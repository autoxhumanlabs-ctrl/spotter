using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Spotter;

public class BrainException(string message) : Exception(message);

// One warm `claude -p` process on the user's own subscription: no tools, no hooks, no plugins, no saved session.
// One per conversation, because pictures pile up in its context.
sealed class Brain : IDisposable
{
    public readonly string Model;
    public double Cost { get; private set; }      // plan usage at API prices; not a bill
    public string Usage { get; private set; } = "";  // Claude's own per-model count, for last-run.txt
    readonly Process p;
    readonly Queue<string> errors = new();
    readonly SemaphoreSlim one = new(1);

    public Brain(string model, string system)
    {
        Model = model;
        var s = new ProcessStartInfo(FindClaude())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var a in new[]
        {
            "-p", "--model", model, "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--tools", "", "--safe-mode", "--strict-mcp-config", "--no-session-persistence", "--permission-prompts", "none", "--effort", "low",
            "--setting-sources", "",
            "--system-prompt", system,
        }) s.ArgumentList.Add(a);
        // Never spend a paid API key by accident, and don't look like a nested session.
        foreach (var k in s.Environment.Keys.Where(k => k.StartsWith("ANTHROPIC_") || k.StartsWith("CLAUDE") && k != "CLAUDE_CONFIG_DIR").ToList()) s.Environment.Remove(k);
        // "advisorModel": "opus" in the user's settings gets past --safe-mode: Haiku then quietly asks Opus, $0.097 instead of $0.0015 a job.
        s.Environment["CLAUDE_CODE_DISABLE_ADVISOR_TOOL"] = "1";
        p = Process.Start(s) ?? throw new BrainException("Claude did not start.");
        Native.DieWithMe(p);
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errors) { errors.Enqueue(e.Data); if (errors.Count > 5) errors.Dequeue(); } };
        p.BeginErrorReadLine();
    }

    static string FindClaude()
    {
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(home)) return home;
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(d, "claude.exe"))) return Path.Combine(d, "claude.exe");
        throw new BrainException("I can't find claude.exe. Install Claude Code and sign in, then try again.");
    }

    public async Task<string> Ask(byte[]? jpeg, string text, Action<string>? partial, CancellationToken ct)
    {
        await one.WaitAsync(ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var content = new List<object>();
            if (jpeg != null) content.Add(new { type = "image", source = new { type = "base64", media_type = "image/jpeg", data = Convert.ToBase64String(jpeg) } });
            content.Add(new { type = "text", text });
            await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { type = "user", message = new { role = "user", content } }).AsMemory(), limit.Token);
            await p.StandardInput.FlushAsync(limit.Token);

            var soFar = new StringBuilder();
            while (await p.StandardOutput.ReadLineAsync(limit.Token) is { } line)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                using var doc = JsonDocument.Parse(line);
                var o = doc.RootElement;
                var type = o.GetProperty("type").GetString();
                if (type == "stream_event" && partial != null)
                {
                    if (o.GetProperty("event") is var ev && ev.TryGetProperty("delta", out var d) && d.TryGetProperty("text", out var t)) { soFar.Append(t.GetString()); partial(soFar.ToString()); }
                }
                else if (type == "result")
                {
                    if (o.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number) Cost = c.GetDouble();   // running total for this process
                    if (o.TryGetProperty("modelUsage", out var u)) Usage = u.GetRawText();
                    var reply = o.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";
                    if (o.TryGetProperty("is_error", out var bad) && bad.ValueKind == JsonValueKind.True) throw new BrainException(reply.Length > 0 ? "Claude says: " + reply : "Claude returned an error.");
                    return reply;
                }
            }
            string why; lock (errors) why = string.Join(" ", errors);
            throw new BrainException("Claude closed early. " + (why.Length > 0 ? why : "Open a terminal and run `claude` to check you are signed in."));
        }
        catch (OperationCanceledException) { Dispose(); ct.ThrowIfCancellationRequested(); throw new BrainException("Claude took longer than 90 seconds, so I gave up."); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        { Dispose(); ct.ThrowIfCancellationRequested(); throw new BrainException("Claude stopped working: " + e.Message); }
        finally { one.Release(); }
    }

    public void Dispose()
    {
        try { if (!p.HasExited) p.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
