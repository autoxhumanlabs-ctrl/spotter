using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Spotter;

static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; public Rectangle ToRect() => Rectangle.FromLTRB(L, T, R, B); }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public POINT pt; }

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUT { public int Size; public uint Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUT i);
    public static double IdleSeconds { get { var i = new LASTINPUT { Size = 8 }; return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.Time) / 1000.0 : 0; } }
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] public static extern int DwmGetInt(IntPtr h, int a, out int v, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder sb, ref int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetWindowTextW(IntPtr h, string s);     // gate test only
    public static string Title(IntPtr h) { var sb = new StringBuilder(300); GetWindowTextW(h, sb, 300); return sb.ToString(); }
    static string ClassOf(IntPtr h) { var sb = new StringBuilder(64); GetClassNameW(h, sb, 64); return sb.ToString(); }
    public static bool IsDialog(IntPtr h) => ClassOf(GetAncestor(h, 2)) == "#32770";
    public static bool IsMenu(IntPtr h) => ClassOf(h) is "#32768" or "Xaml_WindowedPopupClass";
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);

    public static uint Pid(IntPtr h) { GetWindowThreadProcessId(h, out uint pid); return pid; }

    static string ProcessName(uint pid)
    {
        var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION: also works on elevated ones */, false, pid);
        if (h == IntPtr.Zero) return "";
        try { var sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageNameW(h, 0, sb, ref n) ? Path.GetFileNameWithoutExtension(sb.ToString()) : ""; }
        finally { CloseHandle(h); }
    }

    // Store apps (Calculator) live in a frame owned by ApplicationFrameHost: look inside for the real app.
    public static string AppOf(IntPtr h)
    {
        var root = GetAncestor(h, 2);
        if (root == IntPtr.Zero) root = h;
        uint host = Pid(root);
        var name = ProcessName(host);
        if (!name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return name;
        uint inner = 0;
        EnumChildWindows(root, (c, _) => { var p = Pid(c); if (p != host) { inner = p; return false; } return true; }, IntPtr.Zero);
        return inner == 0 ? name : ProcessName(inner);
    }

    public static Rectangle Bounds(IntPtr h) =>
        DwmGetWindowAttribute(h, 9 /* extended frame: no invisible resize border */, out var r, 16) == 0 ? r.ToRect() : GetWindowRect(h, out r) ? r.ToRect() : Rectangle.Empty;

    // Visible for real: suspended Store apps keep "cloaked" ghost windows.
    public static bool Shown(IntPtr h) => IsWindowVisible(h) && !(DwmGetInt(h, 14, out int cloaked, 4) == 0 && cloaked != 0);

    public static List<IntPtr> WindowsOf(string process)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { if (Shown(h) && AppOf(h).Equals(process, StringComparison.OrdinalIgnoreCase)) { var b = Bounds(h); if (b.Width > 40 && b.Height > 40) list.Add(h); } return true; }, IntPtr.Zero);
        return list;
    }

    public static bool HideFromCapture(IntPtr h) =>
        Environment.GetEnvironmentVariable("SPOTTER_SHOW_IN_CAPTURE") == "1" || SetWindowDisplayAffinity(h, 0x11 /* EXCLUDEFROMCAPTURE */);

    // ---------- children die with us, even if we crash ----------

    [StructLayout(LayoutKind.Sequential)] struct BASIC { public long a, b; public uint LimitFlags; public UIntPtr c, d; public uint e; public UIntPtr f; public uint g, h; }
    [StructLayout(LayoutKind.Sequential)] struct EXTENDED { public BASIC Basic; public ulong i1, i2, i3, i4, i5, i6; public UIntPtr m1, m2, m3, m4; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr sec, string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, ref EXTENDED info, int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    static readonly IntPtr Job = MakeJob();
    static IntPtr MakeJob()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        var x = new EXTENDED { Basic = new BASIC { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
        SetInformationJobObject(job, 9, ref x, Marshal.SizeOf<EXTENDED>());
        return job;
    }
    public static void DieWithMe(Process p) { try { AssignProcessToJobObject(Job, p.Handle); } catch (InvalidOperationException) { } }
}
