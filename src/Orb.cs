using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Spotter;

public enum Mood { Idle, Listen, Think, Work, Confirm, Happy, Sad }

// The look. Eye.fx draws it on the graphics card; this only hands over the numbers.
sealed class EyeLook : ShaderEffect
{
    static DependencyProperty Reg(string name, int slot) =>
        DependencyProperty.Register(name, typeof(Point4D), typeof(EyeLook), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(slot)));
    public static readonly DependencyProperty A = Reg("A", 0), B = Reg("B", 1), C = Reg("C", 2), D = Reg("D", 3), E = Reg("E", 4);
    static readonly PixelShader Code = Compile();

    public EyeLook() { PixelShader = Code; foreach (var p in new[] { A, B, C, D, E }) UpdateShaderValue(p); }

    [ComImport, Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBlob { [PreserveSig] IntPtr Data(); [PreserveSig] IntPtr Size(); }
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] src, IntPtr len, string? name, IntPtr defines, IntPtr include, string entry, string target, uint f1, uint f2, out IBlob? code, out IBlob? errors);

    static byte[] Bytes(IBlob b) { var x = new byte[(int)b.Size()]; Marshal.Copy(b.Data(), x, 0, x.Length); return x; }

    static PixelShader Compile()
    {
        using var s = typeof(EyeLook).Assembly.GetManifestResourceStream("Eye.fx")!;
        using var m = new MemoryStream(); s.CopyTo(m);
        if (D3DCompile(m.ToArray(), (IntPtr)m.Length, "Eye.fx", 0, 0, "main", "ps_3_0", 1 << 15 /* best optimisation */, 0, out var code, out var errors) != 0)
            throw new InvalidOperationException("Eye.fx: " + (errors == null ? "?" : Encoding.ASCII.GetString(Bytes(errors))));
        var p = new PixelShader(); p.SetStreamSource(new MemoryStream(Bytes(code!))); p.Freeze();
        return p;
    }
}

// How loud the microphone is right now, as Windows itself meters it. Nothing is recorded, and it reads 0 unless some app (voice typing) has the mic open.
static class Mic
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Devices { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices { void NotUsed(); [PreserveSig] int Default(int flow, int role, out IDevice? d); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object? o); }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMeter { [PreserveSig] int Peak(out float f); }

    static IMeter? meter;
    public static void Open()                                        // again on every use: the default microphone can change
    {
        meter = null;
        try
        {
            var iid = typeof(IMeter).GUID;
            if (((IDevices)new Devices()).Default(1, 0, out var d) == 0 && d!.Activate(ref iid, 23, 0, out var o) == 0) meter = (IMeter)o!;
        }
        catch (COMException) { }                                     // no microphone: the eye simply doesn't pulse
    }
    public static double Level => meter != null && meter.Peak(out float f) == 0 ? Math.Min(1, Math.Sqrt(f) * 1.3) : 0;
}

// Spotter's logo, alive: it floats over every app, watches you, and flies to whatever Spotter is doing.
// All positions are real screen pixels; k turns design pixels into those.
sealed class Orb : Window
{
    const double Side = 200;                                         // the window; the ball is 52 to 100 of it, the rest is room for shadow and voice rings
    static string PlaceFile => Path.Combine(Settings.Folder, "eye-place.txt");
    static bool Calm => !SystemParameters.ClientAreaAnimation;       // "Animation effects" off in Windows settings

    public event Action? Clicked, Menu;
    public Func<Point?> Dock = () => null, Caret = () => null;       // where the open bar wants the eye; where the user is typing
    public Point? WorkAt { get; set; }                                          // the spot a job is about to use
    public Mood Mood { get => mood; set { mood = value; heard = since = Now; if (value == Mood.Listen) Mic.Open(); if (value == Mood.Confirm) Hop(); Wake(); } }
    public Color Tint = Color.FromRgb(0x2B, 0x4B, 0xFF);
    public bool Floating { get => floating; set { floating = value; Save(); Wake(); } }

    readonly EyeLook? look;
    readonly DispatcherTimer timer = new(DispatcherPriority.Render);
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Random dice = new();
    double Now => clock.Elapsed.TotalSeconds;
    IntPtr me;
    public IntPtr Handle => me;
    public IntPtr Behind { get; private set; }                      // the app that was in front before a right-click brought the eye forward for its menu
    Mood mood; (Mood M, double Until) feel; (Point P, double Until) glance;
    bool floating = true, through = true, covered, asleep, drag, thrown;
    Point pos, perch, grab, grabbed; Vector vel;
    double last, chore, heard, since, hold, blink = -9, nextBlink = 3, k = 1;
    double gx, gy, up = -0.3, low = -0.3, pupil = 0.4, turn, swirl, tilt, voice, size = 30, near, pet, seen, air = 1.5, r = 0.17, g = 0.29, b = 1;

    public Orb(IntPtr owner)
    {
        Title = "Spotter eye"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false; Focusable = false; Width = Height = Side; Cursor = Cursors.Hand;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (RenderCapability.IsPixelShaderVersionSupported(3, 0)) Content = new System.Windows.Shapes.Rectangle { Fill = Brushes.Black, Effect = look = new EyeLook() };
        else Content = new System.Windows.Controls.Image { Width = 64, Source = Imaging.CreateBitmapSourceFromHIcon(System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!.Handle, Int32Rect.Empty, null) };   // no graphics card (some remote desktops)
        var help = new WindowInteropHelper(this) { Owner = owner };  // an owned window always stays above its owner, the bar
        SourceInitialized += (_, _) => { me = help.Handle; Native.HideFromCapture(me); Click(); };
        Load();
        pos = perch;
        timer.Tick += (_, _) => Tick();
        MouseLeftButtonDown += (_, _) => { grabbed = Pointer(); grab = pos; thrown = false; drag = CaptureMouse(); };
        MouseLeftButtonUp += (_, _) => Release(true);
        LostMouseCapture += (_, _) => Release(false);                // something else took the mouse: that is not a click
        MouseRightButtonUp += (_, _) => { var f = Native.GetForegroundWindow(); if (f != me) Behind = f; Native.SetForegroundWindow(me); Menu?.Invoke(); };
        Show(); Wake();
    }

    // Alt+F4 must not really close it: its timer would then try to show a closed window. Quit is in the menu.
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) => e.Cancel = true;

    // The menu is gone and nothing else came forward: hand the keyboard back.
    public void GiveBack() { if (Behind != IntPtr.Zero && Native.GetForegroundWindow() == me) Native.SetForegroundWindow(Behind); }

    internal static Func<Point> Pointer = () => Native.GetCursorPos(out var q) ? new(q.X, q.Y) : default;     // the tour swaps in a pretend one

    // Clicks belong to the app underneath, except exactly on the ball.
    void Click() => Native.SetWindowLongPtr(me, -20, Native.GetWindowLongPtr(me, -20) & ~0x20 | (through ? 0x20 : 0) | 0x80 | 0x8000000);

    // ---------- what the bar tells it ----------

    public void Wake() { timer.Interval = TimeSpan.FromMilliseconds(15); if (!timer.IsEnabled) { last = Now; timer.Start(); } }
    public void Blink() { if (!Calm) blink = Now; }
    public void Hop() { if (!Calm) vel.Y -= 420 * k; }
    public void Feel(Mood m, double seconds) { feel = (m, Now + seconds); if (m == Mood.Happy) Hop(); Wake(); }
    public void Glance(Point p, double seconds) => glance = (p, Now + seconds);

    // ---------- where it lives ----------

    void Load()
    {
        var a = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        perch = new(a.Right - 96, a.Y + a.Height * 0.3);
        try
        {
            var p = File.ReadAllText(PlaceFile).Split(' ');
            perch = new(double.Parse(p[0], CultureInfo.InvariantCulture), double.Parse(p[1], CultureInfo.InvariantCulture)); floating = p[2] == "1";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException) { }     // first start, or a damaged file: use the default
        perch = Inside(perch);
    }

    void Save()
    {
        try { File.WriteAllText(PlaceFile, FormattableString.Invariant($"{perch.X:0} {perch.Y:0} {(floating ? 1 : 0)}")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.WriteLine("eye place not saved: " + e.Message); }
    }

    Point Inside(Point p)
    {
        if (!double.IsFinite(p.X + p.Y)) p = default;
        var a = Area(p); double m = 46 * k;
        return new(Math.Clamp(p.X, a.Left + m, a.Right - m), Math.Clamp(p.Y, a.Top + m, a.Bottom - m));
    }
    public void Settle(Point p) { pos = perch = p; vel = default; }     // for the tour; not saved
    static System.Drawing.Rectangle Area(Point p) => System.Windows.Forms.Screen.FromPoint(new((int)Math.Clamp(p.X, -1e6, 1e6), (int)Math.Clamp(p.Y, -1e6, 1e6))).WorkingArea;

    void Release(bool click)
    {
        if (!drag) return;
        drag = false; ReleaseMouseCapture();
        if ((Pointer() - grabbed).Length < 6 * k) { if (click) { Clicked?.Invoke(); hold = Now + 0.35; } return; }     // stays put a moment, so the second half of a double-click hits the eye and not the app underneath
        if (Calm || vel.Length < 250 * k) { perch = Inside(pos); Save(); }
        else { thrown = true; if (vel.Length > 3200 * k) vel *= 3200 * k / vel.Length; }
    }

    // Once a second: is a game or film filling the screen, has the user left, did the screen change?
    void Chores()
    {
        var f = Native.GetForegroundWindow(); var s = System.Windows.Forms.Screen.FromPoint(new((int)pos.X, (int)pos.Y)).Bounds;
        covered = f != IntPtr.Zero && f != me && !Native.IsZoomed(f) && Native.Bounds(f).Contains(s) && !Native.AppOf(f).Equals("explorer", StringComparison.OrdinalIgnoreCase);
        asleep = Native.IdleSeconds > 90;
        if (!drag && !thrown) perch = Inside(perch);
    }

    // ---------- one frame ----------

    void Tick()
    {
        double now = Now, dt = Math.Clamp(now - last, 0.001, 0.05); last = now;
        if (now > chore) { chore = now + 1; Chores(); }
        k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var dock = Dock(); var cur = Pointer(); bool calm = Calm;
        bool held = now < hold, busy = dock != null || mood != Mood.Idle || drag || thrown, rest = asleep && !busy;
        bool want = dock != null || floating && !covered;
        if (want && !IsVisible) { pos = perch; vel = default; Show(); }
        if (!want && seen < 0.02) { if (IsVisible) Hide(); timer.Interval = TimeSpan.FromMilliseconds(500); return; }

        // Where to. A spring pulls it there, so it leans into the move and overshoots a little.
        Point to = perch; double stiff = 130, damp = 18.5, radius = 30;
        if (drag) { to = grab + (cur - grabbed); stiff = 700; damp = 38; radius = 33; }
        else if (held) to = pos;
        else if (WorkAt is { } w)
        {
            var a = Area(w); double off = 74 * k;                   // beside the spot, towards the roomier side
            to = new(w.X + (w.X - off * 2 < a.Left ? off : -off), w.Y + (w.Y - off * 2 < a.Top ? off : -off)); radius = 26;
        }
        else if (dock is { } d) { to = d; radius = 50; }
        if (calm && !drag) { pos = to; vel = default; thrown = false; }
        else for (double left = dt; left > 0; left -= 0.006)
        {
            double h = Math.Min(left, 0.006);
            if (thrown) vel *= Math.Exp(-2.6 * h); else vel += ((to - pos) * stiff - vel * damp) * h;
            pos += vel * h;
        }
        if (thrown)
        {
            var a = Area(pos); double m = 46 * k;
            if (pos.X < a.Left + m && vel.X < 0 || pos.X > a.Right - m && vel.X > 0) { vel.X *= -0.55; Blink(); }
            if (pos.Y < a.Top + m && vel.Y < 0 || pos.Y > a.Bottom - m && vel.Y > 0) { vel.Y *= -0.55; Blink(); }
            pos = Inside(pos);
            if (vel.Length < 70 * k || dock != null) { thrown = false; perch = pos; Save(); }
        }

        // How it feels
        var m2 = mood; if (now < feel.Until && mood is Mood.Idle or Mood.Work) m2 = feel.M;
        double dist = (cur - pos).Length / k; bool over = dist < size * 1.25 && !busy || drag || held;
        Ease(ref near, mood == Mood.Idle ? Math.Clamp(1.4 - dist / 170, 0, 1) : 0, 7);
        Ease(ref pet, over && !drag ? 1 : 0, 2.2);
        double peak = mood == Mood.Listen ? Mic.Level : 0; if (peak > 0.12) heard = now;
        Ease(ref voice, peak, peak > voice ? 26 : 6);
        if (mood == Mood.Listen && (now - heard > 8 || now - since > 60)) mood = Mood.Idle;     // voice typing has stopped by itself, or a call or a noisy room keeps the level up

        double U = 0.80 + 0.22 * near, W = -1.05, P = 0.40 + 0.10 * near, S = 0, T = 0;
        if (pet > 0.35) { W = -0.52; U = 0.70; P = 0.52; T = 0.10 * Math.Sin(now * 2.4); }
        switch (m2)
        {
            case Mood.Listen: U = 1.12 + 0.12 * voice; P = 0.40 + 0.26 * voice; break;
            case Mood.Think: U = 0.52; W = -0.72; P = 0.30; S = 1; break;
            case Mood.Work: U = 0.66; W = -0.85; P = 0.34; break;
            case Mood.Confirm: U = 1.30; W = -1.25; P = 0.27; break;
            case Mood.Happy: U = 0.74; W = -0.40; P = 0.54; T = 0.12 * Math.Sin(now * 9); break;
            case Mood.Sad: U = 0.30; W = -1.05; T = 0.24; break;
        }
        if (rest) { U = -0.34; W = -0.36; T = 0; }

        // Where it looks: what it is doing, then what you type, then your cursor.
        double tx = 0, ty = 0;
        if (m2 == Mood.Think && !calm) { tx = 0.42 * Math.Sin(now * 3.4); ty = 0.16; }
        else if (m2 == Mood.Sad) ty = -0.45;
        else if (m2 != Mood.Confirm && !rest)
        {
            var v = (WorkAt ?? (now < glance.Until ? glance.P : Caret() ?? cur)) - pos;
            double len = Math.Max(v.Length, 1), reach = 0.62 * (1 - Math.Exp(-len / (190 * k)));
            tx = v.X / len * reach; ty = -v.Y / len * reach;
        }
        Ease(ref gx, tx, 17); Ease(ref gy, ty, 17);
        Ease(ref up, U + gy * 0.45, 13); Ease(ref low, W + gy * 0.25, 11); Ease(ref pupil, P, 8); Ease(ref tilt, T, 9);
        Ease(ref swirl, calm ? 0 : S, 4); Ease(ref size, radius + 3 * near, 10); Ease(ref seen, want ? 1 : 0, 9);
        Ease(ref r, Tint.ScR, 9); Ease(ref g, Tint.ScG, 9); Ease(ref b, Tint.ScB, 9);
        turn = (turn + dt * swirl * 3.2) % (2 * Math.PI);
        if (now > nextBlink) { nextBlink = now + 2.2 + dice.NextDouble() * 4.5; if (!rest) Blink(); }
        double shut = Math.Clamp(1 - Math.Abs((now - blink) / 0.085 - 1), 0, 1); shut *= shut * (3 - 2 * shut);

        // The window sits on whole pixels; the shader moves the ball by the fraction, so slow floating stays smooth.
        double breath = rest ? 0.7 : 1.7, bob = calm ? 0 : (0.09 * Math.Sin(now * breath) + 0.03 * Math.Sin(now * breath * 0.61)) * size;
        Ease(ref air, Math.Min(1.42 + vel.Length / k / 900, Math.Min(2.1, Side / 2 / size - 0.35)), 8);     // higher in the air when fast, but the shadow must fit the window
        int half = (int)(Side * k / 2), px = (int)Math.Round(pos.X), py = (int)Math.Round(pos.Y);
        if (!Native.GetWindowRect(me, out var at) || at.L != px - half || at.T != py - half)      // asked every frame: Windows moves it too, when the display scale changes
            Native.SetWindowPos(me, IntPtr.Zero, px - half, py - half, 0, 0, 0x15 /* no size, no order, no focus */);
        if (look != null)
        {
            var pull = new Vector(vel.X, -vel.Y) / k / 5200; if (pull.Length > 0.26) pull *= 0.26 / pull.Length;
            look.SetValue(EyeLook.A, new Point4D(gx, gy, up + (-0.32 - up) * shut, low + (-0.32 - low) * shut));
            look.SetValue(EyeLook.B, new Point4D(pupil, turn, voice, now % 1000));
            look.SetValue(EyeLook.C, new Point4D(Gamma(r), Gamma(g), Gamma(b), Side / size));
            look.SetValue(EyeLook.D, new Point4D(0.5 + (pos.X - px) / k / Side, 0.5 + ((pos.Y - py) / k - bob) / Side, pull.X, pull.Y));
            look.SetValue(EyeLook.E, new Point4D(air + bob / size, swirl, tilt, seen));
        }

        bool pass = !over; if (pass != through) { through = pass; Click(); }
        timer.Interval = TimeSpan.FromMilliseconds(drag || thrown || near > 0.02 || vel.Length > 8 || seen < 0.98 || mood is Mood.Think or Mood.Listen || now < feel.Until ? 15 : rest ? 80 : 28);     // about 60, 12 and 32 frames a second; one costs about 1 ms

        void Ease(ref double x, double target, double speed) => x += (target - x) * (1 - Math.Exp(-speed * dt));
        static double Gamma(double x) => Math.Pow(Math.Clamp(x, 0, 1), 1 / 2.2);      // eased as light, drawn as screen colour
    }
}
