using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Spotter;

public partial class App : Application
{
    static Mutex? single;
    Forms.NotifyIcon? tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0 && e.Args[0].StartsWith("--")) { Shutdown(Checks.Run(e.Args)); return; }

        single = new Mutex(true, "Spotter.SingleInstance", out bool first);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, "Spotter.Show");
        if (!first) { show.Set(); Shutdown(); return; }

        Settings set;
        try { set = Settings.Load(); }
        catch (Exception x) when (x is System.Text.Json.JsonException or System.IO.IOException or UnauthorizedAccessException)
        { MessageBox.Show($"I can't read {Settings.FilePath}:\n\n{x.Message}\n\nFix it, or delete it to start again with the defaults.", "Spotter"); Shutdown(1); return; }

        var hud = new Hud(set);
        var keys = new HwndSource(new HwndSourceParameters("Spotter keys") { ParentWindow = new IntPtr(-3) /* message-only */ });
        keys.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) => { if (msg == 0x0312) { hud.Summon(); handled = true; } return IntPtr.Zero; });
        bool ok = Hotkey(set.Hotkey, out uint mods, out uint vk) && Native.RegisterHotKey(keys.Handle, 1, mods | 0x4000 /* no repeat */, vk);

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Spotter", null, (_, _) => hud.Summon());
        var floating = new Forms.ToolStripMenuItem("Keep the eye on the screen") { Checked = hud.Eye.Floating, CheckOnClick = true };
        floating.CheckedChanged += (_, _) => hud.Eye.Floating = floating.Checked;
        menu.Items.Add(floating);
        hud.Eye.Menu += () => menu.Show(Forms.Cursor.Position);
        menu.Closed += (_, _) => hud.Eye.GiveBack();
        menu.Items.Add("Allowed apps and settings (restart to apply)", null, (_, _) => Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Settings.FilePath}\"") { UseShellExecute = true }));
        menu.Items.Add("Quit", null, (_, _) => { tray!.Visible = false; Shutdown(); });
        tray = new Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = $"Spotter ({set.Hotkey})", Visible = true, ContextMenuStrip = menu };
        tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) hud.Summon(); };
        if (ok) tray.ShowBalloonTip(3000, "Spotter is ready", $"Click the eye or press {set.Hotkey}, and ask about your screen.", Forms.ToolTipIcon.None);
        else tray.ShowBalloonTip(8000, $"{set.Hotkey} is taken", "Another app uses that shortcut, or it isn't valid. Right-click this icon, open settings, change \"hotkey\", then quit and start Spotter again.", Forms.ToolTipIcon.Warning);

        new Thread(() => { while (show.WaitOne()) Dispatcher.BeginInvoke(hud.Summon); }) { IsBackground = true }.Start();
    }

    protected override void OnExit(ExitEventArgs e) { tray?.Dispose(); base.OnExit(e); }

    static bool Hotkey(string s, out uint mods, out uint vk)
    {
        mods = vk = 0;
        try
        {
            var parts = Gate.Normal(s).Split('+');
            foreach (var m in parts[..^1]) mods |= m switch { "alt" => 1u, "ctrl" => 2u, "shift" => 4u, _ => 8u };
            vk = (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(Enum.Parse<System.Windows.Input.Key>(parts[^1] is { Length: 1 } d && char.IsDigit(d[0]) ? "D" + d : parts[^1], true));
            return vk != 0 && mods != 0;
        }
        catch (Exception e) when (e is FormatException or ArgumentException) { return false; }
    }
}
