using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace Spotter;

// Mouse and keyboard output. Every event carries Mark, so the watcher can tell us from the user.
static class Hands
{
    public static readonly UIntPtr Mark = 0x59077E4;

    [StructLayout(LayoutKind.Sequential)] struct MOUSE { public int dx, dy, data; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEY { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSE m; [FieldOffset(0)] public KEY k; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public UNION u; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern short VkKeyScanW(char c);

    static void Send(params INPUT[] i)
    {
        if (SendInput((uint)i.Length, i, Marshal.SizeOf<INPUT>()) != i.Length) throw new InvalidOperationException("Windows blocked the input (the app may be running as administrator).");
    }
    static INPUT Mouse(uint flags, int dx = 0, int dy = 0, int data = 0) => new() { type = 0, u = new UNION { m = new MOUSE { dx = dx, dy = dy, data = data, flags = flags, extra = Mark } } };
    static INPUT Key(ushort vk, bool up, ushort scan = 0, uint flags = 0) => new() { type = 1, u = new UNION { k = new KEY { vk = vk, scan = scan, flags = flags | (up ? 2u : 0), extra = Mark } } };

    static INPUT Move(Point p)
    {
        int x0 = Native.GetSystemMetrics(76), y0 = Native.GetSystemMetrics(77), w = Native.GetSystemMetrics(78), h = Native.GetSystemMetrics(79);
        // +half a unit so the 0..65535 grid rounds to the exact pixel
        return Mouse(0x8000 | 0x4000 | 0x0001, (int)(((p.X - x0) * 65536L + 32768) / w), (int)(((p.Y - y0) * 65536L + 32768) / h));
    }

    // Short glide, so you can see where it is going and hover effects fire before the check.
    public static void Glide(Point to, Action check)
    {
        Native.GetCursorPos(out var at);
        const int steps = 10;
        for (int i = 1; i <= steps; i++)
        {
            check();
            double t = 1 - Math.Pow(1 - (double)i / steps, 3);
            Send(Move(new Point((int)Math.Round(at.X + (to.X - at.X) * t), (int)Math.Round(at.Y + (to.Y - at.Y) * t))));
            Thread.Sleep(12);
        }
    }

    // Move and press travel in one batch, so a nudge of the real mouse can't slip in between and press the neighbour.
    public static void Click(Point p, string button, int count, Action check)
    {
        var (down, up) = button switch { "right" => (0x0008u, 0x0010u), "middle" => (0x0020u, 0x0040u), _ => (0x0002u, 0x0004u) };
        for (int i = 0; i < count; i++) { check(); Send(Move(p), Mouse(down), Mouse(up)); Thread.Sleep(40); }
    }

    public static void Drag(Point from, Point to, Action check)
    {
        check();
        Send(Move(from), Mouse(0x0002));
        var drop = from;                        // stopped half-way: put it back instead of dropping it wherever the mouse is
        try { Thread.Sleep(60); Glide(to, check); Thread.Sleep(60); check(); drop = to; }
        finally { Send(Move(drop), Mouse(0x0004)); }
    }

    public static void Scroll(Point p, int by) => Send(Move(p), Mouse(0x0800, data: by * 120));

    // Real characters, not the clipboard: whatever you had copied stays copied.
    public static void Type(string text, Action check)
    {
        for (int i = 0; i < text.Length; i++)
        {
            check();
            char c = text[i];
            if (c is '\n' or '\t') { ushort vk = c == '\n' ? (ushort)0x0D : (ushort)0x09; Send(Key(vk, false), Key(vk, true)); }
            else Send(Key(0, false, c, 4), Key(0, true, c, 4));
            Thread.Sleep(4);
        }
    }

    static readonly HashSet<ushort> Extended = new() { 0x2E, 0x2D, 0x25, 0x26, 0x27, 0x28, 0x24, 0x23, 0x21, 0x22, 0x5B };

    public static void Press(string combo, Action check)
    {
        var parts = combo.Split('+');
        // A lone character is typed as itself: right on every keyboard layout.
        if (combo is "plus" || combo.Length == 1) { Type(combo == "plus" ? "+" : combo, check); return; }
        var last = parts[^1];
        ushort vk;
        if (Gate.Codes.TryGetValue(last, out var known)) vk = known;
        else if (last.Length == 1 && VkKeyScanW(last[0]) is var s && s != -1) vk = (ushort)(s & 0xFF);
        else throw new FormatException($"unknown key \"{last}\"");
        check();
        var held = new Stack<ushort>();
        try
        {
            foreach (var m in parts[..^1]) { Send(Key(Gate.Codes[m], false)); held.Push(Gate.Codes[m]); }
            uint ext = Extended.Contains(vk) ? 1u : 0;
            Send(Key(vk, false, 0, ext), Key(vk, true, 0, ext));
            Thread.Sleep(20);
        }
        finally { while (held.Count > 0) Send(Key(held.Pop(), true)); }
    }

    // Windows only lets the app with the latest input take the foreground: an empty mouse event makes that us.
    public static void Front(IntPtr h)
    {
        if (Native.IsIconic(h)) Native.ShowWindow(h, 9);
        Send(Mouse(0));
        Native.SetForegroundWindow(h);
        for (int i = 0; i < 20 && Native.GetForegroundWindow() != h; i++) Thread.Sleep(15);
    }

    // Windows' own voice typing (Win+H) goes into whatever text box has the keyboard. Only the mic button calls this.
    public static void Dictate() => Send(Key(0x5B, false, 0, 1), Key(0x48, false), Key(0x48, true), Key(0x5B, true, 0, 1));
}

// Watches the real mouse and keyboard while a job runs: Esc twice stops it, anything else pauses it.
sealed class Watch : IDisposable
{
    delegate IntPtr Hook(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookExW(int id, Hook f, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessageW(out Native.MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? n);
    [StructLayout(LayoutKind.Sequential)] struct MHOOK { public Native.POINT pt; public uint data, flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KHOOK { public uint vk, scan, flags, time; public UIntPtr extra; }

    const int Nudge = 30;           // pixels of real movement that count as "I'm taking over"
    readonly Action stop;
    readonly Hook onMouse, onKey;   // fields: the garbage collector must not take them while Windows holds them
    readonly ManualResetEventSlim ready = new();
    uint thread;
    long quietUntil, lastEsc = -10000;
    int baseX = int.MinValue, baseY;
    volatile bool took, paused;
    public bool Works { get; private set; }

    public bool UserTook => took;

    public Watch(Action stop)
    {
        this.stop = stop; onMouse = MouseHook; onKey = KeyHook;
        Resume();
        // Own thread with its own message pump: a busy UI must never delay the stop key.
        new Thread(Pump) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Spotter.Watch" }.Start();
        ready.Wait();
    }

    void Pump()
    {
        thread = GetCurrentThreadId();
        var mod = GetModuleHandleW(null);
        IntPtr m = SetWindowsHookExW(14, onMouse, mod, 0), k = SetWindowsHookExW(13, onKey, mod, 0);
        Works = m != IntPtr.Zero && k != IntPtr.Zero;
        ready.Set();
        while (GetMessageW(out _, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(m); UnhookWindowsHookEx(k);
    }

    // While Spotter is asking something the user is supposed to use the mouse. Esc twice still works.
    public void Pause() => paused = true;
    public void Resume() { quietUntil = Environment.TickCount64 + 700; baseX = int.MinValue; took = false; paused = false; }

    bool Listening => !paused && Environment.TickCount64 > quietUntil;

    IntPtr MouseHook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            var e = Marshal.PtrToStructure<MHOOK>(l);
            if (e.extra == Hands.Mark || !Listening) { baseX = e.pt.X; baseY = e.pt.Y; }
            else if (w != 0x0200) took = true;
            else if (baseX == int.MinValue) { baseX = e.pt.X; baseY = e.pt.Y; }
            else if (Math.Abs(e.pt.X - baseX) + Math.Abs(e.pt.Y - baseY) > Nudge) took = true;
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    IntPtr KeyHook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && w is 0x0100 or 0x0104)
        {
            var e = Marshal.PtrToStructure<KHOOK>(l);
            if (e.extra != Hands.Mark)
            {
                long now = Environment.TickCount64;
                if (e.vk == 0x1B) { if (now - lastEsc is > 40 and < 700) stop(); lastEsc = now; }
                if (Listening) took = true;          // so the first Esc already pauses
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    public void Dispose() { if (thread != 0) PostThreadMessageW(thread, 0x0012, IntPtr.Zero, IntPtr.Zero); }
}
