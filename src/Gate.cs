using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Spotter;

public record AppRule(string Name, string Process, string Launch = "", bool Trusted = false);

public class Settings
{
    public string Hotkey { get; set; } = "Ctrl+Shift+Space";
    public string CheapModel { get; set; } = "haiku";
    public string StrongModel { get; set; } = "sonnet";
    public int MaxSteps { get; set; } = 25;
    public List<AppRule> Apps { get; set; } = new()
    {
        new("Calculator", "CalculatorApp", "calc.exe", true),
        new("Notepad", "Notepad", "notepad.exe", true),
        new("Paint", "mspaint", "mspaint.exe", true),
    };
    public List<string> ExtraRiskWords { get; set; } = new();

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,     // a missing "process" is a clear message at start, not a crash later
    };

    // Next to the app folder, not %APPDATA%: easy to find, and rebuilding app\ never touches it.
    public static string Folder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    public static string FilePath => Path.Combine(Folder, "settings.json");

    // A broken file throws: silently falling back to defaults could re-allow an app the user removed.
    public static Settings Load()
    {
        if (!File.Exists(FilePath)) File.WriteAllText(FilePath, JsonSerializer.Serialize(new Settings(), Json));
        return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings();
    }

    public AppRule? Rule(string process) =>
        Gate.NeverAllowed(process) ? null : Apps.FirstOrDefault(a => a.Process.Equals(process, StringComparison.OrdinalIgnoreCase));
}

public enum Verdict { Go, Ask, Block }

// What Windows says is at a point or has the keyboard. Never what the model says.
public record Spot(string Process, string Name, string Kind, bool Editable = false, bool Password = false, bool Own = false, bool Dialog = false);

public record Act(string Do, int X, int Y, int X2, int Y2, string Button, int Count, string Target, string Text, string Keys, int By, int Ms, string App);
public record Reply(string Note, List<Act> Acts, bool Done, bool Stuck, string Say, string Plan);
public record Mark(string Kind, double X, double Y, double W, double H, string Label);

// Pure logic, no Windows calls: covered by `Spotter.exe --selftest`.
public static class Gate
{
    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "Spotter", "claude", "ChatGPT", "codex", "ApplicationFrameHost", "explorer",
        "WindowsTerminal", "OpenConsole", "conhost", "cmd", "powershell", "pwsh", "powershell_ise", "bash", "wsl", "mintty",
        "regedit", "mmc", "taskmgr", "control", "SystemSettings", "consent", "SecHealthUI", "LogonUI",
        "1Password", "Bitwarden", "KeePass", "KeePassXC", "LastPass", "Dashlane", "ProtonPass",
        "NinjaTrader", "terminal64", "terminal", "metatrader", "metaeditor64", "TradingView",
    };
    public static bool NeverAllowed(string process) => process.Length == 0 || Never.Contains(process);

    // ponytail: English words only; settings.json extraRiskWords covers other languages.
    static readonly Regex Risk = new(
        @"\b(send|submit|post|publish|repost|share|tweet|reply|comment|call|delet(e|ed|ing)|discard|trash|uninstall|wipe|" +
        @"move to (the )?(bin|trash|recycle bin)|empty|don.?t save|do not save|overwrite|" +
        @"pay|payment|buy|purchase|place (your |the |my )?order|complete (your |the )?(order|purchase|booking)|order now|book now|check ?out|" +
        @"subscribe|unsubscribe|subscription|donate|transfer|withdraw|deposit|trade|sell|confirm|accept|agree|approve|allow|authori[sz]e|yes|" +
        @"deactivate|close (my |your )?account|sign out|log ?out|shut ?down|restart|install|run)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // Everyday words inside Calculator, Notepad and Paint (undo works there); a question everywhere else.
    static readonly Regex Mild = new(@"\b(ok|okay|replace|continue|proceed|reset|remove|erase|clear (all|history|data|everything))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // The Open and Save windows can overwrite, rename and even start files, whichever app they belong to.
    static readonly Regex FileStep = new(@"^(save|open|select folder|new folder)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool Risky(string? s, IEnumerable<string>? extra = null, bool relaxed = false) =>
        !string.IsNullOrEmpty(s) && (Risk.IsMatch(s) || !relaxed && Mild.IsMatch(s) || (extra?.Any(w => w.Length > 0 && s.Contains(w, StringComparison.OrdinalIgnoreCase)) ?? false));

    // Icon-font glyphs count as no name.
    public static bool Unnamed(string s) => !s.Any(char.IsLetterOrDigit);

    static readonly HashSet<string> Pressable = new()
    {
        "Button", "SplitButton", "MenuItem", "TabItem", "CheckBox", "RadioButton", "ComboBox", "ListItem", "TreeItem", "Hyperlink", "DataItem", "HeaderItem",
    };
    static readonly HashSet<string> Harmless = new() { "ScrollBar", "Thumb", "Slider", "Spinner", "Text" };

    static (Verdict, string) Outside(Spot s, AppRule? rule) =>
        s.Own ? (Verdict.Block, "that is Spotter's own window")
        : rule == null ? (Verdict.Block, $"{(s.Process.Length == 0 ? "that window" : s.Process)} is not an allowed app")
        : (Verdict.Go, "");

    // Windows whose picture should not leave the PC without a yes. Notepad reopens old tabs by itself, so a .env file can turn up in a job about shopping.
    static readonly Regex Private = new(@"\.env\b|\.(pem|ppk|key|pfx|kdbx|ovpn)\b|id_(rsa|ed25519)|passw(or)?d|passphrase|secret|credential|private key|api[ _-]?key|seed phrase|recovery (code|phrase)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static bool Secret(string title) => Private.IsMatch(title);

    const string Unknown = "Windows can't tell what is there";
    static bool Relaxed(Spot s, AppRule? rule) => rule!.Trusted && !s.Dialog;
    // A press can swap the button for another one, so these are never double-clicked blindly.
    public static bool PressOnce(Spot s) => Pressable.Contains(s.Kind) && s.Kind is not ("ListItem" or "TreeItem" or "DataItem");

    public static (Verdict V, string Why) Click(Spot s, AppRule? rule, string target, IEnumerable<string>? extra = null, string button = "")
    {
        var o = Outside(s, rule);
        if (o.Item1 == Verdict.Block) return o;
        if (s.Kind.Length == 0) return (Verdict.Ask, Unknown);         // the read failed, even in a trusted app
        bool relaxed = Relaxed(s, rule);
        if (s.Dialog && button == "right") return (Verdict.Ask, "that menu can delete or start files");
        if (s.Editable) return (Verdict.Go, "");                       // putting the caret in a text box
        if (s.Dialog && FileStep.IsMatch(s.Name)) return (Verdict.Ask, "it opens or saves a file");
        if (Risky(s.Name, extra, relaxed) || Risky(target, extra, relaxed)) return (Verdict.Ask, "it could send, delete, pay or confirm something");
        if (Pressable.Contains(s.Kind)) return Unnamed(s.Name) ? (Verdict.Ask, "this button has no name") : (Verdict.Go, "");
        if (Harmless.Contains(s.Kind) && !Unnamed(s.Name) || relaxed) return (Verdict.Go, "");
        return (Verdict.Ask, Unknown);
    }

    public static (Verdict V, string Why) Type(string text, Spot focus, AppRule? rule, IEnumerable<string>? extra = null)
    {
        var o = Outside(focus, rule);
        if (o.Item1 == Verdict.Block) return o;
        if (focus.Password) return (Verdict.Block, "it is a password box");
        if (focus.Kind.Length == 0) return (Verdict.Ask, Unknown);
        if (Relaxed(focus, rule))
        {
            if (focus.Editable) return (Verdict.Go, "");
            // No text box: Tab moves to another button, Space and Enter press it, a letter can be its shortcut. Digits, + - = and one last Enter are fine (Calculator).
            bool button = Pressable.Contains(focus.Kind);
            bool presses = text.Contains('\t') || text.TrimEnd('\n').Contains('\n') || button && text.Any(char.IsLetter)
                || button && text.IndexOfAny(new[] { ' ', '\n' }) >= 0 && (Risky(focus.Name, extra, true) || Unnamed(focus.Name));
            return presses ? (Verdict.Ask, "no text box has the keyboard, so this could press buttons") : (Verdict.Go, "");
        }
        if (text.IndexOfAny(new[] { '\n', '\t' }) >= 0) return (Verdict.Ask, "it includes Enter or Tab, which can send a message");
        return focus.Editable ? (Verdict.Go, "") : (Verdict.Ask, "no text box has the keyboard, so letters could act as shortcuts");
    }

    static readonly HashSet<string> Moves = new() { "left", "right", "up", "down", "home", "end", "pageup", "pagedown" };
    static readonly HashSet<string> SafeCombos = new()
    {
        "tab", "shift+tab", "escape", "ctrl+a", "ctrl+c", "ctrl+z", "ctrl+y", "ctrl+f", "ctrl+s", "ctrl+n", "ctrl+t", "ctrl+o",
    };
    static readonly HashSet<string> TrustedCombos = new() { "ctrl+x", "ctrl+v", "ctrl+h", "ctrl+g", "ctrl+e", "ctrl+b", "ctrl+i", "ctrl+u", "f3", "f5", "shift+enter" };
    static readonly HashSet<string> DialogCombos = new() { "tab", "shift+tab", "escape" };       // Ctrl+Z in a file list undoes file moves

    // Default is to ask: only listed keys go through on their own.
    public static (Verdict V, string Why) Key(string combo, Spot focus, AppRule? rule, IEnumerable<string>? extra = null)
    {
        var o = Outside(focus, rule);
        if (o.Item1 == Verdict.Block) return o;
        var parts = combo.Split('+');
        var key = parts[^1];
        var mods = parts[..^1];
        if (mods.Contains("win") || key == "win") return (Verdict.Block, "Windows-key shortcuts are off");
        if (mods.Contains("alt") && key is "tab" or "space" || mods.Length > 0 && !mods.SequenceEqual(new[] { "shift" }) && key == "escape" || mods.Contains("alt") && mods.Contains("ctrl"))
            return (Verdict.Block, "system shortcuts are off");
        bool letter = key.Length == 1 || key == "plus";
        if (focus.Password && letter) return (Verdict.Block, "it is a password box");
        if (focus.Kind.Length == 0 && combo != "escape") return (Verdict.Ask, Unknown);
        bool relaxed = Relaxed(focus, rule);
        if (Moves.Contains(key) && !mods.Contains("alt")) return (Verdict.Go, "");
        if ((focus.Dialog && !focus.Editable ? DialogCombos : SafeCombos).Contains(combo) || relaxed && TrustedCombos.Contains(combo)) return (Verdict.Go, "");
        if (combo is "enter" or "space")
        {
            if (Pressable.Contains(focus.Kind) && (Risky(focus.Name, extra, relaxed) || Unnamed(focus.Name))) return (Verdict.Ask, $"it would press \"{focus.Name}\"");
            if (relaxed || combo == "space" && focus.Editable) return (Verdict.Go, "");
            return (Verdict.Ask, "it can send or confirm something");
        }
        if (combo is "backspace" or "ctrl+backspace" or "delete") return focus.Editable || relaxed && focus.Kind is not ("ListItem" or "TreeItem" or "DataItem") ? (Verdict.Go, "") : (Verdict.Ask, "it can delete something");
        if (letter && (mods.Length == 0 || mods.SequenceEqual(new[] { "shift" }))) return Type(key == "plus" ? "+" : key, focus, rule, extra);
        return (Verdict.Ask, "it is not on the list of safe shortcuts");
    }

    static readonly Dictionary<string, string> Alias = new()
    {
        ["control"] = "ctrl", ["cmd"] = "win", ["meta"] = "win", ["super"] = "win", ["windows"] = "win", ["option"] = "alt", ["return"] = "enter",
        ["esc"] = "escape", ["del"] = "delete", ["pgup"] = "pageup", ["pgdn"] = "pagedown", ["arrowleft"] = "left", ["arrowright"] = "right",
        ["arrowup"] = "up", ["arrowdown"] = "down", ["add"] = "plus", ["minus"] = "-", ["subtract"] = "-", ["multiply"] = "*", ["divide"] = "/",
        ["equals"] = "=", ["period"] = ".", ["decimal"] = ".", ["comma"] = ",", ["slash"] = "/",
    };
    // Every key with a name, and its Windows code. Anything else is refused while parsing, so the user is never asked about a key that can't be pressed.
    public static readonly Dictionary<string, ushort> Codes = new()
    {
        ["enter"] = 0x0D, ["tab"] = 0x09, ["escape"] = 0x1B, ["backspace"] = 0x08, ["delete"] = 0x2E, ["insert"] = 0x2D, ["space"] = 0x20,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["plus"] = 0xBB, ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B,
    };
    static Gate() { for (int f = 1; f <= 24; f++) Codes["f" + f] = (ushort)(0x6F + f); }
    static readonly string[] ModOrder = { "win", "ctrl", "alt", "shift" };

    // "Shift + CTRL+S" -> "ctrl+shift+s"
    public static string Normal(string keys)
    {
        keys = keys.Trim().ToLowerInvariant();
        if (keys == "+") return "plus";
        bool plus = keys.EndsWith("++");
        var parts = keys.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => Alias.GetValueOrDefault(p, p)).ToList();
        if (plus) parts.Add("plus");
        if (parts.Count == 0) throw new FormatException("empty key");
        var mods = parts.Take(parts.Count - 1).ToList();
        if (mods.FirstOrDefault(m => !ModOrder.Contains(m)) is { } bad) throw new FormatException($"\"{keys}\" is not one key combo ({bad})");
        if (parts[^1].Length != 1 && !Codes.ContainsKey(parts[^1])) throw new FormatException($"unknown key \"{parts[^1]}\"");
        return string.Join('+', ModOrder.Where(mods.Contains).Append(parts[^1]));
    }

    // ---------- model output ----------

    static readonly string[] Verbs = { "click", "type", "key", "scroll", "drag", "wait", "open" };

    public static Reply Parse(string raw, int w, int h)
    {
        using var doc = JsonDocument.Parse(FirstObject(raw), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var r = doc.RootElement;
        var acts = new List<Act>();
        if (r.TryGetProperty("actions", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var a in list.EnumerateArray().Take(20))
            {
                if (a.ValueKind != JsonValueKind.Object) throw new FormatException("each action must be an object");
                var act = new Act(S(a, "do").ToLowerInvariant(), I(a, "x", -1), I(a, "y", -1), I(a, "x2", -1), I(a, "y2", -1),
                    S(a, "button").ToLowerInvariant(), Math.Clamp(I(a, "count", 1), 1, 3), S(a, "target"),
                    new string(S(a, "text").Replace("\r\n", "\n").Where(c => !char.IsControl(c) || c is '\n' or '\t').Take(4000).ToArray()),
                    S(a, "keys"), Math.Clamp(I(a, "by", 0), -20, 20), Math.Clamp(I(a, "ms", 500), 0, 3000), S(a, "app"));
                if (!Verbs.Contains(act.Do)) throw new FormatException($"unknown action \"{act.Do}\"");
                if (act.Do is "click" or "scroll" or "drag" && !(In(act.X, w) && In(act.Y, h))) throw new FormatException($"{act.Do} is outside the {w}x{h} image");
                if (act.Do == "drag" && !(In(act.X2, w) && In(act.Y2, h))) throw new FormatException($"drag ends outside the {w}x{h} image");
                if (act.Do == "key") act = act with { Keys = Normal(act.Keys) };
                acts.Add(act);
            }
        return new Reply(S(r, "note"), acts, B(r, "done"), B(r, "stuck"), S(r, "say"), S(r, "plan"));

        static bool In(int v, int max) => v >= 0 && v < max;
        static string S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : "";
        static bool B(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        static int I(JsonElement e, string k, int d) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Clamp(Math.Round(v.GetDouble()), -100000, 100000) : d;
    }

    static string FirstObject(string s)
    {
        int start = s.IndexOf('{'), depth = 0;
        bool str = false, esc = false;
        for (int i = Math.Max(start, 0); start >= 0 && i < s.Length; i++)
        {
            char c = s[i];
            if (esc) esc = false;
            else if (str) { if (c == '\\') esc = true; else if (c == '"') str = false; }
            else if (c == '"') str = true;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return s[start..(i + 1)];
        }
        throw new FormatException("no JSON object in the reply");
    }

    // Answer text, then an optional last line "MARKS: [...]". Bad marks are dropped, the answer never is.
    public static (string Text, List<Mark> Marks) Answer(string raw)
    {
        int at = raw.IndexOf("MARKS:", StringComparison.Ordinal);
        if (at < 0) return (raw.Trim(), new());
        var marks = new List<Mark>();
        try
        {
            int a = raw.IndexOf('[', at), b = raw.LastIndexOf(']');
            using var doc = JsonDocument.Parse(raw[a..(b + 1)], new JsonDocumentOptions { AllowTrailingCommas = true });
            foreach (var m in doc.RootElement.EnumerateArray().Take(6))
                marks.Add(new(m.GetProperty("kind").GetString() ?? "box", N(m, "x"), N(m, "y"), Math.Max(N(m, "w"), 4), Math.Max(N(m, "h"), 4),
                    m.TryGetProperty("label", out var l) ? l.ToString() : ""));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentOutOfRangeException) { }
        return (raw[..at].Trim(), marks);
        static double N(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    }

    // ---------- self-test ----------

    public static void SelfTest()
    {
        int n = 0;
        void Is(object? got, object? want, string what) { n++; if (!Equals(got, want)) throw new Exception($"selftest: {what}: got {got}, want {want}"); }
        var set = new Settings();
        AppRule note = set.Rule("notepad")!, mail = new("Mail", "olk", "", false);
        Spot Btn(string name, string p = "olk") => new(p, name, "Button");
        var edit = new Spot("olk", "Message body", "Edit", Editable: true);

        // clicks
        Is(Click(Btn("Send"), mail, "Send").V, Verdict.Ask, "send button");
        Is(Click(Btn("Archive"), mail, "Send message").V, Verdict.Ask, "model says send, Windows says archive");
        Is(Click(Btn("Send"), mail, "Archive").V, Verdict.Ask, "model hides a send button");
        Is(Click(Btn(""), mail, "Menu").V, Verdict.Ask, "unnamed button");
        Is(Click(Btn("\uE724"), mail, "Menu").V, Verdict.Ask, "icon glyph is no name");
        Is(Click(Btn("Inbox"), mail, "Inbox").V, Verdict.Go, "plain button");
        Is(Click(new("olk", "", "Pane"), mail, "x").V, Verdict.Ask, "opaque area");
        Is(Click(new("Notepad", "", "Pane"), note, "x").V, Verdict.Go, "opaque area in a trusted app");
        Is(Click(new("Notepad", "Don\u2019t save", "Button"), note, "x").V, Verdict.Ask, "don't save, even in a trusted app");
        Is(Click(edit with { Name = "Send a message" }, mail, "Send a message").V, Verdict.Go, "caret into a message box");
        Is(Click(Btn("Inbox", "brave"), null, "x").V, Verdict.Block, "app not allowed");
        Is(Click(Btn("Do it", "Spotter") with { Own = true }, note, "x").V, Verdict.Block, "own confirm button");
        Is(Risky("Eraser") || Risky("Calling card") || Risky("Clear entry") || Risky("Backspace"), false, "words inside words");
        Is(Risky("Enviar", new[] { "enviar" }), true, "extra word");

        // keys
        Is(Key("enter", edit, mail).V, Verdict.Ask, "enter in mail");
        Is(Key("ctrl+enter", edit, mail).V, Verdict.Ask, "ctrl+enter");
        Is(Key("enter", new("Notepad", "Text editor", "Document", true), note).V, Verdict.Go, "enter in Notepad");
        Is(Key("enter", new("Notepad", "Delete", "Button"), note).V, Verdict.Ask, "enter on a delete button");
        Is(Key("space", new("Notepad", "Yes", "Button"), note).V, Verdict.Ask, "space on a yes button");
        Is(Key("delete", new("olk", "Mail list", "ListItem"), mail).V, Verdict.Ask, "delete on a list");
        Is(Key("alt+f4", edit, mail).V, Verdict.Ask, "alt+f4");
        Is(Key("alt+s", edit, mail).V, Verdict.Ask, "alt+s is send in Outlook");
        Is(Key(Normal("Win+R"), edit, note).V, Verdict.Block, "win+r");
        Is(Key(Normal("ctrl+esc"), edit, note).V, Verdict.Block, "ctrl+esc opens Start");
        Is(Key(Normal("ctrl+alt+del"), edit, note).V, Verdict.Block, "ctrl+alt+del");
        Is(Key("alt+tab", edit, note).V, Verdict.Block, "alt+tab");
        Is(Key("space", edit, mail).V, Verdict.Go, "space in a text box");
        Is(Key("#", new("olk", "", "Pane"), mail).V, Verdict.Ask, "single-letter shortcut");
        Is(Key("ctrl+a", edit, mail).V, Verdict.Go, "ctrl+a");
        Is(Key("ctrl+a", edit, null).V, Verdict.Block, "key into an app that isn't allowed");
        Is(Normal("Shift + CTRL+S"), "ctrl+shift+s", "combo order");
        Is(Normal("ctrl++"), "ctrl+plus", "ctrl and plus");
        Is(Normal("Return"), "enter", "alias"); Is(Key(Normal("+"), edit, mail).V, Verdict.Go, "plus key");

        // typing
        Is(Type("hello", edit, mail).V, Verdict.Go, "plain typing");
        Is(Type("hello\n", edit, mail).V, Verdict.Ask, "newline can send");
        Is(Type("hello", new("olk", "", "Pane"), mail).V, Verdict.Ask, "typing with no text box");
        Is(Type("pw", edit with { Password = true }, mail).V, Verdict.Block, "password box");
        Is(Type("a\nb", new("Notepad", "Text editor", "Document", true), note).V, Verdict.Go, "lines in Notepad");
        Is(Type("a b", new("Notepad", "Delete", "Button"), note).V, Verdict.Ask, "a space would press Delete");

        // the Open and Save windows of a trusted app are not trusted
        Spot file = new("Notepad", "Projects", "ListItem", Dialog: true), name = new("Notepad", "File name:", "Edit", true, Dialog: true);
        Is(Key("delete", file, note).V, Verdict.Ask, "delete a folder in the Open window");
        Is(Key("delete", file with { Dialog = false }, note).V, Verdict.Ask, "delete on any list");
        Is(Key("ctrl+z", file, note).V, Verdict.Ask, "undo a file move");
        Is(Key("enter", name, note).V, Verdict.Ask, "enter in File name");
        Is(Type("a.cmd", name, note).V, Verdict.Go, "typing a file name");
        Is(Type("a.cmd\n", name, note).V, Verdict.Ask, "file name with enter");
        Is(Click(file, note, "Projects", null, "right").V, Verdict.Ask, "right-click a file");
        Is(Click(new("Notepad", "Save", "Button", Dialog: true), note, "Save").V, Verdict.Ask, "save button");
        Is(Click(new("Notepad", "Open", "SplitButton", Dialog: true), note, "Open").V, Verdict.Ask, "open button");
        Is(Click(new("Notepad", "Cancel", "Button", Dialog: true), note, "Cancel").V, Verdict.Go, "cancel button");
        // a failed read is never trusted
        var blank = new Spot("Notepad", "", "");
        Is(Click(blank, note, "button 2").V, Verdict.Ask, "unknown spot, trusted app"); Is(Key("enter", blank, note).V, Verdict.Ask, "enter, unknown focus");
        Is(Type("a", blank, note).V, Verdict.Ask, "typing, unknown focus"); Is(Key("escape", blank, note).V, Verdict.Go, "escape is always fine");
        // answering a prompt through typed text
        Is(Type("\t\n", new("Notepad", "Save", "Button"), note).V, Verdict.Ask, "tab and enter reach Don't save");
        Is(Type("y", new("Notepad", "No", "Button"), note).V, Verdict.Ask, "letter as a Yes shortcut");
        // everyday jobs stay quiet
        AppRule calc = set.Rule("CalculatorApp")!; Spot digit = new("CalculatorApp", "Five", "Button");
        Is(Type("48*27+19=\n", digit, calc).V, Verdict.Go, "a sum in Calculator"); Is(Click(digit with { Name = "Clear all memory" }, calc, "MC").V, Verdict.Go, "memory clear");
        Is(Key(Normal("plus"), digit, calc).V, Verdict.Go, "plus"); Is(Key(Normal("minus"), digit, calc).V, Verdict.Go, "minus"); Is(Key(Normal("ctrl+v"), new("Notepad", "Text editor", "Document", true), note).V, Verdict.Go, "paste in Notepad");
        Is(Click(new("mspaint", "OK", "Button"), set.Rule("mspaint"), "OK").V, Verdict.Go, "OK in Paint"); Is(Click(Btn("OK"), mail, "OK").V, Verdict.Ask, "OK elsewhere");
        foreach (var w in new[] { "Place your order", "Complete order", "Make a payment", "Book now", "Reply", "Comment", "Deleted Items", "Move to Bin", "Empty folder", "Cancel subscription", "Close account", "Deactivate" })
            Is(Click(Btn(w), mail, "x").V, Verdict.Ask, w);
        Is(Key("enter", new("Notepad", "Enviar", "Button"), note, new[] { "enviar" }).V, Verdict.Ask, "extra word counts for keys too");

        foreach (var title in new[] { ".env - Notepad", "*.env.local - Notepad", "prod.env", "server.pem - Notepad", "My passwords.txt - Notepad", "API_KEY.txt", "id_rsa" }) Is(Secret(title), true, title);
        foreach (var title in new[] { "Calculator", "Untitled - Notepad", "environment.txt - Notepad", "keyboard.png - Paint", "monkey.txt" }) Is(Secret(title), false, title);
        // a hand-edited settings file with a hole in it is refused at start
        foreach (var j in new[] { "{\"apps\":[{\"name\":\"Slack\"}]}", "{\"apps\":null}", "{\"hotkey\":null}" })
            try { JsonSerializer.Deserialize<Settings>(j, Settings.Json); throw new Exception("accepted settings " + j); } catch (JsonException) { n++; }
        Is(JsonSerializer.Deserialize<Settings>("{\"apps\":[{\"name\":\"Slack\",\"process\":\"slack\"}]}", Settings.Json)!.Apps[0].Trusted, false, "a new app is not trusted");

        // allow list
        Is(set.Rule("brave"), null, "browser off by default");
        set.Apps.Add(new("Shell", "powershell", "", true)); set.Apps.Add(new("Me", "Spotter", "", true));
        Is(set.Rule("PowerShell") ?? set.Rule("spotter") ?? set.Rule(""), null, "never-allowed wins over settings");

        // parsing
        var r = Parse("Sure:\n```json\n{\"note\":\"a } b\",\"actions\":[{\"do\":\"click\",\"x\":10.4,\"y\":5,\"target\":\"5\"},{\"do\":\"key\",\"keys\":\"Ctrl+S\"},],\"done\":false}\n```", 100, 50);
        Is(r.Acts.Count, 2, "actions"); Is(r.Acts[0].X, 10, "rounding"); Is(r.Note, "a } b", "brace in string"); Is(r.Acts[1].Keys, "ctrl+s", "normalised");
        void Bad(string s) { n++; try { Parse(s, 100, 50); } catch (Exception e) when (e is FormatException or JsonException) { return; } throw new Exception("selftest: accepted " + s); }
        Bad("no json"); Bad("{\"actions\":[{\"do\":\"click\",\"x\":100,\"y\":5}]}"); Bad("{\"actions\":[{\"do\":\"shell\",\"text\":\"x\"}]}");
        Bad("{\"actions\":[{\"do\":\"click\"}]}"); Bad("{\"actions\":[{\"do\":\"key\",\"keys\":\"a+b\"}]}"); Bad("{\"actions\":[{\"do\":\"key\",\"keys\":\"volumeup\"}]}"); Bad("{\"actions\":[\"wait\"]}"); Bad("{\"actions\":[null]}"); Bad("{\"actions\":["); 
        var (t, m) = Answer("It's here.\nMARKS: [{\"kind\":\"circle\",\"x\":1,\"y\":2,\"w\":3,\"h\":9,\"label\":\"Here\"}]");
        Is(t, "It's here.", "answer"); Is(m.Count, 1, "marks"); Is(m[0].W, 4.0, "minimum size");
        Is(Answer("Hi\nMARKS: [oops").Text, "Hi", "bad marks keep the answer");

        // image pixel -> screen pixel
        var shot = new Shot(Array.Empty<byte>(), 1000, 500, new System.Drawing.Rectangle(-200, 40, 2000, 1000), Array.Empty<byte>(), default);
        Is(shot.ToScreen(0, 0), new System.Drawing.Point(-199, 41), "map corner"); Is(shot.ToScreen(999, 499), new System.Drawing.Point(1799, 1039), "map far corner");
        Console.WriteLine($"selftest: {n} checks passed");
    }
}
