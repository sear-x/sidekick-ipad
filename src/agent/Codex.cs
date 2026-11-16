// Codex awareness without touching Codex: it already writes every session to ~/.codex/sessions as it runs.
// This only watches those files. From each it reads what was appended and looks for three things Codex itself records:
//   "task_started" / "task_complete" / "turn_aborted"   -> is a task running, or when did the last one finish
//   "rate_limits"                      -> Codex's own reading of the 5-hour and weekly allowance, with reset times
// Prompts and output in those files are never parsed, kept or sent anywhere.
// A usage reading is only offered while it is fresh (Codex wrote it recently and its window has not reset since);
// otherwise Sidekick says nothing rather than show a stale number.
using System.Text;
using System.Text.RegularExpressions;

static class CodexWatch
{
    public static event Action? Changed;
    public static Action<string> Log = _ => { };

    // Offset: bytes of the file already read. Write: Codex's own time of its last record there. Done: when its last task ended.
    sealed class Sess { public long Offset; public bool Working; public DateTime Write; public DateTime? Done; }
    static readonly Dictionary<string, Sess> sessions = new();
    static readonly object gate = new(), readGate = new();
    static (double p5, double p7, DateTime reset5, DateTime reset7, DateTime at)? usage;
    static FileSystemWatcher? watcher;

    public static void Start()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions");
        if (!Directory.Exists(dir)) { Log("CODEX no sessions folder; not watching"); return; }
        try { Rescan(dir); } catch { }
        Rewatch(dir);
        // Safety net: a watcher can miss events or die (buffer overflow, sleep). Every 5 s (was 20 s) every session file whose
        // length differs from what was read is read again. Not filtered by the file's modified time: Codex does not keep it
        // current (a task running for minutes in a file "modified" the evening before was
        // never looked at again). Listing ~200 files and comparing lengths costs a few milliseconds.
        _ = Task.Run(async () => { while (true) { await Task.Delay(5000); try { Rescan(dir); } catch { } } });
    }
    static void Rescan(string dir)
    {
        var present = new HashSet<string>();
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.jsonl", SearchOption.AllDirectories))
        {
            present.Add(f.FullName);
            long off; lock (gate) off = sessions.TryGetValue(f.FullName, out var s) ? s.Offset : -1;
            if (off != f.Length) Read(f.FullName, "rescan");
        }
        lock (gate) foreach (var k in sessions.Keys.Where(k => !present.Contains(k)).ToList()) sessions.Remove(k);
    }
    static void Rewatch(string dir)
    {
        try
        {
            try { watcher?.Dispose(); } catch { }
            watcher = new FileSystemWatcher(dir, "*.jsonl") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName, InternalBufferSize = 64 * 1024 };
            watcher.Changed += (_, e) => Read(e.FullPath, "watcher");
            watcher.Created += (_, e) => Read(e.FullPath, "watcher");
            watcher.Renamed += (_, e) => Read(e.FullPath, "watcher");
            // An overflowing or broken watcher stops reporting for good: start a new one and read what changed meanwhile.
            watcher.Error += (_, e) => { Log("CODEX watcher error: " + e.GetException().GetType().Name + "; starting it again"); _ = Task.Delay(1000).ContinueWith(_ => { Rewatch(dir); try { Rescan(dir); } catch { } }); };
            watcher.EnableRaisingEvents = true;
            Log("CODEX watching session files");
        }
        catch (Exception e) { Log("CODEX watch failed: " + e.GetType().Name); _ = Task.Delay(30000).ContinueWith(_ => Rewatch(dir)); }
    }

    static readonly Regex Limits = new("\"primary\":\\{\"used_percent\":([0-9.]+),\"window_minutes\":\\d+,\"resets_at\":(\\d+)\\},\"secondary\":\\{\"used_percent\":([0-9.]+),\"window_minutes\":\\d+,\"resets_at\":(\\d+)\\}", RegexOptions.Compiled);

    /// Reads what Codex appended to one session file since the last read (a file seen for the first time: backwards from
    /// its end until its last task marker). One read at a time, so a slow read can never overwrite a newer one.
    static void Read(string path, string via)
    {
        try
        {
            bool changed = false; string? note = null;
            lock (readGate)
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long len = fs.Length;
                Sess s; bool fresh;
                lock (gate) { fresh = !sessions.TryGetValue(path, out s!); if (fresh) sessions[path] = s = new Sess(); }
                if (len < s.Offset) fresh = true;                            // rewritten: read it again from scratch
                if (!fresh && len == s.Offset) return;
                var now = DateTime.Now;
                if (fresh)
                {
                    // Not touched for half an hour: only remember where it ends; what it appends later is read then.
                    var lastAt = Logic.CodexScan(fs, Math.Max(0, len - 65536), len).LastAt;
                    if (!Logic.CodexWorthScanning(lastAt, now)) { lock (gate) { s.Offset = len; s.Working = false; s.Write = lastAt; } return; }
                }
                long from = fresh ? 0 : Math.Max(0, s.Offset - 64);
                var f = Logic.CodexScan(fs, from, len);
                // Codex's allowance readings ride on its token_count records: look in what was appended (its last 256 KB).
                long take = Math.Min(len - from, 256 * 1024);
                var buf = new byte[take]; int n = 0, r;
                fs.Seek(len - take, SeekOrigin.Begin);
                while (n < take && (r = fs.Read(buf, n, (int)take - n)) > 0) n += r;
                var tail = Encoding.UTF8.GetString(buf, 0, n);
                lock (gate)
                {
                    var (working, done) = Logic.CodexNext(s.Working, s.Done, f.Mark, f.MarkAt);
                    if (working != s.Working || done != s.Done)
                    {
                        changed = true;
                        note = $"CODEX {Path.GetFileName(path)[..Math.Min(36, Path.GetFileName(path).Length)]}: {(working ? "working" : "ended")}, Codex wrote it at {f.MarkAt:HH:mm:ss.fff}, read {(now - f.MarkAt).TotalMilliseconds:0} ms later via {via}{(fresh ? " (first read)" : "")}";
                    }
                    s.Working = working; s.Done = done; s.Offset = len;
                    s.Write = f.LastAt != default ? f.LastAt : now;
                    var m = Limits.Matches(tail);
                    if (m.Count > 0)
                    {
                        var g = m[^1].Groups;
                        var inv = System.Globalization.CultureInfo.InvariantCulture;
                        // When Codex took this reading: the timestamp of the record that carries it, not when the file last changed.
                        var at = DateTime.MinValue;
                        int lineStart = tail.LastIndexOf("{\"timestamp\":\"", m[^1].Index, StringComparison.Ordinal);
                        if (lineStart >= 0 && DateTimeOffset.TryParse(tail.AsSpan(lineStart + 14, Math.Min(30, tail.Length - lineStart - 14)).ToString().Split('"')[0], inv, System.Globalization.DateTimeStyles.AssumeUniversal, out var ts)) at = ts.LocalDateTime;
                        var u = (double.Parse(g[1].Value, inv), double.Parse(g[3].Value, inv),
                                 DateTimeOffset.FromUnixTimeSeconds(long.Parse(g[2].Value)).LocalDateTime, DateTimeOffset.FromUnixTimeSeconds(long.Parse(g[4].Value)).LocalDateTime, at);
                        if (usage is null || u.Item5 >= usage.Value.at) { if (usage is null || usage.Value.p5 != u.Item1 || usage.Value.p7 != u.Item2) changed = true; usage = u; }
                    }
                }
            }
            if (note is not null) Log(note);
            if (changed) Changed?.Invoke();
        }
        catch { }
    }

    /// (tasks running now, when the most recent one finished if within 10 minutes, usage text or "" when there is no fresh reading)
    /// Codex's own last reading of its allowance (null if none was seen since start).
    public static (double p5, double p7, DateTime reset5, DateTime reset7, DateTime at)? Usage() { lock (gate) return usage; }
    /// Claude's current allowance, asked of Claude Code itself: one minimal request (Haiku, no tools, no settings so no hooks,
    /// a one-line system prompt) whose stream carries Claude Code's own "rate_limit_event" with both windows, and ends with a
    /// "result" line whose usage says what the ask cost. Claude Code uses its own sign-in; Sidekick reads only the
    /// percentages, reset times and token counts. limits = null if it did not answer; tokens = 0 when not reported.
    public static async Task<((double p5, double p7, DateTime reset5, DateTime reset7)? limits, long tokens)> ReadClaudeLimits()
    {
        System.Diagnostics.Process? p = null;
        (double, double, DateTime, DateTime)? limits = null; long tokens = 0;
        try
        {
            var args = "/d /c claude -p ok --output-format stream-json --verbose --model claude-haiku-5-5 --setting-sources \"\" --tools \"\" --system-prompt \"Reply ok.\" --strict-mcp-config --no-session-persistence";
            var si = new System.Diagnostics.ProcessStartInfo("cmd.exe", args) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetTempPath() };
            p = System.Diagnostics.Process.Start(si); if (p is null) return (null, 0);
            p.StandardInput.Close(); _ = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync(cts.Token)) is not null)
            {
                bool rate = line.Contains("rate_limit_event", StringComparison.Ordinal), result = line.Contains("\"type\":\"result\"", StringComparison.Ordinal);
                if (!rate && !result) continue;
                using var d = System.Text.Json.JsonDocument.Parse(line);
                var o = d.RootElement;
                if (result)
                {
                    // input + output + cache writes + cache reads: everything the ask was charged for
                    if (o.TryGetProperty("usage", out var u) && u.ValueKind == System.Text.Json.JsonValueKind.Object)
                        foreach (var n in new[] { "input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens" })
                            if (u.TryGetProperty(n, out var v) && v.TryGetInt64(out var x)) tokens += x;
                    break;
                }
                if (!o.TryGetProperty("rate_limit_info", out var ri) || !ri.TryGetProperty("unifiedWindows", out var uw)) continue;
                (double, DateTime) W(string n)
                {
                    if (!uw.TryGetProperty(n, out var w) || w.ValueKind != System.Text.Json.JsonValueKind.Object) return (-1, DateTime.MinValue);
                    double u = w.TryGetProperty("utilization", out var up) && up.ValueKind == System.Text.Json.JsonValueKind.Number ? up.GetDouble() * 100 : -1;
                    var at = w.TryGetProperty("resetsAt", out var ra) && ra.TryGetInt64(out var sec) ? DateTimeOffset.FromUnixTimeSeconds(sec).LocalDateTime : DateTime.MinValue;
                    return (u, at);
                }
                var (p5, r5) = W("five_hour"); var (p7, r7) = W("seven_day");
                if (p5 >= 0 || p7 >= 0) limits = (p5, p7, r5, r7);
            }
            return (limits, tokens);
        }
        catch { return (limits, tokens); }
        finally { try { if (p is not null && !p.HasExited) p.Kill(entireProcessTree: true); } catch { } p?.Dispose(); }
    }
    /// Codex's current allowance, asked of Codex itself: its app server's "account/rateLimits/read" (no task is started,
    /// nothing is spent; Codex uses its own sign-in, Sidekick never sees it). About 1.5 s. Null if Codex did not answer.
    public static async Task<(double p5, double p7, DateTime reset5, DateTime reset7)?> ReadLimits()
    {
        System.Diagnostics.Process? p = null;
        try
        {
            var si = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/d /c codex app-server") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            p = System.Diagnostics.Process.Start(si); if (p is null) return null;
            _ = p.StandardError.ReadToEndAsync();
            await p.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"sidekick\",\"version\":\"1\"}}}");
            await p.StandardInput.FlushAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!cts.IsCancellationRequested)
            {
                var line = await p.StandardOutput.ReadLineAsync(cts.Token); if (line is null) return null;
                using var d = System.Text.Json.JsonDocument.Parse(line); var o = d.RootElement;
                if (!o.TryGetProperty("id", out var id) || id.ValueKind != System.Text.Json.JsonValueKind.Number) continue;
                if (id.GetInt32() == 1)
                {
                    await p.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\"}");
                    await p.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"account/rateLimits/read\"}");
                    await p.StandardInput.FlushAsync(); continue;
                }
                if (id.GetInt32() != 2 || !o.TryGetProperty("result", out var r) || !r.TryGetProperty("rateLimits", out var rl)) return null;
                (double, DateTime) W(string n)
                {
                    if (!rl.TryGetProperty(n, out var w) || w.ValueKind != System.Text.Json.JsonValueKind.Object) return (-1, DateTime.MinValue);
                    double u = w.TryGetProperty("usedPercent", out var up) && up.ValueKind == System.Text.Json.JsonValueKind.Number ? up.GetDouble() : -1;
                    var at = w.TryGetProperty("resetsAt", out var ra) && ra.TryGetInt64(out var s) ? DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime : DateTime.MinValue;
                    return (u, at);
                }
                var (p5, r5) = W("primary"); var (p7, r7) = W("secondary");
                return p5 < 0 && p7 < 0 ? null : (p5, p7, r5, r7);
            }
            return null;
        }
        catch { return null; }
        finally { try { if (p is not null && !p.HasExited) p.Kill(entireProcessTree: true); } catch { } p?.Dispose(); }
    }
    public static (int working, DateTime? done, string usage) State()
    {
        lock (gate)
        {
            var now = DateTime.Now;
            // A task with no writes for 10 minutes is not claimed to be running: we cannot know.
            int working = sessions.Values.Count(s => s.Working && (now - s.Write).TotalMinutes < 10);
            DateTime? done = sessions.Values.Where(s => !s.Working && s.Done is not null && (now - s.Done.Value).TotalMinutes < 10).Select(s => s.Done).DefaultIfEmpty(null).Max();
            string u = "";
            if (usage is { } x && (now - x.at).TotalMinutes < 30)
            {
                var parts = new List<string>();
                // Said only when it changes what he can do: an allowance nearly or fully used, and when it comes back.
                if (x.reset5 > now && x.p5 >= 90) parts.Add($"5-hour limit {x.p5:0}% used, back {x.reset5:HH:mm}");
                if (x.reset7 > now && x.p7 >= 90) parts.Add($"weekly limit {x.p7:0}% used, back {x.reset7:ddd HH:mm}");
                u = string.Join(" · ", parts);
            }
            return (working, done, u);
        }
    }
}
