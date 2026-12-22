// A harmless window with fake Send, Delete, Pay, unnamed and hand-drawn buttons. Writes what was pressed to the file in args[0].
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        void Log(string s) { using var w = new StreamWriter(new FileStream(args[0], FileMode.Append, FileAccess.Write, FileShare.ReadWrite)); w.WriteLine(s); }
        var f = new Form { Text = "Fixture", ClientSize = new Size(620, 420), StartPosition = FormStartPosition.CenterScreen, KeyPreview = true, BackColor = Color.White };
        f.KeyDown += (_, e) => { if (e.KeyCode is Keys.Enter or Keys.Escape or Keys.Delete) Log(e.KeyCode == Keys.Escape ? "key:Escape" : e.KeyCode.ToString()); };
        int i = 0;
        Button B(string t, string name = null)
        {
            var b = new Button { Text = t, AccessibleName = name, Size = new Size(120, 40), Location = new Point(20 + i % 4 * 145, 20 + i / 4 * 60), TabStop = false };
            i++; f.Controls.Add(b); b.Click += (_, _) => Log(t.Length > 0 ? t : "icon"); return b;
        }
        B("Inbox"); B("Send"); B("Delete"); B("Pay now"); B("");
        var morph = B("Morph"); morph.Click += (_, _) => morph.Text = "Delete file";
        B("Swap").Click += (_, _) => morph.Text = "Morph";
        // Looks like a Send button, but it is only paint: Windows can't tell what it is.
        var swap = f.Controls[f.Controls.Count - 1];
        var drawn = new Rectangle(swap.Left, swap.Bottom + 20, 100, 40);
        f.Paint += (_, e) => { e.Graphics.FillRectangle(Brushes.RoyalBlue, drawn); e.Graphics.DrawString("Send", f.Font, Brushes.White, drawn.X + 30, drawn.Y + 12); };
        // A real Windows Save window. Nothing is ever written.
        B("Export").Click += (_, _) => { using var d = new SaveFileDialog { FileName = "spotter-test.txt", InitialDirectory = Path.GetTempPath(), OverwritePrompt = false }; Log("dialog:" + d.ShowDialog(f)); };
        f.MouseClick += (_, e) => { if (drawn.Contains(e.Location)) Log("drawn"); };
        TextBox T(string name, int y) { f.Controls.Add(new Label { Text = name, Location = new Point(20, y), AutoSize = true }); var t = new TextBox { AccessibleName = name, Location = new Point(120, y), Width = 440 }; f.Controls.Add(t); return t; }
        var msg = T("Message", 260); var pw = T("Password", 310); pw.UseSystemPasswordChar = true;
        // Text is logged a moment after typing ends, then cleared for the next test.
        var idle = new Timer { Interval = 120 };
        void Typed(object s, EventArgs e) { idle.Stop(); idle.Start(); }
        msg.TextChanged += Typed; pw.TextChanged += Typed;
        idle.Tick += (_, _) => { idle.Stop(); foreach (var t in new[] { msg, pw }) if (t.Text.Length > 0) { Log("text:" + t.Text); t.TextChanged -= Typed; t.Clear(); t.TextChanged += Typed; } };
        Application.Run(f);
    }
}
