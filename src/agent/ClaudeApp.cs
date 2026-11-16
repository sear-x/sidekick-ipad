// What the Claude app itself knows about its Claude Code sessions, read from Claude Code's own registry of live
// sessions (%USERPROFILE%\.claude\sessions\<pid>.json): the session's title as the app shows it, and whether it is busy
// or idle. Only those fields are read; the .key files beside them are never opened.
// And: opening one exact session inside the Claude app, by invoking the app's own sidebar entry with that title
// (UI Automation, the same as a click). Refused when the entry is not found exactly once.
// A nested session (started by another session) is named "<title> Started by Claude from <parent>" in the sidebar and is
// hidden while its parent is collapsed: its title and its parent come from the app's own record of the session
// (Claude-Data\*\claude-code-sessions\**\local_*.json; only title, the two CLI session ids and spawnedFrom are read).
using System.Text.Json;
using System.Windows.Automation;

static class ClaudeApp
{
    public sealed record Entry(string Title, string Status, DateTime StatusAt, bool Desktop);
    static readonly object gate = new();
    static Dictionary<string, Entry> bySession = new();
    static DateTime readAt = DateTime.MinValue;
    static readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");

    /// The registry, re-read at most every 3 s.
    public static Dictionary<string, Entry> Sessions()
    {
        lock (gate) if ((DateTime.UtcNow - readAt).TotalSeconds < 3) return bySession;
        var map = new Dictionary<string, Entry>();
        try
        {
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "*.json"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(f));
                        var o = doc.RootElement;
                        string S(string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                        long L(string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var x) ? x : 0;
                        var id = S("sessionId"); if (id == "") continue;
                        var at = L("statusUpdatedAt"); if (at == 0) at = L("updatedAt");
                        map[id] = new Entry(Desk.Clean(S("name")), S("status"), at > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime : DateTime.MinValue, S("entrypoint") == "claude-desktop");
                    }
                    catch { }
                }
        }
        catch { }
        lock (gate) { bySession = map; readAt = DateTime.UtcNow; }
        return map;
    }

    // ------------------------------------------------------------------ the Claude app's own records of its sessions
    static readonly Dictionary<string, (DateTime mtime, Logic.SessionRec? rec)> recCache = new();
    static List<Logic.SessionRec> Records()
    {
        var list = new List<Logic.SessionRec>();
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
            if (!Directory.Exists(root)) return list;
            var seen = new HashSet<string>();
            foreach (var account in Directory.GetDirectories(root))
            {
                var dir = Path.Combine(account, "claude-code-sessions");
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "local_*.json", SearchOption.AllDirectories))
                {
                    seen.Add(f);
                    DateTime m; try { m = File.GetLastWriteTimeUtc(f); } catch { continue; }
                    Logic.SessionRec? rec;
                    lock (recCache) { if (recCache.TryGetValue(f, out var hit) && hit.mtime == m) { if (hit.rec is { } r0) list.Add(r0); continue; } }
                    rec = ReadRecord(f);
                    lock (recCache) recCache[f] = (m, rec);
                    if (rec is { } r1) list.Add(r1);
                }
            }
            lock (recCache) foreach (var gone in recCache.Keys.Where(k => !seen.Contains(k)).ToList()) recCache.Remove(gone);
        }
        catch { }
        return list;
    }
    static Logic.SessionRec? ReadRecord(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            var o = doc.RootElement;
            string S(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var parent = o.TryGetProperty("spawnedFrom", out var sp) ? S(sp, "sessionId") : "";
            return new Logic.SessionRec(S(o, "sessionId"), S(o, "title"),    // the raw title: the sidebar shows it as is
                S(o, "cliSessionId"), S(o, "lastAssistantCliSessionId"), parent);
        }
        catch { return null; }
    }
    /// The app's record of the Claude Code session with this id (the id its hooks post) and its whole parent chain, or why
    /// it cannot be had exactly (Logic.ResolveSession).
    public static (Logic.Resolved? Ok, string Why, string? Near) Find(string cliSessionId) => Logic.ResolveSession(Records(), cliSessionId);

    // ------------------------------------------------------------------ opening one session in the app
    /// What a touch on a session's card needs to say when the session cannot be opened exactly.
    public static string WhereNote(string title, string? parent) => parent is { Length: > 0 } ? $"Open it in Claude under ‘{parent}’" : title.Length > 0 ? $"Open it in Claude: ‘{title}’" : "Open it from Claude's sidebar";

    static readonly PropertyCondition IsButton = new(AutomationElement.ControlTypeProperty, ControlType.Button);
    /// Sidebar entries for the session: buttons whose name matches (Logic.EntryMatches) AND that have the sidebar's own
    /// "More options for <title>" button right beside them (the conversation can show a plain button with the same title).
    static List<AutomationElement> Entries(AutomationElement root, string title, string? parent)
    {
        var hits = new List<AutomationElement>();
        var walker = TreeWalker.ControlViewWalker;
        foreach (AutomationElement b in root.FindAll(TreeScope.Descendants, IsButton))
        {
            string name; try { name = b.Current.Name ?? ""; } catch { continue; }
            if (!Logic.EntryMatches(name, title, parent)) continue;
            AutomationElement? next = null; try { next = walker.GetNextSibling(b); } catch { }
            string nn = ""; try { nn = next?.Current.Name ?? ""; } catch { }
            if (nn == Logic.OptionsName(title)) hits.Add(b);
        }
        return hits;
    }
    /// The sidebar entries that could matter for this chain: every button whose name shows the session's title or a
    /// parent's (Logic.ShowsTitle), with the title its "More options for" sibling names (a button without one is not a
    /// sidebar entry: left out).
    static (List<Logic.SidebarItem> items, List<AutomationElement> els) Sidebar(AutomationElement root, IReadOnlyList<string> titles)
    {
        var items = new List<Logic.SidebarItem>(); var els = new List<AutomationElement>();
        var walker = TreeWalker.ControlViewWalker;
        const string Opt = "More options for ";
        foreach (AutomationElement b in root.FindAll(TreeScope.Descendants, IsButton))
        {
            string name; try { name = b.Current.Name ?? ""; } catch { continue; }
            if (!titles.Any(t => Logic.ShowsTitle(name, t))) continue;
            AutomationElement? next = null; try { next = walker.GetNextSibling(b); } catch { }
            string nn = ""; try { nn = next?.Current.Name ?? ""; } catch { }
            if (!nn.StartsWith(Opt, StringComparison.Ordinal)) continue;
            items.Add(new Logic.SidebarItem(name, nn[Opt.Length..])); els.Add(b);
        }
        return (items, els);
    }
    static List<AutomationElement> Named(AutomationElement root, string name) =>
        root.FindAll(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name), IsButton)).Cast<AutomationElement>().ToList();

    /// In the Claude app window `win` (already in front), open the session with this CLI session id: unfold its collapsed
    /// parents (the only other thing ever invoked), then invoke the one sidebar entry that is it. Refused, with the honest
    /// note and nothing invoked after it, when: the app's record of the session or of
    /// any parent cannot be had exactly (Logic.ResolveSession); a collapsed ancestor cannot be told apart or does not unfold
    /// (Logic.AncestorOpen); the sidebar does not positively show the whole chain, each ancestor's own entry once and its
    /// title on no other entry, and the entry itself (bare title for a top-level session, "title Started by Claude from
    /// parent" for a nested one) exactly once (Logic.ChainShown). `title` is the registry's title, only for the note.
    public static (bool ok, string note) OpenSession(long win, string cliSessionId, string title)
    {
        var (res, why, near) = Find(cliSessionId);
        if (res is null) { Desk.Log($"AGENT claude app: session not opened: {why}"); return (false, WhereNote(title, near)); }
        title = res.Rec.Title;
        var parents = res.Parents;
        string? parent = parents.Count > 0 ? parents[0] : null;
        var note = WhereNote(title, parent);
        if (title.Length < 2) return (false, note);
        try
        {
            var root = AutomationElement.FromHandle(new IntPtr(win));
            // from the top of the chain down: a collapsed parent hides everything below it
            for (int i = parents.Count - 1; i >= 0; i--)
            {
                var name = Logic.ExpandName(parents[i]);
                var ex = Named(root, name);
                int after = ex.Count; bool expanded = false;
                if (ex.Count == 1)
                {
                    ((InvokePattern)ex[0].GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    Thread.Sleep(350);
                    var again = Named(root, name); after = again.Count;
                    if (after == 1) expanded = ReportsExpanded(again[0]);
                }
                if (!Logic.AncestorOpen(ex.Count, after, expanded))
                {
                    Desk.Log($"AGENT claude app: a parent ({parents.Count - i} up) {(ex.Count > 1 ? $"is shown {ex.Count} times" : "did not unfold")}: not opened");
                    return (false, note);
                }
                if (ex.Count == 1) Desk.Log($"AGENT claude app: unfolded the nested sessions of a parent ({parents.Count - i} up)");
            }
            // The chain must now be positively on screen (Logic.ChainShown): every ancestor's own entry once, its title
            // shown by no other entry, and this session's entry once. Not finding a fold button proves nothing.
            var (items, els) = Sidebar(root, parents.Prepend(title).ToList());
            if (Logic.ChainShown(items, title, parents) is { } why2) { Desk.Log($"AGENT claude app: {why2} ({(parent is null ? "top-level" : $"nested, depth {parents.Count}")}): not opened"); return (false, note); }
            var hit = els[items.FindIndex(x => x.OptionsFor == title && Logic.EntryMatches(x.Name, title, parent))];
            ((InvokePattern)hit.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Desk.Log("AGENT claude app: opened the exact session");
            return (true, "");
        }
        catch (Exception e) { Desk.Log("AGENT claude app: could not open the session: " + e.GetType().Name); return (false, note); }
    }
    static bool ReportsExpanded(AutomationElement e)
    {
        try { return e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var p) && ((ExpandCollapsePattern)p).Current.ExpandCollapseState == ExpandCollapseState.Expanded; }
        catch { return false; }
    }

    /// Read-only check (nothing is invoked): for each live Claude app session, whether its record resolves, how many
    /// sidebar entries match its rule and whether a parent is collapsed; and how the app names the fold buttons
    /// (counts only). For /debug/claude-entries.
    public static string Inspect(long win)
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var root = AutomationElement.FromHandle(new IntPtr(win));
            foreach (var (id, e) in Sessions().Where(kv => kv.Value.Desktop))
            {
                var (res, why, _) = Find(id);
                var title = res?.Rec.Title ?? e.Title;
                var parents = res?.Parents ?? Array.Empty<string>();
                string? parent = parents.Count > 0 ? parents[0] : null;
                int collapsed = parents.Count(p => Named(root, Logic.ExpandName(p)).Count == 1);
                int n = Entries(root, title, parent).Count;
                var chain = res is null ? "-" : Logic.ChainShown(Sidebar(root, parents.Prepend(title).ToList()).items, title, parents) ?? "shown";
                sb.Append($"{id[..Math.Min(8, id.Length)]} | record {(res is null ? "REFUSED: " + why : "ok")} | depth {parents.Count} | collapsed parents {collapsed} | matching entries {n} | chain {chain} | {title}\n");
            }
            int show = 0, hide = 0;
            foreach (AutomationElement b in root.FindAll(TreeScope.Descendants, IsButton))
            {
                string nm; try { nm = b.Current.Name ?? ""; } catch { continue; }
                if (nm.StartsWith("Show nested sessions ", StringComparison.Ordinal)) show++;
                else if (nm.StartsWith("Hide nested sessions ", StringComparison.Ordinal)) hide++;
            }
            sb.Append($"fold buttons: 'Show nested sessions' {show}, 'Hide nested sessions' {hide}\n");
        }
        catch (Exception ex) { sb.Append("failed: " + ex.GetType().Name); }
        return sb.Length == 0 ? "no Claude app sessions live" : sb.ToString();
    }
}
