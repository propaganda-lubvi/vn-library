using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VNLibrary.Core.Vndb;

public enum VndbErrorKind { Offline, Timeout, RateLimited, Server, BadResponse }

public sealed class VndbException(VndbErrorKind kind, string message, TimeSpan? retryAfter = null, Exception? inner = null) : Exception(message, inner)
{
    public VndbErrorKind Kind { get; } = kind;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// Minimal client for the VNDB Kana API (https://api.vndb.org/kana). All calls are asynchronous with a timeout;
/// failures become <see cref="VndbException"/> with a user-facing message. Requests are serialized and spaced out
/// to stay well under VNDB's rate limit (200 requests per 5 minutes).
/// </summary>
public sealed class VndbClient : IDisposable
{
    public const string DefaultEndpoint = "https://api.vndb.org/kana/";
    private const string VnFields = "id,title,alttitle,released,languages,description,image.url,image.dims,image.sexual,image.violence,screenshots.url,screenshots.dims,screenshots.sexual,screenshots.violence,screenshots.thumbnail,screenshots.release.id,length,length_minutes,length_votes,tags.name,tags.rating,tags.spoiler,tags.category,tags.lie,rating,votecount,developers.name," +
        "relations.id,relations.title,relations.released,relations.relation,relations.relation_official"; // v1.32 Previous work / Sequel links
    private const string ReleaseFields = "id,title,alttitle,released,languages.lang,languages.mtl,platforms,extlinks.name,extlinks.id,vns.id,vns.title,vns.rtype,patch,official,freeware,minage";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _spacing;
    private DateTime _lastRequest = DateTime.MinValue;

    public VndbClient(HttpMessageHandler? handler = null, string endpoint = DefaultEndpoint, TimeSpan? timeout = null, TimeSpan? spacing = null)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, ConnectCallback = RaceConnectAsync, MaxConnectionsPerServer = 6, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, disposeHandler: true)
        {
            BaseAddress = new Uri(endpoint),
            Timeout = System.Threading.Timeout.InfiniteTimeSpan, // per-request timeouts below, so cancellation and timeout are distinguishable
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VNLibrary", typeof(VndbClient).Assembly.GetName().Version?.ToString(3) ?? "1"));
        Timeout = timeout ?? TimeSpan.FromSeconds(15);
        _spacing = spacing ?? TimeSpan.FromMilliseconds(300);
    }

    public TimeSpan Timeout { get; }

    /// <summary>
    /// v1.31 connects like "Happy Eyeballs": every resolved address (IPv4 first, then IPv6) is tried, the next one 250 ms after the
    /// previous started, and the first to connect wins. Cause: on a network where IPv6 is broken, a connection to t.vndb.org's
    /// IPv6 address could hang for Windows' ~21 s connect timeout before failing, so screenshots appeared late or never (seen on
    /// the owner's TV and reproduced here: "connection attempt failed … (t.vndb.org:443)" after 21 s while IPv4 connects in 40 ms).
    /// </summary>
    internal static async ValueTask<Stream> RaceConnectAsync(SocketsHttpConnectionContext ctx, CancellationToken ct)
    {
        var addrs = await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct).ConfigureAwait(false);
        var ordered = addrs.Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Concat(addrs.Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)).ToList();
        if (ordered.Count == 0) throw new HttpRequestException($"No address for {ctx.DnsEndPoint.Host}");
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
        all.CancelAfter(TimeSpan.FromSeconds(12));
        var attempts = new List<Task<System.Net.Sockets.Socket>>();
        Exception? last = null;
        async Task<System.Net.Sockets.Socket> One(System.Net.IPAddress ip, int delayMs)
        {
            if (delayMs > 0) await Task.Delay(delayMs, all.Token).ConfigureAwait(false);
            var sock = new System.Net.Sockets.Socket(ip.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { await sock.ConnectAsync(ip, ctx.DnsEndPoint.Port, all.Token).ConfigureAwait(false); return sock; }
            catch (Exception ex) when (ex is not OperationCanceledException || !all.IsCancellationRequested || sw.ElapsedMilliseconds > 5000) { sock.Dispose(); Log.Info($"VNDB connect {ctx.DnsEndPoint.Host} {ip} failed after {sw.ElapsedMilliseconds} ms: {ex.GetType().Name} {ex.Message}"); throw; }
            catch { sock.Dispose(); throw; }
        }
        for (int i = 0; i < ordered.Count; i++) attempts.Add(One(ordered[i], i * 250));
        var pending = attempts.ToList();
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(done);
            if (done.IsCompletedSuccessfully)
            {
                all.Cancel(); // the others stop; any that still connect are closed
                foreach (var other in pending) _ = other.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); }, TaskScheduler.Default);
                return new System.Net.Sockets.NetworkStream(done.Result, ownsSocket: true);
            }
            last = done.Exception?.InnerException ?? last;
        }
        ct.ThrowIfCancellationRequested();
        throw new HttpRequestException($"Couldn't connect to {ctx.DnsEndPoint.Host}:{ctx.DnsEndPoint.Port}", last);
    }

    // ---------- Queries ----------

    /// <summary>Releases whose Steam link is this AppID.</summary>
    public async Task<List<VndbRelease>> ReleasesBySteamAppIdAsync(int appId, CancellationToken ct = default)
    {
        var res = await QueryAsync("release", new JsonArray("extlink", "=", new JsonArray("steam", appId)), ReleaseFields, 25, ct, sort: "released");
        return res.Select(ParseRelease).ToList();
    }

    public async Task<List<VndbVn>> SearchVnsAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return new();
        var trimmed = query.Trim();
        var id = VndbLink.ParseWorkId(trimmed); // v1.67 also V88 and a pasted VNDB work URL
        JsonNode filter = id is not null
            ? new JsonArray("id", "=", id)
            : new JsonArray("search", "=", trimmed);
        var res = await QueryAsync("vn", filter, "id,title,alttitle,released,languages,image.url,image.dims,image.sexual,image.violence", 15, ct, sort: filter[0]!.GetValue<string>() == "search" ? "searchrank" : null);
        return res.Select(ParseVn).ToList();
    }

    /// <summary>v1.75 releases whose title matches a query (VNDB's release title search), for verified edition matches.</summary>
    public async Task<List<VndbRelease>> SearchReleasesAsync(string query, int results, CancellationToken ct = default) =>
        (await QueryAsync("release", new JsonArray("search", "=", query.Trim()), ReleaseFields, Math.Clamp(results, 1, 50), ct, sort: "searchrank")).Select(ParseRelease).ToList();

    public async Task<VndbVn?> GetVnAsync(string id, CancellationToken ct = default) =>
        (await QueryAsync("vn", new JsonArray("id", "=", id), VnFields, 1, ct)).Select(ParseVn).FirstOrDefault();

    /// <summary>v1.34 several works at once (at most 100) with the full fields (synopsis, screenshots, tags, relations): one request
    /// for a whole Discover result set, so the rail's art and each title's preview don't need a request per title.</summary>
    public async Task<List<VndbVn>> GetVnsAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var list = ids.Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        if (list.Count == 0) return new();
        JsonNode filter = list.Count == 1 ? new JsonArray("id", "=", list[0]) : new JsonArray(new JsonNode[] { "or" }.Concat(list.Select(i => (JsonNode)new JsonArray("id", "=", i))).ToArray());
        return (await QueryAsync("vn", filter, VnFields, list.Count, ct)).Select(ParseVn).ToList();
    }

    public async Task<List<VndbRelease>> ReleasesForVnAsync(string vnId, CancellationToken ct = default)
    {
        var res = await QueryAsync("release", new JsonArray("vn", "=", new JsonArray("id", "=", vnId)), ReleaseFields, 100, ct, sort: "released");
        return res.Select(ParseRelease).ToList();
    }

    public async Task<VndbRelease?> GetReleaseAsync(string id, CancellationToken ct = default) =>
        (await QueryAsync("release", new JsonArray("id", "=", id), ReleaseFields, 1, ct)).Select(ParseRelease).FirstOrDefault();

    // ---------- v1.19 discovery ----------

    /// <summary>Works matching a filter, with the discovery fields (best rated first by default).</summary>
    public async Task<List<DiscoverVn>> DiscoverAsync(JsonNode filters, string fields, int results, CancellationToken ct, string? sort = "rating", bool reverse = true) =>
        (await QueryAsync("vn", filters, fields, Math.Clamp(results, 1, 100), ct, sort, reverse)).Select(ParseDiscover).Where(v => v.Id.Length > 0).ToList();

    /// <summary>Works by id (at most 100), with the given fields.</summary>
    public async Task<List<DiscoverVn>> DiscoverByIdsAsync(IEnumerable<string> ids, string fields, CancellationToken ct)
    {
        var list = ids.Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        if (list.Count == 0) return new();
        JsonNode filter = list.Count == 1 ? new JsonArray("id", "=", list[0]) : new JsonArray(new JsonNode[] { "or" }.Concat(list.Select(i => (JsonNode)new JsonArray("id", "=", i))).ToArray());
        return (await QueryAsync("vn", filter, fields, list.Count, ct)).Select(ParseDiscover).ToList();
    }

    /// <summary>Tags by name (for the discovery tag box).</summary>
    public async Task<List<DiscoverTag>> SearchTagsAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return new();
        var res = await QueryAsync("tag", new JsonArray("search", "=", query.Trim()), "id,name,category,searchable", 10, ct, sort: "searchrank");
        return res.Where(n => Bool(n["searchable"]) != false)
            .Select(n => new DiscoverTag(Str(n["id"]) ?? "", Str(n["name"]) ?? "", 0, 0, false, Str(n["category"]) ?? "")).Where(t => t.Id.Length > 0).ToList();
    }

    internal static DiscoverVn ParseDiscover(JsonNode n) => new(Str(n["id"]) ?? "", Str(n["title"]) ?? "")
    {
        AltTitle = Str(n["alttitle"]),
        Released = Str(n["released"]),
        Languages = (n["languages"] as JsonArray)?.Select(x => Str(x)).Where(x => x is not null).Select(x => x!).ToList() ?? new List<string>(),
        ImageUrl = Str(n["image"]?["url"]),
        ThumbnailUrl = Str(n["image"]?["thumbnail"]),
        Platforms = (n["platforms"] as JsonArray)?.Select(x => Str(x)).Where(x => x is not null).Select(x => x!).ToList() ?? new List<string>(),
        ImageSexual = Num(n["image"]?["sexual"]),
        ImageViolence = Num(n["image"]?["violence"]),
        LengthCategory = Int(n["length"]),
        LengthMinutes = Int(n["length_minutes"]),
        LengthVotes = Int(n["length_votes"]) ?? 0,
        Rating = n["rating"] is JsonValue rv && rv.TryGetValue<double>(out var rr) ? rr : null,
        VoteCount = Int(n["votecount"]) ?? 0,
        Tags = (n["tags"] as JsonArray)?.OfType<JsonObject>()
            .Select(t => new DiscoverTag(Str(t["id"]) ?? "", Str(t["name"]) ?? "", Num(t["rating"]), (int)Num(t["spoiler"]), Bool(t["lie"]) ?? false, Str(t["category"]) ?? ""))
            .Where(t => t.Id.Length > 0).ToList() ?? new List<DiscoverTag>(),
        Developers = (n["developers"] as JsonArray)?.OfType<JsonObject>().Select(d => (Str(d["id"]) ?? "", Str(d["name"]) ?? "")).Where(d => d.Item1.Length > 0).ToList() ?? new List<(string, string)>(),
        Relations = (n["relations"] as JsonArray)?.OfType<JsonObject>()
            .Select(r => (Str(r["id"]) ?? "", Str(r["title"]) ?? "", Str(r["relation"]) ?? "", Bool(r["relation_official"]) ?? true)).Where(r => r.Item1.Length > 0).ToList()
            ?? new List<(string, string, string, bool)>(),
    };

    /// <summary>Download an image (cover/screenshot) to <paramref name="path"/>. Max 30 MB.</summary>
    public async Task DownloadAsync(string url, string path, CancellationToken ct = default)
    {
        var uri = new Uri(url);
        if (!Steam.ImageHosts.Allowed(uri)) // v1.58.1 vndb.org, and the Steam store's own image hosts (Steam store screenshots in Details)
            throw new VndbException(VndbErrorKind.BadResponse, "Only images hosted on vndb.org or the Steam store are downloaded.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            using var resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            ThrowForStatus(resp);
            if (resp.Content.Headers.ContentLength > 30_000_000) throw new VndbException(VndbErrorKind.BadResponse, "The image is too large.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".part";
            await using (var src = await resp.Content.ReadAsStreamAsync(cts.Token))
            await using (var dst = File.Create(tmp))
            {
                var buf = new byte[81920]; long total = 0; int n;
                while ((n = await src.ReadAsync(buf, cts.Token)) > 0)
                {
                    total += n;
                    if (total > 30_000_000) throw new VndbException(VndbErrorKind.BadResponse, "The image is too large.");
                    await dst.WriteAsync(buf.AsMemory(0, n), cts.Token);
                }
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (Translate(ex, ct) is VndbException v) { throw v; }
    }

    // ---------- Transport ----------

    private async Task<List<JsonNode>> QueryAsync(string endpoint, JsonNode filters, string fields, int results, CancellationToken ct, string? sort = null, bool reverse = false)
    {
        var body = new JsonObject { ["filters"] = filters, ["fields"] = fields, ["results"] = results };
        if (sort is not null) body["sort"] = sort;
        if (reverse) body["reverse"] = true;
        var json = body.ToJsonString();

        await _gate.WaitAsync(ct);
        try
        {
            var wait = _lastRequest + _spacing - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _lastRequest = DateTime.UtcNow;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var resp = await _http.PostAsync(endpoint, content, cts.Token);
                ThrowForStatus(resp);
                var text = await resp.Content.ReadAsStringAsync(cts.Token);
                var node = JsonNode.Parse(text);
                var arr = node?["results"] as JsonArray ?? throw new VndbException(VndbErrorKind.BadResponse, "VNDB returned an unexpected response.");
                Log.Info($"VNDB {endpoint} {filters.ToJsonString()} -> {arr.Count} result(s)");
                return arr.Where(n => n is not null).Select(n => n!).ToList();
            }
            catch (Exception ex) when (Translate(ex, ct) is VndbException v)
            {
                Log.Warn($"VNDB {endpoint} failed: {v.Message}");
                throw v;
            }
        }
        finally { _gate.Release(); }
    }

    private static void ThrowForStatus(HttpResponseMessage resp)
    {
        if (resp.IsSuccessStatusCode) return;
        if (resp.StatusCode == (HttpStatusCode)429)
        {
            var retry = resp.Headers.RetryAfter?.Delta ?? (resp.Headers.RetryAfter?.Date is DateTimeOffset d ? d - DateTimeOffset.UtcNow : null);
            throw new VndbException(VndbErrorKind.RateLimited,
                $"VNDB is rate-limiting requests. Try again in {(retry is TimeSpan r && r > TimeSpan.Zero ? $"{Math.Ceiling(r.TotalSeconds)} seconds" : "a minute")}.", retry);
        }
        if ((int)resp.StatusCode >= 500) throw new VndbException(VndbErrorKind.Server, $"VNDB is having trouble right now (HTTP {(int)resp.StatusCode}). Try again later.");
        throw new VndbException(VndbErrorKind.BadResponse, $"VNDB rejected the request (HTTP {(int)resp.StatusCode}).");
    }

    /// <summary>Map transport exceptions to <see cref="VndbException"/>; user cancellation passes through.</summary>
    private VndbException? Translate(Exception ex, CancellationToken userToken) => ex switch
    {
        VndbException v => v,
        OperationCanceledException when userToken.IsCancellationRequested => null,
        OperationCanceledException or TimeoutException => new VndbException(VndbErrorKind.Timeout, $"VNDB didn't answer within {Timeout.TotalSeconds:0} seconds. Check your connection and try again.", inner: ex),
        HttpRequestException h => new VndbException(VndbErrorKind.Offline, "Couldn't reach VNDB. You may be offline; cached details still work.", inner: h),
        JsonException j => new VndbException(VndbErrorKind.BadResponse, "VNDB returned an unreadable response.", inner: j),
        IOException io => new VndbException(VndbErrorKind.Offline, $"Download failed: {io.Message}", inner: io),
        _ => null,
    };

    // ---------- Parsing ----------

    internal static VndbVn ParseVn(JsonNode n) => new(
        Str(n["id"]) ?? "",
        Str(n["title"]) ?? "",
        Str(n["alttitle"]),
        Str(n["released"]),
        Str(n["description"]),
        (n["languages"] as JsonArray)?.Select(x => Str(x)).Where(x => x is not null).Select(x => x!).ToList() ?? new List<string>(),
        n["image"] is JsonObject img ? ParseImage(img) : null,
        (n["screenshots"] as JsonArray)?.OfType<JsonObject>().Select(ParseImage).Where(i => i is not null).Select(i => i!).ToList() ?? new List<VndbImage>())
    {
        LengthCategory = Int(n["length"]),
        LengthMinutes = Int(n["length_minutes"]),
        LengthVotes = Int(n["length_votes"]) ?? 0,
        Rating = n["rating"] is JsonValue vr && vr.TryGetValue<double>(out var vrr) ? vrr : null, // v1.75 the shared Details facts
        VoteCount = Int(n["votecount"]) ?? 0,
        Developers = (n["developers"] as JsonArray)?.OfType<JsonObject>().Select(d => Str(d["name"]) ?? "").Where(d => d.Length > 0).ToList() ?? new List<string>(),
        Tags = (n["tags"] as JsonArray)?.OfType<JsonObject>()
            .Select(t => new VndbTag(Str(t["name"]) ?? "", Num(t["rating"]), (int)Num(t["spoiler"]), Str(t["category"]) ?? "", Bool(t["lie"]) ?? false))
            .Where(t => t.Name.Length > 0).ToList() ?? new List<VndbTag>(),
        Relations = (n["relations"] as JsonArray)?.OfType<JsonObject>()
            .Select(r => new VndbRelation(Str(r["id"]) ?? "", Str(r["title"]) ?? "", Str(r["relation"]) ?? "", Bool(r["relation_official"]) ?? false, Str(r["released"])))
            .Where(r => r.Id.Length > 0).ToList() ?? new List<VndbRelation>(),
    };

    private static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? (int)Math.Round(d) : null;

    internal static VndbRelease ParseRelease(JsonNode n) => new(
        Str(n["id"]) ?? "",
        Str(n["title"]) ?? "",
        Str(n["alttitle"]),
        Str(n["released"]),
        (n["languages"] as JsonArray)?.OfType<JsonObject>().Select(l => new VndbLanguage(Str(l["lang"]) ?? "?", l["mtl"]?.GetValue<bool>() ?? false)).ToList() ?? new List<VndbLanguage>(),
        (n["platforms"] as JsonArray)?.Select(x => Str(x) ?? "").Where(x => x.Length > 0).ToList() ?? new List<string>(),
        (n["extlinks"] as JsonArray)?.OfType<JsonObject>().Where(l => Str(l["name"]) == "steam")
            .Select(l => int.TryParse(l["id"]?.ToString(), out var id) ? id : 0).Where(id => id > 0).ToList() ?? new List<int>(),
        (n["vns"] as JsonArray)?.OfType<JsonObject>().Select(v => (Str(v["id"]) ?? "", Str(v["title"]) ?? "")).ToList() ?? new List<(string, string)>(),
        Patch: Bool(n["patch"]) ?? false,
        Official: Bool(n["official"]) ?? true,
        Freeware: Bool(n["freeware"]) ?? false,
        MinAge: n["minage"] is JsonValue ma && ma.TryGetValue<int>(out var age) ? age : null,
        // v1.39 VNDB's release type per work ("complete", "partial" or "trial"): a trial is a demo of that work
        RTypes: (n["vns"] as JsonArray)?.OfType<JsonObject>().Where(v => Str(v["id"]) is { Length: > 0 } && Str(v["rtype"]) is { Length: > 0 })
            .GroupBy(v => Str(v["id"])!.ToLowerInvariant()).ToDictionary(g => g.Key, g => Str(g.First()["rtype"])!.ToLowerInvariant()));

    private static bool? Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static VndbImage? ParseImage(JsonObject o)
    {
        var url = Str(o["url"]);
        if (url is null) return null;
        int w = 0, h = 0;
        if (o["dims"] is JsonArray d && d.Count == 2) { w = d[0]!.GetValue<int>(); h = d[1]!.GetValue<int>(); }
        return new VndbImage(url, w, h, Num(o["sexual"]), Num(o["violence"]), Str(o["thumbnail"]), Str(o["release"]?["id"]));
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    public void Dispose() { _http.Dispose(); _gate.Dispose(); }
}
