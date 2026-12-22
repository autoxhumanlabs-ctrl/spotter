using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Spotter;

// Jpeg goes to the model; Raw (same pixels) is only for "did anything change?".
public record Shot(byte[] Jpeg, int W, int H, Rectangle Area, byte[] Raw, DateTime At)
{
    public Point ToScreen(double x, double y) => new(Area.X + (int)((x + 0.5) * Area.Width / W), Area.Y + (int)((y + 0.5) * Area.Height / H));
}

static class Eyes
{
    // Measured 22 Dec 2026: Haiku hit 5/5 at 1280, 1568, 1920 and 2560 wide, so the native image is sent and small text stays readable.
    const int MaxEdge = 2560;
    static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");

    public static Shot Screen(IntPtr near)
    {
        var area = System.Windows.Forms.Screen.FromHandle(near).Bounds;
        return Grab(area, g => g.CopyFromScreen(area.Location, Point.Empty, area.Size));
    }

    // The window plus its own menus and dialogs. Each one draws itself onto black, so a chat pop-up lying on top never gets into the picture.
    public static Shot Window(IntPtr h)
    {
        var app = Native.AppOf(h);
        var parts = new List<IntPtr>();
        Native.EnumWindows((w, _) =>
        {
            if (w != h && Native.Shown(w) && (Native.GetAncestor(w, 3 /* ROOTOWNER */) == h || Native.IsMenu(w)) && Native.AppOf(w).Equals(app, StringComparison.OrdinalIgnoreCase)
                && Native.Bounds(w) is { Width: > 8, Height: > 8 }) parts.Add(w);
            return true;
        }, IntPtr.Zero);
        parts.Add(h);
        parts.Reverse();                                    // Windows lists them top first; paint bottom first
        var area = parts.Select(Native.Bounds).Aggregate(Rectangle.Union);
        area.Intersect(System.Windows.Forms.SystemInformation.VirtualScreen);
        return Grab(area, g => { foreach (var w in parts) Draw(g, w, area); });
    }

    static void Draw(Graphics g, IntPtr w, Rectangle area)
    {
        Native.GetWindowRect(w, out var r);
        var outer = r.ToRect();                             // PrintWindow includes the invisible resize border; Bounds does not
        var seen = Native.Bounds(w);
        if (outer.Width < 1 || outer.Height < 1) return;
        using var own = new Bitmap(outer.Width, outer.Height, PixelFormat.Format32bppRgb);
        bool ok;
        using (var o = Graphics.FromImage(own)) { var dc = o.GetHdc(); ok = Native.PrintWindow(w, dc, 2 /* RENDERFULLCONTENT: also GPU-drawn apps */); o.ReleaseHdc(dc); }
        if (!ok) { if (Native.IsWindow(w)) throw new InvalidOperationException("Windows would not let me see that app."); return; }
        g.DrawImage(own, new Rectangle(seen.X - area.X, seen.Y - area.Y, seen.Width, seen.Height), new Rectangle(seen.X - outer.X, seen.Y - outer.Y, seen.Width, seen.Height), GraphicsUnit.Pixel);
    }

    static Shot Grab(Rectangle area, Action<Graphics> draw)
    {
        if (area.Width < 1 || area.Height < 1) throw new InvalidOperationException("The window has no visible area.");
        using var full = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full)) draw(g);
        double s = Math.Min(1.0, (double)MaxEdge / Math.Max(area.Width, area.Height));
        using var small = s < 1 ? new Bitmap(Math.Max(1, (int)(area.Width * s)), Math.Max(1, (int)(area.Height * s)), PixelFormat.Format24bppRgb) : null;
        if (small != null) using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(full, 0, 0, small.Width, small.Height); }
        var img = small ?? full;
        using var ms = new MemoryStream();
        using (var q = new EncoderParameters(1)) { q.Param[0] = new EncoderParameter(Encoder.Quality, 82L); img.Save(ms, JpegCodec, q); }
        var d = img.LockBits(new Rectangle(0, 0, img.Width, img.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var raw = new byte[d.Stride * d.Height];
        Marshal.Copy(d.Scan0, raw, 0, raw.Length);
        img.UnlockBits(d);
        return new Shot(ms.ToArray(), img.Width, img.Height, area, raw, DateTime.UtcNow);
    }

    // A blinking caret is ~40 pixels, so anything under 60 counts as "same".
    public static bool Same(Shot a, Shot b)
    {
        if (a.Raw.Length != b.Raw.Length || a.Area != b.Area) return false;
        int diff = 0;
        for (int i = 0; i + 2 < a.Raw.Length; i += 3)      // rows can end in padding bytes
            if (Math.Abs(a.Raw[i] - b.Raw[i]) + Math.Abs(a.Raw[i + 1] - b.Raw[i + 1]) + Math.Abs(a.Raw[i + 2] - b.Raw[i + 2]) > 48 && ++diff > 60) return false;
        return true;
    }

    // ---------- what is really there (UI Automation) ----------

    static readonly int Me = Environment.ProcessId;
    static readonly HashSet<ControlType> Actionable = new()
    {
        ControlType.Button, ControlType.SplitButton, ControlType.MenuItem, ControlType.TabItem, ControlType.CheckBox, ControlType.RadioButton,
        ControlType.ComboBox, ControlType.ListItem, ControlType.TreeItem, ControlType.Hyperlink, ControlType.DataItem, ControlType.HeaderItem, ControlType.Edit,
    };

    public static Spot At(Point p)
    {
        var h = Native.WindowFromPoint(new Native.POINT { X = p.X, Y = p.Y });
        return Describe(h, () => AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y)));
    }

    public static Spot Focus() => Describe(Native.GetForegroundWindow(), () => AutomationElement.FocusedElement);

    static Spot Describe(IntPtr h, Func<AutomationElement> find)
    {
        if (h == IntPtr.Zero) return new("", "", "");
        if (Native.Pid(h) == Me) return new("Spotter", "", "", Own: true);
        var app = Native.AppOf(h);
        bool dialog = Native.IsDialog(h);
        // A hung app must not hang us; no answer means "unknown", which the gate treats as ask.
        var t = Task.Run(() => Read(app, find));
        return (t.Wait(1500) ? t.Result : new(app, "", "")) with { Dialog = dialog };
    }

    static Spot Read(string app, Func<AutomationElement> find)
    {
        try
        {
            var e = find();
            if (e == null) return new(app, "", "");
            // The element must belong to the app we checked (or its Store frame), or its name proves nothing.
            var owner = System.Diagnostics.Process.GetProcessById(e.Current.ProcessId).ProcessName;
            if (!owner.Equals(app, StringComparison.OrdinalIgnoreCase) && owner != "ApplicationFrameHost") return new(app, "", "");
            var names = new List<string>();
            var hit = e;
            // The point often lands on the icon or label inside a button: climb to the button and keep every name on the way.
            for (int i = 0; i < 4 && hit != null; i++)
            {
                if (hit.Current.Name.Length > 0 && !names.Contains(hit.Current.Name)) names.Add(hit.Current.Name);
                if (Actionable.Contains(hit.Current.ControlType)) break;
                hit = TreeWalker.ControlViewWalker.GetParent(hit);
            }
            bool found = hit != null && Actionable.Contains(hit.Current.ControlType);
            var on = found ? hit! : e;
            var kind = on.Current.ControlType.ProgrammaticName.Replace("ControlType.", "");
            var name = found ? string.Join(" / ", names) : e.Current.Name;
            return new(app, name.Length > 120 ? name[..120] : name, kind, Editable(on), on.Current.IsPassword || e.Current.IsPassword);
        }
        catch (Exception x) when (x is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or TimeoutException)
        { return new(app, "", ""); }
    }

    static bool Editable(AutomationElement e)
    {
        var type = e.Current.ControlType;
        if (type != ControlType.Edit && type != ControlType.Document || !e.Current.IsEnabled) return false;
        if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var v)) return !((ValuePattern)v).Current.IsReadOnly;
        return type == ControlType.Edit;
    }

    // Controls on screen with their real boxes: told to the model, and the truth for --bench and --gatetest.
    public static List<(string Name, string Kind, Rectangle Box)> Controls(IntPtr h)
    {
        var list = new List<(string, string, Rectangle)>();
        var want = new CacheRequest { AutomationElementMode = AutomationElementMode.None };      // one trip instead of four per control
        foreach (var p in new[] { AutomationElement.NameProperty, AutomationElement.ControlTypeProperty, AutomationElement.BoundingRectangleProperty, AutomationElement.IsOffscreenProperty }) want.Add(p);
        AutomationElementCollection found;
        var root = AutomationElement.FromHandle(h);         // before Activate, or it comes back without a handle and nothing is found
        using (want.Activate()) found = root.FindAll(TreeScope.Descendants, new OrCondition(Actionable.Select(t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray()));
        foreach (AutomationElement e in found)
        {
            var c = e.Cached;
            var b = c.BoundingRectangle;
            if (!c.IsOffscreen && !b.IsEmpty && b.Width > 0) list.Add((c.Name, c.ControlType.ProgrammaticName.Replace("ControlType.", ""), new Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height)));
        }
        return list;
    }

    // "Five (Button) 161,447" per line. Replaying one keypad job, 22 Dec 2026: 0 of 5 right with x,y first and no list,
    // 4 of 5 with this list, 5 of 5 once the reply also names the target before x,y (Agent.System).
    // ponytail: first 80 controls and 1.2 s at most; big pages fall back to the picture alone.
    public static string Map(IntPtr h, Shot s)
    {
        var t = Task.Run(() =>
        {
            try { return Controls(h); }
            catch (Exception x) when (x is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or TimeoutException) { return new(); }
        });
        if (!t.Wait(1200)) return "";
        return string.Join("\n", t.Result.Where(c => !Gate.Unnamed(c.Name) && s.Area.Contains(c.Box.X + c.Box.Width / 2, c.Box.Y + c.Box.Height / 2)).Take(80).Select(c =>
            $"{(c.Name.Length > 60 ? c.Name[..60] : c.Name).ReplaceLineEndings(" ")} ({c.Kind}) {(c.Box.X + c.Box.Width / 2 - s.Area.X) * s.W / s.Area.Width},{(c.Box.Y + c.Box.Height / 2 - s.Area.Y) * s.H / s.Area.Height}"));
    }
}
