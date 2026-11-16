// Known-good and known-bad cases for each rule in src/agent/Logic.cs.
using static Logic;

int fails = 0, passes = 0;
void Check(string what, bool ok) { if (ok) passes++; else fails++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }

// ---- launcher (DESIGN §7.1)
var t0 = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc).Ticks;
AppWin W(long id, bool min = false, long front = 0, int order = 0) => new(id, min, front, order);
Check("launcher: no windows -> open", DecideLaunch(new List<AppWin>(), 99, false) == new Launch(LaunchKind.Open, 0));
Check("launcher: app's window in front -> minimise it", DecideLaunch(new[] { W(1, front: t0), W(2) }, 1, false) == new Launch(LaunchKind.Minimise, 1));
Check("launcher: app in front -> minimise even if the map said minimised (stale)", DecideLaunch(new[] { W(1, min: true, front: t0) }, 1, false) == new Launch(LaunchKind.Minimise, 1));
Check("launcher: foreground but iconic (just minimised) -> bring it back, not minimise again", DecideLaunch(new[] { W(1, min: true, front: t0) }, 1, true) == new Launch(LaunchKind.Front, 1));
Check("launcher: another app in front -> MRU window of this app to the front", DecideLaunch(new[] { W(1, front: t0), W(2, front: t0 + 10) }, 77, false) == new Launch(LaunchKind.Front, 2));
Check("launcher: two windows, the most recently used one is restored even when minimised", DecideLaunch(new[] { W(1, front: t0, order: 0), W(2, min: true, front: t0 + 50, order: 5) }, 77, false) == new Launch(LaunchKind.Front, 2));
Check("launcher: never seen in front -> topmost in z-order", DecideLaunch(new[] { W(1, order: 4), W(2, order: 1) }, 77, false) == new Launch(LaunchKind.Front, 2));
Check("launcher: seen in front beats z-order", DecideLaunch(new[] { W(1, order: 0), W(2, front: t0, order: 9) }, 77, false) == new Launch(LaunchKind.Front, 2));
Check("launcher: no foreground at all -> front, not minimise", DecideLaunch(new[] { W(1, front: t0) }, 0, false).Kind == LaunchKind.Front);
Check("launcher: other window of this app in front, not this one -> minimise the one in front", DecideLaunch(new[] { W(1, front: t0 + 99), W(2, front: t0) }, 2, false) == new Launch(LaunchKind.Minimise, 2));
Check("in front = foreground and not iconic", InFront(true, false) && !InFront(true, true) && !InFront(false, false));
Check("mru: most recently in front first, then never-seen by z-order", MruOrder(new[] { W(1, order: 3), W(2, front: t0), W(3, front: t0 + 9), W(4, order: 1) }).SequenceEqual(new long[] { 3, 2, 4, 1 }));
Check("mru: its first is the window a touch brings back", MruOrder(new[] { W(1, front: t0, order: 0), W(2, min: true, front: t0 + 50, order: 5) })[0] == DecideLaunch(new[] { W(1, front: t0, order: 0), W(2, min: true, front: t0 + 50, order: 5) }, 77, false).Id);
// MRU race: B brought forward after the last scan (scan said A was last in front), minimised by a touch, touched again.
// The agent records B's front time at the touch (before deciding); the next decision must bring back B, not A.
Check("mru race: B recorded at the minimising touch -> the next touch restores B", DecideLaunch(new[] { W(1, front: t0 + 10), W(2, min: true, front: t0 + 20) }, 0, false) == new Launch(LaunchKind.Front, 2));
Check("mru race: known-bad without that record -> A (what the fix prevents)", DecideLaunch(new[] { W(1, front: t0 + 10), W(2, min: true, front: 0) }, 0, false).Id == 1);
// ---- Edge profile membership
var known = new HashSet<string> { "Me", "Study", "Flow" };
Check("profile in title: named", EdgeProfileInTitle("Inbox and 3 more pages - Study - Microsoft\u200b Edge") == "Study");
Check("profile in title: page title with dashes", EdgeProfileInTitle("A - B - Personal - Microsoft Edge") == "Personal");
Check("profile in title: none named", EdgeProfileInTitle("Something") == "" && EdgeProfileInTitle("") == "");
Check("profile owns: its own named windows", ProfileOwns("Study", "Study", false, known));
Check("profile owns: REFUSED another profile's window", !ProfileOwns("Me", "Study", false, known));
Check("profile owns: default-named claimer takes 'Personal'", ProfileOwns("Personal", null, true, known));
// a window whose profile cannot be recognised belongs to no profile, only to the aggregate
Check("profile owns: REFUSED default claimer taking a window that names no profile", !ProfileOwns("", null, true, known));
Check("profile owns: REFUSED a named entry taking a window that names no profile", !ProfileOwns("", "Study", false, known));
Check("profile owns: may claim unnamed only with exactly one default-named profile", MayClaimUnnamed(1) && !MayClaimUnnamed(0) && !MayClaimUnnamed(2));
// the aggregate Edge key = DecideLaunch over every Edge browser window of every profile (ids 1,2 profile A; 3 profile B)
{
    var all = new[] { W(1, front: t0 + 5, order: 2), W(2, min: true, front: t0 + 1, order: 3), W(3, front: t0 + 9, order: 0) };
    Check("edge aggregate: profile B's window in front -> minimise B (not open/restore A)", DecideLaunch(all, 3, false) == new Launch(LaunchKind.Minimise, 3));
    Check("edge aggregate: REFUSED per-profile A list would not minimise B", DecideLaunch(all.Take(2).ToList(), 3, false).Kind != LaunchKind.Minimise);
    Check("edge aggregate: another app in front -> globally most recent Edge window (B) to the front", DecideLaunch(all, 77, false) == new Launch(LaunchKind.Front, 3));
    Check("edge aggregate: picker in global recency across profiles", MruOrder(all).SequenceEqual(new long[] { 3, 1, 2 }));
    Check("edge aggregate: no Edge window -> open", DecideLaunch(Array.Empty<AppWin>(), 77, false).Kind == LaunchKind.Open);
    Check("edge aggregate: B just minimised (foreground iconic) -> B back", DecideLaunch(all, 3, true) == new Launch(LaunchKind.Front, 3));
}
Check("profile owns: REFUSED default-named claimer taking a named profile's window", !ProfileOwns("Flow", null, true, known));
Check("profile owns: REFUSED a second default-named entry (cannot be told)", !ProfileOwns("Personal", null, false, known));

// ---- Claude sidebar entries (§7.5)
const string T = "Sidekick: design pass", P = "Sidekick: build, verify, report";
Check("entry: exact title", EntryMatches(T, T, null));
Check("entry: title + Started by + parent", EntryMatches(T + " Started by Claude from " + P, T, P));
Check("entry: title + Started by + parent + Running", EntryMatches(T + " Started by Claude from " + P + " Running", T, P));
Check("entry: top-level + Awaiting input", EntryMatches("Draft release notes Awaiting input", "Draft release notes", null));
Check("entry: top-level + Something went wrong", EntryMatches("Tidy the test fixtures Something went wrong", "Tidy the test fixtures", null));
Check("entry: REFUSED a bare title for a nested session (it is only ever 'title Started by Claude from parent')", !EntryMatches(T, T, P));
Check("entry: REFUSED a bare title + status for a nested session", !EntryMatches(T + " Running", T, P));
// regression case: nested "Fix" (parent "Build") hidden under its collapsed parent; an unrelated top-level "Fix" visible
Check("entry: REFUSED unrelated top-level 'Fix' for the nested 'Fix'", !EntryMatches("Fix", "Fix", "Build") && !EntryMatches("Fix Awaiting input", "Fix", "Build"));
Check("entry: the nested 'Fix' itself is found", EntryMatches("Fix Started by Claude from Build", "Fix", "Build"));
Check("entry: REFUSED nested form of another parent", !EntryMatches("Fix Started by Claude from Build 2", "Fix", "Build"));
Check("entry: REFUSED a title that is a prefix of another session's title", !EntryMatches("Fix the build", "Fix", null));
Check("entry: REFUSED prefix + space + another word", !EntryMatches("Draft release notes 2", "Draft release notes", null));
Check("entry: REFUSED unknown suffix", !EntryMatches(T + " Exploding", T, null));
Check("entry: REFUSED other parent", !EntryMatches(T + " Started by Claude from Something else", T, P));
Check("entry: REFUSED Started-by form when no parent is recorded", !EntryMatches(T + " Started by Claude from " + P, T, null));
Check("entry: REFUSED the More options button", !EntryMatches("More options for " + T, T, P));
Check("entry: REFUSED the expand button", !EntryMatches(ExpandName(T), T, null));
Check("entry: REFUSED the chat chip '(Done)'", !EntryMatches("Open session " + T + " (Done)", T, P));
Check("entry: REFUSED empty title", !EntryMatches("x", "", null) && !EntryMatches("", "x", null));
Check("entry: REFUSED case difference", !EntryMatches(T.ToLowerInvariant(), T, null));
Check("entry: REFUSED two statuses", !EntryMatches(T + " Running Running", T, null));

// ---- resolving a session's record and parent chain
SessionRec R(string local, string title, string cli, string parent = "", string last = "") => new(local, title, cli, last, parent);
var top = R("L1", "Build", "c1"); var kid = R("L2", "Fix", "c2", "L1"); var grand = R("L3", "Tests", "c3", "L2");
{
    var r = ResolveSession(new[] { top, kid, grand }, "c3");
    Check("resolve: grandchild -> parents nearest first", r.Ok is { } ok && ok.Rec.Title == "Tests" && ok.Parents.SequenceEqual(new[] { "Fix", "Build" }));
    Check("resolve: top-level -> no parents", ResolveSession(new[] { top, kid }, "c1").Ok is { Parents.Count: 0 });
    Check("resolve: by the last assistant session id too", ResolveSession(new[] { top, R("L9", "Later", "c8", last: "c9") }, "c9").Ok?.Rec.Title == "Later");
    Check("resolve: the same record read twice (two scans of one file) is one record", ResolveSession(new[] { top, top }, "c1").Ok is not null);
    Check("resolve: REFUSED no record", ResolveSession(new[] { top }, "zz").Ok is null);
    Check("resolve: REFUSED empty id", ResolveSession(new[] { top }, "").Ok is null);
    Check("resolve: REFUSED two records for one session id", ResolveSession(new[] { top, R("L7", "Build copy", "c1") }, "c1") is { Ok: null } d && d.Why.Contains("records"));
    Check("resolve: REFUSED one record's id is another's last id", ResolveSession(new[] { top, R("L7", "Other", "c7", last: "c1") }, "c1").Ok is null);
    Check("resolve: REFUSED parent record missing (nested would be matched as top-level)", ResolveSession(new[] { kid }, "c2") is { Ok: null, Near: null });
    Check("resolve: REFUSED grandparent missing", ResolveSession(new[] { kid, grand }, "c3") is { Ok: null } g && g.Near == "Fix");
    Check("resolve: REFUSED parent with two records", ResolveSession(new[] { top, R("L1", "Build again", "c1x"), kid }, "c2").Ok is null);
    Check("resolve: REFUSED untitled parent", ResolveSession(new[] { R("L1", "", "c1"), kid }, "c2").Ok is null);
    Check("resolve: REFUSED untitled session", ResolveSession(new[] { R("L5", " ", "c5") }, "c5").Ok is null);
    Check("resolve: REFUSED a loop", ResolveSession(new[] { R("LA", "A", "ca", "LB"), R("LB", "B", "cb", "LA") }, "ca").Ok is null);
    var deep = Enumerable.Range(0, 12).Select(i => R("D" + i, "T" + i, "d" + i, i == 0 ? "" : "D" + (i - 1))).ToArray();
    Check("resolve: REFUSED a chain deeper than 8", ResolveSession(deep, "d11").Ok is null && ResolveSession(deep, "d8").Ok is not null);
}
// ---- names only one session shows; the chain positively shown before invoking
{
    // counterexample: requested Fix (under Plan #1); another Plan (#2) expanded with its own child Fix
    var p1 = R("P1", "Plan", "cp1"); var c1 = R("C1", "Fix", "cc1", "P1"); var p2 = R("P2", "Plan", "cp2"); var c2 = R("C2", "Fix", "cc2", "P2");
    Check("clash: REFUSED requested Fix when another Plan has a child Fix (records)", ResolveSession(new[] { p1, c1, p2, c2 }, "cc1") is { Ok: null } x1 && x1.Why.Contains("same name"));
    Check("clash: REFUSED another top-level Plan alone (a parent's name is not unique)", ResolveSession(new[] { p1, c1, p2 }, "cc1") is { Ok: null } x2 && x2.Why.Contains("parent"));
    Check("clash: REFUSED two top-level sessions of one title", ResolveSession(new[] { p1, p2 }, "cp1").Ok is null);
    Check("clash: REFUSED a same-titled session whose parent cannot be read", ResolveSession(new[] { p1, c1, R("C9", "Fix", "cc9", "GONE") }, "cc1").Ok is null);
    Check("clash: same title under a different parent title is fine", ResolveSession(new[] { p1, c1, R("Q", "Other", "cq"), R("C3", "Fix", "cc3", "Q") }, "cc1").Ok is not null);
    Check("clash: same title at another depth is fine (top-level 'Fix' vs nested 'Fix')", ResolveSession(new[] { p1, c1, R("F", "Fix", "cf") }, "cc1").Ok is not null);
    Check("clash: the same record read twice is no clash", ResolveSession(new[] { p1, c1, c1, p1 }, "cc1").Ok is not null);
}
{
    SidebarItem E(string name, string opt) => new(name, opt);
    var sb = "Fix Started by Claude from Plan";
    var ok3 = new[] { E("Build", "Build"), E("Plan Started by Claude from Build Running", "Plan"), E("Fix Started by Claude from Plan Awaiting input", "Fix") };
    Check("chain: grandparent, parent, child each once -> invoke", ChainShown(ok3, "Fix", new[] { "Plan", "Build" }) is null);
    Check("chain: top-level once -> invoke", ChainShown(new[] { E("Fix", "Fix") }, "Fix", Array.Empty<string>()) is null);
    Check("chain: nested child under a shown top-level parent -> invoke", ChainShown(new[] { E("Plan", "Plan"), E(sb, "Fix") }, "Fix", new[] { "Plan" }) is null);
    // counterexample at the UI level: requested Plan not rendered; no 'Show nested' button; a same-named child visible
    Check("chain: REFUSED parent not rendered (no Show button is not proof) though the child name is visible", ChainShown(new[] { E(sb, "Fix") }, "Fix", new[] { "Plan" }) is { } r1 && r1.Contains("not shown"));
    Check("chain: REFUSED parent shown twice (two 'Plan' entries, one is another session)", ChainShown(new[] { E("Plan", "Plan"), E("Plan Running", "Plan"), E(sb, "Fix") }, "Fix", new[] { "Plan" }) is not null);
    Check("chain: REFUSED parent's title also shown by another nested entry", ChainShown(new[] { E("Plan", "Plan"), E("Plan Started by Claude from Other", "Plan"), E(sb, "Fix") }, "Fix", new[] { "Plan" }) is { } r2 && r2.Contains("another entry"));
    Check("chain: REFUSED parent entry in the wrong form (top-level 'Plan' when it is nested under Build)", ChainShown(new[] { E("Build", "Build"), E("Plan", "Plan"), E(sb, "Fix") }, "Fix", new[] { "Plan", "Build" }) is not null);
    Check("chain: REFUSED grandparent not rendered", ChainShown(new[] { E("Plan Started by Claude from Build", "Plan"), E(sb, "Fix") }, "Fix", new[] { "Plan", "Build" }) is not null);
    Check("chain: REFUSED child shown twice", ChainShown(new[] { E("Plan", "Plan"), E(sb, "Fix"), E(sb + " Running", "Fix") }, "Fix", new[] { "Plan" }) is not null);
    Check("chain: REFUSED child not shown", ChainShown(new[] { E("Plan", "Plan") }, "Fix", new[] { "Plan" }) is not null);
    Check("chain: REFUSED an entry without its own More options (OptionsFor of another title)", ChainShown(new[] { E("Plan", "Other"), E(sb, "Fix") }, "Fix", new[] { "Plan" }) is not null);
    Check("chain: a different session titled with Plan as a prefix ('Plan B') does not count against Plan", ChainShown(new[] { E("Plan", "Plan"), E("Plan B", "Plan B"), E(sb, "Fix") }, "Fix", new[] { "Plan" }) is null);
    Check("shows title: bare, status, nested of any parent; not a prefix", ShowsTitle("Plan", "Plan") && ShowsTitle("Plan Running", "Plan") && ShowsTitle("Plan Started by Claude from X", "Plan") && !ShowsTitle("Plan B", "Plan") && !ShowsTitle("Fix Started by Claude from Plan", "Plan"));
}
Check("unfold: not collapsed (no Show button) -> open", AncestorOpen(0, 0, false));
Check("unfold: one button, gone after the invoke -> open", AncestorOpen(1, 0, false));
Check("unfold: one button, still there but reports expanded -> open", AncestorOpen(1, 1, true));
Check("unfold: REFUSED one button still there, not expanded (stayed collapsed)", !AncestorOpen(1, 1, false));
Check("unfold: REFUSED two parents of that title", !AncestorOpen(2, 2, false) && !AncestorOpen(2, 0, false));

// ---- usage ask policy (§7.4)
var now = new DateTime(2026, 11, 16, 15, 0, 0);
DateTime M(double minutes) => now.AddMinutes(minutes);
var never = DateTime.MinValue;
Check("ask: nothing ran since the reading -> no", !ShouldAsk(now, M(-60), M(-30), false, M(-40), M(-40)));
Check("ask: nothing ever ran -> no (even with no ask yet)", !ShouldAsk(now, never, M(-300), false, never, never));
Check("ask: busy, last ask 5 min ago -> yes", ShouldAsk(now, M(-5), M(-5), true, now, never));
Check("ask: busy, last ask 3 min ago -> no", !ShouldAsk(now, M(-3), M(-3), true, now, never));
Check("ask: turn ended 50 s ago, asked before it -> yes", ShouldAsk(now, M(-3), M(-3), false, now.AddSeconds(-50), now.AddSeconds(-50)));
Check("ask: turn ended 30 s ago -> not yet", !ShouldAsk(now, M(-3), M(-3), false, now.AddSeconds(-30), now.AddSeconds(-30)));
Check("ask: turn end already answered by an ask after it -> no (once)", !ShouldAsk(now, M(-1.1), M(-1.1), false, M(-2), M(-2)));
Check("ask: never two asks within a minute", !ShouldAsk(now, now.AddSeconds(-30), M(-30), true, now, never));
Check("ranSince: active now", RanSince(M(-1), true, never));
Check("ranSince: active after the reading", RanSince(M(-10), false, M(-5)));
Check("ranSince: REFUSED nothing since the reading", !RanSince(M(-5), false, M(-10)));
Check("touch: ran since -> ask", AskOnTouch(now, M(-5), M(-5), true));
Check("touch: nothing ran, reading 10 min old -> no", !AskOnTouch(now, M(-5), M(-10), false));
Check("touch: nothing ran, reading 2 h old -> ask", AskOnTouch(now, M(-120), M(-120), false));
Check("touch: REFUSED within a minute of the last ask", !AskOnTouch(now, now.AddSeconds(-20), M(-120), true));

// ---- usage: provenance, guards, retry, refresh feedback
Check("posted: status line is real", PostedIsReal("statusline"));
Check("posted: REFUSED as real without the marker / other marker", !PostedIsReal(null) && !PostedIsReal("") && !PostedIsReal("test") && !PostedIsReal("Statusline"));
Check("guard: asks when active, connected, fresh map", AskAllowed(false, true, true));
Check("guard: REFUSED while resting / disconnected / stale map", !AskAllowed(true, true, true) && !AskAllowed(false, false, true) && !AskAllowed(false, true, false));
Check("retry: 2 min after a failed ask", RetryDue(now, M(-2.1), M(-30)));
Check("retry: not yet at 1 min", !RetryDue(now, M(-1), M(-30)));
Check("retry: REFUSED when no failure pending", !RetryDue(now, never, M(-30)));
// a genuine status-line reading supersedes a failed ask
Check("retry: REFUSED a real reading arrived after the failed ask", !RetryDue(now, M(-2.5), M(-1)));
Check("retry: REFUSED a real reading arrived while the failed ask was in flight", !RetryDue(now, M(-3), M(-2.9)));
Check("retry: a reading from before the failed ask does not cancel it", RetryDue(now, M(-2.5), M(-10)));
Check("post: a status-line reading clears the pending retry", FailedAfterPost(M(-1), PostedIsReal("statusline")) == never);
Check("post: REFUSED a test/picture post clearing it", FailedAfterPost(M(-1), PostedIsReal("test")) == M(-1) && FailedAfterPost(M(-1), PostedIsReal(null)) == M(-1));
// ---- the session's lock state for the test gate
Check("lock: WTS flags 1 -> unlocked, 0 -> locked", LockState(true, 1, 1) == "unlocked" && LockState(true, 1, 0) == "locked");
Check("lock: REFUSED as unlocked when the query failed, level is not 1, or flags unknown", LockState(false, 1, 1) == "unknown" && LockState(true, 2, 1) == "unknown" && LockState(true, 1, -1) == "unknown" && LockState(true, 1, 7) == "unknown");
Check("refresh: ran since -> asked", RefreshRefusal(now, M(-5), M(-5), true, false, true, true) is null);
Check("refresh: nothing used since, 10 min old -> 'Up to date'", RefreshRefusal(now, M(-5), M(-10), false, false, true, true) == "Up to date \u2014 nothing used since");
Check("refresh: within a minute -> says so", RefreshRefusal(now, now.AddSeconds(-20), M(-120), true, false, true, true) == "Asked a moment ago");
Check("refresh: resting -> says so", RefreshRefusal(now, M(-5), M(-120), true, true, true, true) == "The PC is resting");
Check("refresh: stale map -> says so", RefreshRefusal(now, M(-5), M(-120), true, false, true, false)!.Contains("not updating"));

// ---- microphone contract: mute:1 mutes, mute:0 unmutes; legacy on keeps its meaning
Check("mic: mute:1 -> mute", MicWish(1, -1) == (true, "mute"));
Check("mic: mute:0 -> unmute", MicWish(0, -1) == (false, "mute"));
Check("mic: legacy on:1 -> mute (as SetMicMute(on == 1) always did)", MicWish(-1, 1) == (true, "on (legacy)"));
Check("mic: legacy on:0 -> unmute", MicWish(-1, 0) == (false, "on (legacy)"));
Check("mic: REFUSED nothing given", MicWish(-1, -1).Mute is null);
Check("mic: REFUSED out-of-range values (mute:2, on:5)", MicWish(2, -1).Mute is null && MicWish(-1, 5).Mute is null);
Check("mic: REFUSED mute and on disagreeing (mute:1 with on:0)", MicWish(1, 0).Mute is null && MicWish(0, 1).Mute is null);
Check("mic: mute and on agreeing -> that", MicWish(1, 1) == (true, "mute") && MicWish(0, 0) == (false, "mute"));
Check("mic: the explicit form wins over a bad legacy value", MicWish(0, 9) == (false, "mute"));

// ---- lights: off means off
Check("lights: REFUSED brightness on a room that is all off", LightsRefusal(null, true, new[] { false, false }) == "The lights are off");
Check("lights: REFUSED colour/white/scene on a single light that is off", LightsRefusal(null, true, new[] { false }) == "The lights are off");
Check("lights: REFUSED an adjustment when no light answers (nothing known to be on)", LightsRefusal(null, true, Array.Empty<bool>()) == "The lights are off");
Check("lights: adjustment with one light on -> goes ahead (on the lit ones)", LightsRefusal(null, true, new[] { false, true }) is null);
Check("lights: adjustment on a lit single light -> goes ahead", LightsRefusal(null, true, new[] { true }) is null);
Check("lights: explicit on -> always allowed (all off)", LightsRefusal(true, false, new[] { false, false }) is null);
Check("lights: explicit on with a setting -> allowed", LightsRefusal(true, true, new[] { false }) is null);
Check("lights: explicit off -> allowed", LightsRefusal(false, false, new[] { true }) is null);
Check("lights: REFUSED off and adjust at once", LightsRefusal(false, true, new[] { true }) is not null);

// ---- music art
Check("artv: stable, 8 hex digits", ArtVersion("https://lh3.googleusercontent.com/a=w120") == ArtVersion("https://lh3.googleusercontent.com/a=w120") && ArtVersion("https://x/a").Length == 8);
Check("artv: a changed picture changes it", ArtVersion("https://lh3.googleusercontent.com/a=w120") != ArtVersion("https://lh3.googleusercontent.com/b=w120"));
Check("artv: no art -> \"\"", ArtVersion("") == "" && ArtVersion(null) == "");
{
    // pictures (BGRA) built row by row: f(x, y) -> (r, g, b)
    byte[] Pic(int w, int h, Func<int, int, (int r, int g, int b)> f) { var a = new byte[w * h * 4]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { var (r, g, b) = f(x, y); int i = (y * w + x) * 4; a[i] = (byte)b; a[i + 1] = (byte)g; a[i + 2] = (byte)r; a[i + 3] = 255; } return a; }
    const int PW = 160, H = 120;
    // a 16:9 video in a 4:3 thumbnail: bars of 15 rows top and bottom, a bright picture between
    var letter = Pic(PW, H, (x, y) => y < 15 || y >= H - 15 ? (2, 2, 2) : (90 + x % 60, 120, 160));
    Check("letterbox: real bars around a bright picture -> trimmed", Letterbox(letter, PW, H) == (15, 15));
    // regression case: a uniformly dark square cover with a dim shape (the old rule cut a quarter off each end)
    var dark = Pic(H, H, (x, y) => (x - 60) * (x - 60) + (y - 60) * (y - 60) < 36 * 36 ? (28, 34, 64) : (4, 6, 18));
    Check("letterbox: REFUSED a dark square cover with a dim shape", Letterbox(dark, H, H) == (0, 0));
    var allDark = Pic(H, H, (_, _) => (5, 5, 8));
    Check("letterbox: REFUSED an all-dark picture", Letterbox(allDark, H, H) == (0, 0));
    var uneven = Pic(PW, H, (x, y) => y < 8 || y >= H - 22 ? (2, 2, 2) : (150, 150, 150));
    Check("letterbox: REFUSED bars of very different height (8 vs 22 rows)", Letterbox(uneven, PW, H) == (0, 0));
    var stars = Pic(PW, H, (x, y) => y < 15 || y >= H - 15 ? (x % 16 == 0 ? (200, 200, 200) : (3, 3, 3)) : (150, 150, 150));
    Check("letterbox: REFUSED dark bands that are not uniform (stars in a night sky)", Letterbox(stars, PW, H) == (0, 0));
    var dimMid = Pic(PW, H, (x, y) => y < 15 || y >= H - 15 ? (2, 2, 2) : (30, 30, 30));
    Check("letterbox: REFUSED when the middle is itself dark (luminance under 40)", Letterbox(dimMid, PW, H) == (0, 0));
    var thin = Pic(PW, H, (x, y) => y < 3 || y >= H - 3 ? (2, 2, 2) : (150, 150, 150));
    Check("letterbox: REFUSED a thin dark edge (under 1/20 of the height)", Letterbox(thin, PW, H) == (0, 0));
    var similar = Pic(PW, H, (x, y) => y < 14 || y >= H - 16 ? (1, 1, 1) : (150, 150, 150));
    Check("letterbox: bars within 25 % of each other -> trimmed", Letterbox(similar, PW, H) == (14, 16));
    Check("letterbox: REFUSED too few pixels for the size", Letterbox(new byte[16], PW, H) == (0, 0));
}

// ---- allowance refresh target
Check("refresh tool: codex -> codex", RefreshTool("codex") == "codex");
Check("refresh tool: claude, or absent (older page) -> claude", RefreshTool("claude") == "claude" && RefreshTool(null) == "claude" && RefreshTool("") == "claude");
Check("refresh tool: REFUSED anything else", RefreshTool("chatgpt") is null && RefreshTool("Codex") is null);

// ---- tint
byte[] Img(int n, Func<int, (int r, int g, int b)> px) { var a = new byte[n * 4]; for (int i = 0; i < n; i++) { var (r, g, b) = px(i); a[i * 4] = (byte)b; a[i * 4 + 1] = (byte)g; a[i * 4 + 2] = (byte)r; a[i * 4 + 3] = 255; } return a; }
(double h, double s, double v) HsvOf(string hex) { int r = Convert.ToInt32(hex[1..3], 16), g = Convert.ToInt32(hex[3..5], 16), b = Convert.ToInt32(hex[5..7], 16); return Hsv(r / 255.0, g / 255.0, b / 255.0); }
var red = Tint(Img(576, _ => (220, 30, 40)));
Check($"tint: red art -> dark red ({red})", HsvOf(red) is var a1 && (a1.h < 15 || a1.h > 345) && a1.v <= 0.32 && a1.s <= 0.56);
var blueOnWhite = Tint(Img(576, i => i % 4 == 0 ? (30, 60, 230) : (250, 250, 250)));
Check($"tint: white art with a blue quarter -> blue, not grey ({blueOnWhite})", HsvOf(blueOnWhite) is var a2 && a2.h > 200 && a2.h < 250 && a2.s > 0.3);
var grey = Tint(Img(576, i => (i % 255, i % 255, i % 255)));
Check($"tint: greyscale art -> neutral ({grey})", HsvOf(grey).s < 0.05 && HsvOf(grey).v < 0.25);
var mostly = Tint(Img(576, i => i % 10 < 7 ? (40, 180, 60) : (230, 200, 30)));
Check($"tint: dominant hue wins (70 % green over 30 % yellow) ({mostly})", HsvOf(mostly).h is > 100 and < 160);
var redWrap = Tint(Img(576, i => i % 2 == 0 ? (230, 20, 35) : (230, 35, 20)));
Check($"tint: reds on both sides of 0° stay red ({redWrap})", HsvOf(redWrap).h is < 15 or > 345);
Check("tint: no pixels -> \"\"", Tint(ReadOnlySpan<byte>.Empty) == "");
Check("tint: always dark enough for white text", new[] { red, blueOnWhite, grey, mostly, Tint(Img(64, _ => (255, 255, 0))) }.All(h => HsvOf(h).v <= 0.31));

// ---- freshness (audit 2026-11-16)
Check("lights: polled every 1.5 s while an iPad is connected, 5 s otherwise", LightsPollEvery(true) == TimeSpan.FromSeconds(1.5) && LightsPollEvery(false) == TimeSpan.FromSeconds(5));
Check("lights: an answer resets the missed count; a silent poll adds one", BulbMissed(5, true) == 0 && BulbMissed(0, false) == 1 && BulbMissed(1, false) == 2);
Check("lights: one missed poll is still answering", BulbAnswering(1, 2));
Check("lights: REFUSED answering after two missed polls in a row (not 30 s)", !BulbAnswering(BulbMissed(BulbMissed(0, false), false), 3));
Check("lights: REFUSED answering on a reading 30 s old even with no missed poll counted", !BulbAnswering(0, 31));
{
    var devs = new List<(string, int, bool)> { ("Example BT", 40, false), ("Example Buds", 80, true) };
    Check("battery: the connected device the output names", BatteryFor("Headphones (Example Buds)", devs) == 80);
    Check("battery: REFUSED a paired but disconnected device's old level", BatteryFor("Headphones (Example BT)", devs) is null);
    Check("battery: an output no device names has none", BatteryFor("Speakers (Realtek(R) Audio)", devs) is null);
    Check("battery: REFUSED an empty device name matching everything", BatteryFor("Speakers", new List<(string, int, bool)> { ("", 50, true) }) is null);
}
{
    var na = new DateTime(2026, 11, 16, 12, 0, 0); var old = na.AddMinutes(-5);
    Check("needs: registry 'waiting' -> still needs, whatever the transcript", NeedsResolved("waiting", na.AddSeconds(10), na, na.AddSeconds(30), na.AddSeconds(40)) is null);
    Check("needs: answered (registry busy after the needs moment) -> working", NeedsResolved("busy", na.AddSeconds(8), na, old, na.AddSeconds(10)) == "working");
    Check("needs: dismissed with Esc (registry idle after the needs moment) -> idle", NeedsResolved("idle", na.AddSeconds(8), na, old, na.AddSeconds(10)) == "idle");
    Check("needs: REFUSED clearing in the first 3 s (registry may not have said 'waiting' yet)", NeedsResolved("busy", na.AddSeconds(1), na, old, na.AddSeconds(2)) is null);
    Check("needs: REFUSED clearing on a registry status from before the question", NeedsResolved("busy", old, na, old, na.AddSeconds(30)) is null);
    Check("needs: idle_prompt (registry idle since before) stays needs", NeedsResolved("idle", na.AddSeconds(-60), na, na.AddSeconds(-61), na.AddSeconds(30)) is null);
    Check("needs: transcript written after the needs moment -> working", NeedsResolved(null, DateTime.MinValue, na, na.AddSeconds(5), na.AddSeconds(6)) == "working");
    Check("needs: REFUSED clearing on a transcript write at the needs moment (the question itself)", NeedsResolved(null, DateTime.MinValue, na, na.AddSeconds(1), na.AddSeconds(20)) is null);
}

// ---- ChatGPT report ordering and closed-tab reconciliation
Check("chatgpt seq: first report for a tab accepted", ChatReportFresh(null, 100));
Check("chatgpt seq: newer report accepted", ChatReportFresh(100, 101));
Check("chatgpt seq: REFUSED stale retry ('working', seq 100) after the newer 'finished' (seq 101) was accepted", !ChatReportFresh(101, 100));
Check("chatgpt seq: REFUSED the same report twice", !ChatReportFresh(101, 101));
Check("chatgpt seq: REFUSED a stale 'working' retry after the tab's 'gone' (its seq is kept after the card goes)", !ChatReportFresh(205, 204));
Check("chatgpt seq: an extension without seq (1.4.0) still accepted", ChatReportFresh(101, 0));
{
    var cards = new Dictionary<long, long> { [11] = 50, [12] = 60, [13] = 900 };
    Check("chatgpt inventory: REFUSED ghost card (tab 11 absent from the inventory) -> dropped", ChatGhosts(cards, new long[] { 12 }, 500).SequenceEqual(new long[] { 11 }));
    Check("chatgpt inventory: a card reported after the inventory was taken is kept (tab opened since)", !ChatGhosts(cards, new long[] { 12 }, 500).Contains(13));
    Check("chatgpt inventory: a card whose tab is listed is kept", !ChatGhosts(cards, new long[] { 11, 12 }, 500).Any());
    Check("chatgpt inventory: empty inventory drops every earlier card", ChatGhosts(cards, Array.Empty<long>(), 1000).SequenceEqual(new long[] { 11, 12, 13 }));
}

// ---- Codex session files (latency investigation 2026-11-17): the last task marker, wherever it is in the file
{
    string Rec(string at, string type) => "{\"timestamp\":\"" + at + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + type + "\",\"x\":1}}\n";
    string Big(string at, int kb) => "{\"timestamp\":\"" + at + "\",\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"t\":\"" + new string('a', kb * 1024) + "\"}}\n";
    MemoryStream Ms(string s) => new(System.Text.Encoding.UTF8.GetBytes(s));
    DateTime L(string at) => DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture).LocalDateTime;
    // A real sequence: a task started, then megabytes were written; the agent restarted four minutes later.
    var running = Rec("2026-11-16T18:36:30.671Z", "task_started") + Big("2026-11-16T18:37:00.000Z", 3000) + Rec("2026-11-16T18:40:00.000Z", "token_count");
    var ms = Ms(running);
    var f = CodexScan(ms, 0, ms.Length);
    Check("codex: task_started 3 MB back -> Started (the old 256 KB tail said 'unknown', so the task was never shown)", f.Mark == CodexMark.Started);
    Check("codex: the start is timed by Codex's own record", f.MarkAt == L("2026-11-16T18:36:30.671Z"));
    Check("codex: last record time = Codex's last write (the file's modified time is not kept current)", f.LastAt == L("2026-11-16T18:40:00.000Z"));
    var old256 = System.Text.Encoding.UTF8.GetString(ms.ToArray()[^(256 * 1024)..]);
    Check("codex: known-bad: the old fixed tail sees no marker at all", !old256.Contains("task_started") && !old256.Contains("task_complete"));
    var ended = Ms(running + Rec("2026-11-16T19:01:09.518Z", "task_complete"));
    var e = CodexScan(ended, 0, ended.Length);
    Check("codex: task_complete after it -> Ended at its record time", e.Mark == CodexMark.Ended && e.MarkAt == L("2026-11-16T19:01:09.518Z"));
    var ab = Ms(Rec("2026-11-16T10:00:00Z", "task_started") + Rec("2026-11-16T10:00:05Z", "turn_aborted"));
    Check("codex: turn_aborted (an interrupted task) ends it (was ignored: 'working' stayed)", CodexScan(ab, 0, ab.Length).Mark == CodexMark.Ended);
    var again = Ms(Rec("2026-11-16T10:00:00Z", "task_complete") + Rec("2026-11-16T10:01:00Z", "task_started"));
    Check("codex: a new task after a finished one -> Started", CodexScan(again, 0, again.Length).Mark == CodexMark.Started);
    var none = Ms(Big("2026-11-16T10:00:00Z", 10));
    var nf = CodexScan(none, 0, none.Length);
    Check("codex: no marker -> None (what was known stands)", nf.Mark == CodexMark.None && CodexNext(true, null, nf.Mark, nf.MarkAt) == (true, (DateTime?)null));
    // Appended bytes only: the marker written since the last read is found; older ones before `from` are not re-read.
    var inc = Ms(Rec("2026-11-16T10:00:00Z", "task_complete") + Rec("2026-11-16T10:05:00Z", "task_started"));
    long firstLen = System.Text.Encoding.UTF8.GetByteCount(Rec("2026-11-16T10:00:00Z", "task_complete"));
    Check("codex: incremental read sees only the newly appended start", CodexScan(inc, firstLen - 64, inc.Length).Mark == CodexMark.Started);
    // A marker split by a chunk edge (small chunks to force it) is still found.
    var split = Ms(Big("2026-11-16T10:00:00Z", 1) + Rec("2026-11-16T10:00:01Z", "task_started") + Big("2026-11-16T10:00:02Z", 1));
    bool allFound = true;
    for (int c = 100; c < 140; c++) allFound &= CodexScan(split, 0, split.Length, c).Mark == CodexMark.Started;
    Check("codex: a marker split across chunk edges is found for every chunk size", allFound);
    // A partly written last record: its time is skipped, the previous record's is used.
    var partial = Ms(Rec("2026-11-16T10:00:00Z", "task_started") + "{\"timestamp\":\"2026-11-1");
    Check("codex: partly written last record -> the previous record's time", CodexScan(partial, 0, partial.Length).LastAt == L("2026-11-16T10:00:00Z"));
    var t = new DateTime(2026, 11, 17, 0, 31, 9);
    Check("codex: start -> working, earlier finish kept", CodexNext(false, t.AddHours(-1), CodexMark.Started, t) == (true, t.AddHours(-1)));
    Check("codex: end -> not working, done at Codex's time", CodexNext(true, null, CodexMark.Ended, t) == (false, t));
    Check("codex: first sight, written 5 min ago -> read it in full", CodexWorthScanning(t.AddMinutes(-5), t));
    Check("codex: first sight, untouched for 2 hours -> only its end is remembered", !CodexWorthScanning(t.AddHours(-2), t));
    Check("codex: first sight, time unreadable -> read it", CodexWorthScanning(default, t));
}

Console.WriteLine($"{passes} passed, {fails} failed");
return fails == 0 ? 0 : 1;
