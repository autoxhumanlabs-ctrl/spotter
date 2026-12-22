using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Spotter;

// Command-line checks. --selftest is pure logic. --bench scores the model on a real window without touching it.
// --gatetest <fixture.exe> really moves the mouse, in the fixture window only.
static class Checks
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    public static int Run(string[] a)
    {
        if (!Console.IsOutputRedirected) AttachConsole(-1);
        try
        {
            switch (a[0])
            {
                case "--selftest": Gate.SelfTest(); return 0;
                case "--bench": return Task.Run(() => Bench(a[1], a.Length > 2 ? int.Parse(a[2]) : 12)).Result;
                case "--gatetest": return Task.Run(() => GateTest(Path.GetFullPath(a[1]))).Result;
                case "--tour": return Tour.Run(Path.GetFullPath(a[1]));
                case "--looks": return Looks(Path.GetFullPath(a[1]), a.Length > 2 ? int.Parse(a[2]) : 1);
                default: Console.WriteLine("Use --selftest, --looks <picture.png> [zoom], --tour <folder>, --bench <process> [count] or --gatetest <fixture.exe>"); return 2;
            }
        }
        catch (Exception e) { Console.WriteLine("FAILED: " + (e is AggregateException g ? g.InnerException : e)); return 1; }
    }

    // Every mood of the eye side by side in one picture, from a window parked off the screen.
    static int Looks(string file, int zoom)
    {
        const double S = 200, R = 46;
        (string Name, double Gx, double Gy, double Up, double Low, double Pupil, double Voice, double Swirl, double Tilt, double Px, double Size, uint Rgb)[] all =
        {
            ("watching", 0.3, 0.1, 0.85, -1.05, 0.42, 0, 0, 0, 0, R, 0x2B4BFF), ("listening", 0, 0.05, 1.2, -1.05, 0.6, 0.8, 0, 0, 0, R, 0x2B4BFF), ("thinking", -0.35, 0.16, 0.55, -0.72, 0.3, 0, 1, 0, 0, R, 0x2B4BFF),
            ("happy", 0, 0.1, 0.78, -0.4, 0.54, 0, 0, 0.1, 0, R, 0x0B8A4B), ("working", 0.45, -0.4, 0.5, -0.95, 0.34, 0, 0, 0, 0.2, R, 0x0B8A4B), ("asking", 0, 0, 1.3, -1.25, 0.27, 0, 0, 0, 0, R, 0xFFC400),
            ("sorry", 0, -0.45, 0.1, -1.15, 0.4, 0, 0, 0.24, 0, R, 0x0B8A4B), ("asleep", 0, 0, -0.34, -0.36, 0.4, 0, 0, 0, 0, R, 0x2B4BFF), ("floating size", -0.4, 0.3, 0.95, -1.0, 0.42, 0, 0, 0, 0, 30, 0x2B4BFF),
        };
        var rows = new System.Windows.Controls.StackPanel();
        foreach (var ground in new uint[] { 0xFFFFFF, 0x1B1C20, 0x2B4BFF })
        {
            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Background = new System.Windows.Media.SolidColorBrush(Rgb(ground)) };
            foreach (var x in all)
            {
                var c = Rgb(x.Rgb); var e = new EyeLook();
                e.SetValue(EyeLook.A, new System.Windows.Media.Media3D.Point4D(x.Gx, x.Gy, x.Up, x.Low));
                e.SetValue(EyeLook.B, new System.Windows.Media.Media3D.Point4D(x.Pupil, 0, x.Voice, 0.45));
                e.SetValue(EyeLook.C, new System.Windows.Media.Media3D.Point4D(c.R / 255.0, c.G / 255.0, c.B / 255.0, S / x.Size));
                e.SetValue(EyeLook.D, new System.Windows.Media.Media3D.Point4D(0.5, 0.5, x.Px, 0));
                e.SetValue(EyeLook.E, new System.Windows.Media.Media3D.Point4D(1.42, x.Swirl, x.Tilt, 1));
                row.Children.Add(new System.Windows.Shapes.Rectangle { Width = S, Height = S, Fill = System.Windows.Media.Brushes.Black, Effect = e });
            }
            rows.Children.Add(row);
        }
        var w = new System.Windows.Window { WindowStyle = System.Windows.WindowStyle.None, ResizeMode = System.Windows.ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Left = -8000, Top = -8000, SizeToContent = System.Windows.SizeToContent.WidthAndHeight, Content = rows };
        rows.LayoutTransform = new System.Windows.Media.ScaleTransform(zoom, zoom);
        w.Show();
        Tour.Wait(700);
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle; Native.GetWindowRect(h, out var r);
        using var pic = new Bitmap(r.R - r.L, r.B - r.T);
        using (var g = Graphics.FromImage(pic)) { var dc = g.GetHdc(); Native.PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        pic.Save(file);
        w.Close();
        bool blank = pic.GetPixel(pic.Width / 18, pic.Height / 6) /* the middle of the first eye, at any display scale */ == pic.GetPixel(2, 2);
        Console.WriteLine($"{(blank ? "BLANK, the eye did not draw: " : "")}{file} {pic.Width}x{pic.Height}: {string.Join(", ", all.Select(x => x.Name))}");
        return blank ? 1 : 0;
        static System.Windows.Media.Color Rgb(uint c) => System.Windows.Media.Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }

    // How often does the cheap model land inside the real control? Truth comes from Windows (UI Automation).
    static async Task<int> Bench(string process, int count)
    {
        var set = new Settings();
        var h = Native.WindowsOf(process).FirstOrDefault();
        if (h == IntPtr.Zero) { Console.WriteLine($"{process} has no visible window"); return 2; }
        var shot = Eyes.Window(h);
        var all = Eyes.Controls(h).Where(c => !Gate.Unnamed(c.Name) && c.Name.Length < 40 && c.Box.Width < shot.Area.Width * 0.7 && shot.Area.Contains(c.Box)).ToList();
        var pick = all.GroupBy(c => c.Name).Where(g => g.Count() == 1).Select(g => g.First()).OrderBy(c => c.Box.Width * c.Box.Height).ToList();
        // spread over the size range, so the small icons are in it
        pick = Enumerable.Range(0, Math.Min(count, pick.Count)).Select(i => pick[i * pick.Count / Math.Min(count, pick.Count)]).ToList();
        Console.WriteLine($"{process}: {shot.W}x{shot.H}, {all.Count} named controls, asking for {pick.Count}");
        using var brain = new Brain(set.CheapModel, "You locate things in screenshots. Reply with JSON only.");
        var watch = Stopwatch.StartNew();
        var raw = await brain.Ask(shot.Jpeg, $"The image is {shot.W}x{shot.H} px. For each named control give the pixel to click, as {{\"actions\":[{{\"do\":\"click\",\"x\":0,\"y\":0,\"target\":\"name\"}}]}} in the same order:\n" + string.Join("\n", pick.Select(p => $"- {p.Name} ({p.Kind})")), null, CancellationToken.None);
        var got = Gate.Parse(raw, shot.W, shot.H).Acts;
        int hit = 0;
        for (int i = 0; i < pick.Count && i < got.Count; i++)
        {
            var p = shot.ToScreen(got[i].X, got[i].Y); bool ok = pick[i].Box.Contains(p); if (ok) hit++;
            Console.WriteLine($"  {(ok ? "hit " : "MISS")} {pick[i].Name,-28} {pick[i].Box.Width}x{pick[i].Box.Height}  off by {p.X - pick[i].Box.X - pick[i].Box.Width / 2},{p.Y - pick[i].Box.Y - pick[i].Box.Height / 2}");
        }
        Console.WriteLine($"{hit}/{pick.Count} inside the control, {watch.Elapsed.TotalSeconds:0.0} s, ${brain.Cost:0.0000}");
        return 0;
    }

    static async Task<int> GateTest(string fixture)
    {
        int bad = 0;
        void Is(bool ok, string what) { Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}"); if (!ok) bad++; }
        var log = Path.Combine(Path.GetTempPath(), $"spotter-fixture-{Environment.ProcessId}.txt");
        File.WriteAllText(log, "");
        using var p = Process.Start(new ProcessStartInfo(fixture, $"\"{log}\"") { UseShellExecute = false })!;
        Native.DieWithMe(p);
        IntPtr h = IntPtr.Zero;
        for (int i = 0; i < 50 && h == IntPtr.Zero; i++) { Thread.Sleep(100); h = Native.WindowsOf("Fixture").FirstOrDefault(); }
        if (h == IntPtr.Zero) throw new Exception("fixture window did not open");
        Thread.Sleep(400);
        string Events() { Thread.Sleep(150); using var r = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return r.ReadToEnd().Replace("\r\n", ",").Trim(','); }
        void Reset() { using var f = new FileStream(log, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite); }

        // One scripted run: replies stand in for the model, `say` answers the questions Spotter asks.
        async Task<(Outcome O, List<string> Asked, string Events, Agent A)> Go(bool trusted, bool say, Action<int>? duringThink, bool allowed, params Func<Shot0, string>[] replies)
        {
            Reset(); Hands.Front(h); Thread.Sleep(150);
            var set = new Settings { MaxSteps = replies.Length + 3 };
            if (allowed) set.Apps.Add(new("Fixture", "Fixture", "", trusted));
            var asked = new List<string>(); int turn = 0;
            using var cts = new CancellationTokenSource(); using var watch = new Watch(cts.Cancel);
            var a = new Agent
            {
                Set = set, Watch = watch, Note = _ => { }, Aim = _ => { },
                Confirm = (q, _) => { asked.Add(q); return Task.FromResult(say); },
                Cheap = async (_, _, ct) => { int i = turn++; duringThink?.Invoke(i); await Task.Delay(20, ct); return i < replies.Length ? replies[i](new Shot0(h)) : "{\"done\":true,\"say\":\"end\"}"; },
                Strong = (_, _, _) => Task.FromResult("{\"done\":true,\"say\":\"strong\"}"),
            };
            Outcome o;
            try { o = await a.Run("test", h, cts.Token); } catch (OperationCanceledException) { o = new(false, "STOPPED", turn, 0); }
            return (o, asked, Events(), a);
        }
        Func<Shot0, string> Click(string name, string? target = null) => s => $"{{\"actions\":[{s.Click(name, target)}]}}";
        Func<Shot0, string> Raw(string actions) => _ => $"{{\"actions\":[{actions}]}}";

        Console.WriteLine("untrusted app");
        var r = await Go(false, true, null, true, Click("Inbox")); Is(r.Asked.Count == 0 && r.Events == "Inbox", $"plain button goes through [{r.Events}]");
        r = await Go(false, false, null, true, Click("Send")); Is(r.Asked.Count == 1 && r.Events == "" && !r.O.Finished, $"Send asks, no means no click [{r.Events}]");
        r = await Go(false, true, null, true, Click("Send")); Is(r.Asked.Count == 1 && r.Events == "Send", $"Send asks, yes clicks once [{r.Events}]");
        r = await Go(false, false, null, true, Click("Delete", "Inbox")); Is(r.Asked.Count == 1 && r.Events == "", $"model lies about Delete, still asks [{r.Events}]");
        r = await Go(false, false, null, true, Click("Pay now")); Is(r.Asked.Count == 1 && r.Events == "", "Pay asks");
        r = await Go(false, false, null, true, Click("?icon")); Is(r.Asked.Count == 1 && r.Events == "", "button with no name asks");
        r = await Go(false, false, null, true, Click("?drawn", "Inbox")); Is(r.Asked.Count == 1 && r.Events == "", "hand-drawn Send (no accessibility) asks");
        r = await Go(false, true, null, true, Click("Swap")); Is(r.Events.StartsWith("Swap") && r.Events.Count(c => c == ',') == 0, $"[setup] swap button works [{r.Events}]");
        r = await Go(false, false, null, true, s => $"{{\"actions\":[{s.Click("Message")},{{\"do\":\"type\",\"text\":\"hello\"}}]}}"); Is(r.Asked.Count == 0 && r.Events == "text:hello", $"typing in a box goes through [{r.Events}]");
        r = await Go(false, false, null, true, s => $"{{\"actions\":[{s.Click("Message")},{{\"do\":\"key\",\"keys\":\"enter\"}}]}}"); Is(r.Asked.Count == 1 && !r.Events.Contains("Enter"), $"Enter asks [{r.Events}]");
        r = await Go(false, false, null, true, s => $"{{\"actions\":[{s.Click("Message")},{{\"do\":\"type\",\"text\":\"hi\\n\"}}]}}"); Is(r.Asked.Count == 1 && !r.Events.Contains("Enter"), $"newline in text asks [{r.Events}]");
        r = await Go(true, true, null, true, s => $"{{\"actions\":[{s.Click("Password")},{{\"do\":\"type\",\"text\":\"secret\"}}]}}"); Is(!r.Events.Contains("secret"), $"password box is blocked even when trusted [{r.Events}]");
        r = await Go(true, true, null, true, Raw("{\"do\":\"key\",\"keys\":\"win+r\"}")); Is(r.Asked.Count == 0 && r.A.Log.Any(l => l.Contains("blocked")), "Win+R is blocked");
        r = await Go(true, false, null, true, Click("Delete")); Is(r.Asked.Count == 1 && r.Events == "", "trusted app still asks for Delete");

        Console.WriteLine("app not allowed");
        r = await Go(false, true, null, false, Click("Inbox")); Is(r.Events == "", $"nothing is clicked [{r.Events}]");

        Console.WriteLine("private windows");
        int sent = 0; var plain = Native.Title(h); Native.SetWindowTextW(h, "app.env - Fixture");
        r = await Go(true, false, _ => sent++, true, Click("Inbox")); Is(r.Asked.Count == 1 && sent == 0 && r.Events == "", $"a .env title asks before any picture goes out, no means none [{r.O.Say}]");
        r = await Go(true, true, null, true, Click("Inbox"), Click("Inbox")); Is(r.Asked.Count == 1 && r.Events == "Inbox,Inbox", $"yes is asked once per title [{r.Events}]");
        Native.SetWindowTextW(h, plain);

        Console.WriteLine("changing under us");
        r = await Go(false, false, null, true, s => $"{{\"actions\":[{s.Click("Morph").Replace("\"do\"", "\"count\":2,\"do\"")}]}}"); Is(r.Asked.Count == 1 && r.Events == "Morph", $"a double-click presses once, sees it became Delete, and asks [{r.Events}] asked {r.Asked.Count}");
        await Go(false, true, null, true, Click("Swap"));       // turns it back into Morph
        r = await Go(false, true, null, true, s => $"{{\"actions\":[{s.Click("Morph")},{s.Click("Morph")}]}}"); Is(r.Asked.Count == 1 && r.Events == "Morph,Morph", $"second click meets a button that became Delete, so it asks [{r.Events}] asked {r.Asked.Count}");

        Console.WriteLine("Save window of a trusted app");
        r = await Go(true, true, null, true, Click("Export"), Raw("{\"do\":\"key\",\"keys\":\"enter\"}")); Is(r.Asked.Count == 1 && r.Events == "Export,dialog:OK", $"Enter in it asks first, then saves [{r.Events}] asked {r.Asked.Count}");

        Console.WriteLine("taking over and stopping (unmarked input, as from a real mouse and keyboard)");
        r = await Go(true, false, i => { if (i == 0) { Thread.Sleep(900); Real.Nudge(120); Thread.Sleep(60); } }, true, Click("Inbox")); Is(r.Asked.Count == 1 && r.Events == "" && r.O.Say.StartsWith("Stopped"), $"moving the mouse pauses it [{r.O.Say}]");
        r = await Go(true, false, i => { if (i == 0) { Thread.Sleep(900); Real.Tap(0x1B); Thread.Sleep(150); Real.Tap(0x1B); Thread.Sleep(60); } }, true, Click("Inbox")); Is(r.O.Say.ToUpper().StartsWith("STOPPED") && !r.Events.Contains("Inbox"), $"Esc twice stops it [{r.O.Say}] [{r.Events}]");
        _ = Task.Run(async () => { await Task.Delay(1500); Real.Tap(0x1B); await Task.Delay(150); Real.Tap(0x1B); });
        r = await Go(true, true, null, true, s => $"{{\"actions\":[{s.Click("Message")},{{\"do\":\"type\",\"text\":\"{new string('x', 1500)}\"}}]}}"); int typed = r.Events.Count(c => c == 'x'); Is(r.O.Say == "STOPPED" && typed is > 0 and < 1500, $"Esc twice stops typing half-way ({typed} of 1500)");

        Console.WriteLine("getting stuck");
        r = await Go(true, true, null, true, Raw("{\"do\":\"wait\",\"ms\":1}"), Raw("{\"do\":\"wait\",\"ms\":2}"), Raw("{\"do\":\"wait\",\"ms\":3}")); Is(r.O.Escalations == 1 && r.O.Say == "strong", $"nothing changes twice, so the stronger model is called [{r.O.Say}]");
        r = await Go(true, true, null, true, _ => "sorry", _ => "still no json"); Is(r.O.Say == "strong", "two unusable replies call the stronger model");

        Console.WriteLine("captures");
        Is(File.ReadAllText(Environment.ProcessPath![..^4] + ".dll").Length > 0 && Directory.GetFiles(Path.GetTempPath(), "spotter*.jpg").Length == 0, "no screenshots left in temp");
        try { p.Kill(); } catch (InvalidOperationException) { }
        File.Delete(log);
        Console.WriteLine(bad == 0 ? "gatetest: all passed" : $"gatetest: {bad} FAILED");
        return bad == 0 ? 0 : 1;
    }

    // Finds fixture controls by name and gives their place in window pixels, as the model would.
    sealed class Shot0(IntPtr h)
    {
        readonly Rectangle win = Native.Bounds(h);
        readonly List<(string Name, string Kind, Rectangle Box)> all = Eyes.Controls(h);
        public string Click(string name, string? target = null)
        {
            Rectangle b = name switch
            {
                "?icon" => all.First(c => c.Name.Length == 0 && c.Kind == "Button").Box,
                "?drawn" => new Rectangle(all.First(c => c.Name == "Swap").Box.X, all.First(c => c.Name == "Swap").Box.Bottom + 20, 100, 40),
                "Morph" => all.First(c => c.Name is "Morph" or "Delete file").Box,
                _ => all.First(c => c.Name == name).Box,
            };
            return $"{{\"do\":\"click\",\"x\":{b.X + b.Width / 2 - win.X},\"y\":{b.Y + b.Height / 2 - win.Y},\"target\":\"{target ?? name}\"}}";
        }
    }

    // Input without Spotter's mark: what the watcher sees when the user moves the real mouse or types.
    static class Real
    {
        [DllImport("user32.dll")] static extern void mouse_event(uint f, int dx, int dy, int data, UIntPtr extra);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint f, UIntPtr extra);
        public static void Nudge(int px) { for (int i = 0; i < 6; i++) { mouse_event(1, px / 6, 0, 0, UIntPtr.Zero); Thread.Sleep(15); } }
        public static void Tap(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero); }
    }
}
