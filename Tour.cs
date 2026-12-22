using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace Spotter;

// Spotter.exe --tour <folder>: the real bar and eye play a short scene over a pretend poster app, and every frame is saved.
// It made the pictures in the README. It asks Claude one real question, about the pretend app only: nothing else on your screen
// is read, sent or saved. The job in the second half is acted out. Your mouse and keyboard are never touched; the cursor is a drawing.
static class Tour
{
    const int W = 1440, H = 860;
    static readonly Canvas page = new() { Width = W, Height = H, Background = Paint(0xE4E7EC) };
    static readonly FontFamily Display = new("Switzer, Segoe UI Variable Display, Segoe UI"), Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static System.Drawing.Rectangle area;
    static Point at = new(1010, 470);                                 // the pretend cursor, inside the scene

    static Brush Paint(uint c) { var b = new SolidColorBrush(Rgb(c)); b.Freeze(); return b; }
    static Color Rgb(uint c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    static Point Real(Point p) => new(area.X + p.X * area.Width / W, area.Y + p.Y * area.Height / H);

    static T Put<T>(T e, double x, double y) where T : UIElement { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); page.Children.Add(e); return e; }
    static void Box(double x, double y, double w, double h, uint c, double round = 0) => Put(new Rectangle { Width = w, Height = h, Fill = Paint(c), RadiusX = round, RadiusY = round }, x, y);
    static void Text(string s, double x, double y, double size, uint c = 0x0A0A0A, bool bold = false, FontFamily? face = null, double line = 0)
    {
        var t = new TextBlock { Text = s, FontSize = size, Foreground = Paint(c), FontFamily = face ?? Display, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal };
        if (line > 0) { t.LineHeight = line; t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; }
        Put(t, x, y);
    }

    static void PosterApp()
    {
        Box(64, 48, 1160, 640, 0xFFFFFF, 10);
        Text("Lantern Night poster", 92, 66, 15, bold: true);
        Box(1030, 60, 74, 34, 0xEFEFEF); Text("Share", 1048, 67, 14, bold: true);
        Box(1114, 60, 84, 34, 0x0A0A0A); Text("Export", 1133, 67, 14, 0xFFFFFF, true);
        Box(64, 108, 1160, 1, 0xE3E5E9);
        int i = 0; foreach (var g in new[] { "\uE8B0", "\uE8D2", "\uE91B", "\uE790", "\uE81E" }) Text(g, 88, 136 + i++ * 54, 20, 0x5F6368, face: Icons);
        Box(136, 109, 800, 579, 0xF1F2F4);
        Box(370, 136, 366, 518, 0xFF5B01);                            // the poster itself, A4 shaped
        Put(new Ellipse { Width = 210, Height = 210, Fill = Paint(0xFFC400) }, 484, 178);
        Box(562, 136, 54, 42, 0x0A0A0A); Box(540, 372, 98, 16, 0x0A0A0A);
        Text("Lantern\nNight", 394, 412, 78, 0x0A0A0A, true, line: 74);
        Text("Riverside Park, Saturday 7 pm", 398, 602, 17, 0x0A0A0A, true);
        double y = 134;
        foreach (var (name, value) in new[] { ("Page size", "A4"), ("Orientation", "Portrait"), ("Margins", "None"), ("Paper colour", "Orange"), ("Print quality", "300 dpi") })
        {
            Text(name, 960, y, 13, 0x5F6368); Box(960, y + 22, 238, 38, 0xF1F2F4); Text(value, 974, y + 31, 15, bold: true); Text("\uE70D", 1172, y + 35, 11, 0x5F6368, face: Icons);
            y += 80;
        }
    }

    public static void Wait(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; t.Tick += (_, _) => { t.Stop(); frame.Continue = false; }; t.Start();
        Dispatcher.PushFrame(frame);
    }

    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir, "f?????.jpg")) File.Delete(old);        // only this tour's own frames
        Environment.SetEnvironmentVariable("SPOTTER_SHOW_IN_CAPTURE", "1");
        PosterApp();
        var arrow = Put(new Polygon { Points = PointCollection.Parse("0,0 0,21 5,16.6 8.4,24 12,22.4 8.6,15.2 15,15"), Fill = Brushes.Black, Stroke = Brushes.White, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round }, at.X, at.Y);

        var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var back = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Title = "Spotter tour", Content = new Viewbox { Child = page } };
        IntPtr stage = default;
        back.SourceInitialized += (_, _) =>
        {
            double k = Math.Min(VisualTreeHelper.GetDpi(back).DpiScaleX, Math.Min((double)work.Width / W, (double)work.Height / H));
            area = new(work.X + (int)(work.Width - W * k) / 2, work.Y + (int)(work.Height - H * k) / 2, (int)(W * k), (int)(H * k));
            stage = new WindowInteropHelper(back).Handle;
            Native.SetWindowLongPtr(stage, -20, Native.GetWindowLongPtr(stage, -20) | 0x8000000);          // a stray click must not lift it over the bar
            Native.SetWindowPos(stage, -1, area.X, area.Y, area.Width, area.Height, 0x10);
        };
        back.Show();
        Orb.Pointer = () => Real(at);
        var hud = new Hud(new Settings()) { ShowActivated = false, IsHitTestVisible = false }; var eye = hud.Eye;
        eye.Settle(Real(new(1330, 210)));

        void Move(double x, double y, int ms)
        {
            var from = at; var t = Stopwatch.StartNew();
            while (t.ElapsedMilliseconds < ms) { double u = t.ElapsedMilliseconds / (double)ms; u = u * u * (3 - 2 * u); at = new(from.X + (x - from.X) * u, from.Y + (y - from.Y) * u); Canvas.SetLeft(arrow, at.X); Canvas.SetTop(arrow, at.Y); Wait(12); }
        }
        void Type(string s)
        {
            arrow.Visibility = Visibility.Hidden;
            for (int i = 1; i <= s.Length; i++)
            {
                hud.Box.Text = s[..i]; hud.UpdateLayout(); Wait(38);
                var c = hud.Box.PointToScreen(hud.Box.GetRectFromCharacterIndex(i).BottomRight); at = new((c.X - area.X) * W / area.Width, (c.Y - area.Y) * H / area.Height);
            }
        }

        Wait(1200);
        using var stop = new CancellationTokenSource(); var film = new Thread(() => Film(dir, stop.Token)) { IsBackground = true }; film.Start();
        Wait(300); Move(520, 300, 800); Move(1120, 600, 700); Move(1332, 214, 650); Wait(1300);            // it watches the cursor, and likes being stroked
        hud.Show(); hud.Place(area); eye.Blink(); Wait(850);
        Type("How do I print this on A3?"); Wait(350);
        hud.shot = Eyes.Window(stage); hud.front = stage;                                                    // the pretend app, and nothing else
        var ask = hud.Go(hud.Box.Text); for (int i = 0; i < 600 && !ask.IsCompleted; i++) Wait(50);
        at = new(1240, 760); Wait(3600);
        hud.Clear(); hud.DoMode.IsChecked = true; Type("Then export it as a PDF"); Wait(350);
        hud.InputRow.Visibility = hud.Tools.Visibility = Visibility.Collapsed; hud.Foot.Text = "Esc twice stops it. Moving the mouse pauses it.";
        hud.SetSay("Looking"); eye.Mood = Mood.Think; Wait(900);
        hud.SetSay("Opening Page size"); eye.Mood = Mood.Work; eye.WorkAt = Real(new(1080, 175)); Wait(1300);
        hud.SetSay("Opening Export"); eye.WorkAt = Real(new(1156, 122)); Wait(1300);
        eye.WorkAt = null; eye.Mood = Mood.Confirm; hud.Paint(Rgb(0xFFC400)); hud.SetSay("This will replace Lantern Night.pdf. Go ahead?"); hud.Yes.Content = "Replace it"; hud.Choice.Visibility = Visibility.Visible; Wait(2400);
        hud.Hide(); hud.Paint(Rgb(0x2B4BFF)); eye.Mood = Mood.Idle; at = new(1010, 470); arrow.Visibility = Visibility.Visible; Canvas.SetLeft(arrow, at.X); Canvas.SetTop(arrow, at.Y); Wait(1500);
        stop.Cancel(); film.Join();
        Console.WriteLine($"{Directory.GetFiles(dir, "f?????.jpg").Length} frames in {dir}. Claude answered: {hud.Say.Text}");
        return ask.IsCompletedSuccessfully ? 0 : 1;
    }

    // Each file name is the time in milliseconds, so the player can keep the real speed.
    static void Film(string dir, CancellationToken stop)
    {
        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg"); using var q = new EncoderParameters(1); q.Param[0] = new EncoderParameter(Encoder.Quality, 96L);
        var t = Stopwatch.StartNew(); long next = 0;
        while (!stop.IsCancellationRequested)
        {
            long now = t.ElapsedMilliseconds; if (now < next) { Thread.Sleep(2); continue; }
            next = now + 48;
            using var pic = new System.Drawing.Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
            using (var g = System.Drawing.Graphics.FromImage(pic)) g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
            pic.Save(Path.Combine(dir, $"f{now:00000}.jpg"), jpeg, q);
        }
    }
}
