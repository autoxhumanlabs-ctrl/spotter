using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Spotter;

// Circles, boxes, arrows and labels drawn over the screen. Clicks go straight through. Exists only while there is something to show.
sealed class Marks : Window
{
    static readonly Brush Ink = Frozen(0x0A, 0x0A, 0x0A), Blue = Frozen(0x2B, 0x4B, 0xFF), White = Brushes.White;
    static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    readonly Canvas canvas = new();
    readonly System.Drawing.Rectangle screen;

    Marks(Shot shot, List<Mark> marks)
    {
        screen = System.Windows.Forms.Screen.FromRectangle(shot.Area).Bounds;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false; IsHitTestVisible = false; Focusable = false; Title = "Spotter marks";
        WindowStartupLocation = WindowStartupLocation.Manual; Left = screen.X; Top = screen.Y; Width = 10; Height = 10;
        Content = canvas;
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowLongPtr(h, -20, Native.GetWindowLongPtr(h, -20) | 0x20 | 0x80 | 0x8000000);   // click-through, no Alt+Tab entry, never takes focus
            Native.HideFromCapture(h);
            Native.SetWindowPos(h, -1, screen.X, screen.Y, screen.Width, screen.Height, 0x10);
            double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
            foreach (var m in marks) Draw(m, shot, k);
        };
    }

    public static Marks? Open(Shot shot, List<Mark> marks)
    {
        if (marks.Count == 0) return null;
        var w = new Marks(shot, marks);
        w.Show();
        return w;
    }

    void Draw(Mark m, Shot shot, double k)
    {
        var a = shot.ToScreen(m.X, m.Y); var b = shot.ToScreen(m.X + m.W, m.Y + m.H);
        double W = screen.Width / k, H = screen.Height / k;
        var r = new Rect(new Point((a.X - screen.X) / k, (a.Y - screen.Y) / k), new Point((b.X - screen.X) / k, (b.Y - screen.Y) / k));
        r.Intersect(new Rect(0, 0, W, H));
        if (r.IsEmpty) return;
        double tagX = r.X - 8, tagY = r.Y - 44;
        if (m.Kind == "arrow")
        {
            // Come from the side with more room, stop just short of the thing.
            var c = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            int sx = c.X > W / 2 ? -1 : 1, sy = c.Y > H / 2 ? -1 : 1;
            var tip = new Point(c.X + sx * Math.Min(r.Width / 2 + 4, 60), c.Y + sy * (r.Height / 2 + 6));
            var tail = new Point(tip.X + sx * 90, tip.Y + sy * 70);
            var v = tip - tail; v.Normalize(); var n = new Vector(-v.Y, v.X);
            var g = new StreamGeometry();
            using (var x = g.Open())
            {
                x.BeginFigure(tail, false, false); x.LineTo(tip, true, true);
                x.BeginFigure(tip - v * 20 + n * 13, false, false); x.LineTo(tip, true, true); x.LineTo(tip - v * 20 - n * 13, true, true);
            }
            g.Freeze();
            Stroke(() => new Path { Data = g, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round }, 0, 0);
            tagX = tail.X - (sx < 0 ? 40 : 10); tagY = sy < 0 ? tail.Y - 36 : tail.Y + 4;
        }
        else
        {
            r.Inflate(8, 8);
            bool circle = m.Kind == "circle";
            Stroke(() => circle ? new Ellipse { Width = r.Width, Height = r.Height } : new Rectangle { Width = r.Width, Height = r.Height }, r.X, r.Y);
            if (tagY < 0) tagY = r.Bottom + 6;
        }
        if (m.Label.Length == 0) return;
        var tag = new Border
        {
            Background = Blue, Padding = new Thickness(10, 5, 10, 6), MaxWidth = 320,
            Child = new TextBlock { Text = m.Label, Foreground = White, FontSize = 15, FontWeight = FontWeights.SemiBold, FontFamily = Hud.Face, TextWrapping = TextWrapping.Wrap },
        };
        tag.Measure(new Size(320, 200));
        Canvas.SetLeft(tag, Math.Clamp(tagX, 4, Math.Max(4, W - tag.DesiredSize.Width - 4)));
        Canvas.SetTop(tag, Math.Clamp(tagY, 4, Math.Max(4, H - tag.DesiredSize.Height - 4)));
        canvas.Children.Add(tag);
    }

    // White under blue, so it shows on dark and light apps alike.
    void Stroke(Func<Shape> make, double x, double y)
    {
        foreach (var (brush, width) in new[] { (White, 8.0), (Blue, 4.0) })
        {
            var s = make(); s.Stroke = brush; s.StrokeThickness = width;
            Canvas.SetLeft(s, x); Canvas.SetTop(s, y); canvas.Children.Add(s);
        }
    }
}
