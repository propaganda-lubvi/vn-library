using System.Windows;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Inbox;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.40 Add from phone in TV Mode. Once a connection code is set (TV Settings › Add from phone), VN Library syncs the phone
/// inbox at start-up and says what happened in the footer. Want to read shows a "From phone" button beside the searches, with
/// a badge while links need attention; it opens a sheet: links that need a choice (several works, nothing found) first, each
/// with its candidates, Try again and Dismiss; then what was added recently (A shows the saved title); Sync now at the end.
/// </summary>
public partial class MainWindow
{
    private void InitPhoneInbox()
    {
        AfterUpdateStart(); // v1.57
        InitSharing(); // v1.59 collections imported on the phone
        InitActivity(); // v1.60 live activity for Your PCs and friends
        PhoneInbox.ExpireKept(); // v1.43 Recently removed keeps entries 30 days, connected or not
        UpdateProfileAvatar();   // v1.43 the header's My Profile avatar
        PhoneInbox.Changed += () => Dispatcher.BeginInvoke(UpdatePhoneButton);
        PhoneInbox.LibrarySnapshot = BuildPhoneLibrary; // v1.57 the Mini App's Library page
        PhoneInbox.LibraryCoverFiles = () => _phoneCoverFiles; // v1.58 their covers as thumbnails (filled by BuildPhoneLibrary)
        TvWantScroll.SizeChanged += (_, e) => { if (e.WidthChanged) FitWantToolbar(); };
        UpdatePhoneButton();
        // v1.42 while VN Library runs: a cheap check every 45 s (adds or removals waiting → sync; Want to read changed here → the
        // phone gets the new list), so changes from the phone arrive without a restart
        Wishlist.Changed += PhoneInbox.WantChanged;
        // v1.46 the check runs on a schedule that follows use (PhonePollPolicy: 5 s with the launcher in front, slower in the
        // background, idle or during a game, backing off when offline or rate-limited) instead of a fixed 45 s
        _phonePoll = new DispatcherTimer(DispatcherPriority.Background);
        _phonePoll.Tick += (_, _) => { _phonePoll.Stop(); _ = CheckPhoneAsync(); };
        Activated += (_, _) => { if (PhoneInbox.Connected && _phoneNextUtc - DateTime.UtcNow > TimeSpan.FromSeconds(3)) SchedulePhoneCheck(TimeSpan.FromSeconds(1), "window activated"); };
        SchedulePhoneCheck(PhonePollPolicy.Background, "start-up"); // the start-up sync below runs first
        if (!PhoneInbox.Connected) return;
        // at start-up, quietly after the first screen is up (the network may still be connecting)
        var t = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(2.5) };
        t.Tick += (_, _) => { t.Stop(); _ = SyncPhoneAsync("start-up", quietWhenNothing: true); };
        t.Start();
    }

    private DispatcherTimer? _phonePoll;
    private DateTime _phoneNextUtc = DateTime.MaxValue;
    private int _phoneFailures;
    private TimeSpan? _phoneRetryAfter;
    private bool _phoneChecking;
    private TimeSpan _phoneLastInterval;

    /// <summary>v1.46 the next phone check, after <paramref name="after"/> or what the policy says now.</summary>
    private void SchedulePhoneCheck(TimeSpan? after = null, string? why = null)
    {
        if (_phonePoll is null) return;
        var since = TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - WindowActivation.LastInputTick()));
        bool game = S.ActiveSession is { HasEnded: false };
        bool active = IsActive || (DebugHooks && Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_ASSUME_ACTIVE") == "1"); // verification: the isolated test window is never active
        var next = after ?? PhonePollPolicy.Next(WindowState == WindowState.Minimized, game, active, since, _phoneFailures, _phoneRetryAfter);
        _phonePoll.Stop();
        _phonePoll.Interval = next;
        _phoneNextUtc = DateTime.UtcNow + next;
        _phonePoll.Start();
        if (why is not null || next != _phoneLastInterval)
            Log.Info($"Add from phone: next check in {next.TotalSeconds:0.#} s ({why ?? (_phoneRetryAfter is not null ? "rate-limited" : _phoneFailures > 0 ? $"{_phoneFailures} failed" : game ? "game running" : active ? "in use" : "background/idle")})");
        _phoneLastInterval = next;
    }

    private async Task CheckPhoneAsync()
    {
        if (_phoneChecking) return;
        _phoneChecking = true;
        try
        {
            if (!PhoneInbox.Connected) return;
            if (await PhoneInbox.CheckAsync() is not { } chk) return; // a sync is already running: just check again later
            if (chk.Failure is InboxRateLimitedException rl) { _phoneFailures++; _phoneRetryAfter = rl.RetryAfter ?? TimeSpan.FromMinutes(1); }
            else if (chk.Failure is not null) { _phoneFailures++; _phoneRetryAfter = null; if (_phoneFailures == 1) Log.Info($"Add from phone: check failed ({chk.Failure.Message}); backing off"); }
            else { if (_phoneFailures > 0) Log.Info("Add from phone: the inbox answers again"); _phoneFailures = 0; _phoneRetryAfter = null; }
            if (chk.Synced is { } r) ReportPhoneSync(r, quietWhenNothing: true);
            if (chk.Failure is null) await CheckGamePhoneAsync(chk.GameOps); // v1.45 Game Shelf's own changes (own endpoints)
        }
        finally { _phoneChecking = false; SchedulePhoneCheck(); }
    }

    private async Task SyncPhoneAsync(string how, bool quietWhenNothing = false)
    {
        var r = await PhoneInbox.SyncAsync(how);
        if (r is null) return;
        ReportPhoneSync(r, quietWhenNothing);
        if (r.Error is null) await SyncGamePhoneAsync(how, force: true); // v1.45
        if (r.Error is null) await SyncAccountProfileAsync(how); // v1.61.2 avatar and username (at most once a minute)
    }

    private void ReportPhoneSync(InboxSyncResult r, bool quietWhenNothing)
    {
        bool nothing = r.Error is null && !r.Changed && r.Waiting == 0;
        if (!(nothing && quietWhenNothing)) _vm.SetStatus(r.Summary, error: r.Error is not null);
        if (r.Imported > 0 && _tv) Cue(UiCue.Confirm, "phone inbox imported");
    }

    private void UpdatePhoneButton()
    {
        bool on = PhoneInbox.Connected;
        int attention = on ? PhoneInbox.State.NeedsAttention.Count() : 0;
        TvWantPhone.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        TvWantPhoneBadge.Visibility = attention > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvWantPhoneBadgeText.Text = attention.ToString();
        FitWantToolbar();
        SyncWantPhoneEntry(); // v1.72
        System.Windows.Automation.AutomationProperties.SetName(TvWantPhone, attention > 0 ? $"Added from phone, {attention} need attention" : "Added from phone");
    }

    private void TvWantPhone_Click(object sender, RoutedEventArgs e) => OpenPhoneSheet(focusKey: null);

    private static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago" : $"{(int)d.TotalDays} d ago";
    }

    private static string ShortLink(string url) => url.Replace("https://", "").Replace("store.steampowered.com/app/", "Steam app ").TrimEnd('/');

    private void OpenPhoneSheet(string? focusKey, FrameworkElement? anchor = null)
    {
        var st = PhoneInbox.State;
        var rows = new List<SheetRow>();
        var attention = st.NeedsAttention.ToList();
        if (attention.Count > 0)
        {
            rows.Add(new SheetRow(null, false, $"Needs attention ({attention.Count})", false, "Needs attention", () => { }) { Heading = true });
            foreach (var r in attention)
                rows.Add(new SheetRow(null, false, ShortLink(r.Url), false, $"Needs attention: {r.Url}. {r.Note}", () => OpenPhoneItemSheet(r))
                { Glyph = "", Note = r.Candidates.Count > 0 ? $"{r.Candidates.Count} matches" : "Not found", Opens = true, Key = $"a{r.Id}" });
        }
        var done = st.Done.Take(12).ToList();
        if (done.Count > 0)
        {
            rows.Add(new SheetRow(null, false, "Recently added", false, "Recently added", () => { }) { Heading = true });
            foreach (var r in done)
            {
                var id = r.VnId;
                rows.Add(new SheetRow(null, false, r.Title ?? (r.VnId is { } v ? Wishlist.Get(v)?.Title : null) ?? ShortLink(r.Url), false, $"{r.Title}: {(r.Status == InboxStatus.Imported ? "added" : "already saved")}",
                    () => { if (id is not null) ShowSavedOnWant(id, "Added from phone"); })
                { Glyph = r.Status == InboxStatus.Imported ? "" : "", Note = (r.Status == InboxStatus.Imported ? "Added " : "Already saved · ") + Ago(r.UpdatedUtc), Key = $"d{r.Id}" });
            }
        }
        // v1.42 titles removed from Want to read on the phone (Restore is on the phone; it brings back the same entry)
        var removed = st.Removals.Where(x => x.Result == "applied" && !RecentlyRemoved.IsFromPc(x)).Take(8).ToList(); // v1.43 not the PC's own
        if (removed.Count > 0)
        {
            rows.Add(new SheetRow(null, false, "Removed from phone", false, "Removed from phone", () => { }) { Heading = true });
            foreach (var r in removed)
                rows.Add(new SheetRow(null, false, r.Title ?? r.VnId, false, $"{r.Title}: removed from Want to read on the phone", () => { })
                { Glyph = "", Note = "Removed " + Ago(r.UpdatedUtc), Key = $"r{r.Id}" });
        }
        rows.Add(new SheetRow(null, false, PhoneInbox.Syncing ? "Syncing…" : "Sync now", false, "Sync now", () => _ = SyncPhoneAndReopen())
        { Glyph = "", Key = "sync", Stay = true, Note = st.LastSyncUtc is { } ls ? $"Last {Ago(ls)}" : null });
        string sub = PhoneInbox.Connection is { } c
            ? $"Links you send to your bot. {(st.LastError is { } err ? $"Last sync failed: {err}" : attention.Count == 0 && done.Count == 0 ? "Nothing has arrived yet." : "")}"
            : "Not connected. TV Settings › Add from phone.";
        if (TvSheetOpen) CloseTvSheet("phone sheet rebuilt", null);
        OpenTvSheet("Added from phone", sub.Trim(), rows, anchor is { IsVisible: true } ? anchor : TvWantPhone, "phone inbox", focusKey: focusKey, width: TvMenuWidth + 120);
        Log.Info($"TV Want to read: Added from phone opened ({attention.Count} need attention, {done.Count} recent)");
    }

    private async Task SyncPhoneAndReopen()
    {
        await SyncPhoneAsync("Sync now");
        if (TvSheetOpen && _tvSheetName == "phone inbox") OpenPhoneSheet("sync");
    }

    /// <summary>A link that needs attention: its candidates (choose one to save it), Try again, Dismiss.</summary>
    private void OpenPhoneItemSheet(InboxRecord r)
    {
        var rows = new List<SheetRow>();
        foreach (var c in r.Candidates)
        {
            var cand = c;
            rows.Add(new SheetRow(null, false, c.Title, false, $"Save {c.Title}", () => _ = ResolvePhoneAsync(r, cand.VnId, $"chose {cand.VnId}"))
            { Glyph = "", Note = (c.Released is { Length: >= 4 } y ? y[..4] : "") + (c.Trial ? " · demo release" : ""), Key = c.VnId });
        }
        rows.Add(new SheetRow(null, false, "Try again", false, "Try again", () => _ = ResolvePhoneAsync(r, null, "Try again")) { Glyph = "", Key = "retry" });
        rows.Add(new SheetRow(null, false, "Dismiss this link", false, "Dismiss this link", () => _ = DismissPhoneAsync(r)) { Glyph = "", Key = "dismiss", Note = "Nothing is saved" });
        OpenTvSheet(ShortLink(r.Url), r.Note ?? "", rows, TvWantPhone, "phone item", back: () => OpenPhoneSheet($"a{r.Id}"), width: TvMenuWidth + 120);
    }

    private async Task ResolvePhoneAsync(InboxRecord r, string? vnId, string how)
    {
        var st = await PhoneInbox.ResolveAsync(r, vnId, how);
        var now = PhoneInbox.State.Get(r.Id);
        _vm.SetStatus(st switch
        {
            InboxStatus.Imported => $"“{now?.Title}” saved to Want to read.",
            InboxStatus.Present => $"“{now?.Title}” was already in Want to read.",
            InboxStatus.Attention => $"Still needs attention: {now?.Note}",
            _ => "VNDB couldn't be reached. The link stays in the inbox.",
        });
        if (st is InboxStatus.Imported or InboxStatus.Present && now?.VnId is { } id) ShowSavedOnWant(id, "Added from phone");
        else OpenPhoneSheet($"a{r.Id}");
    }

    private async Task DismissPhoneAsync(InboxRecord r)
    {
        bool acked = await PhoneInbox.DismissAsync(r);
        _vm.SetStatus(acked ? "The link was dismissed." : "Dismissed here; the inbox is told on the next sync.");
        OpenPhoneSheet(null);
    }

    // ---------- TV Settings › Add from phone ----------

    private List<SetRow> PhoneSettingsRows() =>
    [
        new SetRow { Key = "phonestatus", Label = "Status", Kind = SetKind.Note,
            Value = () => PhoneInbox.Connection is { } c ? $"Connected to {c.Display}" : "Not connected",
            Help = () => PhoneInbox.Connection is null
                ? "Send VNDB or Steam links to your private Telegram bot, even while this PC is off. They are added to Want to read the next time VN Library starts online. Connect with the code your inbox service prints (vnl_inbox.py connect-code)."
                : (PhoneInbox.State.LastSyncUtc is { } t ? $"Last sync {Ago(t)}. " : "Not synced yet. ") + (PhoneInbox.LastResult?.Summary ?? "")
                  // v1.41 the Mini App's read-only list: titles, years and VNDB covers only
                  + (PhoneInbox.State.WantSharedUtc is { } w ? $" Want to read (titles, years and VNDB covers) shared with the phone app {Ago(w)}." : " After each sync the phone app gets a read-only copy of Want to read (titles, years and VNDB covers).") },
        // v1.58 the pairing's result (apart from the sync status above)
        new SetRow { Key = "phonepairresult", Label = "Pairing", Kind = SetKind.Note, Visible = () => _pairResult is not null,
            Value = () => _pairResult is { } pv ? pv.State switch { "ok" => $"Connected at {pv.At:HH:mm}{(_pairAccount is { Length: > 0 } pa ? $" as {pa}" : "")}", "error" => $"Failed: {_pairWhy}", _ => "Pairing…" } : "",
            Help = () => _pairResult is { } pr ? $"{pr.Text} ({pr.At:HH:mm})" : "" },
        // v1.57 a friend's PC (or any PC of an account on a shared service): the one-time code from the Mini App's Account page
        new SetRow { Key = "phonepair", Label = "Pair with code", Kind = SetKind.Action, Verb = "Type",
            Run = () => AskName("Pairing code", "", "Pair", code => ConnectPhone(code, "typed pairing code"), maxLength: 400, freeText: true),
            Help = () => "In Telegram open VN Library › Account (person icon) › Make a pairing code, then type the 8 characters here"
                         + (PhoneInbox.Connection is null && PhoneInbox.DefaultServiceUrl is null ? " with the service address the app shows (for example https://… K7QM-4TZP)." : ".")
                         + " It works once, for 10 minutes." },
        new SetRow { Key = "phonepaste", Label = "Paste connection code", Kind = SetKind.Action, Verb = "Paste",
            Run = () => ConnectPhone(ReadClipboardText(), "pasted"),
            Help = () => "Copy the code (vnlinbox1:… or a full pairing code vnlpair1:…) on this PC, then Paste. It is stored encrypted for your Windows account, never in settings or backups." },
        new SetRow { Key = "phonetype", Label = "Type connection code", Kind = SetKind.Action, Verb = "Type",
            Run = () => AskName("Connection code", "", "Connect", code => ConnectPhone(code, "typed"), maxLength: 400, freeText: true),
            Help = () => "The on-screen keyboard (or a keyboard)." },
        new SetRow { Key = "phonesync", Label = "Sync now", Kind = SetKind.Action, Verb = "Sync", Visible = () => PhoneInbox.Connected,
            Run = () => _ = SyncPhoneAsync("TV Settings"), Help = () => "VN Library also syncs every time it starts." },
        new SetRow { Key = "phoneoff", Label = "Disconnect", Kind = SetKind.Action, Verb = "Disconnect", Visible = () => PhoneInbox.Connected,
            Run = () => { PhoneInbox.Disconnect(); _vm.SetStatus("Add from phone disconnected. Links stay in your inbox."); if (TvSettingsOpen) RefreshSetRows(); },
            Help = () => "Forgets the connection on this PC. Links you already sent stay in the inbox until you connect again." },
    ];

    private static string ReadClipboardText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (Exception ex) { Log.Warn($"Add from phone: clipboard not read ({ex.GetType().Name})"); return ""; }
    }

    private void ConnectPhone(string code, string how)
    {
        if (!code.TrimStart().StartsWith(InboxConnection.CodePrefix, StringComparison.Ordinal)) { _ = PairPhoneAsync(code, how); return; } // v1.57 a pairing code
        if (PhoneInbox.Connect(code) is not { } c)
        {
            _vm.SetStatus("That isn't a connection code (vnlinbox1:…, HTTPS address).", error: true);
            return;
        }
        _vm.SetStatus($"Add from phone connected to {c.Display}. Syncing…");
        Log.Info($"Add from phone: connection code {how}");
        if (TvSettingsOpen) RefreshSetRows();
        _ = SyncPhoneAsync("just connected");
    }

    /// <summary>v1.57 exchanges a pairing code from the Mini App for this PC's own token, then syncs.</summary>
    private async Task PairPhoneAsync(string code, string how)
    {
        // v1.58 the pairing's own result, shown after the request completes (a row in Settings › Add from phone and a toast), apart
        // from the queue's sync messages ("nothing new"); the on-screen keyboard closing is no longer the only sign
        _pairResult = ("busy", "Pairing with your phone app…", DateTime.Now);
        if (TvSettingsOpen) RefreshSetRows();
        (InboxConnection? c, string? account, string? error) r;
        try { r = await PhoneInbox.PairAsync(code); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.IO.IOException)
        {
            r = (null, null, "The phone service couldn't be reached. Check this PC's internet connection, then Pair with code again.");
            Log.Warn($"Add from phone: pairing request failed ({ex.GetType().Name})");
        }
        var (c, account, error) = r;
        if (c is null)
        {
            string why = error ?? "That isn't a pairing code.";
            _pairWhy = why;
            _pairResult = ("error", $"{why} Make a new code in Telegram (VN Library › Account › Make a pairing code), then Pair with code again within 10 minutes.", DateTime.Now);
            Log.Info($"Add from phone: pairing result shown: failed ({why})");
            if (_tv) ShowTvToast("Pairing failed", ok: false, sub: why);
            if (TvSettingsOpen) RefreshSetRows();
            return;
        }
        Log.Info($"Add from phone: {how}");
        _pairAccount = account;
        _pairResult = ("ok", $"Paired with your phone app{(account is { Length: > 0 } ? $" as {account}" : "")} ({c.Display}). This PC now appears under Account › Your PCs.", DateTime.Now);
        Log.Info($"Add from phone: pairing result shown: connected{(account is { Length: > 0 } ? $" as {account}" : "")}");
        if (_tv) ShowTvToast("Connected to your phone app", ok: true, sub: account is { Length: > 0 } ? $"Account: {account}" : c.Display);
        if (TvSettingsOpen) RefreshSetRows();
        await SyncPhoneAsync("just paired");
        if (TvSettingsOpen) RefreshSetRows();
    }

    /// <summary>v1.58 the last pairing attempt in this session: "busy", "ok" or "error", its message and time.</summary>
    private (string State, string Text, DateTime At)? _pairResult;
    private string? _pairWhy, _pairAccount;

    /// <summary>
    /// v1.57 what the Mini App's Library page shows: each title's name, shelf, VNDB / store id, edition, status, favourite, play time,
    /// last played, year and a PUBLIC cover address (VNDB's, or Steam's library art), plus collection names and members. Executables,
    /// paths, saves, screenshots and your own artwork files never leave this PC.
    /// </summary>
    private System.Text.Json.Nodes.JsonObject BuildPhoneLibrary()
    {
        var items = new System.Text.Json.Nodes.JsonArray();
        var seen = new HashSet<Guid>();
        var coverFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(EntryViewModel e, string shelf)
        {
            if (!seen.Add(e.Id)) return;
            var m = e.Model;
            if (S.Paths.ResolveArt(m.EffectiveCoverFile) is { } cf && System.IO.File.Exists(cf)) coverFiles[e.Id.ToString("N")] = cf; // v1.58 the cover this PC shows (never sent as a path)
            string? cover = m.Vndb?.CoverUrl is { } cu && cu.StartsWith("https://", StringComparison.Ordinal) ? cu
                : m.SteamAppId is int app ? $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{app}/library_600x900_2x.jpg" : null;
            int? year = m.Vndb?.Released is { Length: >= 4 } r && int.TryParse(r[..4], out var y) ? y : null;
            items.Add(new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = e.Id.ToString("N"), ["title"] = e.Title, ["shelf"] = shelf, ["vnId"] = m.VndbId,
                ["gameId"] = shelf == "games" && m.SteamAppId is int sa ? $"steam:{sa}" : null,
                ["edition"] = e.EditionIsGeneric ? null : e.Edition, ["status"] = e.HasStatus ? e.StatusText : null, ["favorite"] = m.Favorite,
                ["playMinutes"] = (e.EffectivePlaySeconds ?? 0) / 60, ["lastPlayedUtc"] = e.EffectiveLastPlayedUtc?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["year"] = year, ["coverUrl"] = cover, ["coverSexual"] = m.Vndb?.CoverSensitive == true ? 2 : 0,
                // v1.58.1 what the Mini App's Details needs for a title without VNDB data (an installed demo): its Steam app, whether
                // it is a demo, and the full game Steam names for it; the service reads the store pages itself. Sent for every title,
                // so an existing entry picks it up on the next sync without being added again.
                ["steamAppId"] = m.SteamAppId, ["demo"] = m.IsDemo ? true : null, ["baseSteamAppId"] = m.IsDemo ? m.Demo?.FullSteamAppId : null,
                // v1.59 a card with no copy on this PC yet (added from Want to read): the Mini App says "Not installed"
                ["notInstalled"] = HasNoLaunch(m) ? true : null,
            });
        }
        var vn = GamesActive ? _shelfVn : _vm.Entries.ToList();
        var games = (GamesActive ? _vm.Entries.ToList() : _shelfGames).Where(e => !_steamView.ContainsKey(e.Id)).ToList();
        foreach (var e in vn) Add(e, "vn");
        foreach (var e in games) Add(e, "games");
        // the current shelf's collections (Favorites and your own, manual and smart); All games and the other built-ins are left out
        var cols = new System.Text.Json.Nodes.JsonArray();
        foreach (var t in CollectionTiles().Where(t => t.Id is not null && (!t.BuiltIn || t.Id == SmartCollections.Favorites.Id)))
            cols.Add(new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = t.Id!.Value.ToString("N"), ["name"] = t.Name, ["shelf"] = GamesActive ? "games" : "vn", ["smart"] = t.Rule is not null,
                // v1.60 the revision a phone edit must still match (manual collections only)
                ["rev"] = t.Rule is null && !t.BuiltIn && _vm.Collections.Get(t.Id!.Value) is { } lc ? Core.Models.CollectionSet.Rev(lc) : null,
                ["ids"] = new System.Text.Json.Nodes.JsonArray(t.Games.Select(g => (System.Text.Json.Nodes.JsonNode?)g.Id.ToString("N")).ToArray()),
            });
        _phoneCoverFiles = coverFiles;
        return new System.Text.Json.Nodes.JsonObject { ["generatedUtc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), ["items"] = items, ["collections"] = cols };
    }
}
