using System.Diagnostics;
using System.Windows.Forms;

// FakeGame [--handoff] [--seconds N] [--nowindow N] [--topmost] [--rect x,y,w,h] [--linger N] [--hang N] [--retop] [--title T] [--delay N]
//   --handoff   start a copy of itself (without --handoff) and exit at once, like a launcher stub
//   --seconds N close the window after N seconds (default: stay open until closed)
//   --nowindow N exit after N seconds without ever showing a window (a crash / untracked hand-off)
// v1.38 (focus and stacking checks):
//   --topmost   an always-on-top window, like a fullscreen visual-novel engine
//   --retop     put itself back on top every 300 ms (a game that insists)
//   --rect      window position and size in pixels
//   --linger N  after the window closes, the process stays alive N seconds (a game that exits slowly)
//   --hang N    after N seconds the UI thread stops pumping messages for good (a game that stops responding)
//   --delay N   show the window only after N seconds (a slow start)
//   --title T   window title
// v1.60.2 (overlay checks):
//   --image P   paint the window with picture P (zoomed to fill): a bright or a dark scene
//   --scene S   paint a built-in scene: bright (day sky, hills, dark dialogue text) or dark (night, lit windows, light text),
//               with a 4 px magenta frame on the client edges (the dim must cover the last pixels)
//   --framed    keep the normal window frame and title bar with --rect (a windowed game; the overlay covers only the client area)
//   --motion    a block sweeps across the bottom of the window (motion stays visible under the dim)
static string? Opt(string[] v, string n) { int i = Array.IndexOf(v, n); return i >= 0 && i + 1 < v.Length ? v[i + 1] : null; }

var a = args;
// v1.82 (launch checks): with VNL_FAKEGAME_NOTE set, append "<exe>|<working directory>|<args>" to that file first
if (Environment.GetEnvironmentVariable("VNL_FAKEGAME_NOTE") is { Length: > 0 } note)
    try { File.AppendAllText(note, $"{Environment.ProcessPath}|{Environment.CurrentDirectory}|{string.Join(" ", a)}{Environment.NewLine}"); } catch (IOException) { }
if (a.Contains("--handoff"))
{
    var rest = string.Join(" ", a.Where(x => x != "--handoff"));
    Process.Start(new ProcessStartInfo(Environment.ProcessPath!, rest) { UseShellExecute = false })?.Dispose();
    return;
}
if (Opt(a, "--nowindow") is { } nw) { Thread.Sleep(TimeSpan.FromSeconds(double.Parse(nw))); return; }
if (Opt(a, "--delay") is { } dl) Thread.Sleep(TimeSpan.FromSeconds(double.Parse(dl)));

ApplicationConfiguration.Initialize();
int[] rc = Opt(a, "--rect")?.Split(',').Select(int.Parse).ToArray() ?? [4200, 1300, 640, 360];
var f = new Form { Text = Opt(a, "--title") ?? "VN Library test game", StartPosition = FormStartPosition.Manual, Left = rc[0], Top = rc[1], Width = rc[2], Height = rc[3],
    BackColor = System.Drawing.Color.FromArgb(30, 20, 40), TopMost = a.Contains("--topmost") };
if (a.Contains("--rect") && !a.Contains("--framed")) f.FormBorderStyle = FormBorderStyle.None;
if (Opt(a, "--image") is { } img && File.Exists(img)) { f.BackgroundImage = System.Drawing.Image.FromFile(img); f.BackgroundImageLayout = ImageLayout.Stretch; f.BackColor = System.Drawing.Color.Black; }
if (Opt(a, "--scene") is { } sc) f.Paint += (_, e) => Scene(e.Graphics, f.ClientSize, sc == "bright");
f.Resize += (_, _) => f.Invalidate();
if (a.Contains("--motion"))
{
    var block = new Panel { BackColor = System.Drawing.Color.FromArgb(255, 210, 60), Width = 80, Height = 24 };
    f.Controls.Add(block);
    var mt = new System.Windows.Forms.Timer { Interval = 33 };
    mt.Tick += (_, _) => { block.Top = f.ClientSize.Height - 40; block.Left = (block.Left + 8) % Math.Max(1, f.ClientSize.Width); };
    mt.Start();
}
if (Opt(a, "--scene") is null) f.Controls.Add(new Label { Text = f.Text, ForeColor = System.Drawing.Color.White, AutoSize = true, Left = 24, Top = 24, Font = new System.Drawing.Font("Segoe UI", 20) });
if (Opt(a, "--seconds") is { } s)
{
    var t = new System.Windows.Forms.Timer { Interval = (int)(double.Parse(s) * 1000) };
    t.Tick += (_, _) => f.Close();
    t.Start();
}
if (a.Contains("--retop"))
{
    var t = new System.Windows.Forms.Timer { Interval = 300 };
    t.Tick += (_, _) => { f.TopMost = false; f.TopMost = true; };
    t.Start();
}
if (Opt(a, "--hang") is { } hg)
{
    var t = new System.Windows.Forms.Timer { Interval = (int)(double.Parse(hg) * 1000) };
    t.Tick += (_, _) => Thread.Sleep(Timeout.Infinite);
    t.Start();
}
Application.Run(f);
if (Opt(a, "--linger") is { } lg) Thread.Sleep(TimeSpan.FromSeconds(double.Parse(lg)));

static void Scene(System.Drawing.Graphics g, System.Drawing.Size sz, bool bright)
{
    int w = Math.Max(1, sz.Width), h = Math.Max(1, sz.Height);
    using (var sky = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Rectangle(0, 0, w, h),
        bright ? System.Drawing.Color.FromArgb(250, 250, 255) : System.Drawing.Color.FromArgb(10, 12, 30),
        bright ? System.Drawing.Color.FromArgb(150, 200, 255) : System.Drawing.Color.FromArgb(30, 30, 60), 90f))
        g.FillRectangle(sky, 0, 0, w, h);
    using var b1 = new System.Drawing.SolidBrush(bright ? System.Drawing.Color.FromArgb(255, 230, 120) : System.Drawing.Color.FromArgb(225, 225, 240));
    g.FillEllipse(b1, w * 0.72f, h * 0.1f, h * 0.22f, h * 0.22f);
    using var ground = new System.Drawing.SolidBrush(bright ? System.Drawing.Color.FromArgb(110, 190, 90) : System.Drawing.Color.FromArgb(25, 25, 35));
    g.FillRectangle(ground, 0, h * 0.72f, w, h);
    using var house = new System.Drawing.SolidBrush(bright ? System.Drawing.Color.FromArgb(200, 90, 70) : System.Drawing.Color.FromArgb(45, 42, 66));
    using var lamp = new System.Drawing.SolidBrush(bright ? System.Drawing.Color.FromArgb(90, 140, 220) : System.Drawing.Color.FromArgb(240, 200, 90));
    for (int i = 0; i < 6; i++) { float x = w * (0.06f + i * 0.155f); g.FillRectangle(house, x, h * 0.5f, w * 0.1f, h * 0.22f); g.FillRectangle(lamp, x + w * 0.03f, h * 0.56f, w * 0.03f, h * 0.05f); }
    using var box = new System.Drawing.SolidBrush(bright ? System.Drawing.Color.White : System.Drawing.Color.Black);
    g.FillRectangle(box, w * 0.03f, h * 0.8f, w * 0.94f, h * 0.15f);
    using var ink = new System.Drawing.SolidBrush(bright ? System.Drawing.Color.FromArgb(30, 30, 40) : System.Drawing.Color.FromArgb(240, 240, 240));
    using var big = new System.Drawing.Font("Segoe UI", Math.Max(8, h * 0.05f), System.Drawing.GraphicsUnit.Pixel);
    using var small = new System.Drawing.Font("Segoe UI", Math.Max(8, h * 0.032f), System.Drawing.GraphicsUnit.Pixel);
    g.DrawString(bright ? "Bright scene" : "Dark scene", big, ink, w * 0.04f, h * 0.06f);
    g.DrawString("“The blossoms fall at five centimetres per second.”", small, ink, w * 0.05f, h * 0.83f);
    using var edge = new System.Drawing.Pen(System.Drawing.Color.Magenta, 4) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
    g.DrawRectangle(edge, 0, 0, w - 1, h - 1);
}
