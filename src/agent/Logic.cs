// The agent's pure decisions: no Windows, no P/Invoke, no WinRT, no clock of its own. Everything they need is passed in,
// so tests/logic can check each rule with known-good and known-bad cases without touching the PC.
//   Launch       what a touch on a launcher entry does (DESIGN §7.1)
//   MruOrder, EdgeProfileInTitle, ProfileOwns   the launcher's window order and Edge profile membership
//   EntryMatches whether a Claude app sidebar entry is a given session (§7.5); ResolveSession, AncestorOpen, ChainShown: when it may be opened
//   AskAllowed, RetryDue, RefreshRefusal, PostedIsReal   Claude usage guards and provenance
//   ShouldAsk    whether Claude's allowance is worth asking for now (§7.4)
//   Tint         one dark colour for the ambient canvas from a picture's pixels
public static class Logic
{
    // ------------------------------------------------------------------ launcher
    /// One window of an app: its id, whether the last scan saw it minimised, when it was last really in front (UTC ticks,
    /// 0 = never seen in front), and its place in Windows' front-to-back order (0 = topmost) for windows never seen in front.
    public readonly record struct AppWin(long Id, bool Minimized, long LastFront, int Order);
    public enum LaunchKind { Minimise, Front, Open }
    public readonly record struct Launch(LaunchKind Kind, long Id);

    /// Decided at the moment of the touch from the real foreground window (not from the page's copy of the map).
    /// `foreground` = the foreground window now; `foregroundIconic` = it is minimised now (Windows often leaves a window it
    /// has just minimised as the foreground window: that is not "in front").
    /// The app's foreground window, not minimised -> minimise it. Else its most recently used window (minimised included) ->
    /// to the front. No window -> open the app.
    public static Launch DecideLaunch(IReadOnlyList<AppWin> wins, long foreground, bool foregroundIconic)
    {
        if (foreground != 0 && !foregroundIconic)
            foreach (var w in wins) if (w.Id == foreground) return new Launch(LaunchKind.Minimise, w.Id);
        if (wins.Count == 0) return new Launch(LaunchKind.Open, 0);
        var best = wins[0];
        foreach (var w in wins.Skip(1))
            if (w.LastFront > best.LastFront || (w.LastFront == best.LastFront && w.Order < best.Order)) best = w;
        return new Launch(LaunchKind.Front, best.Id);
    }

    /// An app's windows, most recently used first: the one last really in front first; windows never seen in front after
    /// them in Windows' front-to-back order. The same order DecideLaunch restores from (its first is the one brought back).
    public static List<long> MruOrder(IEnumerable<AppWin> wins) =>
        wins.OrderByDescending(w => w.LastFront).ThenBy(w => w.Order).Select(w => w.Id).ToList();

    // ------------------------------------------------------------------ which Edge profile a browser window is
    /// The profile Edge names in a browser window's title ("<page> and 3 more pages - Study - Microsoft Edge" -> "Study"),
    /// "" when the title names none. Edge puts the profile's own name there (a profile still on its default name shows as
    /// "Personal" or similar, not under its folder's name).
    public static string EdgeProfileInTitle(string? windowTitle)
    {
        if (string.IsNullOrEmpty(windowTitle)) return "";
        var m = System.Text.RegularExpressions.Regex.Match(windowTitle, @" - ([^-]+) - Microsoft\W{0,3}Edge$");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }
    /// Does an Edge profile launcher entry own a browser window whose title names `windowProfile`? An entry for a profile
    /// with a name of its own (`entryName`): only windows naming exactly it. The one entry that `claimsUnnamed` (the
    /// profile still on Edge's default name, and the only such profile Edge has: MayClaimUnnamed): windows that DO name a
    /// profile, and one that is none of the profiles with names of their own. A window whose title names no profile at
    /// all cannot be told: it belongs to no profile entry, only to the aggregate Edge key.
    public static bool ProfileOwns(string windowProfile, string? entryName, bool claimsUnnamed, IReadOnlyCollection<string> knownNames) =>
        entryName is { Length: > 0 } ? windowProfile == entryName
            : claimsUnnamed && windowProfile.Length > 0 && !knownNames.Contains(windowProfile);
    /// A default-named profile's entry may claim the windows naming an unknown profile only when Edge has exactly one
    /// default-named profile (with two, a title such as "Personal" could be either).
    public static bool MayClaimUnnamed(int defaultNamedProfiles) => defaultNamedProfiles == 1;

    // ------------------------------------------------------------------ the session's lock state, for the test gate
    /// From WTSQuerySessionInformation(WTSSessionInfoEx): `queried` = the call succeeded, `level` = WTSINFOEX level,
    /// `flags` = SessionFlags (WTS_SESSIONSTATE_LOCK = 0, UNLOCK = 1, UNKNOWN = -1). Anything else is "unknown".
    public static string LockState(bool queried, int level, int flags) =>
        !queried || level != 1 ? "unknown" : flags == 0 ? "locked" : flags == 1 ? "unlocked" : "unknown";

    /// "In front" for the map and the page: the foreground window, and not minimised.
    public static bool InFront(bool isForeground, bool iconic) => isForeground && !iconic;

    // ------------------------------------------------------------------ Claude app sidebar
    /// What the Claude app appends to a sidebar entry's accessible name to say how the session is. The first three were read
    /// in the live app (UI Automation, 2026-11-16); the others are exact phrases the app may use and are harmless if unused.
    public static readonly string[] SidebarStatuses = { "Awaiting input", "Running", "Something went wrong", "Awaiting permission", "Needs permission", "Done", "Interrupted" };
    const string StartedBy = " Started by Claude from ";

    /// Is the sidebar entry named `name` the session titled `title` (whose recorded parent, if it was started by another
    /// session, is titled `parentTitle`)? A session WITH a recorded parent: only the title + " Started by Claude from " +
    /// the parent's title. A session without one: only the bare title. Either may be followed by one known status. Never a
    /// prefix ("Fix" is not "Fix the build"), and never the bare title for a nested session: an unrelated top-level session
    /// of the same title would pass.
    public static bool EntryMatches(string? name, string? title, string? parentTitle)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(title)) return false;
        var form = string.IsNullOrWhiteSpace(parentTitle) ? title : title + StartedBy + parentTitle;
        if (name == form) return true;
        if (name.Length > form.Length + 1 && name.StartsWith(form, StringComparison.Ordinal) && name[form.Length] == ' ')
        {
            var rest = name[(form.Length + 1)..];
            foreach (var s in SidebarStatuses) if (rest == s) return true;
        }
        return false;
    }

    /// The Claude app's record of one session: its own id, title, the Claude Code session ids it ran under, and the app id
    /// of the session that started it ("" = top-level).
    public readonly record struct SessionRec(string LocalId, string Title, string Cli, string LastCli, string Parent);
    /// A session resolved for opening: its record and the titles of its parents, nearest first (empty = top-level).
    public sealed record Resolved(SessionRec Rec, IReadOnlyList<string> Parents);
    /// Find the one record for a Claude Code session id and its whole parent chain. Refused (Ok null, Why says why) when:
    /// no record; two different records claim the id; the title is empty; any parent's record is missing, duplicated or
    /// untitled; the chain loops or is deeper than 8. `Near` = the nearest parent's title when it is known, for the note.
    public static (Resolved? Ok, string Why, string? Near) ResolveSession(IReadOnlyList<SessionRec> all, string cli)
    {
        if (string.IsNullOrEmpty(cli)) return (null, "no session id", null);
        var mine = all.Where(r => r.Cli == cli || r.LastCli == cli).Distinct().ToList();
        if (mine.Count == 0) return (null, "the app has no record of it", null);
        if (mine.Count > 1) return (null, $"{mine.Count} records claim it", null);
        var rec = mine[0];
        if (string.IsNullOrWhiteSpace(rec.Title)) return (null, "its record has no title", null);
        var parents = new List<string>(); var seen = new HashSet<string> { rec.LocalId };
        string? near = null;
        for (var p = rec.Parent; p != ""; )
        {
            if (!seen.Add(p)) return (null, "its parent chain loops", near);
            if (parents.Count >= 8) return (null, "its parent chain is deeper than 8", near);
            var pr = all.Where(r => r.LocalId == p).Distinct().ToList();
            if (pr.Count != 1) return (null, pr.Count == 0 ? "a parent's record is missing" : "a parent has two records", near);
            if (string.IsNullOrWhiteSpace(pr[0].Title)) return (null, "a parent's record has no title", near);
            parents.Add(pr[0].Title); near ??= pr[0].Title;
            p = pr[0].Parent;
        }
        // Every name of the chain must be one only this session can show: another record with the same title under a
        // parent of the same title (or under a parent that cannot be read) would show the very same sidebar name, and a
        // visible entry could then be either (the requested parent scrolled away, another
        // parent of that title expanded with a child of the same title).
        var chain = new List<SessionRec> { rec };
        for (var p = rec.Parent; p != ""; ) { var pr = all.First(r => r.LocalId == p); chain.Add(pr); p = pr.Parent; }
        for (int i = 0; i < chain.Count; i++)
        {
            var me = chain[i]; var myParent = i + 1 < chain.Count ? chain[i + 1].Title : "";
            foreach (var o in all)
            {
                if (o.LocalId == me.LocalId || o.Title != me.Title) continue;
                string? op = o.Parent == "" ? "" : all.Where(r => r.LocalId == o.Parent).Select(r => r.Title).Distinct().ToList() is { Count: 1 } t ? t[0] : null;
                if (op is null || op == myParent)
                    return (null, i == 0 ? "another session shows the same name in the sidebar" : $"another session shows the same name as a parent ({i} up)", near);
            }
        }
        return (new Resolved(rec, parents), "", near);
    }
    /// One sidebar entry as read from the Claude app: its accessible name, and the title its own "More options for
    /// <title>" button names (the button right beside every sidebar entry, and nowhere in the conversation).
    public readonly record struct SidebarItem(string Name, string OptionsFor);
    /// Does a sidebar entry show `title` as its title (bare, with a status, or as a nested session of any parent)?
    public static bool ShowsTitle(string name, string title) =>
        EntryMatches(name, title, null) || name.StartsWith(title + StartedBy, StringComparison.Ordinal);
    /// Before a nested (or top-level) session's entry is invoked, the sidebar must POSITIVELY show its whole chain
    /// (a missing "Show nested sessions" button is not proof of ancestry): each ancestor's own
    /// entry, in its own name form (with its own parent), exactly once, and no other entry showing that ancestor's
    /// title; then the session's own entry exactly once. null = it may be invoked; else why not. `parents` nearest first.
    public static string? ChainShown(IReadOnlyList<SidebarItem> items, string title, IReadOnlyList<string> parents)
    {
        for (int i = parents.Count - 1; i >= 0; i--)
        {
            var t = parents[i]; var tp = i + 1 < parents.Count ? parents[i + 1] : null;
            int own = items.Count(x => x.OptionsFor == t && EntryMatches(x.Name, t, tp));
            if (own != 1) return own == 0 ? $"a parent ({i + 1} up) is not shown in the sidebar" : $"a parent ({i + 1} up) is shown {own} times";
            int shows = items.Count(x => ShowsTitle(x.Name, t));
            if (shows != 1) return $"another entry shows the title of a parent ({i + 1} up)";
        }
        var p = parents.Count > 0 ? parents[0] : null;
        int me = items.Count(x => x.OptionsFor == title && EntryMatches(x.Name, title, p));
        return me == 1 ? null : $"the session's entry is shown {me} times";
    }
    /// Whether an ancestor's nested sessions are showing, from its "Show nested sessions <title>" buttons: none -> not
    /// collapsed as far as the buttons say (NOT proof that it is there: ChainShown must still find it); two or more -> two parents share the title, cannot tell which is it (refuse); one -> it must be gone after
    /// the invoke, or report itself as expanded. Anything else: the ancestor stayed collapsed (refuse: another session's
    /// entry of the same name may be the only one visible).
    public static bool AncestorOpen(int buttonsBefore, int buttonsAfter, bool reportsExpanded) =>
        buttonsBefore == 0 || (buttonsBefore == 1 && (buttonsAfter == 0 || reportsExpanded));
    /// The name of the button that unfolds a collapsed parent's nested sessions.
    public static string ExpandName(string parentTitle) => "Show nested sessions " + parentTitle;
    /// The name of the "More options" button that sits beside every sidebar entry (and nowhere in the conversation).
    public static string OptionsName(string title) => "More options for " + title;

    // ------------------------------------------------------------------ Claude usage: when to ask
    public static readonly TimeSpan BusyEvery = TimeSpan.FromMinutes(4), AfterEnd = TimeSpan.FromSeconds(45), Floor = TimeSpan.FromSeconds(60);
    /// Has Claude been used since the reading was taken? `active` = in use now (a Claude Code session busy, the Claude
    /// window or a claude.ai tab in front); `lastActive` = the last moment it was.
    public static bool RanSince(DateTime readingAt, bool active, DateTime lastActive) => active || lastActive > readingAt;
    /// While in use: at most every 4 min. Once, 45 s after use ends. Never when nothing ran since the reading. Never two
    /// asks within a minute.
    public static bool ShouldAsk(DateTime now, DateTime lastAsk, DateTime readingAt, bool active, DateTime lastActive, DateTime lastEnd)
    {
        if (!RanSince(readingAt, active, lastActive)) return false;
        if (now - lastAsk < Floor) return false;
        if (active && now - lastAsk >= BusyEvery) return true;
        if (!active && lastEnd != DateTime.MinValue && lastEnd > lastAsk && now - lastEnd >= AfterEnd) return true;
        return false;
    }
    /// A touch on the reading: asks when Claude ran since it, or when it is over 30 min old; never twice within a minute.
    public static bool AskOnTouch(DateTime now, DateTime lastAsk, DateTime readingAt, bool ranSince) =>
        now - lastAsk >= Floor && (ranSince || now - readingAt > TimeSpan.FromMinutes(30));

    /// Asking costs tokens and only helps someone looking: never while the PC rests (locked, display off), while no iPad
    /// is connected, or while the window map is stale (its "Claude in front" may be a window from before the lock).
    public static bool AskAllowed(bool resting, bool connected, bool mapFresh) => !resting && connected && mapFresh;
    /// After an ask that got no answer: once more, about 2 minutes later (and only once).
    public static readonly TimeSpan RetryAfterFail = TimeSpan.FromMinutes(2);
    /// `failedAt` = when the failed ask was made; `realAt` = when the last genuine status-line reading arrived. A real
    /// reading that arrived after that ask supersedes it: no (paid) retry.
    public static bool RetryDue(DateTime now, DateTime failedAt, DateTime realAt) =>
        failedAt != DateTime.MinValue && realAt < failedAt && now - failedAt >= RetryAfterFail;
    /// The pending retry after a reading is posted: a genuine status-line reading clears it; anything else leaves it.
    public static DateTime FailedAfterPost(DateTime failedAt, bool real) => real ? DateTime.MinValue : failedAt;
    /// A touch on the reading asking for a fresh one: null = it will be asked; else what the page says instead (and the
    /// page stops its "reading" indicator at once).
    public static string? RefreshRefusal(DateTime now, DateTime lastAsk, DateTime readingAt, bool ranSince, bool resting, bool connected, bool mapFresh)
    {
        if (!AskAllowed(resting, connected, mapFresh)) return resting ? "The PC is resting" : !connected ? "Not connected" : "The window list is not updating; try again in a moment";
        if (now - lastAsk < Floor) return "Asked a moment ago";
        if (!AskOnTouch(now, lastAsk, readingAt, ranSince)) return "Up to date — nothing used since";
        return null;
    }
    /// A reading posted to the agent is the real one only when Claude Code's own status line sent it (it marks itself
    /// src:"statusline"); anything else (a test, the picture script) is shown but never kept or trusted.
    public static bool PostedIsReal(string? src) => src == "statusline";

    // ------------------------------------------------------------------ the microphone
    /// The `mic` action's wish: `mute` = 1 mute / 0 unmute (the explicit form); the legacy `on` keeps exactly its old meaning
    /// (on:1 -> mute, as Sound.SetMicMute(on == 1) always did). -1 = absent. Both given and disagreeing -> refused (null).
    public static (bool? Mute, string Form) MicWish(int mute, int on)
    {
        bool hasM = mute is 0 or 1, hasO = on is 0 or 1;
        if (hasM && hasO && (mute == 1) != (on == 1)) return (null, "conflicting mute and on");
        if (hasM) return (mute == 1, "mute");
        if (hasO) return (on == 1, "on (legacy)");
        return (null, "none");
    }

    // ------------------------------------------------------------------ lights: off means off
    /// Brightness, white, colour or a scene (`adjusting`) never switch a light on: only an explicit on does. `lit` = whether
    /// each answering target light is on now (for the room: every answering light in it; for one light: that light).
    /// null = go ahead (for the room, on the lights that are on); else the reason it is refused.
    public static string? LightsRefusal(bool? on, bool adjusting, IReadOnlyCollection<bool> lit)
    {
        if (!adjusting) return null;
        if (on == false) return "Nothing was done";             // switch off and adjust at once: contradictory
        if (on == true) return null;                             // an explicit on, with the setting to switch on at
        return lit.Any(x => x) ? null : "The lights are off";
    }

    // ------------------------------------------------------------------ freshness (audit 2026-11-16)
    /// How often the room's bulbs are asked for their state (getPilot only): fast while an iPad is looking, so a change made
    /// with a wall switch or WiZ's own app shows within about 2 s; slow otherwise.
    public static TimeSpan LightsPollEvery(bool clientConnected) => TimeSpan.FromSeconds(clientConnected ? 1.5 : 5);
    /// Consecutive polls a bulb has not answered: an answer resets it, a poll without one adds one.
    public static int BulbMissed(int before, bool answered) => answered ? 0 : before + 1;
    /// A bulb counts as answering until it has missed two polls in a row (and never on a reading older than 30 s).
    public static bool BulbAnswering(int missed, double secondsSinceLastAnswer) => missed < 2 && secondsSinceLastAnswer < 30;

    /// The battery level to show for a sound output: the first CONNECTED device whose name the output's name contains.
    /// A paired device that is not connected keeps reporting its last level; it says nothing about this output.
    public static int? BatteryFor(string output, IEnumerable<(string name, int percent, bool connected)> devices)
    {
        foreach (var d in devices) if (d.connected && d.name != "" && output.Contains(d.name, StringComparison.OrdinalIgnoreCase)) return d.percent;
        return null;
    }

    /// A Claude Code session shown as "needs you": has the question gone away without a hook saying so (Esc on a
    /// permission prompt sends no event; an answer sends one only after the tool has run)? Evidence, in order:
    ///   Claude Code's own registry (~/.claude/sessions) says "waiting" while a dialog is open: still needs.
    ///   It says busy / idle, written after the needs moment, with the needs at least 3 s old (time for the registry to
    ///   have said "waiting" had the dialog still been open): busy -> working, idle -> idle (dismissed: nothing to announce).
    ///   The session's transcript written more than 2 s after the needs moment: it went on -> working.
    /// null = still needs him.
    public static string? NeedsResolved(string? registryStatus, DateTime registryAt, DateTime needsAt, DateTime transcriptAt, DateTime now)
    {
        if (registryStatus == "waiting") return null;
        if (registryStatus is "busy" or "idle" && registryAt > needsAt && (now - needsAt).TotalSeconds >= 3)
            return registryStatus == "busy" ? "working" : "idle";
        if (transcriptAt > needsAt.AddSeconds(2)) return "working";
        return null;
    }

    // ------------------------------------------------------------------ music art
    /// A short, stable version of an art address (FNV-1a, 8 hex digits): the page asks /music/art/{n}?v=… and replaces the
    /// picture when it changes. "" for no art.
    public static string ArtVersion(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        uint h = 2166136261;
        foreach (var c in url) { h ^= c; h *= 16777619; }
        return h.ToString("x8");
    }
    /// Letterbox bars (top, bottom rows) of a picture in 32-bit BGRA, (0,0) for none. Trimmed only when it is plainly a
    /// letterbox: both bands uniformly near-black, each 1/20..1/4 of the height, within 25 % of each other in height, and the
    /// middle third clearly not dark (average luminance over 40 and over 3x the bars'). A dark album cover is not trimmed.
    public static (int top, int bottom) Letterbox(ReadOnlySpan<byte> bgra, int w, int h)
    {
        if (w <= 0 || h < 20 || bgra.Length < w * h * 4) return (0, 0);
        int step = Math.Max(1, w / 120);
        double Lum(ReadOnlySpan<byte> p, int i) => 0.114 * p[i] + 0.587 * p[i + 1] + 0.299 * p[i + 2];
        (double avg, double max) Row(ReadOnlySpan<byte> p, int y)
        {
            double sum = 0, mx = 0; int n = 0;
            for (int x = 0; x < w; x += step) { var l = Lum(p, (y * w + x) * 4); sum += l; if (l > mx) mx = l; n++; }
            return (sum / n, mx);
        }
        bool Bar(ReadOnlySpan<byte> p, int y) { var (a, m) = Row(p, y); return a < 14 && m < 28; }
        int t = 0, b = 0;
        while (t < h / 4 && Bar(bgra, t)) t++;
        while (b < h / 4 && Bar(bgra, h - 1 - b)) b++;
        if (t < h / 20 || b < h / 20) return (0, 0);
        if (Math.Abs(t - b) > 0.25 * Math.Max(t, b)) return (0, 0);
        double barSum = 0; for (int y = 0; y < t; y++) barSum += Row(bgra, y).avg; for (int y = 0; y < b; y++) barSum += Row(bgra, h - 1 - y).avg;
        double bars = barSum / (t + b);
        double midSum = 0; int y0 = h / 3, y1 = 2 * h / 3; for (int y = y0; y < y1; y++) midSum += Row(bgra, y).avg;
        double mid = midSum / Math.Max(1, y1 - y0);
        return mid > 40 && mid > 3 * bars ? (t, b) : (0, 0);
    }

    /// Which tool a touch on the allowance asks to refresh: "claude" or "codex"; absent -> "claude" (the page before the
    /// tool field); anything else -> null (refused).
    public static string? RefreshTool(string? tool) => tool switch { null or "" or "claude" => "claude", "codex" => "codex", _ => null };

    // ------------------------------------------------------------------ ChatGPT report ordering
    /// Whether a ChatGPT report for a tab is accepted: its sequence number must be above the last one accepted for that
    /// tab. A report without one (seq <= 0: an extension before 1.4.1) is accepted as before; a stale or repeated one is not.
    public static bool ChatReportFresh(long? lastAccepted, long seq) => seq <= 0 || lastAccepted is null || seq > lastAccepted.Value;

    /// The extension's complete list of open ChatGPT tabs (taken with sequence number `inventorySeq`): the cards to drop
    /// are those whose tab is not in it, unless the card was last reported after the list was taken (a tab opened since).
    public static List<long> ChatGhosts(IReadOnlyDictionary<long, long> cardLastSeq, IReadOnlyCollection<long> inventory, long inventorySeq) =>
        cardLastSeq.Where(kv => !inventory.Contains(kv.Key) && kv.Value < inventorySeq).Select(kv => kv.Key).OrderBy(k => k).ToList();

    // ------------------------------------------------------------------ ambient tint
    /// One colour for a dark canvas from a picture (32-bit BGRA pixels, any size): the dominant hue among its colourful
    /// pixels, saturation capped, value darkened. A picture with no colour gives a neutral dark grey. "" for no pixels.
    public static string Tint(ReadOnlySpan<byte> bgra)
    {
        if (bgra.Length < 4) return "";
        const int Bins = 24;
        var weight = new double[Bins]; var hx = new double[Bins]; var hy = new double[Bins]; var sat = new double[Bins];
        double total = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            double b = bgra[i] / 255.0, g = bgra[i + 1] / 255.0, r = bgra[i + 2] / 255.0;
            var (h, s, v) = Hsv(r, g, b);
            if (s < 0.18 || v < 0.15) continue;                     // greys, near-black: no hue to speak of
            double wgt = s * v; int bin = (int)(h / 360.0 * Bins) % Bins;
            weight[bin] += wgt; total += wgt; sat[bin] += s * wgt;
            hx[bin] += Math.Cos(h * Math.PI / 180) * wgt; hy[bin] += Math.Sin(h * Math.PI / 180) * wgt;
        }
        int pixels = bgra.Length / 4;
        if (total < pixels * 0.01) return Hex(0.16, 0.16, 0.16);   // essentially no colour: a neutral dark
        // the strongest hue, counted with its neighbours so a hue split across two bins is not beaten by a narrow one
        int best = 0; double bestW = -1;
        for (int k = 0; k < Bins; k++) { double w3 = weight[k] + 0.5 * (weight[(k + Bins - 1) % Bins] + weight[(k + 1) % Bins]); if (w3 > bestW) { bestW = w3; best = k; } }
        double X = 0, Y = 0, S = 0, W = 0;
        foreach (var k in new[] { (best + Bins - 1) % Bins, best, (best + 1) % Bins }) { X += hx[k]; Y += hy[k]; S += sat[k]; W += weight[k]; }
        double hue = (Math.Atan2(Y, X) * 180 / Math.PI + 360) % 360;
        double sOut = Math.Min(0.55, W > 0 ? S / W : 0.4);
        double vOut = 0.30;
        var (ro, go, bo) = Rgb(hue, sOut, vOut);
        return Hex(ro, go, bo);
    }
    public static (double h, double s, double v) Hsv(double r, double g, double b)
    {
        double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), d = mx - mn, h = 0;
        if (d > 0) h = mx == r ? 60 * (((g - b) / d) % 6) : mx == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, mx == 0 ? 0 : d / mx, mx);
    }
    public static (double r, double g, double b) Rgb(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return (r + m, g + m, b + m);
    }
    static string Hex(double r, double g, double b) => $"#{(int)Math.Round(r * 255):x2}{(int)Math.Round(g * 255):x2}{(int)Math.Round(b * 255):x2}";

    // ---- Codex session files (latency investigation 2026-11-17). Codex appends one JSON record per line and does not keep
    // the file's modified time current (it stays at creation, or the last turn's end), and one task can write megabytes
    // after its "task_started" (found: 256 KB passed in under 3 minutes). So a fixed tail can lose the start, and the file
    // time cannot say what is active. The state is the LAST task marker in the file, found by reading backwards from the
    // end (or only the bytes appended since the last read) until one is found; times are Codex's own record timestamps.
    public enum CodexMark { None, Started, Ended }
    public readonly record struct CodexFound(CodexMark Mark, DateTime MarkAt, DateTime LastAt);
    static readonly byte[] CxStarted = "\"payload\":{\"type\":\"task_started\""u8.ToArray();
    static readonly byte[] CxComplete = "\"payload\":{\"type\":\"task_complete\""u8.ToArray();
    static readonly byte[] CxAborted = "\"payload\":{\"type\":\"turn_aborted\""u8.ToArray();     // an interrupted task ends with this, not task_complete
    static readonly byte[] CxRecord = "{\"timestamp\":\""u8.ToArray();
    const int CxOverlap = 64;                                                                      // > any marker: one split by a chunk edge is still found

    /// The last task marker in bytes [from, to) of a session file, read backwards in chunks until one is found, and the
    /// time of the last record. MarkAt/LastAt are default when not found.
    public static CodexFound CodexScan(Stream fs, long from, long to, int chunk = 1 << 20)
    {
        var buf = new byte[chunk + CxOverlap];
        DateTime lastAt = default; bool first = true;
        for (long end = to; end > from;)
        {
            long start = Math.Max(from, end - chunk);
            int want = (int)(Math.Min(to, end + CxOverlap) - start), n = 0, r;
            fs.Seek(start, SeekOrigin.Begin);
            while (n < want && (r = fs.Read(buf, n, want - n)) > 0) n += r;
            var span = new ReadOnlySpan<byte>(buf, 0, n);
            if (first) { lastAt = CodexRecordTime(span, span.Length) ?? default; first = false; }
            int s = span.LastIndexOf(CxStarted), e = Math.Max(span.LastIndexOf(CxComplete), span.LastIndexOf(CxAborted));
            if (s >= 0 || e >= 0)
            {
                int at = Math.Max(s, e);
                return new(s > e ? CodexMark.Started : CodexMark.Ended, CodexRecordTime(span, at) ?? lastAt, lastAt);
            }
            end = start;
        }
        return new(CodexMark.None, default, lastAt);
    }
    /// The timestamp of the record that starts before position `before` (a partly written last record is skipped).
    public static DateTime? CodexRecordTime(ReadOnlySpan<byte> span, int before)
    {
        var part = span[..before];
        for (int tries = 0; tries < 2; tries++)
        {
            int i = part.LastIndexOf(CxRecord); if (i < 0) return null;
            var rest = span[(i + CxRecord.Length)..];
            int q = rest.IndexOf((byte)'"');
            if (q > 0 && q < 40 && DateTimeOffset.TryParse(System.Text.Encoding.ASCII.GetString(rest[..q]), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)) return t.LocalDateTime;
            part = part[..i];
        }
        return null;
    }
    /// What a marker means: a start is a running task; an end (complete or aborted) finishes it at the time Codex recorded.
    public static (bool Working, DateTime? Done) CodexNext(bool working, DateTime? done, CodexMark mark, DateTime markAt) => mark switch
    {
        CodexMark.Started => (true, done),
        CodexMark.Ended => (false, markAt),
        _ => (working, done),
    };
    /// A file seen for the first time is read in full only when Codex wrote to it recently (or its last time is unreadable).
    public static bool CodexWorthScanning(DateTime lastAt, DateTime now) => lastAt == default || (now - lastAt).TotalMinutes < 30;
}
