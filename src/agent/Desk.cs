// Desk: what only the PC can know and do for the iPad's "map" and quick controls.
//  - Volume: master volume and mute of the default output device.
//  - Map: every ordinary window on every virtual desktop; Edge windows are opened up into their tabs.
//  - Jump: bring one of those windows (and tab) to the front. Minimise the front window. Show the desktop.
// The iPad can only name a window/tab from the last map it was sent; it cannot supply titles, paths or commands.
// InPrivate windows are never listed.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

sealed class DeskTab { public string Title = "", Rid = ""; public bool Selected, Audio, Muted, Asleep; }   // Rid: UI Automation's runtime id of the tab, which outlives its title
sealed class DeskWindow
{
    public long Id; public string App = "", Proc = "", Title = ""; public bool Here, Minimized, Front; public Guid Desktop; public int Pid;
    public List<DeskTab> Tabs = new();
    public int Pages;            // Edge: how many tabs the window title says it has
    public bool Remembered;      // Edge: tabs shown from the last successful read, not read just now
    public long LastFront;       // when it was last really in front (UTC ticks; 0 = not seen in front since the agent started)
    public int Order;            // place in Windows' front-to-back order at the scan (0 = topmost)
    public bool Browser;         // an Edge browser window (tabs), not an installed web app's window
    public string Profile = "";  // Edge browser window: the profile its title names ("" = none named)
}

static class Desk
{
    public static Action<string> Log = _ => { };
    static readonly object gate = new();
    static long lastRealFront;
    static readonly Dictionary<long, long> frontAt = new();          // window -> when it was last really in front (UTC ticks): the launcher's "most recently used"
    static readonly HashSet<long> loggedIconicFront = new();
    static List<DeskWindow> last = new();

    // ------------------------------------------------------------------ map
    public static List<DeskWindow> Scan()
    {
        var wins = new List<DeskWindow>();
        var front = GetForegroundWindow();
        var vdm = Vdm();
        EnumWindows((h, _) =>
        {
            try
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
                if ((GetWindowLongPtr(h, -20).ToInt64() & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;
                var title = Text(h); if (title.Length == 0) return true;
                var cls = Class(h);
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow") return true;
                GetWindowThreadProcessId(h, out var pid);
                string proc; try { proc = Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); } catch { return true; }
                if (proc is "textinputhost" or "sidekick.agent" or "shellexperiencehost" or "startmenuexperiencehost" or "searchhost" or "lockapp") return true;
                if (title.Contains("InPrivate", StringComparison.OrdinalIgnoreCase)) return true;     // never listed
                Guid desk = Guid.Empty; bool here = true;
                if (vdm is not null) { try { vdm.GetWindowDesktopId(h, out desk); vdm.IsWindowOnCurrentVirtualDesktop(h, out here); } catch { } }
                if (vdm is not null && desk == Guid.Empty) return true;                              // not a real desktop window (suspended app ghosts)
                bool iconic = IsIconic(h);
                // "In front" = the foreground window AND not minimised: after a minimise sent from a background program,
                // Windows often leaves the minimised window as the foreground one (DESIGN §10).
                if (h == front && iconic && loggedIconicFront.Add(h.ToInt64())) Log($"DESK the foreground window is minimised ({proc}): not counted as in front");
                var w = new DeskWindow { Id = h.ToInt64(), Pid = (int)pid, App = AppName(proc), Proc = proc, Title = Trim(Clean(title), 160), Here = here, Minimized = iconic, Front = Logic.InFront(h == front, iconic), Desktop = desk, Order = wins.Count };
                lock (gate) { if (w.Front) frontAt[w.Id] = DateTime.UtcNow.Ticks; w.LastFront = frontAt.TryGetValue(w.Id, out var lf) ? lf : 0; }
                if (proc == "msedge" && cls == "Chrome_WidgetWin_1")
                {
                    w.Browser = EdgeTail.IsMatch(title);
                    if (w.Browser) w.Profile = Logic.EdgeProfileInTitle(title);
                    var m = MorePages.Match(title);
                    w.Pages = m.Success ? int.Parse(m.Groups[1].Value) + 1 : 1;
                    var active = EdgeTitle(title);
                    w.Tabs = EdgeTabs(h);
                    if (w.Tabs.Count > 0) tabCache[w.Id] = w.Tabs;
                    else if (w.Pages > 1 && tabCache.TryGetValue(w.Id, out var known) && known.Count == w.Pages)
                    {
                        // The tab strip cannot be read right now (full-screen video, minimised, or a window on another desktop
                        // that has not answered yet). Show the tabs as last seen; the window title says which one is showing.
                        w.Tabs = known.Select(t => new DeskTab { Title = t.Title, Rid = t.Rid, Selected = active.Length > 0 && t.Title.StartsWith(active, StringComparison.Ordinal) }).ToList();
                        w.Remembered = true;
                    }
                    w.Title = Trim(Clean(active), 160);
                }
                wins.Add(w);
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        // The taskbar, Start, search or the Alt+Tab switcher being in front does not mean you left your window:
        // keep the last real one marked, unless the desktop itself is showing.
        var real = wins.Find(w => w.Front);
        if (real is not null) lastRealFront = real.Id;
        else if (!DesktopInFront() && wins.Find(w => w.Id == lastRealFront && w.Here && !w.Minimized) is { } keep) keep.Front = true;
        // Order: the desktop you are on first, then by desktop; inside a desktop keep Windows' own front-to-back order.
        foreach (var gone in tabCache.Keys.Where(k => !wins.Any(w => w.Id == k)).ToList()) tabCache.Remove(gone);
        lock (gate) foreach (var gone in frontAt.Keys.Where(k => !wins.Any(w => w.Id == k)).ToList()) frontAt.Remove(gone);
        loggedIconicFront.RemoveWhere(id => id != front.ToInt64() || !IsIconic(front));     // logged again the next time it happens
        var ordered = wins.Where(w => w.Here).Concat(wins.Where(w => !w.Here).GroupBy(w => w.Desktop).OrderBy(g => DeskNumber(g.Key)).SelectMany(g => g)).ToList();
        lock (gate) { last = ordered; NoteFront(ordered); }
        return ordered;
    }

    public static object Snapshot(List<DeskWindow> wins)
    {
        PruneIdentities(wins);
        return wins.Select(w => { var (prod, ico) = IdentityOf(w); return new
        {
            id = w.Id, app = w.App, prod, ico, title = w.Title, here = w.Here, min = w.Minimized, front = w.Front, desk = DeskNumber(w.Desktop),
            pages = w.Pages, remembered = w.Remembered, nc = NoClose(w), full = w.Front && Win.IsFull(new IntPtr(w.Id)),
            tabs = w.Tabs.Select((t, i) => new { i, t = Trim(t.Title, 160), id = TitleHash(TabId(t)), sel = t.Selected, au = t.Audio, mu = t.Muted, zz = t.Asleep }).ToArray(),
        }; }).ToArray();
    }

    // ------------------------------------------------------------------ recents: the places you were, newest first
    // A place is a window, plus the showing tab for Edge. It counts once you have stayed about a second, so flipping
    // through tabs to find something does not fill the list.
    // A place is (window, tab identity). A tab's identity is UI Automation's runtime id for it, which stays the same when
    // the page renames itself (ChatGPT names a new chat after its first answer; YouTube per video). Where no id could be
    // read, the title stands in. A place is dropped only when no tab with that identity exists any more.
    sealed record Place(long Win, string Tab);
    static string TabId(DeskTab t) => t.Rid != "" ? "r:" + t.Rid : "t:" + t.Title;
    static int FindTab(DeskWindow w, string id) => id == "" ? -1 : w.Tabs.FindIndex(t => TabId(t) == id || (id.StartsWith("t:", StringComparison.Ordinal) && t.Title == id[2..]));
    static readonly List<Place> mru = new();
    static Place? pending; static DateTime pendingAt;
    static readonly Dictionary<Place, DateTime> lastAt = new();        // when each place was last in front
    // Back to is for getting back to what he was working on: a place counts once it has been in front for about 90 s in all
    // (a window opened to check something, or to test, does not). Time is added up while it is in front.
    static readonly Dictionary<Place, double> dwell = new(); static DateTime dwellAt = DateTime.UtcNow; const double Worth = 90;
    static Place? Current(List<DeskWindow> wins)
    {
        var f = wins.Find(w => w.Front); if (f is null) return null;
        var sel = f.Tabs.Find(t => t.Selected);
        return new Place(f.Id, sel is null ? "" : TabId(sel));
    }
    public static bool SettlePending => pending is not null && (mru.Count == 0 || mru[0] != pending);
    static void NoteFront(List<DeskWindow> wins)
    {
        var cur = Current(wins);
        if (cur is null) { pending = null; return; }
        void Commit(Place pl) { if (mru.Count > 0 && mru[0] == pl) return; mru.Remove(pl); mru.Insert(0, pl); if (mru.Count > 12) { lastAt.Remove(mru[^1]); mru.RemoveAt(mru.Count - 1); } }
        lastAt[cur] = DateTime.UtcNow;                                  // for every other place this stays at the moment he left it
        var now = DateTime.UtcNow; double step = Math.Min(30, (now - dwellAt).TotalSeconds); dwellAt = now;
        if (pending is not null) dwell[pending] = (dwell.TryGetValue(pending, out var d0) ? d0 : 0) + step;
        if (pending != cur)
        {
            // Leaving a place: it counts if it has been in front long enough, in all.
            if (pending is not null && dwell.TryGetValue(pending, out var dp) && dp >= Worth) Commit(pending);
            pending = cur; pendingAt = now;
        }
        else if (dwell.TryGetValue(cur, out var dc) && dc >= Worth) Commit(cur);
        if (dwell.Count > 200) foreach (var k in dwell.Keys.Where(k => !mru.Contains(k) && k != cur).ToList()) dwell.Remove(k);
        // forget places whose window or tab is gone, and when they were last in front with them
        mru.RemoveAll(pl => { var w = wins.Find(x => x.Id == pl.Win); return w is null || (pl.Tab != "" && w.Tabs.Count > 0 && FindTab(w, pl.Tab) < 0); });
        foreach (var k in lastAt.Keys.Where(k => k != cur && k != pending && !mru.Contains(k)).ToList()) lastAt.Remove(k);
    }
    public static object Recents(List<DeskWindow> wins)
    {
        var cur = Current(wins);
        List<Place> places; Dictionary<Place, DateTime> left;
        lock (gate) { places = mru.ToList(); left = new(lastAt); }      // both change on another thread (found as 13 scan errors in one day's log)
        return places.Where(pl => pl != cur).Select(pl => (pl, w: wins.Find(x => x.Id == pl.Win))).Where(x => x.w is not null).Take(6).Select(x =>
        {
            int tab = FindTab(x.w!, x.pl.Tab);
            // The title shown is the tab's title now, looked up by its identity.
            // Cut exactly as the map cuts it: the touch is checked against a hash of this text (80 here once refused every long title).
            var title = tab >= 0 ? x.w!.Tabs[tab].Title : x.pl.Tab.StartsWith("t:", StringComparison.Ordinal) ? x.pl.Tab[2..] : x.w!.Title;
            return new { win = x.pl.Win, tab, rid = tab >= 0 ? TitleHash(TabId(x.w!.Tabs[tab])) : 0, t = Trim(title, 160), app = x.w!.App, here = x.w.Here, desk = DeskNumber(x.w.Desktop), left = left.TryGetValue(x.pl, out var la) ? new DateTimeOffset(la, TimeSpan.Zero).ToUnixTimeMilliseconds() / 60000 * 60000 : 0 };
        }).ToArray();
    }
    /// For checking by hand that a tab keeps its runtime id between scans: "title-hash = id" for every Edge tab.
    public static string TabIds() { List<DeskWindow> wins; lock (gate) wins = last; return string.Join("\n", wins.SelectMany(w => w.Tabs.Select(t => $"{w.Id} {TitleHash(t.Title):x8} {t.Rid}"))); }

    public sealed record MediaWhere(long Win, int Tab, int Th, bool Here, bool Front, int Desk, string Title);
    /// Where the thing in the media row actually is: the tab (or player window) whose title carries the media title.
    /// Null when it cannot be tied to exactly one place; then nothing is claimed about where it is.
    public static MediaWhere? MediaPlace(string mediaTitle, string sessionApp)
    {
        if (mediaTitle.Length < 4) return null;
        List<DeskWindow> wins; lock (gate) wins = last;
        var hits = wins.SelectMany(w => w.Tabs.Select((t, i) => (w, t, i))).Where(x => x.t.Title.StartsWith(mediaTitle, StringComparison.Ordinal) || x.t.Title.Contains(mediaTitle, StringComparison.Ordinal)).ToList();
        if (hits.Count > 1) hits = hits.Where(x => x.t.Audio).ToList();     // several tabs carry that title: only the one making sound can be it
        if (hits.Count == 1) { var x = hits[0]; return new MediaWhere(x.w.Id, x.i, TitleHash(Trim(x.t.Title, 160)), x.w.Here, x.w.Front && x.t.Selected, DeskNumber(x.w.Desktop), x.t.Title); }
        if (hits.Count == 0)
        {
            // A window with no tab strip whose title carries it: an installed web app (YouTube Music) or a player program.
            var pw = sessionApp.Contains("music.youtube", StringComparison.OrdinalIgnoreCase)
                ? wins.Find(w => w.Proc == "msedge" && w.Tabs.Count == 0 && w.Title.Contains("YouTube Music"))
                : wins.Where(w => w.Tabs.Count == 0 && w.Title.Contains(mediaTitle, StringComparison.Ordinal)).Take(2).ToList() is { Count: 1 } one ? one[0] : null;
            if (pw is not null) return new MediaWhere(pw.Id, -1, 0, pw.Here, pw.Front, DeskNumber(pw.Desktop), pw.Title);
        }
        return null;
    }
    /// A player's name for "ready to play": the label the owner gave it in the dock, else the program's own name.
    public static string PlayerName(string hint)
    {
        var e = dock.Find(d => d.AppId is not null && d.AppId.Contains(hint, StringComparison.OrdinalIgnoreCase));
        if (e is not null) return e.Label;
        return hint.Contains("youtube", StringComparison.OrdinalIgnoreCase) ? "YouTube Music" : hint.Length > 0 ? char.ToUpperInvariant(hint[0]) + hint[1..] : "Player";
    }
    /// A plain console window (cmd, PowerShell, the classic console host): it holds one program, so one session at most.
    /// Not Windows Terminal (tabs, panes) and not the Claude app (several sessions).
    static readonly HashSet<string> PlainConsoles = new() { "cmd", "powershell", "pwsh", "conhost", "openconsole" };
    public static bool PlainConsole(long win) { List<DeskWindow> wins; lock (gate) wins = last; return wins.Find(w => w.Id == win) is { } w && PlainConsoles.Contains(w.Proc); }
    /// Tabs that are making sound right now, anywhere.
    public static object Sound(List<DeskWindow> wins) =>
        wins.SelectMany(w => w.Tabs.Select((t, i) => (w, t, i))).Where(x => x.t.Audio)
            .Select(x => new { win = x.w.Id, tab = x.i, t = Trim(x.t.Title, 160), here = x.w.Here, front = x.w.Front && x.t.Selected, muted = x.t.Muted }).ToArray();

    // ------------------------------------------------------------------ dock: go to an app if it is open, open it if not
    // Entries come only from config/dock.json on the PC. The iPad sends a position in that list, nothing else.
    public sealed class DockEntry
    {
        public string Label { get; set; } = ""; public string? AppId { get; set; } public string? EdgeProfile { get; set; } public string? Match { get; set; }
        public string? Url { get; set; }     // with edgeProfile: open this one address in that profile (a fixed page such as a new chat)
        public bool Multi { get; set; }      // having several windows of it is normal (a terminal, a file window): "open another" is offered
        public string? Under { get; set; }   // no button of its own: offered by the long press of the button with this label
        public string? IconOf { get; set; }  // with url: the label of the app entry whose icon it shows (else found from the address)
        [System.Text.Json.Serialization.JsonIgnore] public System.Text.RegularExpressions.Regex? Rx;
        // Edge profile entries: the name Edge puts in the profile's window titles (null: the profile is on Edge's default
        // name, which the title does not give), and whether this entry owns browser windows naming no known profile
        [System.Text.Json.Serialization.JsonIgnore] public string? TitleName;
        [System.Text.Json.Serialization.JsonIgnore] public bool ClaimsUnnamed;
    }
    static HashSet<string> knownProfileNames = new();
    static string? defaultProfile; static bool hasDefaultFolder;
    static List<DockEntry> dock = new();
    public static void LoadDock(string path)
    {
        try
        {
            var list = System.Text.Json.JsonSerializer.Deserialize<List<DockEntry>>(File.ReadAllText(path), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip }) ?? new();
            foreach (var e in list) if (!string.IsNullOrEmpty(e.Match)) e.Rx = new System.Text.RegularExpressions.Regex(e.Match, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            dock = list.Where(e => e.Label != "" && (e.AppId is not null || e.EdgeProfile is not null)).Take(16).ToList();
            // Edge profiles are called what Edge itself calls them (its own record of profile names), not what this file guessed.
            var names = EdgeProfileNames();
            foreach (var e in dock) if (e.EdgeProfile is not null && e.Url is null && names.TryGetValue(e.EdgeProfile, out var nm)) { e.Label = "Edge \u00b7 " + nm.shown; e.TitleName = nm.own; }
            // which Edge window belongs to which profile entry (the launcher's membership): by
            // the profile name in the window's title. The entry for Edge's one default-named profile (only when there is
            // exactly one) takes windows naming a profile that is none of the named ones; a window naming no profile
            // belongs to no entry, only to the aggregate Edge key.
            knownProfileNames = names.Values.Where(v => v.own is not null).Select(v => v.own!).ToHashSet();
            defaultProfile = names.Where(kv => kv.Value.own is null).Select(kv => kv.Key).ToList() is { } dn && Logic.MayClaimUnnamed(dn.Count) ? dn[0] : null;
            hasDefaultFolder = names.ContainsKey("Default");
            var claimer = defaultProfile is null ? null : dock.Find(e => e.EdgeProfile == defaultProfile && e.Url is null);
            if (claimer is not null) claimer.ClaimsUnnamed = true;
            Log($"DOCK {dock.Count} entries from {path}");
        }
        catch (Exception e) { Log("DOCK config not loaded: " + e.Message); }
    }
    /// Profile folder -> the name Edge shows for it. A profile still carrying Edge's default name ("Profile 1") is shown
    /// by its owner's first name, as Edge does. Only names are read; nothing else in that file is looked at.
    /// (shown: the name for the label; own: the name Edge writes into the profile's window titles, null when the profile is
    /// on Edge's default name).
    static Dictionary<string, (string shown, string? own)> EdgeProfileNames()
    {
        var map = new Dictionary<string, (string shown, string? own)>();
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "User Data", "Local State");
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            foreach (var p in doc.RootElement.GetProperty("profile").GetProperty("info_cache").EnumerateObject())
            {
                string Get(string f) => p.Value.TryGetProperty(f, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
                bool dflt = p.Value.TryGetProperty("is_using_default_name", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.True;
                var name = Get("name"); var own = dflt || name == "" ? null : name;
                var person = Get("gaia_given_name"); if (person == "") person = Get("gaia_name").Split(' ')[0];
                if (dflt && person != "") name = person;
                if (name != "") map[p.Name] = (name.Length > 18 ? name[..18] : name, own);
            }
        }
        catch { }
        return map;
    }
    /// The launcher's one membership model, used for the page's state, picker and
    /// actions alike: an entry that opens an address owns no window; an Edge profile entry owns only Edge browser windows,
    /// and of those only its own profile's (Logic.ProfileOwns); any other entry owns the windows its pattern matches that
    /// are not Edge browser windows (an installed web app such as YouTube Music is its own entry's, never a profile's).
    static bool Owns(DockEntry e, DeskWindow w) =>
        e.Url is null && (e.EdgeProfile is not null
            ? w.Browser && Logic.ProfileOwns(w.Profile, e.TitleName, e.ClaimsUnnamed, knownProfileNames)
            : e.Rx is not null && !w.Browser && e.Rx.IsMatch(w.Proc + "|" + w.Title));
    static long FrontAt(long id) { lock (gate) return frontAt.TryGetValue(id, out var t) ? t : 0; }
    /// An entry's windows, most recently used first (Logic.MruOrder), with when each was last in front as of now.
    static List<DeskWindow> Mine(DockEntry e, List<DeskWindow> wins)
    {
        var own = wins.Where(w => Owns(e, w)).ToList();
        var order = Logic.MruOrder(own.Select(w => new Logic.AppWin(w.Id, w.Minimized, FrontAt(w.Id), w.Order)));
        return order.Select(id => own.First(w => w.Id == id)).ToList();
    }
    static DeskWindow? DockWindow(DockEntry e, List<DeskWindow> wins) => Mine(e, wins).FirstOrDefault();
    /// Per entry: `wins` = its window ids, most recently used first (the page's picker and launcher state use only this),
    /// `win` = the first of them, `open` = it has one, `front` = one of them is in front.
    public static object DockSnapshot(List<DeskWindow> wins) =>
        dock.Select((e, n) => { var mine = Mine(e, wins); var (prod, ico) = DockIdentity(n); return new { n, label = e.Label, prod, ico, open = mine.Count > 0, front = mine.Any(x => x.Front), profile = e.EdgeProfile is not null && e.Url is null, url = e.Url is not null, multi = e.Multi, under = e.Under ?? "", win = mine.Count > 0 ? mine[0].Id : 0, wins = mine.Select(x => x.Id).Take(8).ToArray() }; }).ToArray();
    public static string? DockAppId(int n) => n >= 0 && n < dock.Count && dock[n].Url is null ? (dock[n].AppId ?? (dock[n].EdgeProfile is not null ? "MSEdge" : null)) : null;

    /// A touch on a launcher entry (DESIGN §7.1), decided now from the real foreground window, not the page's map:
    /// the app's window in front (and not minimised) -> minimised; else its most recently used window -> to the front
    /// (restored, its desktop switched to); else the app is opened. For an Edge profile entry the app's windows are Edge's
    /// browser windows (not installed web apps such as YouTube Music). Returns ("min" | "jump" | "open" | null, why not).
    public static (string? how, string note) AppTap(int n)
    {
        if (n < 0 || n >= dock.Count) return (null, "That app is no longer in the list");
        var e = dock[n];
        if (e.Url is not null || (e.Rx is null && e.EdgeProfile is null)) return DockTap(n, false) is { } h ? (h, "") : (null, $"{e.Label} could not be opened");
        return Tap(w => Owns(e, w), e.Label, () => DockTap(n, true, force: true));
    }
    /// The one aggregate Edge key: every Edge browser window of every profile (never an
    /// installed web app's window). One in front, not minimised -> minimised; else the most recently used of them all ->
    /// to the front (restored, its desktop switched to); else Edge is opened (its "Default" profile folder when Edge has
    /// one, else Edge's own choice). Returns ("min" | "jump" | "open" | null, why not), as AppTap.
    public static (string? how, string note) EdgeTap() => Tap(w => w.Browser, "Edge", OpenEdge);
    static string? OpenEdge()
    {
        try
        {
            var psi = new ProcessStartInfo("msedge.exe") { UseShellExecute = true };
            psi.ArgumentList.Add("--new-window");
            if (hasDefaultFolder) psi.ArgumentList.Add("--profile-directory=Default");
            Process.Start(psi);
            return "open";
        }
        catch (Exception ex) { Log("DOCK Edge open failed: " + ex.GetType().Name); return null; }
    }
    /// The aggregate Edge key for the map: all Edge browser windows, most recently used first across profiles, and
    /// whether one of them is in front.
    public static object EdgeSnapshot(List<DeskWindow> wins)
    {
        var all = wins.Where(w => w.Browser).ToList();
        var order = Logic.MruOrder(all.Select(w => new Logic.AppWin(w.Id, w.Minimized, FrontAt(w.Id), w.Order)));
        return new { wins = order.Take(12).ToArray(), front = all.Any(w => w.Front) };
    }
    static (string? how, string note) Tap(Func<DeskWindow, bool> mine, string label, Func<string?> open)
    {
        List<DeskWindow> wins; lock (gate) wins = last;
        var fg = GetForegroundWindow(); bool fgIconic = fg != IntPtr.Zero && IsIconic(fg);
        // The window really in front now was used just now, whatever the last scan said: record it before deciding, so a
        // window brought forward since that scan and then minimised by this touch is the one the next touch brings back
        // (the MRU race).
        if (fg != IntPtr.Zero && !fgIconic) lock (gate) frontAt[fg.ToInt64()] = DateTime.UtcNow.Ticks;
        var list = wins.Where(mine).Select(w => new Logic.AppWin(w.Id, w.Minimized, FrontAt(w.Id), w.Order)).ToList();
        // the window in front may be newer than the last scan: look at it now
        if (fg != IntPtr.Zero && !list.Any(x => x.Id == fg.ToInt64()) && Live(fg) is { } lw && mine(lw)) list.Add(new Logic.AppWin(lw.Id, fgIconic, FrontAt(lw.Id), -1));
        var d = Logic.DecideLaunch(list, fg.ToInt64(), fgIconic);
        switch (d.Kind)
        {
            case Logic.LaunchKind.Minimise:
                return MinimiseWindow(new IntPtr(d.Id)) ? ("min", "") : (null, $"Windows did not minimise {label}");
            case Logic.LaunchKind.Front:
                bool known; lock (gate) known = last.Any(x => x.Id == d.Id);
                bool ok = known ? Jump(d.Id, -1) : IsWindow(new IntPtr(d.Id)) && ToFront(new IntPtr(d.Id));
                if (ok) lock (gate) frontAt[d.Id] = DateTime.UtcNow.Ticks;
                return ok ? ("jump", "") : (null, $"Windows did not bring {label} to the front");
            default:
                return open() is { } h2 ? (h2, "") : (null, $"{label} could not be opened");
        }
    }
    /// The foreground window as a scan would list it, read now (null for windows a scan does not list).
    static DeskWindow? Live(IntPtr h)
    {
        try
        {
            if (!IsWindowVisible(h)) return null;
            var title = Text(h); if (title.Length == 0 || title.Contains("InPrivate", StringComparison.OrdinalIgnoreCase)) return null;
            GetWindowThreadProcessId(h, out var pid);
            var proc = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant();
            bool edge = proc == "msedge" && Class(h) == "Chrome_WidgetWin_1";
            return new DeskWindow { Id = h.ToInt64(), Pid = (int)pid, Proc = proc, App = AppName(proc), Title = Trim(Clean(edge ? EdgeTitle(title) : title), 160), Browser = edge && EdgeTail.IsMatch(title), Profile = edge && EdgeTail.IsMatch(title) ? Logic.EdgeProfileInTitle(title) : "" };
        }
        catch { return null; }
    }
    /// Minimise one window and say so in the map at once (minimised, not in front), so the next touch is decided right.
    public static bool MinimiseWindow(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindow(h)) return false;
        var cls = Class(h);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        ShowWindow(h, 6 /* SW_MINIMIZE */);
        bool done = false;
        for (int i = 0; i < 10 && !(done = IsIconic(h)); i++) Thread.Sleep(30);
        if (done) lock (gate) foreach (var x in last) if (x.Id == h.ToInt64()) { x.Minimized = true; x.Front = false; }
        return done;
    }

    /// Returns "jump", "open" or null (refused / failed).
    public static string? DockTap(int n) => DockTap(n, false);
    /// another = open one more window of it even though one exists. Honoured only for entries marked as such (and Edge profiles).
    public static string? DockTap(int n, bool another, bool force = false)
    {
        if (n < 0 || n >= dock.Count) return null;
        var e = dock[n];
        List<DeskWindow> wins; lock (gate) wins = last;
        var w = DockWindow(e, wins);
        if (another && !force && !e.Multi && e.EdgeProfile is null) return null;
        if (w is not null && !another) return Jump(w.Id, -1) ? "jump" : null;
        try
        {
            // The address comes from the config file on this PC and nowhere else; only http(s) pages are opened.
            if (e.EdgeProfile is not null && e.Url is not null && Uri.TryCreate(e.Url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http")
                Process.Start(new ProcessStartInfo("msedge.exe") { UseShellExecute = true, ArgumentList = { "--profile-directory=" + e.EdgeProfile, e.Url } });
            else if (e.Url is not null) return null;
            else if (e.EdgeProfile is not null)
                Process.Start(new ProcessStartInfo("msedge.exe") { UseShellExecute = true, ArgumentList = { "--new-window", "--profile-directory=" + e.EdgeProfile } });
            else
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { @"shell:AppsFolder\" + e.AppId } });
            return "open";
        }
        catch (Exception ex) { Log("DOCK open failed: " + ex.GetType().Name); return null; }
    }

    // ------------------------------------------------------------------ identity: one icon and one product name per window
    // (DESIGN §7.2) In this order: (1) a dock entry that matches the window -> that entry's app; (2) the window's own
    // AppUserModelID -> the shell's icon and name for it; (3) the program file -> its icon and description. The page gets
    // `prod` and `ico` (a URL with a version, or "" while unknown / when there is none). A candidate whose icon fails is
    // tried once more 2 s later, then the next one is used; a window with no icon at all is logged once.
    public static Action? IdentityChanged;
    sealed class Ident
    {
        public string Prod = "", Ico = "", Source = "";
        public readonly List<(string source, string parsingName)> Cands = new();
        public bool Started, Done; public DateTime DoneAt; public bool Logged;
        /// No icon was found (or finding one failed): tried again a minute later, as long as the window is there.
        public bool RetryDue(DateTime now) => Done && Ico == "" && now - DoneAt >= RetryAfter;
    }
    static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(60);
    static readonly Dictionary<string, Ident> idents = new();
    /// A window's identity is kept per window AND per the dock entry its title matches now: an Edge-hosted window whose
    /// title moves from one entry's pattern to another's (or to none) is classified again.
    static string WinKey(DeskWindow w) => $"w:{w.Id}:{w.Pid}:{dock.IndexOf(DockFor(w)!)}";
    static string WinPrefix(DeskWindow w) => $"w:{w.Id}:{w.Pid}:";
    /// The dock entry whose app a window is: the same membership as the launcher's (an Edge browser window is never an
    /// installed web app's, whatever tab it shows).
    static DockEntry? DockFor(DeskWindow w) => dock.Find(e => e.AppId is not null && e.Url is null && e.EdgeProfile is null && Owns(e, w));
    /// (product name, icon URL) for a window as known now; starts finding them the first time a window is seen.
    static (string prod, string ico) IdentityOf(DeskWindow w)
    {
        Ident id; var e = DockFor(w); var key = WinKey(w);
        lock (idents)
        {
            if (!idents.TryGetValue(key, out id!) || id.RetryDue(DateTime.UtcNow))
            {
                var fresh = new Ident { Logged = id?.Logged ?? false };
                fresh.Prod = e?.Label ?? w.App;
                if (e?.AppId is { } a) fresh.Cands.Add(("dock", @"shell:AppsFolder\" + a));
                idents[key] = id = fresh;
            }
            if (id.Started) return (id.Prod, id.Ico);
            id.Started = true;
        }
        _ = Resolve(id, w.Id, w.Pid, w.Proc, w.Title, e?.AppId);
        return (id.Prod, id.Ico);
    }
    static async Task Resolve(Ident id, long win, int pid, string proc, string title, string? dockAppId)
    {
        try
        {
            // the dock entry first (its name), then the window's own ID and its program file (also the fall-backs for the icon)
            var aumid = Icons.WindowAumid(new IntPtr(win), pid, proc);
            var path = Proc.ImagePath(pid);
            bool exe = path != "" && !path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
            if (aumid != "") id.Cands.Add(("aumid", @"shell:AppsFolder\" + aumid));
            if (exe) id.Cands.Add(("exe", path));
            string? prod = dockAppId is not null ? await Icons.AppName(dockAppId) : null;
            if (prod is null && dockAppId is null && aumid != "") prod = await Icons.AppName(aumid);
            if (prod is null && dockAppId is null && exe) { try { var d = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription; if (!string.IsNullOrWhiteSpace(d) && d.Length <= 40) prod = d.Trim(); } catch { } }
            if (prod is not null) id.Prod = prod;
            await Pick(id, $"{proc} | {title}");
        }
        catch (Exception e) { Log("ICON identity failed for " + proc + ": " + e.GetType().Name + " (tried again in a minute)"); }
        finally { id.DoneAt = DateTime.UtcNow; id.Done = true; try { IdentityChanged?.Invoke(); } catch { } }
    }
    static async Task Pick(Ident id, string what)
    {
        foreach (var (source, name) in id.Cands.ToList())
        {
            var png = await Icons.Get(name);
            if (png is null) { await Task.Delay(2000); png = await Icons.Get(name); }
            if (png is not null) { id.Ico = Icons.Url(name, png); id.Source = source; if (id.Logged) Log($"ICON found on a later try for {what}"); return; }
            if (!id.Logged) Log($"ICON {source} gave no icon for {what}: trying the next way");
        }
        id.Source = "none";
        if (!id.Logged) Log($"ICON none for {what} (tried again every minute while it is there)");
        id.Logged = true;
    }
    /// The entry whose app stands for an entry that opens an address (New chat -> ChatGPT): named by `iconOf` in the
    /// config, else the app entry whose pattern takes the address's site name as a process ("chatgpt.com" -> "chatgpt|").
    static int IconTwin(DockEntry e)
    {
        if (e.Url is null) return -1;
        if (e.IconOf is { Length: > 0 } io) return dock.FindIndex(d => d.Label == io && d.AppId is not null && d.Url is null);
        if (!Uri.TryCreate(e.Url, UriKind.Absolute, out var u)) return -1;
        var site = u.Host.StartsWith("www.", StringComparison.Ordinal) ? u.Host[4..] : u.Host;
        var name = site.Split('.')[0];
        return name == "" ? -1 : dock.FindIndex(d => d.AppId is not null && d.Url is null && d.EdgeProfile is null && d.Rx is not null && d.Rx.IsMatch(name + "|"));
    }
    /// A dock entry's identity: its app's icon and the shell's name for it (else its label). An entry that opens an
    /// address shows the icon of the app it stands for (New chat: ChatGPT's; the page adds its own small plus).
    static (string prod, string ico) DockIdentity(int n)
    {
        var e = dock[n]; var key = "d:" + n;
        Ident id;
        lock (idents)
        {
            if (!idents.TryGetValue(key, out id!) || id.RetryDue(DateTime.UtcNow))
            {
                var fresh = new Ident { Prod = e.Label, Logged = id?.Logged ?? false };
                int twin = IconTwin(e);
                var appId = twin >= 0 ? dock[twin].AppId : e.AppId ?? (e.EdgeProfile is not null ? "MSEdge" : null);
                if (appId is not null) fresh.Cands.Add((twin >= 0 ? "dock:" + dock[twin].Label : "dock", @"shell:AppsFolder\" + appId));
                if (twin >= 0 && e.EdgeProfile is not null) fresh.Cands.Add(("dock", @"shell:AppsFolder\MSEdge"));     // only if that app's icon cannot be had
                idents[key] = id = fresh;
            }
            if (id.Started) return (id.Prod, id.Ico);
            id.Started = true;
        }
        _ = Task.Run(async () =>
        {
            try { if (e.AppId is not null && e.Url is null && e.EdgeProfile is null && await Icons.AppName(e.AppId) is { } dn) id.Prod = dn; await Pick(id, "dock entry " + e.Label); }
            catch (Exception ex) { Log("ICON dock identity failed for " + e.Label + ": " + ex.GetType().Name); }
            finally { id.DoneAt = DateTime.UtcNow; id.Done = true; try { IdentityChanged?.Invoke(); } catch { } }
        });
        return (id.Prod, id.Ico);
    }
    /// Forget identities of windows that are gone (window ids are reused by Windows).
    static void PruneIdentities(List<DeskWindow> wins)
    {
        var live = wins.Select(WinPrefix).ToHashSet();
        lock (idents) foreach (var k in idents.Keys.Where(k => k.StartsWith("w:", StringComparison.Ordinal) && !live.Contains(k[..(k.LastIndexOf(':') + 1)])).ToList()) idents.Remove(k);
    }
    /// Read-only check for /debug/icons: every current window and dock entry, waited for, and where its icon came from.
    public static async Task<string> IconReport()
    {
        List<DeskWindow> wins; lock (gate) wins = last;
        foreach (var w in wins) IdentityOf(w);
        for (int i = 0; i < dock.Count; i++) DockIdentity(i);
        for (int t = 0; t < 120; t++) { bool all; lock (idents) all = idents.Values.All(x => x.Done); if (all) break; await Task.Delay(250); }
        var sb = new StringBuilder();
        int ok = 0, total = 0;
        foreach (var w in wins) { Ident? id; lock (idents) idents.TryGetValue(WinKey(w), out id); total++; if (id?.Ico is { Length: > 0 }) ok++; sb.Append($"window | {w.Proc} | prod {id?.Prod} | {(id?.Ico is { Length: > 0 } ? "icon from " + id.Source : "NO ICON" + (id?.Done == true ? "" : " (still looking)"))}\n"); }
        for (int i = 0; i < dock.Count; i++) { Ident? id; lock (idents) idents.TryGetValue("d:" + i, out id); total++; if (id?.Ico is { Length: > 0 }) ok++; sb.Append($"dock {i} | {dock[i].Label} | prod {id?.Prod} | {(id?.Ico is { Length: > 0 } ? "icon from " + id.Source : "NO ICON")}\n"); }
        return $"{ok} of {total} have an icon\n" + sb;
    }

    // App icons as the PC's shell draws them (Start-menu apps by their AppID), as PNG for the iPad (Icons: one STA thread).
    public static Task<byte[]?> IconPng(string appId, int size = 96) => Icons.Get(@"shell:AppsFolder\" + appId, size);
    /// A window's icon, as its identity gives it (dock app, AppUserModelID, program file); null when none.
    public static async Task<byte[]?> WindowIcon(long id)
    {
        List<DeskWindow> wins; lock (gate) wins = last;
        var w = wins.Find(x => x.Id == id); if (w is null) return null;
        IdentityOf(w);
        Ident? idt; lock (idents) idents.TryGetValue(WinKey(w), out idt);
        if (idt is null) return null;
        for (int t = 0; t < 40 && !idt.Done; t++) await Task.Delay(100);
        var c = idt.Cands.Find(x => x.source == idt.Source);
        return c.parsingName is null ? null : Icons.Known(c.parsingName);
    }

    static string AppName(string proc) => proc switch
    {
        "msedge" => "Edge", "claude" => "Claude", "windowsterminal" => "Terminal", "explorer" => "Files", "code" => "VS Code",
        "applicationframehost" => "App", "whatsapp.root" => "WhatsApp", _ => proc.Length > 0 ? char.ToUpperInvariant(proc[0]) + proc[1..] : proc,
    };
    static string Trim(string s, int n) => s.Length > n ? s[..n] : s;
    /// Windows a close request must never be sent to: a console or terminal closes at once, without asking, and takes
    /// whatever is running in it along (a build, an agent session, an SSH link).
    static readonly HashSet<string> Consoles = new() { "windowsterminal", "powershell", "pwsh", "cmd", "conhost", "openconsole", "wsl", "wslhost", "bash", "mintty", "wezterm-gui", "alacritty" };
    public static bool NoClose(DeskWindow w) => Consoles.Contains(w.Proc);

    // Edge's tab strip through UI Automation. Never walks into page content (Document), so it stays fast (~100 ms a window).
    static List<AutomationElement> TabElements(IntPtr h)
    {
        var found = new List<AutomationElement>();
        var walker = TreeWalker.ControlViewWalker;
        var q = new Queue<(AutomationElement e, int d)>();
        q.Enqueue((AutomationElement.FromHandle(h), 0));
        while (q.Count > 0)
        {
            var (e, d) = q.Dequeue();
            for (var c = walker.GetFirstChild(e); c is not null; c = walker.GetNextSibling(c))
            {
                var t = c.Current.ControlType;
                if (t == ControlType.TabItem) found.Add(c);
                else if (t != ControlType.Document && d < 9) q.Enqueue((c, d + 1));
            }
        }
        return found;
    }
    // Edge adds status to a tab's accessible name ("... - Memory usage - 19.4 MB", "... - Sleeping"). It changes by itself
    // and is not part of the title, so it is removed before a title is shown or compared.
    // The same suffixes are also the only outside sign of which tab is making sound, so they are read before being removed.
    static readonly System.Text.RegularExpressions.Regex TabNoise = new(@"( - Memory usage - [\d.,]+ ?[KMG]B| - Sleeping| - Discarded| - Audio playing| - Audio muted| - Muted| - Camera or microphone recording)+$", System.Text.RegularExpressions.RegexOptions.Compiled);
    static string TabTitle(string? name) => Clean(TabNoise.Replace(name ?? "", ""));

    /// Text as the iPad can draw it. Its fonts (iOS 8) lack the "fancy letter" alphabets people decorate titles with and
    /// every emoji added since 2015; those would show as empty boxes. Decorated letters become plain letters (their
    /// compatibility form); what still cannot be drawn is left out.
    public static string Clean(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        bool plain = true; foreach (var ch in s) if (ch >= 0x2000) { plain = false; break; }
        if (plain) return s;
        try { s = s.Normalize(System.Text.NormalizationForm.FormKC); } catch { }
        var sb = new System.Text.StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                int cp = char.ConvertToUtf32(c, s[i + 1]); i++;
                bool known = cp is >= 0x1F300 and <= 0x1F5FF or >= 0x1F600 and <= 0x1F64F or >= 0x1F680 and <= 0x1F6C5 or >= 0x1F1E6 and <= 0x1F1FF or 0x1F004 or 0x1F0CF or >= 0x1F170 and <= 0x1F251;
                if (cp is >= 0x1F3FB and <= 0x1F3FF or >= 0x1F54B and <= 0x1F54F or >= 0x1F57A and <= 0x1F5A4) known = false;
                if (known) sb.Append(c).Append(s[i]);
                continue;
            }
            if (char.IsSurrogate(c) || c == 0xFFFD || c is >= (char)0xE000 and <= (char)0xF8FF || c is >= (char)0x200B and <= (char)0x200F || c is >= (char)0x2060 and <= (char)0x206F) continue;
            sb.Append(c);
        }
        var t = sb.ToString(); while (t.Contains("  ")) t = t.Replace("  ", " ");
        return t.Trim();
    }

    static readonly Dictionary<long, List<DeskTab>> tabCache = new();
    static readonly System.Text.RegularExpressions.Regex MorePages = new(@" and (\d+) more pages?", System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex EdgeTail = new(@"( and \d+ more pages?)?( - [^-]+)? - Microsoft\W{0,3}Edge$", System.Text.RegularExpressions.RegexOptions.Compiled);
    /// An Edge window title without "and 5 more pages - Personal - Microsoft Edge": what is left is the showing tab's title.
    static string EdgeTitle(string windowTitle) => EdgeTail.Replace(windowTitle, "").Trim();

    static List<DeskTab> EdgeTabs(IntPtr h)
    {
        var tabs = new List<DeskTab>();
        try
        {
            foreach (var t in TabElements(h))
            {
                bool sel = false; try { sel = ((SelectionItemPattern)t.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected; } catch { }
                var name = t.Current.Name ?? "";
                var tail = TabNoise.Match(name).Value;
                string rid = ""; try { rid = string.Join(".", t.GetRuntimeId()); } catch { }
                tabs.Add(new DeskTab { Title = TabTitle(name), Rid = rid, Selected = sel, Audio = tail.Contains(" - Audio playing"), Muted = tail.Contains("muted", StringComparison.OrdinalIgnoreCase),
                    Asleep = tail.Contains(" - Sleeping") || tail.Contains(" - Discarded") });
            }
        }
        catch { }
        return tabs;
    }

    // ------------------------------------------------------------------ actions
    /// Bring a window from the last map to the front; for Edge optionally select a tab (by position, checked against its title).
    /// The same 32-bit hash the page computes over a title it was sent. Lets the iPad say WHICH tab it meant
    /// (a number, never text), so a tab that moved or was replaced since the map was drawn is not acted on by position.
    public static int TitleHash(string s) { unchecked { uint h = 2166136261; foreach (char c in s) { h ^= c; h *= 16777619; } return (int)h; } }
    /// Position of the tab the iPad meant: the given position if its title still matches; else the one other tab with
    /// that title; else -2 (refuse: gone, or ambiguous).
    static int ResolveTab(DeskWindow w, int tab, int hash, int rid = 0)
    {
        if (tab < 0) return -1;
        // the tab's own identity (UI Automation's runtime id) when the iPad sent it: exact, whatever moved or shares a title
        if (rid != 0) { var byId = Enumerable.Range(0, w.Tabs.Count).Where(i => TitleHash(TabId(w.Tabs[i])) == rid).ToList(); return byId.Count == 1 ? byId[0] : -2; }
        if (hash == 0) return tab < w.Tabs.Count ? tab : -2;                       // old client: position only
        if (tab < w.Tabs.Count && TitleHash(Trim(w.Tabs[tab].Title, 160)) == hash) return tab;
        var same = Enumerable.Range(0, w.Tabs.Count).Where(i => TitleHash(Trim(w.Tabs[i].Title, 160)) == hash).ToList();
        return same.Count == 1 ? same[0] : -2;
    }

    static AutomationElement? ByRid(List<AutomationElement> els, string rid) { if (rid == "") return null; foreach (var e in els) { try { if (string.Join(".", e.GetRuntimeId()) == rid) return e; } catch { } } return null; }
    public static bool Jump(long id, int tab) => Jump(id, tab, 0);
    public static bool Jump(long id, int tab, int hash, int rid = 0)
    {
        DeskWindow? w; lock (gate) w = last.Find(x => x.Id == id);
        if (w is null) return false;                                   // only windows we listed ourselves
        var h = new IntPtr(id);
        if (!IsWindow(h)) return false;
        tab = ResolveTab(w, tab, hash, rid);
        if (tab == -2) return false;                                    // the tab that was touched is not there any more
        bool tabOk = true;
        if (tab >= 0)
        {
            tabOk = false;
            try
            {
                var els = TabElements(h);
                var want = w.Tabs[tab].Title;
                var el = w.Tabs[tab].Rid != "" ? ByRid(els, w.Tabs[tab].Rid) : (tab < els.Count && TabTitle(els[tab].Current.Name) == want ? els[tab] : null);
                if (el is null && w.Tabs[tab].Rid == "") { var same = els.Where(e => TabTitle(e.Current.Name) == want).ToList(); if (same.Count == 1) el = same[0]; }
                if (el is not null) { ((SelectionItemPattern)el.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); tabOk = true; }
            }
            catch (Exception e) { Log("DESK tab select failed: " + e.GetType().Name); }
        }
        if (!ToFront(h)) return false;
        if (!tabOk) { lock (gate) { foreach (var x in last) x.Front = x.Id == id; } return false; }   // the window came forward, the tab did not: say so
        // Mark the new place at once in what we last sent, so the iPad shows "you are here" without waiting for a rescan.
        lock (gate)
        {
            foreach (var x in last) x.Front = x.Id == id;
            if (tab >= 0 && tab < w.Tabs.Count) for (int i = 0; i < w.Tabs.Count; i++) w.Tabs[i].Selected = i == tab;
            w.Minimized = false;
            frontAt[id] = DateTime.UtcNow.Ticks;
            NoteFront(last);
        }
        return true;
    }
    public static List<DeskWindow> Last() { lock (gate) return last; }

    static bool ToFront(IntPtr h)
    {
        if (IsIconic(h)) ShowWindow(h, 9 /* SW_RESTORE */);
        // A background program may not take the foreground. Borrow the right from the thread that has it.
        var fg = GetForegroundWindow();
        uint fgThread = GetWindowThreadProcessId(fg, out _), me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try { BringWindowToTop(h); SetForegroundWindow(h); }
        finally { if (attached) AttachThreadInput(me, fgThread, false); }
        if (GetForegroundWindow() != h)
        {
            // Second way: a tap of Alt makes this process the last to have sent input.
            Synth.Key(0x12, 0); Synth.Key(0x12, 2);
            SetForegroundWindow(h);
        }
        Thread.Sleep(60);
        return GetForegroundWindow() == h;
    }

    /// Ask a window (or one Edge tab) from the last map to close, the ordinary way: the same as clicking its X.
    /// The app is free to ask about unsaved work; nothing is ever killed. Returns "closed", "asked" (still open:
    /// it is probably asking something on the PC) or null (refused / not possible).
    public static string? Close(long id, int tab) => Close(id, tab, 0);
    public static string? Close(long id, int tab, int hash, int rid = 0)
    {
        DeskWindow? w; lock (gate) w = last.Find(x => x.Id == id);
        if (w is null) return null;
        var h = new IntPtr(id);
        if (!IsWindow(h)) return null;
        if (NoClose(w)) { Log("DESK close refused: a terminal is not closed from the iPad"); return null; }
        // A request about a tab is only ever about that tab. If the tab cannot be identified it is refused; it must never
        // widen into closing the window (reproduced 2026-11-11: tab 99 closed a whole 3-tab window).
        if (tab >= 0)
        {
            tab = ResolveTab(w, tab, hash, rid);
            if (tab < 0) return null;
        }
        // A window holding several tabs is not closed from one row: that would close things the owner cannot see listed.
        else if (w.Pages > 1 || w.Tabs.Count > 1) return null;
        // a window that gained a tab since the last scan is not closed whole: look at it live first
        else if (w.App == "Edge") { try { if (TabElements(h).Count > 1) { Log("DESK close refused: the window has more tabs now"); return null; } } catch { return null; } }
        if (tab >= 0 && w.Tabs.Count > 1)
        {
            try
            {
                var want = w.Tabs[tab].Title;
                AutomationElement? Find()
                {
                    var els = TabElements(h);
                    if (w.Tabs[tab].Rid != "") return ByRid(els, w.Tabs[tab].Rid);     // its identity is known: that tab or nothing
                    if (tab < els.Count && TabTitle(els[tab].Current.Name) == want) return els[tab];
                    var same = els.Where(e => TabTitle(e.Current.Name) == want).ToList();
                    return same.Count == 1 ? same[0] : null;             // two tabs with that title and the position moved: refuse
                }
                var el = Find(); if (el is null) return null;
                int before = TabElements(h).Count;
                string? showing = w.Tabs.Find(t => t.Selected)?.Title; bool switched = false;
                AutomationElement? CloseButton(AutomationElement t) => t.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                var btn = CloseButton(el);
                if (btn is null)
                {   // Edge only shows the close button on the showing tab: show it first.
                    ((SelectionItemPattern)el.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                    Thread.Sleep(150); switched = true;
                    el = Find(); btn = el is null ? null : CloseButton(el);
                }
                if (btn is null || !(btn.Current.Name ?? "").StartsWith("Close", StringComparison.OrdinalIgnoreCase)) return null;
                // The tab can be gone before these calls return (the element "is not available"): that is the close working,
                // not a failure. What counts is the check below: is there one tab fewer.
                try { ((InvokePattern)btn.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); } catch (ElementNotAvailableException) { }
                int Left() { try { return TabElements(h).Count; } catch { return int.MaxValue; } }
                void PutBack()
                {   // Closing a tab he was not on must not change the tab he was on.
                    if (!switched || showing is null || showing == want || !IsWindow(h)) return;
                    try { var back = TabElements(h).Where(e => TabTitle(e.Current.Name) == showing).ToList(); if (back.Count == 1) ((SelectionItemPattern)back[0].GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); } catch { }
                }
                for (int i = 0; i < 25; i++) { Thread.Sleep(120); if (!IsWindow(h) || Left() < before) { PutBack(); return "closed"; } }
                PutBack();
                return "asked";
            }
            catch (Exception e) { Log("DESK tab close failed: " + e.GetType().Name); return null; }
        }
        PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 12; i++) { Thread.Sleep(120); if (!IsWindow(h) || !IsWindowVisible(h)) return "closed"; }
        return "asked";
    }

    /// When a dedicated player is the window in front (an installed web app such as YouTube Music, or a media program),
    /// part of the name its media session will carry. Null for ordinary browser windows and everything else.
    public static string? FrontPlayerHint()
    {
        var h = GetForegroundWindow(); if (h == IntPtr.Zero) return null;
        GetWindowThreadProcessId(h, out var pid);
        string proc; try { proc = Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); } catch { return null; }
        var title = Text(h);
        if (proc == "msedge") return EdgeTail.IsMatch(title) ? null : title.Contains("YouTube Music") ? "music.youtube.com" : null;
        return proc is "spotify" or "vlc" or "foobar2000" or "musicbee" or "applemusic" ? proc : null;
    }

    // ------------------------------------------------------------------ virtual desktops, in the order Windows shows them
    // The public interface only says which desktop a window is on, by id. The order of the desktops is kept by the shell
    // in the registry (read-only here). A desktop can be switched to by bringing one of its windows forward; an empty
    // desktop therefore cannot be a target and is shown as such.
    static List<Guid> deskOrder = new(); static DateTime deskOrderAt; static Dictionary<Guid, string> deskNames = new(); static string namesSaid = "";
    // where Windows keeps the name of each desktop ("Desktops\{guid}" value "Name"); read-only here
    const string DesktopsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops";
    static List<Guid> DesktopOrder()
    {
        if ((DateTime.UtcNow - deskOrderAt).TotalSeconds < 5) return deskOrder;
        var list = new List<Guid>();
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");
            if (k?.GetValue("VirtualDesktopIDs") is byte[] raw) for (int i = 0; i + 16 <= raw.Length; i += 16) list.Add(new Guid(raw.AsSpan(i, 16)));
        }
        catch { }
        // the names he gave his desktops (Windows keeps them here; unnamed ones have none)
        var names = new Dictionary<Guid, string>();
        foreach (var g in list)
        {
            try { using var dk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(DesktopsKey + @"\" + g.ToString("B")); if (dk?.GetValue("Name") is string nm && nm.Trim() != "") names[g] = Trim(Clean(nm.Trim()), 40); } catch { }
        }
        var said = $"{list.Count}:{string.Join("|", names.Values)}";
        if (said != namesSaid) { namesSaid = said; Log(names.Count == 0 ? $"DESK desktop names: none of the {list.Count} desktops is named" : $"DESK desktop names: {names.Count} of {list.Count} named"); }
        deskNames = names;
        deskOrder = list; deskOrderAt = DateTime.UtcNow;
        return list;
    }
    static int DeskNumber(Guid g) { int i = DesktopOrder().IndexOf(g); return i < 0 ? -1 : i + 1; }
    public static object DesktopList(List<DeskWindow> wins)
    {
        var order = DesktopOrder();
        var here = Win.CurrentDesktop() ?? wins.Find(w => w.Here)?.Desktop;        // Windows' own answer: right on an empty desktop too
        // top = the title of what is on top there (the showing tab for Edge), not the app's name, which was "Edge" on
        // nearly every desktop: enough to answer "which desktop was that on" without remembering.
        var names = deskNames;
        return order.Select((g, i) => new { n = i + 1, name = names.TryGetValue(g, out var nm) ? nm : "", cur = here == g, windows = wins.Count(w => w.Desktop == g), top = TopTitle(wins.Find(w => w.Desktop == g && !w.Minimized) ?? wins.Find(w => w.Desktop == g)) }).ToArray();
    }
    static string TopTitle(DeskWindow? w)
    {
        if (w is null) return "";
        var t = w.Tabs.Find(x => x.Selected)?.Title ?? w.Title;
        if (t == "" || System.Text.RegularExpressions.Regex.IsMatch(t, @"^[A-Za-z]:\\.*\.exe\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) t = w.App;   // a console's title is often its program's path
        return Trim(t.Trim(), 24);
    }
    public static bool JumpToDesktop(int number)
    {
        var order = DesktopOrder(); if (number < 1 || number > order.Count) return false;
        List<DeskWindow> wins; lock (gate) wins = last;
        var w = wins.Find(x => x.Desktop == order[number - 1] && !x.Minimized) ?? wins.Find(x => x.Desktop == order[number - 1]);
        if (w is not null) return Jump(w.Id, -1);
        // Nothing on that desktop to bring forward: go there the way the keyboard does, and say yes only once Windows agrees.
        var cur = Win.CurrentDesktop(); int ci = cur is null ? -1 : order.IndexOf(cur.Value);
        if (ci < 0) return false;
        if (ci != number - 1) Win.StepDesktops(number - 1 - ci);
        for (int i = 0; i < 15; i++) { if (Win.CurrentDesktop() == order[number - 1]) return true; Thread.Sleep(100); }
        return false;
    }
    /// Go to the tab with this title. Exact titles only (the agent keeps the first 120 characters, so a longer title
    /// matches on those). Exactly one such tab: that tab (exact = true). Several: the window of the first, not a tab
    /// (exact = false; we cannot know which he meant). None: refused.
    public static (bool went, bool exact) JumpToTabTitled(string title)
    {
        List<DeskWindow> wins; lock (gate) wins = last;
        bool Same(string t) => t == title || (title.Length >= 120 && t.StartsWith(title, StringComparison.Ordinal));
        var hits = wins.SelectMany(w => w.Tabs.Select((t, i) => (w, t, i))).Where(x => Same(x.t.Title)).ToList();
        if (hits.Count == 1) return (Jump(hits[0].w.Id, hits[0].i, TitleHash(Trim(hits[0].t.Title, 160))), true);
        if (hits.Count > 1) return (Jump(hits[0].w.Id, -1), false);
        return (false, false);
    }
    public static bool JumpToProcess(params string[] names)
    {
        List<DeskWindow> wins; lock (gate) wins = last;
        var w = wins.Find(x => names.Any(n => x.Proc.Contains(n)));
        return w is not null && Jump(w.Id, -1);
    }
    /// File Explorer windows now (their handles), to tell a window Explorer is about to open from one already there.
    public static HashSet<long> FolderWindows()
    {
        var set = new HashSet<long>();
        EnumWindows((h, _) => { if (IsWindowVisible(h) && Class(h) == "CabinetWClass") set.Add(h.ToInt64()); return true; }, IntPtr.Zero);
        return set;
    }
    /// After asking Explorer to show something in a folder: bring that folder's window to the front. Explorer opens it
    /// behind the window in front when the request comes from a background program (the agent), so it has to be raised.
    /// A new window is preferred; after 1.5 s an existing window of that folder (Explorer reuses one) is accepted.
    public static bool RaiseFolderWindow(string folder, HashSet<long> before)
    {
        for (int i = 0; i < 30; i++)
        {
            IntPtr fresh = IntPtr.Zero, old = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (IsWindowVisible(h) && Class(h) == "CabinetWClass" && Text(h).StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                { if (!before.Contains(h.ToInt64())) fresh = h; else if (old == IntPtr.Zero) old = h; }
                return true;
            }, IntPtr.Zero);
            var pick = fresh != IntPtr.Zero ? fresh : i >= 15 ? old : IntPtr.Zero;
            if (pick != IntPtr.Zero) return ToFront(pick);
            Thread.Sleep(100);
        }
        return false;
    }
    /// Press Space in the player that is in front (its own play key). Does nothing unless a known player really is in front.
    public static bool PressSpaceInFrontPlayer()
    {
        if (FrontPlayerHint() is null) return false;
        Synth.Key(0x20, 0); Synth.Key(0x20, 2);
        return true;
    }

    /// The window that hosts a process, given that process and its ancestors: a window owned by one of them (terminal app,
    /// the Claude app), or a console window whose own process is a child of one of them. 0 if none is on the map.
    public static long WindowForPids(int[] chain)
    {
        if (chain.Length == 0) return 0;
        List<DeskWindow> wins; lock (gate) wins = last;
        var direct = wins.Find(w => chain.Contains(w.Pid));
        if (direct is not null) return direct.Id;
        var child = wins.Find(w => chain.Contains(Proc.Parent(w.Pid)));
        return child?.Id ?? 0;
    }
    public static long FrontWindowId() { lock (gate) return last.Find(w => w.Front)?.Id ?? 0; }

    /// Bring forward the window most likely to hold a coding agent's session: the Claude app, else a terminal.
    public static bool GoToAgentWindow()
    {
        List<DeskWindow> wins; lock (gate) wins = last;
        var w = wins.Find(x => x.Proc == "claude") ?? wins.Find(x => x.Proc == "windowsterminal");
        return w is not null && Jump(w.Id, -1);
    }

    /// Minimise whatever window is in front. Nothing is closed; the window keeps its state.
    public static bool MinimizeFront() => MinimizeFront(0);
    /// expected = the window the iPad was showing as "where you are". If something else is in front by now, refuse.
    public static bool MinimizeFront(long expected)
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return false;
        if (expected != 0 && h.ToInt64() != expected) return false;
        if (IsIconic(h)) return false;                                  // already minimised: nothing in front to minimise
        return MinimiseWindow(h);
    }

    /// Same as Win+D: show the desktop, or bring the windows back. Asks the taskbar to do it (its own "toggle desktop"
    /// command), and reports success only if the desktop state actually flipped.
    /// (The Shell.Application.ToggleDesktop COM call returned without error and did nothing when called from this process.)
    public static bool ToggleDesktop()
    {
        var tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return false;
        bool before = DesktopInFront();
        PostMessage(tray, 0x0111 /* WM_COMMAND */, (IntPtr)407 /* toggle desktop */, IntPtr.Zero);
        for (int i = 0; i < 20; i++) { Thread.Sleep(40); if (DesktopInFront() != before) return true; }
        return false;
    }
    static bool DesktopInFront() { var c = Class(GetForegroundWindow()); return c is "WorkerW" or "Progman"; }

    // ------------------------------------------------------------------ volume (default output device)
    public static (int level, bool muted)? Volume()
    {
        try
        {
            var ep = Endpoint(); if (ep is null) return null;
            try { ep.GetMasterVolumeLevelScalar(out var v); ep.GetMute(out var m); return ((int)Math.Round(v * 100), m); }
            finally { Marshal.FinalReleaseComObject(ep); }
        }
        catch { return null; }
    }
    public static bool SetVolume(int level)
    {
        try
        {
            var ep = Endpoint(); if (ep is null) return false;
            try { var g = Guid.Empty; ep.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 100) / 100f, ref g); return true; }
            finally { Marshal.FinalReleaseComObject(ep); }
        }
        catch { return false; }
    }
    public static bool ToggleMute()
    {
        try
        {
            var ep = Endpoint(); if (ep is null) return false;
            try { ep.GetMute(out var m); var g = Guid.Empty; ep.SetMute(!m, ref g); return true; }
            finally { Marshal.FinalReleaseComObject(ep); }
        }
        catch { return false; }
    }
    static IAudioEndpointVolume? Endpoint()
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (en.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var dev) != 0 || dev is null) return null;
            try { var iid = typeof(IAudioEndpointVolume).GUID; dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o); return (IAudioEndpointVolume)o; }
            finally { Marshal.FinalReleaseComObject(dev); }
        }
        finally { Marshal.FinalReleaseComObject(en); }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { int EnumAudioEndpoints(int flow, int mask, out IntPtr devices); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface); }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr n); int UnregisterControlChangeNotify(IntPtr n); int GetChannelCount(out int c);
        int SetMasterVolumeLevel(float db, ref Guid ctx); int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        int GetMasterVolumeLevel(out float db); int GetMasterVolumeLevelScalar(out float level);
        int SetChannelVolumeLevel(int ch, float db, ref Guid ctx); int SetChannelVolumeLevelScalar(int ch, float level, ref Guid ctx);
        int GetChannelVolumeLevel(int ch, out float db); int GetChannelVolumeLevelScalar(int ch, out float level);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx); int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    // ------------------------------------------------------------------ virtual desktops (public shell interface)
    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")] class VirtualDesktopManager { }
    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVirtualDesktopManager
    {
        int IsWindowOnCurrentVirtualDesktop(IntPtr h, [MarshalAs(UnmanagedType.Bool)] out bool on);
        int GetWindowDesktopId(IntPtr h, out Guid id);
        int MoveWindowToDesktop(IntPtr h, ref Guid id);
    }
    static IVirtualDesktopManager? vdmCache;
    static IVirtualDesktopManager? Vdm() { try { return vdmCache ??= (IVirtualDesktopManager)new VirtualDesktopManager(); } catch { return null; } }

    // ------------------------------------------------------------------ Win32
    delegate bool EnumProc(IntPtr h, IntPtr l);
    public static string FrontTitle() => Text(GetForegroundWindow());
    static string Text(IntPtr h) { var s = new StringBuilder(400); GetWindowText(h, s, 400); return s.ToString(); }
    static string Class(IntPtr h) { var s = new StringBuilder(80); GetClassName(h, s, 80); return s.ToString(); }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
}
