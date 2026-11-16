// Sidekick agent — PROBE STAGE.
// Proves one thing: the real Windows media session shown on, and controlled from, the real iPad.
// Listens on loopback only. The iPad reaches it through an SSH reverse tunnel opened from the PC,
// so nothing is exposed on the LAN and no firewall rule is needed.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

const int Port = 5757;
// Find wwwroot whether started by `dotnet run` (cwd = src/agent) or as the built exe from anywhere (sign-in autostart).
var contentRoot = Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"))
    ? Directory.GetCurrentDirectory() : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = contentRoot });
builder.WebHost.UseUrls($"http://127.0.0.1:{Port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
app.UseWebSockets();

var logDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "probe-log");
Directory.CreateDirectory(logDir);
// Nothing Sidekick writes is kept for ever: its own logs 14 days, the usage log 45 days. Checked at start and then
// once a day (the agent can run for weeks without a restart).
void Prune()
{
    try
    {
        foreach (var f in Directory.GetFiles(logDir, "*.log").Concat(Directory.GetFiles(logDir, "reports*.jsonl"))) if ((DateTime.Now - File.GetLastWriteTime(f)).TotalDays > 14) File.Delete(f);
        var usageDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidekick", "usage");
        if (Directory.Exists(usageDir)) foreach (var f in Directory.GetFiles(usageDir, "usage-*.jsonl")) if ((DateTime.Now - File.GetLastWriteTime(f)).TotalDays > 45) File.Delete(f);
    }
    catch { }
}
Prune();
_ = Task.Run(async () => { while (true) { await Task.Delay(TimeSpan.FromHours(24)); Prune(); } });
var logLock = new object();
void Log(string s)
{
    var line = $"{DateTime.Now:HH:mm:ss.fff} {s}";
    Console.WriteLine(line);
    lock (logLock) { try { File.AppendAllText(Path.Combine(logDir, $"agent-{DateTime.Now:yyyy-MM-dd}.log"), line + "\n"); } catch { } }
}

var clients = new ConcurrentDictionary<WebSocket, SemaphoreSlim>();
var lanes = new ConcurrentDictionary<string, SemaphoreSlim>();        // action lanes (see Lane)
int playSeq = 0;                                                     // the latest music choice (an earlier one is superseded)
var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
var gate = new SemaphoreSlim(1, 1);
var hooked = new Dictionary<string, Session>();   // sessions we listen to, by app id
string? sticky = null;                            // app id of the session Sidekick is controlling
string mediaJson = "";
DateTime mediaFakeUntil = DateTime.MinValue;                   // picture-only: a made-up media line is showing (see /debug/media)
var mediaTitles = new ConcurrentDictionary<string, string>();   // the title each session carries now, by app id (read in Refresh, used by Pick)
// What the buttons are must not change during a track change: YouTube Music briefly reports next / previous as not
// available while it switches ("previous" collapsed the three buttons to one pause for a moment).
string capsApp = ""; bool capsNext = false, capsPrev = false, capsToggle = false; DateTime capsAt = DateTime.MinValue;
int lastWakeRc = 0;
Action? wakeIpad = null;     // set by the link supervisor: unlock the iPad and bring Sidekick to the front
bool forceRest = false;      // test switch, see /debug/rest

// A client that does not take a message within 3 s is stalled (an iPad whose Wi-Fi went away without closing the
// connection): it is closed, and reconnects by itself. Nothing else waits on it.
async Task Send(WebSocket ws, string text)
{
    if (!clients.TryGetValue(ws, out var l)) return;
    if (!await l.WaitAsync(3000)) { Drop(ws, "a send waited 3 s for the previous one"); return; }
    try
    {
        using var cts = new CancellationTokenSource(3000);
        if (ws.State == WebSocketState.Open) await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cts.Token);
    }
    catch (OperationCanceledException) { Drop(ws, "a send took over 3 s"); }
    catch { }
    finally { l.Release(); }
}
void Drop(WebSocket ws, string why)
{
    if (!clients.TryRemove(ws, out _)) return;
    Log("client closed: " + why);
    try { ws.Abort(); } catch { }
}

Status? StatusOf(Session s) { try { return s.GetPlaybackInfo()?.PlaybackStatus; } catch { return null; } }
async Task<string> TitleOf(Session s) { try { return (await s.TryGetMediaPropertiesAsync())?.Title ?? ""; } catch { return ""; } }

// Which session the controls act on. Windows' own "current session" is NOT used as the answer:
// observed 2026-11-11: taps were sent to a paused YouTube tab in another Edge profile, which accepted
// them ("ok") and did nothing, while YouTube Music was what the owner meant.
// Rule: the session we are already controlling if it still exists; if something else is the only thing
// playing, that; Windows' current session only when we have nothing better.
DateTime stickySeen = DateTime.MinValue;
bool holding = false;      // the session being controlled vanished a moment ago: say and do nothing until it is back or 2.5 s pass
Session? Pick(IReadOnlyList<Session> all)
{
    holding = false;
    Session? mine = null, playing = null;
    foreach (var s in all)
    {
        var st = StatusOf(s);
        var isPlaying = st == Status.Playing;
        if (s.SourceAppUserModelId == sticky && st is not null && st != Status.Closed) { mine = s; stickySeen = DateTime.UtcNow; if (isPlaying) return s; }
        else if (isPlaying && s.SourceAppUserModelId != sticky) playing ??= s;
    }
    // YouTube Music's session reports Closed and drops out of the list for up to half a second on every track change.
    // Falling back to another session in that gap showed the wrong title for a moment and could send a tap to the
    // wrong tab (seen twice). Hold instead.
    if (mine is null && sticky is not null && (DateTime.UtcNow - stickySeen).TotalMilliseconds < 2500) { holding = true; return null; }
    if (playing is not null) { sticky = playing.SourceAppUserModelId; stickySeen = DateTime.UtcNow; return playing; }
    // Nothing is playing. If the owner has just brought a player to the front (YouTube Music, say), that is what the
    // controls should mean, not whatever was paused somewhere else.
    var hint = Desk.FrontPlayerHint();
    if (hint is not null)
        foreach (var s in all)
            if (s.SourceAppUserModelId.Contains(hint, StringComparison.OrdinalIgnoreCase)) { sticky = s.SourceAppUserModelId; stickySeen = DateTime.UtcNow; return s; }
    // The player is in front and has no session yet (never played): the controls mean IT, not something paused in
    // another tab. Returning nothing here lets "Ready to play" show and Play press the player's own key.
    if (hint is not null) return null;
    // The same rule for an ordinary tab or window: if the piece of media a session carries is tied to the tab (or window)
    // now in front, that is what he means. Windows knows a tab's player only once it has loaded media; before that,
    // nothing here claims anything.
    foreach (var s in all)
        if (mediaTitles.TryGetValue(s.SourceAppUserModelId, out var mt) && Desk.MediaPlace(mt, s.SourceAppUserModelId) is { Front: true })
        { if (sticky != s.SourceAppUserModelId) Log("MEDIA the player in the tab or window in front is now the one controlled"); sticky = s.SourceAppUserModelId; stickySeen = DateTime.UtcNow; return s; }
    if (mine is not null) return mine;
    Session? cur = null; try { cur = mgr.GetCurrentSession(); } catch { }
    if (cur is not null) { sticky = cur.SourceAppUserModelId; stickySeen = DateTime.UtcNow; }
    return cur;
}

// The message as sent: with the PC's clock at this moment, so the iPad can place "updated at" on its own clock.
string MediaOut() => mediaJson.Length > 2 ? mediaJson[..^1] + ",\"srv\":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "}" : mediaJson;
// Cover art, as the player hands it to Windows. Kept in memory for the piece showing now; never written anywhere.
// Windows can announce a new title while its thumbnail is still the previous song's, and correct the thumbnail a moment
// later under the same title. So the picture is known by its bytes, never by the title it arrived with: every media event
// reads the thumbnail again (a few KB) and a different picture gets a new version, whatever the title says.
static async Task<byte[]?> ReadThumb(Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
{
    if (thumb is null) return null;
    try
    {
        using var st = await thumb.OpenReadAsync();
        if (st.Size is < 200 or > 3_000_000) return null;
        var buf = new byte[st.Size]; using var rd = st.AsStreamForRead(); int n = 0, r;
        while (n < buf.Length && (r = await rd.ReadAsync(buf.AsMemory(n))) > 0) n += r;
        return n == buf.Length ? buf : null;
    }
    catch { return null; }
}
static ulong BytesHash(byte[] b) { ulong h = 14695981039346656037; foreach (var x in b) { h ^= x; h *= 1099511628211; } return h ^ (ulong)b.Length; }
// A new title that arrives with exactly the previous song's picture is not believed at once (it is usually the old
// thumbnail, corrected a moment later): no picture is given, and the session is read again in 1.5 s. If the picture is
// still the same then, it is this song's too (another song from the same album) and is shown.
string artKey = ""; byte[]? artBytes = null; string artType = "image/jpeg"; int artV = 0, artCount = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 100000) * 1000; ulong artHash = 0, artPrevHash = 0; string artDoubt = ""; DateTime artDoubtAt = DateTime.MinValue, ytmArtDoubtAt = DateTime.MinValue;   // versions differ per run: a page that outlives a restart never mistakes a new picture for one it holds
async Task<int> Art(string key, Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
{
    bool sameTitle = key == artKey;
    if (!sameTitle) { if (artHash != 0) artPrevHash = artHash; artKey = key; artBytes = null; artV = 0; artHash = 0; }
    var buf = await ReadThumb(thumb);
    if (buf is null) return artV;
    var h = BytesHash(buf);
    if (artBytes is not null && h == artHash) return artV;
    if (artBytes is null && h == artPrevHash && (artDoubt != key || (DateTime.UtcNow - artDoubtAt).TotalMilliseconds < 1400)) { if (artDoubt == key) return 0; artDoubt = key; artDoubtAt = DateTime.UtcNow; Log("MEDIA new title came with the previous song's picture: held back, looking again"); _ = Task.Delay(1500).ContinueWith(_ => Refresh()); return 0; }
    if (sameTitle && artBytes is not null) Log("MEDIA art changed after the title (the late picture is shown)");
    artDoubt = ""; artBytes = buf; artHash = h; artType = buf.Length > 4 && buf[0] == 0x89 && buf[1] == 0x50 ? "image/png" : "image/jpeg"; artV = ++artCount;
    return artV;
}
app.MapGet("/media/art", (int? v) => artBytes is { } b && (v is null || v == artV) ? Results.Bytes(b, artType) : Results.NotFound());
// YouTube Music's own thumbnail as Windows holds it (the Music page's art when the extension has not sent a sharper one).
// Known by its bytes, as above.
bool aptLogged = false;
string ytmArtKey = ""; byte[]? ytmArtBytes = null; int ytmArtV = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 100000) * 1000; ulong ytmArtHash = 0; string ytmArtDoubt = "";
async Task<int> YtmArt(string key, Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
{
    var buf = await ReadThumb(thumb);
    if (buf is null) return key == ytmArtKey ? ytmArtV : 0;
    var h = BytesHash(buf);
    if (h == ytmArtHash && ytmArtBytes is not null)
    {
        // the previous song's picture under a new title: held back once, as above
        if (key != ytmArtKey && (ytmArtDoubt != key || (DateTime.UtcNow - ytmArtDoubtAt).TotalMilliseconds < 1400)) { if (ytmArtDoubt == key) return 0; ytmArtDoubt = key; ytmArtDoubtAt = DateTime.UtcNow; Log("MEDIA YouTube Music: new title came with the previous song's picture: held back, looking again"); _ = Task.Delay(1500).ContinueWith(_ => Refresh()); return 0; }
        ytmArtKey = key; return ytmArtV;
    }
    var jpg = await MusicLink.Jpeg(buf, 480);
    if (jpg is null) return 0;
    if (key == ytmArtKey && ytmArtBytes is not null) Log("MEDIA YouTube Music art changed after the title (the late picture is shown)");
    ytmArtDoubt = ""; ytmArtKey = key; ytmArtHash = h; ytmArtBytes = jpg; return ++ytmArtV;
}
app.MapGet("/media/ytm-art", (int? v) => ytmArtBytes is { } b && (v is null || v == ytmArtV) ? Results.Bytes(b, "image/jpeg") : Results.NotFound());
// The art's own colour, darkened and muted so text stays readable on it: the average of its more colourful pixels.
int accentFor = -1; string accent = "", tint = ""; bool artWide = false;   // artWide: the art is a video frame (wider than tall)
int ytmTintFor = -1; string ytmTint = "";
// The ambient canvas colour for a picture: its dominant hue, darkened (Logic.Tint). "" when it cannot be read.
async Task<string> TintOf(byte[] img)
{
    try
    {
        using var src = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await src.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(img)); src.Seek(0);
        var dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(src);
        var px = await dec.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
            new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = 32, ScaledHeight = 32 }, Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        return Logic.Tint(px.DetachPixelData());
    }
    catch { return ""; }
}
async Task<string> Accent(byte[] img)
{
    try
    {
        using var src = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await src.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(img)); src.Seek(0);
        var dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(src);
        artWide = dec.PixelWidth > dec.PixelHeight * 1.2;
        var px = await dec.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
            new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = 24, ScaledHeight = 24 }, Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        var b = px.DetachPixelData(); double r = 0, g = 0, bl = 0, w = 0;
        for (int i = 0; i + 2 < b.Length; i += 4)
        {
            int B = b[i], G = b[i + 1], R = b[i + 2]; int mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B));
            double sat = mx == 0 ? 0 : (mx - mn) / (double)mx, weight = 0.15 + sat * (mx / 255.0);
            r += R * weight; g += G * weight; bl += B * weight; w += weight;
        }
        if (w == 0) return "";
        // Scale so the brightest channel sits at about 30 % (a dark, coloured field).
        double R2 = r / w, G2 = g / w, B2 = bl / w, k = 78 / Math.Max(1, Math.Max(R2, Math.Max(G2, B2)));
        return $"#{(int)Math.Min(255, R2 * k):x2}{(int)Math.Min(255, G2 * k):x2}{(int)Math.Min(255, B2 * k):x2}";
    }
    catch { return ""; }
}

Action? mediaMoved = null;      // set with the map below: playing / paused / a session came or went changes the Desk's sound dots
async Task Refresh()
{
    await gate.WaitAsync();
    try
    {
        var all = mgr.GetSessions();
        var ids = all.Select(s => s.SourceAppUserModelId).ToHashSet();
        foreach (var gone in hooked.Keys.Where(k => !ids.Contains(k)).ToList()) hooked.Remove(gone);
        foreach (var s in all)
            if (hooked.TryAdd(s.SourceAppUserModelId, s))
            {
                s.MediaPropertiesChanged += (_, _) => _ = Refresh();
                s.PlaybackInfoChanged += (_, _) => { _ = Refresh(); mediaMoved?.Invoke(); };
            }

        foreach (var gone in mediaTitles.Keys.Where(k => !ids.Contains(k)).ToList()) mediaTitles.TryRemove(gone, out _);
        foreach (var s in all) { var st0 = Desk.Clean(await TitleOf(s)); if (st0 != "") mediaTitles[s.SourceAppUserModelId] = st0; }
        // YouTube Music on its own, for the Music page: its session whatever else Windows would pick.
        object? ytmNow = null;
        var ys = all.FirstOrDefault(x => x.SourceAppUserModelId.Contains("music.youtube", StringComparison.OrdinalIgnoreCase));
        if (ys is not null)
        {
            try
            {
                var yp = await ys.TryGetMediaPropertiesAsync(); var yc = ys.GetPlaybackInfo()?.Controls; var ytl = ys.GetTimelineProperties();
                double ydur = (ytl.EndTime - ytl.StartTime).TotalSeconds, ypos = (ytl.Position - ytl.StartTime).TotalSeconds;
                var yart = await YtmArt(Desk.Clean(yp?.Title ?? ""), yp?.Thumbnail);
                if (yart > 0 && ytmArtV != ytmTintFor) { ytmTintFor = ytmArtV; ytmTint = ytmArtBytes is { } yb ? await TintOf(yb) : ""; }
                ytmNow = new
                {
                    title = Desk.Clean(yp?.Title ?? ""), artist = Desk.Clean(yp?.Artist ?? ""), playing = StatusOf(ys) == Status.Playing,
                    canToggle = yc is not null && (yc.IsPlayEnabled || yc.IsPauseEnabled || yc.IsPlayPauseToggleEnabled), canNext = yc?.IsNextEnabled ?? false, canPrev = yc?.IsPreviousEnabled ?? false,
                    dur = Math.Round(ydur), pos = Math.Round(ypos), upd = ytl.LastUpdatedTime.Year > 2000 ? ytl.LastUpdatedTime.ToUnixTimeMilliseconds() : 0,
                    art = yart, tint = yart > 0 ? ytmTint : "",
                };
            }
            catch { }
        }
        var t = Pick(all);
        if (holding) { _ = Task.Delay(700).ContinueWith(_ => Refresh()); return; }     // keep showing what was there; look again shortly
        string json;
        // A player in front that has not played anything yet has no media session. Offer the one thing that makes sense: play.
        // (A paused track, by contrast, stays in the console for as long as its player's session exists.)
        if (t is null && Desk.FrontPlayerHint() is { } fh)
            json = JsonSerializer.Serialize(new { type = "media", present = true, title = Desk.PlayerName(fh), artist = "Ready to play", playing = false, canToggle = true, canNext = false, canPrev = false, music = true, app = "front-player" });
        else if (t is null) json = "{\"type\":\"media\",\"present\":false}";
        else
        {
            string title = "", artist = ""; int art = 0;
            // The art reads above (thumbnail streams, re-encoding) can resume this method on an STA thread, from which the
            // session objects can no longer be called (COMException 0x8001010E, wrong thread): the title came back empty and
            // the page showed "Untitled" (since art was read on every event, 16 Nov). Back to an MTA pool thread first.
            var aptBefore = Thread.CurrentThread.GetApartmentState();
            if (aptBefore != ApartmentState.MTA) await Task.Run(() => { });
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA) await Task.Yield();
            if (aptBefore != ApartmentState.MTA && !aptLogged) { aptLogged = true; Log($"MEDIA resumed on a {aptBefore} thread after the art reads; moved to {Thread.CurrentThread.GetApartmentState()}"); }
            try
            {
                var p = await t.TryGetMediaPropertiesAsync(); title = Desk.Clean(p?.Title ?? ""); artist = Desk.Clean(p?.Artist ?? "");
                art = await Art(t.SourceAppUserModelId + "|" + title, p?.Thumbnail);
                if (art != accentFor) { accentFor = art; accent = artBytes is { } ab ? await Accent(ab) : ""; tint = artBytes is { } tb ? await TintOf(tb) : ""; }
            }
            catch (Exception e) { Log("MEDIA could not read the playing piece: " + e.GetType().Name + " 0x" + e.HResult.ToString("X8") + " at " + (e.StackTrace ?? "").Split((char)10).FirstOrDefault()?.Trim() + " | title read: " + (title != "")); }
            var c = t.GetPlaybackInfo()?.Controls;
            // Where it is in the piece, as the player last reported it. The iPad moves it on by itself while playing.
            double dur = 0, pos = 0; long upd = 0;
            try { var tl = t.GetTimelineProperties(); dur = (tl.EndTime - tl.StartTime).TotalSeconds; pos = (tl.Position - tl.StartTime).TotalSeconds; upd = tl.LastUpdatedTime.Year > 2000 ? tl.LastUpdatedTime.ToUnixTimeMilliseconds() : 0; } catch { }
            bool canSeek = c?.IsPlaybackPositionEnabled == true && dur > 5;
            bool canToggle = c is not null && (c.IsPlayEnabled || c.IsPauseEnabled || c.IsPlayPauseToggleEnabled), canNext = c?.IsNextEnabled ?? false, canPrev = c?.IsPreviousEnabled ?? false;
            // During a change-over of the same player (it reports fewer controls than a moment ago), keep showing the
            // controls it had for up to 2.5 s. A real change that lasts longer is shown.
            var appId = t.SourceAppUserModelId;
            bool fewer = appId == capsApp && ((capsNext && !canNext) || (capsPrev && !canPrev) || (capsToggle && !canToggle));
            if (fewer && (DateTime.UtcNow - capsAt).TotalMilliseconds < 2500)
            {
                if (canNext != capsNext || canPrev != capsPrev) Log("MEDIA the player reported fewer controls during a change: the ones it had are kept for up to 2.5 s");
                canNext |= capsNext; canPrev |= capsPrev; canToggle |= capsToggle;
                _ = Task.Delay(2600).ContinueWith(_ => Refresh());
            }
            else { capsApp = appId; capsNext = canNext; capsPrev = canPrev; capsToggle = canToggle; capsAt = DateTime.UtcNow; }
            var place = Desk.MediaPlace(title, appId);
            // Previous / next belong to music. Known from the player's own name, or from the tab or window it was tied to.
            bool music = System.Text.RegularExpressions.Regex.IsMatch(appId, "music|spotify|tidal|deezer|zune", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                || (place?.Title is { } pt && (pt.EndsWith("YouTube Music", StringComparison.Ordinal) || pt.EndsWith("Spotify", StringComparison.Ordinal)));
            json = JsonSerializer.Serialize(new
            {
                type = "media", present = true, title, artist,
                playing = StatusOf(t) == Status.Playing,
                canToggle, canNext, canPrev,
                canSeek, music, art, accent = art > 0 ? accent : "", tint = art > 0 ? tint : "", wide = art > 0 && artWide, dur = Math.Round(dur), pos = Math.Round(pos), upd,
                ytm = ytmNow,
                app = appId,
                where = place is null ? null : new { win = place.Win, tab = place.Tab, th = place.Th, here = place.Here, front = place.Front, desk = place.Desk },
            });
        }
        if (json == mediaJson || DateTime.UtcNow < mediaFakeUntil) return;
        mediaJson = json;
        foreach (var ws in clients.Keys) _ = Send(ws, MediaOut());
    }
    catch (Exception e) { Log("refresh error: " + e.Message); }
    finally { gate.Release(); }
}
mgr.CurrentSessionChanged += (_, _) => _ = Refresh();
mgr.SessionsChanged += (_, _) => { _ = Refresh(); mediaMoved?.Invoke(); };
await Refresh();

// Every media session Windows knows about, as Windows reports it (diagnostics).
async Task<string> Snapshot()
{
    var sb = new StringBuilder();
    string? curId = null; try { curId = mgr.GetCurrentSession()?.SourceAppUserModelId; } catch { }
    foreach (var s in mgr.GetSessions())
    {
        var c = s.GetPlaybackInfo()?.Controls;
        sb.Append($"\n    [{(s.SourceAppUserModelId == curId ? "WIN-CURRENT" : "           ")}]{(s.SourceAppUserModelId == sticky ? "[SIDEKICK-TARGET]" : "                 ")} {s.SourceAppUserModelId} | {StatusOf(s)} | play={c?.IsPlayEnabled} pause={c?.IsPauseEnabled} next={c?.IsNextEnabled} seek={c?.IsPlaybackPositionEnabled} | title {(await TitleOf(s)).Length} chars");
    }
    return sb.Length == 0 ? "\n    (no sessions)" : sb.ToString();
}
// Safety net + timeline: re-evaluate twice a second, and print the session list whenever it changes.
_ = Task.Run(async () =>
{
    string prev = "";
    while (true)
    {
        try { await Refresh(); var s = await Snapshot(); if (s != prev) { prev = s; Log("SESSIONS:" + s); } } catch { }
        await Task.Delay(clients.IsEmpty ? 3000 : 500);          // nobody is looking: no need to look this often
    }
});
app.MapGet("/debug/sessions", async () => DateTime.Now.ToString("HH:mm:ss.fff") + await Snapshot());
// Picture-only: show a made-up media line for at most 60 s (none / seek / music), or the real one again (off).
// For the state pictures; it changes only what the screen shows, never what the controls act on.
app.MapGet("/debug/testart/{name}", async (string name) =>
{
    if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[a-z-]+\.jpg$")) return Results.NotFound();
    var f = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "..", "scripts", "dev", "fixtures", "art", name));
    if (!File.Exists(f)) return Results.NotFound();
    return await MusicLink.Jpeg(await File.ReadAllBytesAsync(f), 480) is { } j ? Results.Bytes(j, "image/jpeg") : Results.NotFound();
});
app.MapGet("/debug/media", (string fake) =>
{
    long upd = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    string? j = fake switch
    {
        "none" => "{\"type\":\"media\",\"present\":false}",
        // picture-only stress art (scripts/dev/fixtures/art): a letterboxed video frame, a plain 16:9 frame, a messy low-quality
        // thumbnail, white square art, a tall picture, a dark album cover (which must not be trimmed). The page shows them through testArt; the agent's own art path trims bars.
        "wide-letterbox" or "wide" or "messy" or "white" or "tall" or "dark-square" => JsonSerializer.Serialize(new { type = "media", present = true, title = fake == "messy" ? "A video with a messy thumbnail" : fake.StartsWith("wide") ? "A landscape video thumbnail, which must stay landscape" : "Album art: " + fake, artist = "Stress test", playing = true, canToggle = true, canNext = true, canPrev = true, canSeek = true, music = false, art = 0, testArt = "/debug/testart/" + fake + ".jpg", tint = fake switch { "dark-square" => "#0c1230", "white" => "#3a3a3a", "tall" => "#3c2459", "messy" => "#5a3a20", _ => "#24506e" }, dur = 245, pos = 61, upd, app = "picture" }),
        "seek" => JsonSerializer.Serialize(new { type = "media", present = true, title = "Lecture 7: Fourier series and the heat equation", artist = "MIT OpenCourseWare", playing = true, canToggle = true, canNext = false, canPrev = false, canSeek = true, music = false, art = 0, dur = 3120, pos = 1200, upd, app = "picture" }),
        "music" => JsonSerializer.Serialize(new { type = "media", present = true, title = "A track with a fairly long name for the picture", artist = "An artist whose name is long enough to give way", playing = true, canToggle = true, canNext = true, canPrev = true, canSeek = true, music = true, art = 0, dur = 245, pos = 61, upd, app = "picture", where = new { win = 0, tab = 1, th = 0, here = false, front = false, desk = 2 } }),
        _ => null,
    };
    mediaFakeUntil = j is null ? DateTime.MinValue : DateTime.UtcNow.AddSeconds(60);
    foreach (var ws in clients.Keys) _ = Send(ws, j ?? MediaOut());
    return j is null ? "real media line again" : "made-up media line for 60 s";
});

// The complete set of things a client can make the PC do at this stage: play/pause, next, previous.
// Returns immediately after Windows accepts the command; `verify` then reports whether anything actually changed.
// (Windows returns "ok" even when the app ignores the command, so ok alone proves nothing.)
bool boundGone = false;
async Task<(bool ok, Task<bool?> verify)> Act(string a, string to = "")
{
    // The Music page's buttons mean YouTube Music, whatever else Windows would pick (a video paused in a tab, say).
    if (to == "ytm")
    {
        var y = mgr.GetSessions().FirstOrDefault(x => x.SourceAppUserModelId.Contains("music.youtube", StringComparison.OrdinalIgnoreCase));
        if (y is null) { Log($"ACTION {a} for YouTube Music: it has no media session"); return (false, Task.FromResult<bool?>(false)); }
        return await ActOn(y, a);
    }
    // Home's and rest's buttons name the player they show ("app:" + its id): only that one, or nothing.
    if (to.StartsWith("app:", StringComparison.Ordinal) && to != "app:front-player" && to != "app:picture")
    {
        var id = to[4..];
        var y = mgr.GetSessions().FirstOrDefault(x => x.SourceAppUserModelId == id);
        for (int i = 0; y is null && i < 8; i++) { await Task.Delay(150); y = mgr.GetSessions().FirstOrDefault(x => x.SourceAppUserModelId == id); }
        boundGone = y is null;
        if (y is null) { Log($"ACTION {a}: the player shown on the iPad has gone"); return (false, Task.FromResult<bool?>(false)); }
        return await ActOn(y, a);
    }
    // Pick reads and writes what Refresh also does (which session is being controlled): never both at once.
    async Task<(Session?, bool)> PickLocked() { await gate.WaitAsync(); try { var p = Pick(mgr.GetSessions()); return (p, holding); } finally { gate.Release(); } }
    var (t, held) = await PickLocked();
    for (int i = 0; i < 10 && held; i++) { await Task.Delay(120); (t, held) = await PickLocked(); }     // mid track change: wait for the session to return
    bool holdingNow = held;
    if (t is null && !holdingNow && a == "playpause" && Desk.FrontPlayerHint() is { } front)
    {
        // The player is in front but has never played: press its own play key (Space) and report whether sound started.
        bool sent = Desk.PressSpaceInFrontPlayer();
        var check = Task.Run(async () =>
        {
            for (int i = 0; i < 25; i++) { await Task.Delay(100); foreach (var x in mgr.GetSessions()) if (x.SourceAppUserModelId.Contains(front, StringComparison.OrdinalIgnoreCase) && StatusOf(x) == Status.Playing) { _ = Refresh(); return (bool?)true; } }
            return (bool?)false;
        });
        Log($"ACTION playpause -> front player (Space key) sent={sent}");
        return (sent, check);
    }
    if (t is null) { Log($"ACTION {a}: no media session exists"); return (false, Task.FromResult<bool?>(false)); }
    return await ActOn(t, a);
}
async Task<(bool ok, Task<bool?> verify)> ActOn(Session t, string a)
{
    string? winCur = null; try { winCur = mgr.GetCurrentSession()?.SourceAppUserModelId; } catch { }
    if (a is "fwd" or "rew")
    {
        // Ten seconds on or back, asked of the player itself (no keys). Refused unless the player says it can be moved.
        var ctl = t.GetPlaybackInfo()?.Controls; var tl0 = t.GetTimelineProperties();
        if (ctl?.IsPlaybackPositionEnabled != true || tl0.EndTime <= tl0.StartTime) { Log($"ACTION {a}: this player cannot be moved"); return (false, Task.FromResult<bool?>(false)); }
        var run = StatusOf(t) == Status.Playing && tl0.LastUpdatedTime.Year > 2000 ? DateTimeOffset.UtcNow - tl0.LastUpdatedTime : TimeSpan.Zero;
        if (run < TimeSpan.Zero || run > tl0.EndTime - tl0.StartTime) run = TimeSpan.Zero;
        var target = tl0.Position + run + TimeSpan.FromSeconds(a == "fwd" ? 10 : -10);
        if (target < tl0.StartTime) target = tl0.StartTime; if (target > tl0.EndTime) target = tl0.EndTime;
        bool sent = await t.TryChangePlaybackPositionAsync(target.Ticks);
        var seen = Task.Run(async () =>
        {
            for (int i = 0; i < 24; i++)
            {
                await Task.Delay(75);
                try { var tl = t.GetTimelineProperties(); if (tl.LastUpdatedTime != tl0.LastUpdatedTime && Math.Abs((tl.Position - target).TotalSeconds) < 5) { _ = Refresh(); Log($"ACTION {a} ok={sent} effect=True"); return (bool?)true; } } catch { }
            }
            _ = Refresh(); Log($"ACTION {a} ok={sent} effect=False");
            return (bool?)false;
        });
        return (sent, seen);
    }

    var st0 = StatusOf(t); var title0 = await TitleOf(t);
    bool ok = a switch
    {
        // Explicit play or pause from the state we observe, not a blind toggle.
        "playpause" => st0 == Status.Playing ? await t.TryPauseAsync() : await t.TryPlayAsync(),
        "next" => await t.TrySkipNextAsync(),
        "prev" => await t.TrySkipPreviousAsync(),
        _ => false,
    };
    var id = t.SourceAppUserModelId;
    var verify = Task.Run(async () =>
    {
        bool? effect = a == "prev" ? null : false;   // "previous" may just restart the track: nothing observable
        for (int i = 0; i < 30 && effect == false; i++)
        {
            await Task.Delay(30);
            if (StatusOf(t) != st0 || (a == "next" && await TitleOf(t) != title0)) effect = true;
        }
        _ = Refresh();
        Log($"ACTION {a} -> {id} ok={ok} effect={(effect?.ToString() ?? "n/a")} was={st0} now={StatusOf(t)}" +
            (winCur != id ? $"  ** Windows' current session was {winCur ?? "none"}: the old code would have sent this there **" : ""));
        return effect;
    });
    return (ok, verify);
}

// A browser always says which page a request comes from (Origin). Only Sidekick's own page may use the agent; its own
// Edge extension may use the one ChatGPT route. Any other web page is refused before it reaches anything.
// (Verified 2026-11-11: a handshake claiming to be https://evil.example was accepted and sent the window map.)
// Local programs (tests, Claude Code's hooks) send no Origin; they run as the owner already.
// The ChatGPT extension's link to the agent, made observable (installed, and nothing happened).
// Every request to its route leaves one log line, whatever happens to it: method, status, the state it reported.
// Never the title.
var ext = new ExtensionSeen();
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path != "/agents/chatgpt") { await next(); return; }
    var o = ctx.Request.Headers.Origin.ToString();
    var s = ctx.Request.Headers["Sec-Fetch-Site"].ToString();
    var who = o.StartsWith("chrome-extension://", StringComparison.Ordinal) ? "extension" : o == "" ? "no origin" : "a web page";
    await next();
    if (ctx.Response.StatusCode != 200) { lock (ext) { if (ctx.Request.Method == "OPTIONS") ext.Preflights++; else ext.Refused++; } Log($"CHATGPT {ctx.Request.Method} {ctx.Response.StatusCode} from {who} (fetch site: {(s == "" ? "not said" : s)})"); }
});
var extensionIds = new HashSet<string>(StringComparer.Ordinal);
try
{
    using var exd = JsonDocument.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(contentRoot, "..", "..", "config", "extension.json"))));
    foreach (var e in exd.RootElement.GetProperty("ids").EnumerateArray()) if (e.GetString() is { Length: 32 } id) extensionIds.Add(id);
}
catch { }
app.Use(async (ctx, next) =>
{
    // Who may talk to the agent: its own page, and programs on this PC that are not web pages (Claude Code's hooks, tests).
    // A web page elsewhere must not, by any of the routes a browser offers:
    //   a request addressed to another name that merely resolves here (DNS rebinding)  -> the Host must be ours;
    //   a script or form on another site, or a sandboxed frame (Origin: null)          -> the Origin, when sent, must be ours;
    //   an image tag or link on another site (sends no Origin at all)                  -> Edge says so in Sec-Fetch-Site.
    var origin = ctx.Request.Headers.Origin.ToString();
    var host = ctx.Request.Host.Value ?? "";
    var site = ctx.Request.Headers["Sec-Fetch-Site"].ToString();
    // Only Sidekick's own extension, by its id (config/extension.json), and only on its two routes.
    bool extension = origin.StartsWith("chrome-extension://", StringComparison.Ordinal) && extensionIds.Contains(origin["chrome-extension://".Length..].TrimEnd('/'))
        && (ctx.Request.Path == "/agents/chatgpt" || ctx.Request.Path == "/ext");
    bool refuse = host != $"127.0.0.1:{Port}" && host != $"localhost:{Port}";
    if (!extension && origin != "" && origin != $"http://127.0.0.1:{Port}") refuse = true;
    if (!extension && site is "cross-site" or "same-site") refuse = true;
    if (refuse) { ctx.Response.StatusCode = 403; return; }
    ctx.Response.Headers.CacheControl = "no-store";
    if (extension)
    {
        // A browser may ask first whether a JSON post is allowed (a "pre-flight"), and read the answer only if this
        // server says that page may. Without these the extension's posts could fail before they are sent.
        ctx.Response.Headers["Access-Control-Allow-Origin"] = origin;
        if (ctx.Request.Method == "OPTIONS")
        {
            ctx.Response.Headers["Access-Control-Allow-Methods"] = "POST";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
            ctx.Response.Headers["Access-Control-Max-Age"] = "600";
            ctx.Response.StatusCode = 204;
            return;
        }
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/report", async (HttpRequest req) =>
{
    using var r = new StreamReader(req.Body);
    var body = await r.ReadToEndAsync();
    if (body.Length > 64_000) return Results.BadRequest();
    await File.AppendAllTextAsync(Path.Combine(logDir, $"reports-{DateTime.Now:yyyy-MM-dd}.jsonl"), "{\"at\":\"" + DateTime.Now.ToString("HH:mm:ss") + "\",\"r\":" + body.ReplaceLineEndings(" ") + "}\n");
    return Results.Ok();
});

// ---- PC state ---------------------------------------------------------------------------------
// The iPad rests (dim clock) while the PC is locked or its display is off. On this laptop "sleep" is
// Modern Standby with the network still connected, so the link does not drop: the PC has to say so.
string pcJson = JsonSerializer.Serialize(new { type = "pc", rest = false, why = "" });
void EvalPc()
{
    bool locked = PcState.SessionLocked(), off = PcState.DisplayOff;
    var why = locked ? "locked" : off ? "display off" : forceRest ? "test" : "";
    var json = JsonSerializer.Serialize(new { type = "pc", rest = why != "", why });
    if (json == pcJson) return;
    pcJson = json;
    Log("PC " + (why == "" ? "active" : "resting: " + why));
    if (why == "") wakeIpad?.Invoke();   // the iPad may have gone to sleep while resting
    foreach (var ws in clients.Keys) _ = Send(ws, json);
}
PcState.Start();
_ = Task.Run(async () => { while (true) { try { EvalPc(); } catch { } await Task.Delay(300); } });
// idleMs: how long since the last keyboard or mouse input on this PC (the GUI test gate waits for him to be away).
// synthAt: ms since the Unix epoch of the last input this agent injected itself (0 = none since it started; Synth.Key).
// lock: "unlocked" | "locked" | "unknown", read now from the session's own WTS lock state (not from the rest reason).
app.MapGet("/debug/pc", () => DateTime.Now.ToString("HH:mm:ss.fff") + " " + pcJson[..^1] + ",\"idleMs\":" + PcState.IdleMs() + ",\"synthAt\":" + Synth.At + ",\"lock\":\"" + PcState.LockState() + "\"}");
// Test switch: make the iPad rest (on=1) or stop forcing it (on=0) without locking the PC.
app.MapGet("/debug/rest", (int on) => { forceRest = on == 1; EvalPc(); return pcJson; });

// ---- Desk: volume, the map of windows and tabs, jump / minimise / show desktop -------------------
Desk.Log = Log;
var dockFile = Path.GetFullPath(Path.Combine(contentRoot, "..", "..", "config", "dock.json"));
if (!File.Exists(dockFile)) Log("DOCK config/dock.json is missing: copy config/dock.example.json to it (the dock stays empty until then)");
Desk.LoadDock(dockFile);
Icons.Log = Log;
Icons.Warm();
app.MapGet("/win/icon/{id:long}", async (long id) => await Desk.WindowIcon(id) is { } png ? Results.Bytes(png, "image/png") : Results.NotFound());
// The icon a window's or dock entry's `ico` names (its version is in the query: the page may keep it for good).
app.MapGet("/ico/{key}", (HttpContext ctx, string key) =>
{
    if (Icons.ByKey(key) is not { } png) return Results.NotFound();
    if (ctx.Request.Query.ContainsKey("v")) ctx.Response.OnStarting(() => { ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable"; return Task.CompletedTask; });
    return Results.Bytes(png, "image/png");
});
// Read-only: does every window and dock entry get an icon, and from where.
app.MapGet("/debug/icons", async () => await Desk.IconReport());
app.MapGet("/dock/icon/{n:int}", async (int n) => Desk.DockAppId(n) is { } id && await Desk.IconPng(id) is { } png ? Results.Bytes(png, "image/png") : Results.NotFound());
string volJson = "{}", mapJson = "{}";
int volMisses = 0;
void EvalVolume()
{
    var v = Desk.Volume();
    // One failed read of the output device (it happens while Windows changes devices) is not "no volume": keep the last level.
    if (v is null && ++volMisses < 2 && volJson.Contains("\"present\":true")) return;
    if (v is not null) volMisses = 0;
    var json = JsonSerializer.Serialize(new { type = "vol", present = v is not null, level = v?.level ?? 0, muted = v?.muted ?? false });
    if (json == volJson) return;
    volJson = json;
    foreach (var ws in clients.Keys) _ = Send(ws, json);
}
Action? afterMap = null;        // set further down: lets agent awareness notice that the owner has gone to look
// The map is published from the scan, from an action's "what we already know" and from an identity found in the
// background: one at a time (they read and write shared state, and mapJson), never interleaved.
var mapPublish = new object();
void SendMap(List<DeskWindow> wins) { lock (mapPublish) SendMapLocked(wins); }
void SendMapLocked(List<DeskWindow> wins)
{
    try { afterMap?.Invoke(); } catch { }
    // He has the Downloads folder in front: he has seen what arrived.
    // (Windows 11 titles the window "Downloads - File Explorer".)
    if (wins.Find(w => w.Front) is { Proc: "explorer" } fe && fe.Title.StartsWith("Downloads", StringComparison.OrdinalIgnoreCase)) Notices.ClearKind("download");
    var json = JsonSerializer.Serialize(new { type = "map", windows = Desk.Snapshot(wins), recent = Desk.Recents(wins), sound = Desk.Sound(wins), dock = Desk.DockSnapshot(wins), edge = Desk.EdgeSnapshot(wins), desks = Desk.DesktopList(wins) });
    if (json == mapJson) return;
    mapJson = json;
    foreach (var ws in clients.Keys) _ = Send(ws, json);
}
var mapGate = new SemaphoreSlim(1, 1);
DateTime mapAt = DateTime.MinValue;      // the last scan that succeeded (UTC)
int mapMs = 0, scanFails = 0; bool mapAgain = false;
// A window scan that hangs (a UI Automation call stuck inside another app cannot be cancelled): after 10 s the iPad says the
// window list is not updating and actions that name windows are refused; after 45 s the agent exits and its supervisor
// starts it again (seconds), which is the only real recovery from a stuck cross-process call.
DateTime scanStartedAt = DateTime.MinValue; bool scanHung = false;
bool MapFresh() => !scanHung && (DateTime.UtcNow - mapAt).TotalSeconds < 15;
_ = Task.Run(async () =>
{
    while (true)
    {
        await Task.Delay(3000);
        var since = scanStartedAt == DateTime.MinValue ? 0 : (DateTime.UtcNow - scanStartedAt).TotalSeconds;
        if (since > 10 && !scanHung) { scanHung = true; Log("MAP scan has hung for 10 s"); foreach (var ws in clients.Keys) _ = Send(ws, "{\"type\":\"mapstale\",\"on\":true}"); }
        if (since > 45) { Log("MAP scan hung for 45 s: exiting so the supervisor restarts the agent"); Environment.Exit(3); }
    }
});
async Task EvalMap()
{
    if (!await mapGate.WaitAsync(0)) { mapAgain = true; return; }   // a scan is already running: have it run once more when it ends
    try
    {
        var sw = Stopwatch.StartNew(); scanStartedAt = DateTime.UtcNow;
        var wins = await Task.Run(Desk.Scan);
        if (scanHung) { scanHung = false; foreach (var ws in clients.Keys) _ = Send(ws, "{\"type\":\"mapstale\",\"on\":false}"); }
        mapMs = (int)sw.ElapsedMilliseconds; mapAt = DateTime.UtcNow;
        SendMap(wins);
        if (scanFails >= 2) foreach (var ws in clients.Keys) _ = Send(ws, "{\"type\":\"mapstale\",\"on\":false}");
        scanFails = 0;
    }
    catch (Exception e)
    {
        Log("DESK scan error: " + e.GetType().Name + " at " + (e.StackTrace ?? "").Split('\n').FirstOrDefault()?.Trim());
        // The link can be perfectly healthy while the list of windows is not being refreshed. Then the iPad must say so.
        if (++scanFails == 2) foreach (var ws in clients.Keys) _ = Send(ws, "{\"type\":\"mapstale\",\"on\":true}");
    }
    finally { scanStartedAt = DateTime.MinValue; mapGate.Release(); }   // a scan that threw is over too: only a scan still running counts as hung
    if (mapAgain) { mapAgain = false; await EvalMap(); }
}
// An icon or product name found (they are looked up in the background): send the map again, at most every 300 ms.
int identityPending = 0;
Desk.IdentityChanged = () => { if (Interlocked.Exchange(ref identityPending, 1) == 0) _ = Task.Delay(300).ContinueWith(_ => { identityPending = 0; if (!clients.IsEmpty) SendMap(Desk.Last()); }); };
// Volume is cheap to read: 4 times a second. The map is rescanned when the front window changes, and every 3 s
// anyway (tabs open, close and get renamed without the front window changing). Nothing is scanned while no iPad is
// connected, nor while the PC rests (locked, display off): nobody is at it. On return the first pass scans at once.
_ = Task.Run(async () =>
{
    IntPtr lastFront = IntPtr.Zero; string lastTitle = ""; var since = Stopwatch.StartNew(); bool wasResting = false;
    while (true)
    {
        try
        {
            bool resting = pcJson.Contains("\"rest\":true");
            if (resting != wasResting) { wasResting = resting; lastFront = IntPtr.Zero; }
            if (!clients.IsEmpty && !resting)
            {
                EvalVolume();
                var front = Desk.GetForegroundWindow();
                var title = Desk.FrontTitle();          // changes when you switch tab inside the same window
                // Also rescan about a second after arriving somewhere, so a place you stay on enters the "back to" list promptly.
                bool settle = Desk.SettlePending && since.ElapsedMilliseconds > 1200;
                if (front != lastFront || title != lastTitle || settle || since.ElapsedMilliseconds > 3000) { lastFront = front; lastTitle = title; since.Restart(); await EvalMap(); }
            }
        }
        catch { }
        await Task.Delay(250);
    }
});
// Something started or stopped playing: Edge's tab "playing audio" mark follows with a short lag, so look at the map
// twice (0.5 s and 2 s after), not only at the next 3-second pass (freshness audit 2026-11-16).
int mediaMapPending = 0;
mediaMoved = () =>
{
    if (clients.IsEmpty || pcJson.Contains("\"rest\":true") || Interlocked.Exchange(ref mediaMapPending, 1) == 1) return;
    _ = Task.Run(async () =>
    {
        try { await Task.Delay(500); mediaMapPending = 0; await EvalMap(); await Task.Delay(1500); await EvalMap(); }
        catch { } finally { mediaMapPending = 0; }
    });
};
app.MapGet("/debug/tabids", () => Desk.TabIds());
app.MapGet("/debug/desk", () => $"{DateTime.Now:HH:mm:ss.fff} last map scan {mapMs} ms, {mapJson.Length} bytes; {volJson}");

// ---- Coding agents: is one working, finished, or waiting for the owner? ---------------------------
// ---- Notices: said once, when they matter (a finished download, a device about to go flat, the laptop on its battery)
string noticesJson = "{\"type\":\"notices\",\"items\":[]}";
void EvalNotices()
{
    var json = JsonSerializer.Serialize(new { type = "notices", items = Notices.Snapshot() });
    if (json == noticesJson) return;
    noticesJson = json;
    foreach (var ws in clients.Keys) _ = Send(ws, json);
}
Notices.Log = Log;
Notices.Changed += () => { try { EvalNotices(); } catch { } };
Notices.StartDownloads(Desk.FrontTitle);
string devicesSeen = ""; var batteries = new List<(string name, int percent, bool connected)>(); var batGate = new object();
Action? batteriesRead = null;               // set below, with the sound: send the outputs' levels again after a reading
var batReading = new SemaphoreSlim(1, 1);
// Headphones matter only while the sound is actually going through them. So: which output is Windows using now, and
// does that very device report a battery level? Being paired, or merely connected, is not enough. Read every 60 s and
// at once when the output changes (freshness audit 2026-11-16: was every 5th minute).
async Task ReadBatteries()
{
    if (!await batReading.WaitAsync(0)) return;            // a reading is under way: it is fresh enough
    try
    {
        var output = await Devices.OutputName();
        var found = await Devices.Batteries();
        lock (batGate) batteries = found;
        devicesSeen = $"sound goes to: {(output == "" ? "unknown" : output)}; " + string.Join("; ", found.Select(d => $"{d.name} {d.percent}%{(d.connected ? "" : " (not connected)")}"));
        foreach (var d in found)
        {
            bool inUse = d.connected && output.Contains(d.name, StringComparison.OrdinalIgnoreCase);
            if (inUse && d.percent <= 20) Notices.Set("bat:" + d.name, "battery", d.name, d.percent + " % battery \u00b7 you are listening on it", true);
            else if (!inUse || d.percent >= 30) Notices.Clear("bat:" + d.name);
        }
        EvalNotices();
        try { batteriesRead?.Invoke(); } catch { }
    }
    finally { batReading.Release(); }
}
// The laptop itself: worth a line only when it is running down unplugged. Checked every 60 s, and within 300 ms of the
// charger being plugged in or pulled (Windows' power-source notification, PcState.AcChanged).
void CheckPower()
{
    if (Win.Power() is { onBattery: true, percent: <= 30 } pw) Notices.Set("pc:power", "battery", "Laptop on battery", pw.percent + " % left", true); else Notices.Clear("pc:power");
    EvalNotices();
}
_ = Task.Run(async () =>
{
    while (true)
    {
        try { CheckPower(); } catch { }
        try { await ReadBatteries(); } catch { }
        for (int i = 0; i < 200; i++)
        {
            await Task.Delay(300);
            if (PcState.AcChanged)
            {
                PcState.AcChanged = false; Log("POWER source changed");
                try { CheckPower(); } catch { }
                _ = Task.Delay(2000).ContinueWith(_ => { try { CheckPower(); } catch { } });      // and once more, should the level lag
            }
        }
    }
});
app.MapGet("/debug/devices", () => devicesSeen == "" ? "nothing reports a battery level" : devicesSeen);

// ---- Sound beyond the master volume: outputs (with the battery of the one that has one), per-app levels, microphone.
string soundJson = "";
int? BatteryOf(string output) { lock (batGate) return Logic.BatteryFor(output, batteries); }     // connected devices only
string soundDefault = "";
var soundGate = new object();
void EvalSound() { lock (soundGate) EvalSoundLocked(); }      // from the poll, an action, a device callback: one at a time
void EvalSoundLocked()
{
    var (outs, levels, mic) = Sound.Read();
    // The output in use changed: its battery level is read at once (it is sent again when the reading is in).
    var def = outs.Find(o => o.Default)?.Id ?? "";
    if (def != soundDefault) { bool first = soundDefault == ""; soundDefault = def; if (!first && def != "") _ = Task.Run(ReadBatteries); }
    var json = JsonSerializer.Serialize(new
    {
        type = "sound",
        outputs = outs.Select(o => new { n = o.N, name = ShortOutput(o.Name), full = o.Name, cur = o.Default, bat = BatteryOf(o.Name) }).ToArray(),
        apps = levels.Select(a => new { n = a.N, app = a.App, level = a.Level, muted = a.Muted, active = a.Active }).ToArray(),
        mic = mic is null ? null : new { name = ShortOutput(mic.Name), muted = mic.Muted, usedBy = mic.UsedBy },
    });
    if (json == soundJson) return;
    soundJson = json;
    foreach (var ws in clients.Keys) _ = Send(ws, json);
}
// "Headphones (Example Buds)" -> "Example Buds"; "Speakers (Realtek(R) Audio)" -> "Speakers".
static string ShortOutput(string n)
{
    var m = System.Text.RegularExpressions.Regex.Match(n, @"^(.*?) \((.*)\)$");
    if (!m.Success) return n;
    var inner = m.Groups[2].Value;
    return System.Text.RegularExpressions.Regex.IsMatch(inner, "realtek|high definition|intel|amd|nvidia|usb audio", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? m.Groups[1].Value : inner;
}
Sound.Log = Log;
bool SoundWanted() => !clients.IsEmpty && !pcJson.Contains("\"rest\":true");
batteriesRead = () => { if (SoundWanted()) EvalSound(); };
// Windows says the default output or microphone changed, a device came or went, or the output's or microphone's own
// level or mute changed (Core Audio notifications, Sound.Watch): read the sound now, off the callback's thread.
Sound.Changed += () => { try { if (SoundWanted()) EvalSound(); } catch { } };     // (the master volume is read 4 times a second anyway)
Sound.Watch();
// Safety net, and per-app levels (Windows has no single notification for those): every 2 s while an iPad is looking.
_ = Task.Run(async () => { while (true) { try { if (SoundWanted()) EvalSound(); } catch { } await Task.Delay(2000); } });
app.MapGet("/debug/sound", () => soundJson);

// ---- Lights (WiZ, local UDP)
Lights.Log = Log;
Lights.Changed += () => { var j = Lights.Json; foreach (var ws in clients.Keys) _ = Send(ws, j); };
Lights.Start(() => !clients.IsEmpty);
app.MapGet("/debug/lights", () => Lights.Json);
app.MapGet("/debug/notice", (string text) => { Notices.Set("test:" + text, "test", text.Length > 40 ? text[..40] : text, "test notice", true); return "ok"; });

// Claude Code posts its own lifecycle events here (HTTP hooks in ~/.claude/settings.json, installed by
// scripts/claude-hooks.mjs). Only the session id, the project folder name and the event name are kept;
// prompts, tool input and output in those posts are never read past the first few KB and never stored.
var agentGate = new object();
var claude = new Dictionary<string, ClaudeSession>();
var chatgpt = new Dictionary<long, ChatTab>();                                          // by Edge tab id, from Sidekick's own extension
var chatgptSeq = new Dictionary<long, ChatSeq>();                                       // last report accepted per tab id, kept after the card goes
var agentTargets = new Dictionary<int, (string kind, string key)>();                    // what a tap on line k goes to; k stays the same while the line lives
int nextSeq = 1;
int lastWaiting = 0, lastNeeds = 0; DateTime lastRestWake = DateTime.MinValue; bool wakeForWaiting = false;
string agentsJson = "{\"type\":\"agents\",\"items\":[],\"marks\":[]}";
var agentsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidekick", "agents.json");
void SaveAgents() { try { string j; lock (agentGate) j = JsonSerializer.Serialize(claude.Values.ToList()); File.WriteAllText(agentsFile, j); } catch { } }
try
{
    // What was waiting before the agent restarted is still waiting, provided the session's own process is still there.
    if (File.Exists(agentsFile))
        foreach (var x in JsonSerializer.Deserialize<List<ClaudeSession>>(File.ReadAllText(agentsFile)) ?? new())
            if (x.Id != "" && x.Pids.Length > 0 && Proc.Same(x.Pids[0], x.Born)) { if (x.Born == 0) x.Born = Proc.Started(x.Pids[0]); x.Seq = nextSeq++; claude[x.Id] = x; }
    if (claude.Count > 0) Log($"AGENT remembered {claude.Count} Claude Code session(s) from before the restart");
}
catch { }
// ChatGPT cards are kept on disk the same way (freshness audit 2026-11-16: a restart of the agent lost a finished answer's
// card). Titles and states only; anything older than 12 h is dropped on loading (and the usual rules apply after that).
var chatgptFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidekick", "agents-chatgpt.json");
var chatgptJsonOpts = new JsonSerializerOptions { IncludeFields = true };
string chatgptSaved = "";
// The whole save is one step under its own lock: snapshots can never be written out of
// order, and the file is replaced atomically (written beside it, then moved over it), so an interruption leaves either
// the old file or the new one, never half of one. Sequence numbers older than 12 h are forgotten here.
var chatgptSaveGate = new object();
void SaveChatgpt()
{
    lock (chatgptSaveGate)
    {
        try
        {
            string j;
            lock (agentGate)
            {
                var cut = DateTime.Now.AddHours(-12);
                foreach (var k in chatgptSeq.Where(kv => kv.Value.At < cut && !chatgpt.ContainsKey(kv.Key)).Select(kv => kv.Key).ToList()) chatgptSeq.Remove(k);
                j = JsonSerializer.Serialize(new ChatStore { Tabs = chatgpt, Seqs = chatgptSeq }, chatgptJsonOpts);
            }
            if (j == chatgptSaved) return;
            var tmp = chatgptFile + ".tmp";
            File.WriteAllText(tmp, j);
            File.Move(tmp, chatgptFile, overwrite: true);
            chatgptSaved = j;
        }
        catch (Exception e) { Log($"AGENT chatgpt: saving the cards failed ({e.GetType().Name}); the previous file is kept"); }
    }
}
try
{
    if (File.Exists(chatgptFile))
    {
        try
        {
            var text = File.ReadAllText(chatgptFile);
            using var d = JsonDocument.Parse(text);
            Dictionary<long, ChatTab> tabs; Dictionary<long, ChatSeq> seqs;
            if (d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("Tabs", out _))
            { var st = JsonSerializer.Deserialize<ChatStore>(text, chatgptJsonOpts) ?? new(); tabs = st.Tabs ?? new(); seqs = st.Seqs ?? new(); }
            else { tabs = JsonSerializer.Deserialize<Dictionary<long, ChatTab>>(text, chatgptJsonOpts) ?? new(); seqs = new(); }   // before 1.4.1: the cards alone
            foreach (var (k, v) in seqs) if (v is not null) chatgptSeq[k] = v;
            foreach (var (k, v) in tabs) if (v is not null && (DateTime.Now - v.At).TotalHours < 12) chatgpt[k] = v;
        }
        catch (Exception e)
        {
            // An unreadable file is set aside, not silently lost: renamed .bad (once; a later bad file replaces it).
            chatgpt.Clear(); chatgptSeq.Clear();
            try { File.Move(chatgptFile, chatgptFile + ".bad", overwrite: true); } catch { }
            Log($"AGENT chatgpt: the saved cards could not be read ({e.GetType().Name}); set aside as {Path.GetFileName(chatgptFile)}.bad");
        }
    }
    if (chatgpt.Count > 0) Log($"AGENT remembered {chatgpt.Count} ChatGPT tab(s) from before the restart");
}
catch { }

(double p5, double p7, DateTime r5, DateTime r7, DateTime at) claudeUse = (0, 0, DateTime.MinValue, DateTime.MinValue, DateTime.MinValue);
// ---- Limits: Claude's and Codex's own last readings of their 5-hour and weekly allowance, always shown when known, with
// when each was read and when each window resets. Kept on disk, so a restart of the agent does not forget them.
// An old reading is still shown (the page says how old): use only adds to it, so it is a lower bound until it resets.
string limitsJson = "";
var limitsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidekick", "limits.json");
(double p5, double p7, DateTime r5, DateTime r7, DateTime at) codexUse = (-1, -1, DateTime.MinValue, DateTime.MinValue, DateTime.MinValue);
// The last REAL reading: the agent's own ask of Claude Code, a post from Claude Code's own status line (it marks itself
// src:"statusline"), or the saved one at start. Any other posted reading (a test's, the picture script's) is a display-only
// override: shown, never saved, never this, never used to decide when to ask. A test's "clear" goes back to it (it used to wipe the
// reading: "not read yet" until the next ask), and it is what stays on disk when there is nothing better.
DateTime claudeLastActive = DateTime.MinValue; bool claudeActive = false;     // Claude in use (see the ask policy below)
(double p5, double p7, DateTime r5, DateTime r7, DateTime at) lastRealClaude = (0, 0, DateTime.MinValue, DateTime.MinValue, DateTime.MinValue);
try
{
    if (File.Exists(limitsFile))
    {
        using var ld = JsonDocument.Parse(File.ReadAllText(limitsFile));
        (double, double, DateTime, DateTime, DateTime) Rd(string n)
        {
            var o = ld.RootElement.GetProperty(n);
            DateTime T(string k) => o.TryGetProperty(k, out var v) && v.TryGetInt64(out var ms) && ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : DateTime.MinValue;
            return (o.GetProperty("p5").GetDouble(), o.GetProperty("p7").GetDouble(), T("r5"), T("r7"), T("at"));
        }
        if (ld.RootElement.TryGetProperty("claude", out _) && claudeUse.at == DateTime.MinValue) lastRealClaude = claudeUse = Rd("claude");
        if (ld.RootElement.TryGetProperty("codex", out _)) codexUse = Rd("codex");
    }
}
catch { }
long Ms(DateTime t) => t == DateTime.MinValue ? 0 : new DateTimeOffset(t).ToUnixTimeMilliseconds();
// Claude's limit actually reached: Claude Code writes the refusal into the session's transcript (apiErrorParams.
// rate_limit_info: status "rejected", rateLimitType, resetsAt). Read from transcripts written in the last 6 hours, last
// 256 KB of each; only that field is taken, nothing of the conversation. This works for the desktop app as well.
(string kind, DateTime until) claudeHit = ("", DateTime.MinValue);
void ReadClaudeHit()
{
    var best = ("", DateTime.MinValue);
    try
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
        foreach (var f in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
        {
            var fi = new FileInfo(f); if (DateTime.Now - fi.LastWriteTime > TimeSpan.FromHours(6)) continue;
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(Math.Max(0, fs.Length - 262144), SeekOrigin.Begin);
            using var sr = new StreamReader(fs);
            string? line;
            while ((line = sr.ReadLine()) is not null)
            {
                int i = line.IndexOf("\"rate_limit_info\"", StringComparison.Ordinal); if (i < 0) continue;
                var m = System.Text.RegularExpressions.Regex.Match(line[i..Math.Min(line.Length, i + 400)], "\"status\":\"rejected\",\"resetsAt\":([0-9]+),\"rateLimitType\":\"([a-z_]+)\"");
                if (!m.Success) continue;
                var until = DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[1].Value)).LocalDateTime;
                if (until > DateTime.Now && until > best.Item2) best = (m.Groups[2].Value, until);
            }
        }
    }
    catch { }
    if (best != claudeHit) { claudeHit = best; EvalLimits(); }
}
_ = Task.Run(async () => { while (true) { try { ReadClaudeHit(); } catch { } await Task.Delay(TimeSpan.FromSeconds(60)); } });
object? LimitObj((double p5, double p7, DateTime r5, DateTime r7, DateTime at) u) => u.at == DateTime.MinValue ? null : new { p5 = u.p5, p7 = u.p7, r5 = Ms(u.r5), r7 = Ms(u.r7), at = Ms(u.at) };
void EvalLimits()
{
    if (CodexWatch.Usage() is { } cx && cx.at >= codexUse.at) codexUse = (cx.p5, cx.p7, cx.reset5, cx.reset7, cx.at);
    var hit = claudeHit.until > DateTime.Now ? new { kind = claudeHit.kind, until = Ms(claudeHit.until) } : null;
    // ranSince: Claude was used after this reading was taken, so it may be behind (the page shows its age only then)
    bool ranSince; lock (agentGate) ranSince = claudeUse.at != DateTime.MinValue && Logic.RanSince(claudeUse.at, claudeActive, claudeLastActive);
    var j = JsonSerializer.Serialize(new { type = "limits", claude = LimitObj(claudeUse), claudeHit = hit, codex = LimitObj(codexUse), ranSince });
    if (j == limitsJson) return;
    limitsJson = j;
    foreach (var ws in clients.Keys) _ = Send(ws, j);
}
// Saved whole or not at all (written beside it, then swapped in): a write cut short by a restart left an unreadable file, the
// next start read nothing, and its first save wrote the "no reading" stub over the real one, so a good reading showed as
// "not read yet" a minute later (DESIGN §10). For the same reason a missing reading never replaces a saved one: the
// last real reading stays on disk.
void SaveLimits()
{
    try
    {
        var none = new { p5 = -1.0, p7 = -1.0, r5 = 0L, r7 = 0L, at = 0L };
        var cl = LimitObj(lastRealClaude);          // only a real reading is ever kept (an override is display-only)
        var json = JsonSerializer.Serialize(new { claude = cl ?? (object)none, codex = LimitObj(codexUse) ?? (object)none });
        lock (limitsFile) { var tmp = limitsFile + ".tmp"; File.WriteAllText(tmp, json); File.Move(tmp, limitsFile, true); }
    }
    catch { }
}
EvalLimits();
app.MapGet("/debug/limits", () => limitsJson);
// Claude's allowance, asked of Claude Code (the desktop app reports it nowhere else). DESIGN §7.4, §10:
// "in use" = a Claude Code session working, or the Claude app's window or a claude.ai tab in front (the app's chats and
// claude.ai spend the same allowance and post no hooks). While in use: at most every 4 min; once 45 s after use ends;
// never when nothing has used it since the reading (Logic.ShouldAsk). A touch on the reading asks when it ran since, or
// when the reading is over 30 min old. Each ask's cost (tokens, from Claude Code's own result line) is logged with a
// running total for the day, so the price of freshness is a measured number.
DateTime claudeAskedAt = DateTime.MinValue, claudeLastEnd = DateTime.MinValue; bool claudeAskNow = false;
long askTokensToday = 0; DateTime askTokensDay = DateTime.Today;
try
{
    // the day's total so far, from this agent's own log (a restart does not start it again at 0)
    var todayLog = Path.Combine(logDir, $"agent-{DateTime.Now:yyyy-MM-dd}.log");
    if (File.Exists(todayLog))
        foreach (var line in File.ReadLines(todayLog))
            if (System.Text.RegularExpressions.Regex.Match(line, @"LIMITS claude ask cost \d+ tokens, today (\d+)") is { Success: true } tm) askTokensToday = long.Parse(tm.Groups[1].Value);
}
catch { }
DateTime claudeAskFailedAt = DateTime.MinValue;      // the last ask that got no answer and has not been tried again
void ClaudeUsedSomething() { lock (agentGate) { claudeLastActive = DateTime.Now; claudeLastEnd = DateTime.Now; } }
bool PcResting() => pcJson.Contains("\"rest\":true");
// Claude in use right now (call without agentGate held). The window in front counts only from a fresh map.
bool ClaudeInUse(bool mapUsable)
{
    var now = DateTime.Now;
    lock (agentGate) if (claude.Values.Any(x => x.State == "working" && (now - Activity(x)).TotalMinutes < 5)) return true;
    if (!mapUsable) return false;
    var f = Desk.Last().Find(w => w.Front);
    if (f is null) return false;
    if (f.Proc == "claude") return true;
    // a claude.ai tab showing in Edge: its title ends in "Claude" ("<chat> - Claude", or just "Claude")
    return f.Proc == "msedge" && f.Tabs.Find(t => t.Selected) is { } st && System.Text.RegularExpressions.Regex.IsMatch(st.Title, @"(^|\s[-–—]\s)Claude$");
}
bool ClaudeRanSince() { lock (agentGate) return Logic.RanSince(lastRealClaude.at, claudeActive, claudeLastActive); }
_ = Task.Run(async () =>
{
    bool lastRan = false;
    while (true)
    {
        try
        {
            var now = DateTime.Now;
            bool allowed = Logic.AskAllowed(PcResting(), !clients.IsEmpty, MapFresh());
            bool active = ClaudeInUse(allowed);
            lock (agentGate)
            {
                if (active) claudeLastActive = now;
                else if (claudeActive) claudeLastEnd = now;            // use just ended: one reading 45 s from now
                claudeActive = active;
            }
            bool ran = ClaudeRanSince();
            if (ran != lastRan) { lastRan = ran; EvalLimits(); }
            bool due, retry = false;
            lock (agentGate)
            {
                var readAt = lastRealClaude.at;
                due = allowed && (claudeAskNow ? Logic.AskOnTouch(now, claudeAskedAt, readAt, ran) : Logic.ShouldAsk(now, claudeAskedAt, readAt, active, claudeLastActive, claudeLastEnd));
                if (allowed && !due && Logic.RetryDue(now, claudeAskFailedAt, readAt)) due = retry = true;
            }
            claudeAskNow = false;
            if (due)
            {
                claudeAskedAt = now; claudeAskFailedAt = DateTime.MinValue;
                var cl = await CodexWatch.ReadClaudeLimits();
                // tried once more in about 2 minutes, unless a real status-line reading arrives after this ask was made
                if (cl.limits is null && !retry) lock (agentGate) claudeAskFailedAt = now;
                if (cl.tokens > 0)
                {
                    if (askTokensDay != DateTime.Today) { askTokensDay = DateTime.Today; askTokensToday = 0; }
                    askTokensToday += cl.tokens;
                    Log($"LIMITS claude ask cost {cl.tokens} tokens, today {askTokensToday}");
                }
                if (cl.limits is { } c) { lock (agentGate) { claudeUse = (c.p5, c.p7, c.reset5, c.reset7, DateTime.Now); lastRealClaude = claudeUse; } EvalLimits(); SaveLimits(); }
                Log("LIMITS claude " + (cl.limits is null ? (retry ? "did not answer the retry either" : "did not answer: one retry in 2 minutes") : "read from Claude Code") + (retry ? " (retry)" : ""));
            }
        }
        catch { }
        await Task.Delay(TimeSpan.FromSeconds(5));
    }
});
// A touch on Codex's allowance: read it now ("" = read; else the note the page shows). One read at a time.
int codexReading = 0;
async Task<string> RefreshCodex()
{
    if (Interlocked.Exchange(ref codexReading, 1) == 1) return "Asked a moment ago";
    try
    {
        var cx = await CodexWatch.ReadLimits();
        if (cx is not { } c) { Log("LIMITS codex refresh: Codex did not answer"); return "Codex did not answer"; }
        codexUse = (c.p5, c.p7, c.reset5, c.reset7, DateTime.Now); EvalLimits(); SaveLimits();
        Log("LIMITS codex read on a touch"); return "";
    }
    finally { codexReading = 0; }
}
// Codex's allowance, asked of Codex (free: its app server reads it without starting a task) every 2 minutes while the
// iPad is connected, and once at start.
_ = Task.Run(async () =>
{
    bool first = true;
    while (true)
    {
        try
        {
            if (first || !clients.IsEmpty)
            {
                var cx = await CodexWatch.ReadLimits();
                if (cx is { } c) { codexUse = (c.p5, c.p7, c.reset5, c.reset7, DateTime.Now); EvalLimits(); SaveLimits(); if (first) Log("LIMITS codex read from Codex itself"); }
                else if (first) Log("LIMITS codex did not answer");
                first = false;
            }
        }
        catch { }
        await Task.Delay(TimeSpan.FromMinutes(2));
    }
});
string? ClaudeUsageLine()
{
    var u = claudeUse; var now = DateTime.Now;
    if ((now - u.at).TotalMinutes > 15) return null;                 // an old reading is not a reading
    var parts = new List<string>();
    if (u.r5 > now || u.r5 == DateTime.MinValue) parts.Add($"5 h {u.p5:0} %");
    if (u.r7 > now || u.r7 == DateTime.MinValue) parts.Add($"week {u.p7:0} %");
    return parts.Count == 0 ? null : string.Join(" \u00b7 ", parts);
}
int Hosted(long win) => claude.Values.Count(s => s.Pids.Length > 0 && Desk.WindowForPids(s.Pids) == win);      // sessions living in that window (call with agentGate held)
// A session is alone in its window only when that window is a plain console, which can hold one session. The Claude app
// and Windows Terminal can hold several, and Sidekick knows only the ones that have posted since it started: being the
// only KNOWN session there proves nothing. Call with agentGate held.
bool Alone(long win) => win != 0 && Desk.PlainConsole(win) && Hosted(win) <= 1;
DateTime TranscriptAt(ClaudeSession x) { try { if (x.Transcript != "" && File.Exists(x.Transcript)) return File.GetLastWriteTime(x.Transcript); } catch { } return DateTime.MinValue; }
DateTime Activity(ClaudeSession x) { var t = x.Last; try { if (x.Transcript != "" && File.Exists(x.Transcript)) { var m = File.GetLastWriteTime(x.Transcript); if (m > t) t = m; } } catch { } return t; }

void EvalAgents()
{
    string json; bool save = false;
    lock (agentGate)
    {
        var now = DateTime.Now;
        // A session whose own process has ended is gone: that is evidence, not a timer.
        foreach (var x in claude.Values.Where(x => (x.Pids.Length > 0 && !Proc.Same(x.Pids[0], x.Born)) || (now - x.Last).TotalHours > 24).ToList()) { claude.Remove(x.Id); save = true; Log($"AGENT claude {x.Name}: gone"); }
        // A generating tab reports at least every 30 s (a tab in the background is slowed to about once a minute): three
        // minutes without a word and it is not claimed any more. A finished answer is kept for an hour.
        foreach (var k in chatgpt.Where(kv => kv.Value.State == "working" ? (now - kv.Value.Heard).TotalMinutes > 3 : (now - kv.Value.At).TotalMinutes > 60).Select(kv => kv.Key).ToList()) chatgpt.Remove(k);
        var lines = new List<(int k, string tool, string name, string state, DateTime at, string note, string kind, string key)>();
        // Finished, and he has been to its window since: kept as a quiet line for half an hour, then dropped.
        foreach (var x in claude.Values.Where(x => x.State == "done" && x.Seen && (now - x.At).TotalMinutes > 30)) { x.State = "idle"; save = true; }
        // Claude Code's own registry says the session went idle after our last event from it and no Stop came (an
        // interrupted turn sends none): it is not working any more. He was there to interrupt it, so nothing to announce.
        var registry = ClaudeApp.Sessions();
        foreach (var x in claude.Values.Where(x => x.State == "working"))
            if (registry.TryGetValue(x.Id, out var re) && re.Status == "idle" && re.StatusAt > x.Last && (now - re.StatusAt).TotalSeconds > 15)
            { x.State = "idle"; x.At = now; save = true; Log($"AGENT claude {x.Name}: idle without a Stop event (interrupted)"); }
        // A question that went away with no hook saying so: Esc on the prompt (no event at all), or answered and the tool
        // still running (PostToolUse comes only when it ends). Logic.NeedsResolved says when (freshness audit 2026-11-16).
        foreach (var x in claude.Values.Where(x => x.State == "needs"))
        {
            registry.TryGetValue(x.Id, out var rn);
            if (Logic.NeedsResolved(rn?.Status, rn?.StatusAt ?? DateTime.MinValue, x.At, TranscriptAt(x), now) is { } to)
            { x.State = to; x.At = now; x.Seen = false; save = true; Log($"AGENT claude {x.Name}: {to}, its question has gone ({(rn is null ? "transcript" : "registry " + rn.Status)})"); }
        }
        var named = new Dictionary<string, int>();
        foreach (var x in claude.Values.OrderBy(x => x.Seq))
        {
            // Two sessions in folders of the same name must not make two identical lines: the later one is numbered.
            // Counted among all sessions of that name, idle ones too, so a number does not move when another one goes quiet.
            int nth = named[x.Name] = named.GetValueOrDefault(x.Name) + 1;
            if (x.State == "idle") continue;
            var shownName = nth == 1 ? x.Name : $"{x.Name} \u00b7 {nth}";
            // "Working" is claimed only while there are signs of it. Five minutes with no event and no write to the
            // session's transcript is shown as quiet: it may have been interrupted, we cannot know.
            var act = Activity(x);
            bool quiet = x.State == "working" && (now - act).TotalMinutes >= 5;
            // Loud only until he has been to its window. After that it is a quiet line: we know he went there, not what he read.
            var shownAs = quiet ? "quiet" : x.Seen && x.State == "done" ? "seen" : x.Seen && x.State == "needs" ? "asked" : x.State;
            lines.Add((x.Seq, "Claude Code", shownName, shownAs, quiet ? act : x.At, "", "claude", x.Id));
        }
        // ChatGPT: a tab that is generating is a quiet working line, exactly like a Claude Code session, whether or not its
        // tab is in front (so a working chain can be seen working). It leaves when the answer ends in view; ended out of
        // view, it becomes a card. A card whose title is shared by another tab becomes a quiet line once visited.
        foreach (var kv in chatgpt)
            lines.Add((1_000_000 + (int)((ulong)kv.Key.GetHashCode() % 1_000_000_000UL), "ChatGPT", kv.Value.Title, kv.Value.State == "done" && kv.Value.Seen ? "seen" : kv.Value.State, kv.Value.At, "", "chatgpt", kv.Key.ToString()));
        var (cw, cdone, cuse) = CodexWatch.State();
        // Codex: its files say that a task runs or ended, not whether he has looked. So it is never loud: a quiet line.
        if (cw > 0) lines.Add((-1, "Codex", cw == 1 ? "Codex" : $"Codex \u00b7 {cw} tasks", "working", now, cuse, "codex", ""));
        else if (cdone is { } d) lines.Add((-1, "Codex", "Codex", "seen", d, cuse, "codex", ""));
        int Rank(string st) => st == "needs" ? 0 : st == "done" ? 1 : st == "working" ? 2 : 3;
        var ordered = lines.OrderBy(l => Rank(l.state)).ThenByDescending(l => l.at).ToList();
        // Everything that waits for him is sent: a count of things he cannot reach is worse than a longer list.
        var shown = ordered.Where(l => Rank(l.state) <= 1).Take(30).Concat(ordered.Where(l => Rank(l.state) >= 2).Take(8)).ToList();
        int more = ordered.Count - shown.Count;                     // only lines that are not sent at all
        int waitingNow = shown.Count(l => Rank(l.state) <= 1);
        // At rest only a question wakes the iPad (a routine "finished" can wait until he is back)
        int needsNow = shown.Count(l => Rank(l.state) == 0);
        if (needsNow > lastNeeds && pcJson.Contains("\"rest\":true") && (now - lastRestWake).TotalMinutes >= 5) { lastRestWake = now; wakeForWaiting = true; }
        lastNeeds = needsNow;
        lastWaiting = waitingNow;
        // Claude's own account of its limits (from the status line of a Claude Code session), while fresh and while it matters.
        agentTargets = shown.GroupBy(l => l.k).ToDictionary(g => g.Key, g => (g.First().kind, g.First().key));
        json = JsonSerializer.Serialize(new
        {
            type = "agents",
            items = shown.Select(l =>
            {
                // A Claude Code session is named as the Claude app names it, with its folder underneath; and the card says
                // where a touch goes: that session, the app it lives in (when it cannot be reached exactly), or its window.
                string name = l.name, sub = "", go = l.kind switch { "chatgpt" => "tab", "codex" => "app", _ => "" };
                if (l.kind == "claude" && claude.TryGetValue(l.key, out var cs))
                {
                    sub = l.name;
                    if (registry.TryGetValue(cs.Id, out var en) && en.Title != "") name = en.Title; else sub = "";
                    var w = Desk.Last().Find(v => v.Id == Desk.WindowForPids(cs.Pids));
                    go = w is null ? "none" : w.Proc == "claude" ? (registry.TryGetValue(cs.Id, out var e2) && e2.Title != "" ? "session" : "app") : "window";
                }
                return new { k = l.k, tool = l.tool, name, sub, go, state = l.state, at = new DateTimeOffset(l.at).ToUnixTimeMilliseconds(), note = l.note, timed = l.kind != "codex" || l.state == "done" };
            }).ToArray(),
            more,
            marks = chatgpt.Values.Select(v => new { t = v.Title, s = v.State }).ToArray(),
        });
    }
    if (save) SaveAgents();
    SaveChatgpt();          // written only when the ChatGPT tabs changed
    // Something new waits while the PC rests: wake the iPad once (at most every 5 minutes) so the rest screen shows the
    // line. iOS's own auto-lock darkens it again.
    if (wakeForWaiting) { wakeForWaiting = false; Log("WAKE: something new is waiting while the PC rests"); wakeIpad?.Invoke(); }
    if (json == agentsJson) return;
    agentsJson = json;
    foreach (var ws in clients.Keys) _ = Send(ws, json);
}
// What kind of step just finished (PostToolUse fires after the tool has run, so this is past tense), never what it was.
string Did(string tool) => tool switch
{
    "Edit" or "Write" or "MultiEdit" or "NotebookEdit" => "edited files",
    "Bash" or "PowerShell" => "ran a command",
    "Read" or "Grep" or "Glob" => "read files",
    "WebFetch" or "WebSearch" => "looked something up",
    "Agent" or "Task" => "used a helper",
    "" => "",
    _ => "used a tool",
};
app.MapPost("/agents/claude", async (HttpRequest req) =>
{
    var buf = new byte[16384]; int n = 0, r;
    while (n < buf.Length && (r = await req.Body.ReadAsync(buf.AsMemory(n))) > 0) n += r;      // the start is enough; the rest is not read
    var head = Encoding.UTF8.GetString(buf, 0, n);
    string Field(string name) { var m = System.Text.RegularExpressions.Regex.Match(head, "\"" + name + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""); return m.Success ? System.Text.RegularExpressions.Regex.Unescape(m.Groups[1].Value) : ""; }
    string id = Field("session_id"), ev = Field("hook_event_name"), cwd = Field("cwd"), kind = Field("notification_type"), msg = Field("message"), tool = Field("tool_name"), transcript = Field("transcript_path");
    if (id == "" || ev == "") return Results.Ok();
    var name = cwd == "" ? "session" : cwd.TrimEnd('\\', '/').Split('\\', '/').Last();
    int remotePort = req.HttpContext.Connection.RemotePort;
    lock (agentGate)
    {
        claude.TryGetValue(id, out var x);
        if (ev is "Stop" or "SessionEnd") ClaudeUsedSomething();      // usage moved: read Claude's allowance again soon
        if (ev == "SessionEnd") { if (x is not null) { claude.Remove(id); Log($"AGENT claude {x.Name}: ended"); } }
        else
        {
            string? state = ev switch
            {
                "UserPromptSubmit" => "working",
                "PostToolUse" => x is null || x.State is "needs" or "idle" ? "working" : null,     // a permission was answered and the tool ran / a session already under way
                "Stop" => "done",
                // Claude Code itself says it is waiting: for a permission, for an answer to a question it put, or (idle_prompt,
                // about a minute after it stopped typing) for input while we still believed it was working.
                "Notification" => kind is "permission_prompt" or "elicitation_dialog" || msg.Contains("permission", StringComparison.OrdinalIgnoreCase) ? "needs"
                                : kind == "idle_prompt" && x is not null && x.State == "working" ? "needs" : null,
                _ => null,
            };
            if (ev == "Notification" && state is null) Log($"AGENT claude {name}: notification of type '{kind}' (no change of state)");     // the type only, never the text
            if (x is null && state is not null) { x = new ClaudeSession { Id = id, Name = name, Seq = nextSeq++, At = DateTime.Now, State = "" }; claude[id] = x; }
            if (x is not null)
            {
                x.Last = DateTime.Now; x.Name = name; if (transcript != "") x.Transcript = transcript;
                // The process that posted this IS the session. It and its ancestors lead to the window that hosts it.
                if (x.Pids.Length == 0 || !Proc.Same(x.Pids[0], x.Born)) { var pid = Proc.PidForLocalPort(remotePort, Port); if (pid > 0) { x.Pids = Proc.Chain(pid); x.Born = Proc.Started(pid); } }
                if (ev == "PostToolUse" && Did(tool) != "") x.Doing = Did(tool);
                if (ev == "UserPromptSubmit") x.Doing = "";
                if (state is not null && state != x.State)
                {
                    // Finished while its own window is the one in front: the owner is looking at it. Nothing to announce.
                    // Only when that window is a plain console holding this session alone. The Claude app and Windows
                    // Terminal can keep several sessions in one window: being there says nothing about which one he is
                    // reading, so those are always announced.
                    if (state == "done" && Desk.WindowForPids(x.Pids) is var win && win != 0 && win == Desk.FrontWindowId() && Alone(win)) state = "idle";
                    x.State = state; x.At = DateTime.Now; x.Seen = false;
                    Log($"AGENT claude {name}: {state}{(ev == "Notification" ? $" ({kind})" : "")}");
                }
            }
        }
    }
    EvalAgents(); SaveAgents();
    return Results.Ok();
});
// From the status line of a Claude Code session (scripts/claude-statusline.mjs): how much of the 5-hour and weekly
// allowance is used and when each comes back. Four numbers; nothing else from that session.
app.MapPost("/agents/claude-usage", async (HttpRequest req) =>
{
    try
    {
        using var doc = await JsonDocument.ParseAsync(req.Body); var o = doc.RootElement;
        // Tests and the picture script post made-up readings; this forgets them so nothing made up stays on his screen.
        if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("clear", out var clr) && clr.ValueKind == JsonValueKind.True)
        {
            lock (agentGate) claudeUse = lastRealClaude;
            EvalLimits();
            Notices.Clear("claude:5h"); Notices.Clear("claude:7d"); EvalAgents();
            return Results.Ok();
        }
        double Num(string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : -1;
        DateTime When(string n) { var t = Num(n); return t > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)t).LocalDateTime : DateTime.MinValue; }
        double p5 = Num("p5"), p7 = Num("p7");
        if (p5 < 0 && p7 < 0) return Results.Ok();
        bool first = claudeUse.at == DateTime.MinValue;
        // Only Claude Code's own status line (src:"statusline") posts a real reading: it is kept and trusted. Anything else
        // is a display-only override (tests, the picture script): shown until "clear" or the next real reading, never saved.
        bool real = Logic.PostedIsReal(o.TryGetProperty("src", out var srcEl) && srcEl.ValueKind == JsonValueKind.String ? srcEl.GetString() : null);
        // "at" (seconds) is only for a test putting back the reading it found, with its real age; never in the future.
        var at = When("at"); if (real || at == DateTime.MinValue || at > DateTime.Now) at = DateTime.Now;
        lock (agentGate) { claudeUse = (p5 < 0 ? -1 : Math.Clamp(p5, 0, 100), p7 < 0 ? -1 : Math.Clamp(p7, 0, 100), When("r5"), When("r7"), at); if (real) lastRealClaude = claudeUse; claudeAskFailedAt = Logic.FailedAfterPost(claudeAskFailedAt, real); }
        EvalLimits(); if (real) SaveLimits();
        if (first) Log("AGENT claude usage: first reading received" + (real ? " (status line)" : " (posted override, not kept)"));
        // Close to a limit is worth saying once, wherever he is looking.
        if (p5 >= 90) Notices.Set("claude:5h", "limit", "Claude 5-hour limit", $"{p5:0} % used" + (claudeUse.r5 > DateTime.Now ? $" \u00b7 back {claudeUse.r5:HH:mm}" : ""), true); else if (p5 < 85) Notices.Clear("claude:5h");
        if (p7 >= 90) Notices.Set("claude:7d", "limit", "Claude weekly limit", $"{p7:0} % used" + (claudeUse.r7 > DateTime.Now ? $" \u00b7 back {claudeUse.r7:ddd HH:mm}" : ""), true); else if (p7 < 85) Notices.Clear("claude:7d");
        EvalAgents();
    }
    catch { }
    return Results.Ok();
});
// Read-only (nothing is invoked): for each live Claude app session, how many sidebar entries match it (must be 1).
app.MapGet("/debug/claude-entries", () => Desk.Last().Find(w => w.Proc == "claude") is { } cw ? ClaudeApp.Inspect(cw.Id) : "no Claude window on the map");
// For checking by hand: each session, its state, and which window it resolves to (app name only).
app.MapGet("/debug/agents", () => { lock (agentGate) return ext.Describe() + "\n" + (chatgpt.Count == 0 ? "ChatGPT tabs known: none" : "ChatGPT tabs known: " + string.Join(", ", chatgpt.Values.Select(v => $"{v.State}{(v.Seen ? " (visited)" : "")} for {(DateTime.Now - v.At).TotalSeconds:F0} s, last heard {(DateTime.Now - v.Heard).TotalSeconds:F0} s ago"))) + "\n" + string.Join("  ||  ", claude.Values.Select(x => { var w = Desk.WindowForPids(x.Pids); var win = Desk.Last().Find(v => v.Id == w); return $"{x.Name} | {x.State}{(x.Seen ? " (seen)" : "")} | process chain {x.Pids.Length} | window: {(win is null ? "none found" : win.App + (win.Here ? "" : " (other desktop)"))}"; })); });
// Going to look clears it. When the window that hosts a finished session has been in front for a second, its line goes.
// What "going to look" proves depends on the window:
//   a window that holds this one session (a terminal): he has seen it. Finished -> cleared. Asked -> no longer loud.
//   a window that holds several sessions (the Claude app): he has been to the app, we cannot know which session he
//   read. Counted only when he ARRIVES there after the event, and then it becomes a quiet line, not nothing.
// The window in front when the agent starts is not an arrival: he may have been there all along, before what is waiting
// happened (found by the restart test, 2026-11-12: a remembered "needs your answer" went quiet after a restart).
long seenFront = 0; DateTime seenSince = DateTime.MinValue; bool firstFront = true;
afterMap = () =>
{
    var front = Desk.FrontWindowId();
    if (front != seenFront) { seenFront = front; seenSince = firstFront && front != 0 ? DateTime.MinValue : DateTime.Now; if (front != 0) firstFront = false; return; }
    if (front == 0 || seenSince == DateTime.MinValue || (DateTime.Now - seenSince).TotalMilliseconds < 1000) return;
    bool changed = false;
    lock (agentGate)
    {
        // A finished ChatGPT answer is seen when its tab is the one showing in the window in front. Titles are all there is
        // to match by: only when exactly one finished answer has that title is it cleared. Several with the same title
        // ("New chat") become quiet lines: he has been to one of them, we cannot know which.
        if (chatgpt.Count > 0 && Desk.Last().Find(w => w.Front) is { } fw && fw.Tabs.Find(t => t.Selected) is { } ft)
        {
            var showing = System.Text.RegularExpressions.Regex.Replace(ft.Title, @"^ChatGPT\s*[-\u2013]\s*", "");
            if (showing.Length > 120) showing = showing[..120];
            var hits = chatgpt.Where(kv => kv.Value.State == "done" && kv.Value.Title == showing).ToList();
            if (hits.Count == 1) { chatgpt.Remove(hits[0].Key); changed = true; Log("AGENT chatgpt: seen (its tab is in front)"); }
            else foreach (var h in hits.Where(h => !h.Value.Seen)) { h.Value.Seen = true; changed = true; Log("AGENT chatgpt: a tab with that title visited, several share it: now a quiet line"); }
        }
        var here = claude.Values.Where(x => x.Pids.Length > 0 && Desk.WindowForPids(x.Pids) == front).ToList();
        foreach (var x in here.Where(x => x.State is "done" or "needs" && !x.Seen))
        {
            bool alone = Alone(front);
            if (!alone && seenSince <= x.At) continue;                 // already in the app when it happened: proves nothing
            var after = $"{(DateTime.Now - x.At).TotalSeconds:F0} s after it {(x.State == "done" ? "finished" : "asked")}";
            if (alone && x.State == "done") { x.State = "idle"; x.At = DateTime.Now; Log($"AGENT claude {x.Name}: seen {after}"); }
            else { x.Seen = true; Log($"AGENT claude {x.Name}: {(alone ? "seen" : "its window visited")} {after}; now a quiet line"); }
            changed = true;
        }
    }
    if (changed) { EvalAgents(); SaveAgents(); }
};
// From Sidekick's own Edge extension (extension/): one small post when a ChatGPT tab starts or stops generating,
// is looked at, or closes. It carries the tab's title and three flags, nothing from the conversation.
app.MapPost("/agents/chatgpt", async (HttpRequest req) =>
{
    string said = "malformed";
    try
    {
        using var doc = await JsonDocument.ParseAsync(req.Body);
        var o = doc.RootElement;
        long id = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out var iv) ? iv : 0;
        string Str(string n, int max) { var v = o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : ""; return v.Length > max ? v[..max] : v; }
        int Int(string n) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var x) ? x : -1;
        // How the page script decided: which of its selectors matched ("none" if none did) and, when none did, the names
        // of the page's controls that look like stop / send / composer. Names of controls only, never page content.
        var sel = System.Text.RegularExpressions.Regex.Replace(Str("sel", 60), "[^A-Za-z0-9_ =\"\\[\\]*:-]", "");
        var ids = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("ids", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array
            ? string.Join(",", idsEl.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => System.Text.RegularExpressions.Regex.Replace(e.GetString() ?? "", "[^A-Za-z0-9_-]", "")).Where(s => s.Length is > 0 and <= 40).Take(12)) : "";
        lock (ext) { ext.Posts++; ext.Heard = DateTime.Now; if (Str("v", 12) is { Length: > 0 } ver) ext.Version = ver; if (sel != "") ext.Selector = sel; if (sel == "none") ext.Controls = ids; if (Int("sent") >= 0) ext.Sent = Int("sent"); if (Int("failed") >= 0) ext.Failed = Int("failed"); }
        long seq = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("seq", out var sqEl) && sqEl.ValueKind == JsonValueKind.Number && sqEl.TryGetInt64(out var sqv) ? sqv : 0;
        // The complete list of open ChatGPT tabs, sent by the extension when its link to the agent opens: a card whose tab
        // is not in it (and was last reported before the list was taken) is a ghost of a tab that closed unheard.
        if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("inventory", out var invEl) && invEl.ValueKind == JsonValueKind.Array)
        {
            var inv = invEl.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out _)).Select(e => e.GetInt64()).ToHashSet();
            List<long> ghosts;
            lock (agentGate)
            {
                ghosts = seq > 0 ? Logic.ChatGhosts(chatgpt.Keys.ToDictionary(k => k, k => chatgptSeq.TryGetValue(k, out var cs) ? cs.Seq : 0L), inv, seq) : new();
                foreach (var g in ghosts) chatgpt.Remove(g);
            }
            said = $"inventory of {inv.Count} open tab(s)" + (ghosts.Count > 0 ? $", {ghosts.Count} card(s) of closed tabs dropped" : "");
            if (ghosts.Count > 0) EvalAgents();
        }
        else if (id != 0)
        {
            string title = Desk.Clean(Str("title", 400)); if (title.Length > 120) title = title[..120];
            bool gen = o.TryGetProperty("generating", out var gEl) && gEl.ValueKind == JsonValueKind.True;
            bool seen = o.TryGetProperty("visible", out var vEl) && vEl.ValueKind == JsonValueKind.True;
            bool gone = o.TryGetProperty("gone", out var xEl) && xEl.ValueKind == JsonValueKind.True;
            said = (gone ? "tab closed" : gen ? "generating" : "not generating") + (gone ? "" : seen ? ", in view" : ", out of view") + (sel == "" ? "" : $", selector {sel}") + (sel == "none" && ids != "" ? $", controls on the page: {ids}" : "");
            bool stale = false;
            lock (agentGate)
            {
                chatgpt.TryGetValue(id, out var cur);
                var now = DateTime.Now;
                // A report older than the last accepted for this tab (a late retry) never overwrites newer state.
                if (!Logic.ChatReportFresh(chatgptSeq.TryGetValue(id, out var last) ? last.Seq : null, seq)) stale = true;
                else if (seq > 0) chatgptSeq[id] = new ChatSeq { Seq = seq, At = now };
                if (stale) { }
                else if (gone) chatgpt.Remove(id);
                else if (gen) { if (cur is null || cur.State != "working") chatgpt[id] = cur = new ChatTab { At = now }; cur.State = "working"; cur.Title = title; cur.Heard = now; cur.Seen = false; }
                else if (cur?.State == "working") { if (seen) chatgpt.Remove(id); else { cur.State = "done"; cur.Title = title; cur.At = now; cur.Heard = now; Log("AGENT chatgpt: an answer finished out of view"); } }
                else if (cur?.State == "done") { if (seen) chatgpt.Remove(id); else { cur.Title = title; cur.Heard = now; } }
            }
            if (stale) said = "stale report refused (an older one than the last accepted for that tab)";
            else EvalAgents();
        }
        else said = "no tab number";
    }
    catch { }
    Log($"CHATGPT POST 200 {said}");
    return Results.Ok();
});
// A limit notice says something about a moment: it goes when its limit has reset, or when the reading behind it is
// over 15 minutes old (one outlived the reset). Test notices go after 2 minutes.
_ = Task.Run(async () =>
{
    while (true)
    {
        await Task.Delay(2000);
        try
        {
            var u = claudeUse; var now = DateTime.Now; bool old = (now - u.at).TotalMinutes > 15;
            if (old || (u.r5 != DateTime.MinValue && u.r5 <= now)) Notices.Clear("claude:5h");
            if (old || (u.r7 != DateTime.MinValue && u.r7 <= now)) Notices.Clear("claude:7d");
            Notices.ExpireTests(TimeSpan.FromMinutes(2));
        }
        catch { }
    }
});
CodexWatch.Log = Log;
// Timed (latency investigation 2026-11-17): a Codex change is logged when read (CODEX ...) and when the page was told.
CodexWatch.Changed += () => { try { var t = System.Diagnostics.Stopwatch.StartNew(); EvalAgents(); Log($"AGENT codex: pages told in {t.ElapsedMilliseconds} ms ({clients.Count} page(s))"); EvalLimits(); SaveLimits(); } catch { } };

CodexWatch.Start();
// What was remembered from before a restart is on the screen at once, not at the first 20-second pass.
try { EvalAgents(); } catch { }
// Every 3 s (was 20 s): a dismissed or answered question clears within seconds. Cheap reads only: the registry (re-read
// at most every 3 s), a file time per session, what is already in memory; nothing is sent unless it changed.
_ = Task.Run(async () => { while (true) { await Task.Delay(3000); try { EvalAgents(); } catch { } } });
// Tell open pages when the page file changes, so an edit on the PC shows on the iPad within a couple of seconds.
_ = Task.Run(async () => { var v = PageVersion(); while (true) { await Task.Delay(2000); try { var n = PageVersion(); if (n != v) { v = n; foreach (var ws in clients.Keys) _ = Send(ws, JsonSerializer.Serialize(new { type = "hello", v = n })); } } catch { } } });

// ---- Screenshot of the iPad's own rendering, for judging the design (kept in probe-log/shots, never committed) ----
var shotDir = Path.Combine(logDir, "shots");
app.MapGet("/debug/shot", () => { foreach (var ws in clients.Keys) _ = Send(ws, "{\"type\":\"shot\"}"); return "asked " + clients.Count + " client(s)"; });
app.MapGet("/debug/orient", (string to) => { foreach (var ws in clients.Keys) _ = Send(ws, "{\"type\":\"orient\",\"to\":\"" + (to == "l" ? "l" : "p") + "\"}"); return "asked"; });
app.MapGet("/debug/full", () => Win.LastRects);
app.MapGet("/debug/ui", (string? what, int? list, int? on, string? label) => { var lab = System.Text.RegularExpressions.Regex.Replace(label ?? "", "[^a-z0-9-]", ""); if (lab.Length > 60) lab = lab[..60]; var w = what is "audit" or "sure" or "say" or "sheet" or "nosheet" or "fault" or "home" or "music" or "desk" or "sound" or "lights" or "open" or "probe" ? what : "list"; bool o = (list ?? on ?? 0) == 1; foreach (var ws in clients.Keys) _ = Send(ws, "{\"type\":\"ui\",\"what\":\"" + w + "\",\"label\":\"" + lab + "\",\"on\":" + (o ? "true" : "false") + "}"); return "asked " + w; });
app.MapPost("/shot", async (HttpRequest req) =>
{
    using var ms = new MemoryStream();
    await req.Body.CopyToAsync(ms);
    if (ms.Length is < 100 or > 8_000_000) return Results.BadRequest();
    Directory.CreateDirectory(shotDir);
    var f = Path.Combine(shotDir, $"ipad-{DateTime.Now:HHmmss}.png");
    await File.WriteAllBytesAsync(f, ms.ToArray());
    Log($"SHOT saved {Path.GetFileName(f)} ({ms.Length / 1024} KB)");
    return Results.Ok();
});

// The page reloads itself when the page file on the PC has changed since it was loaded.
string PageVersion() { try { return Directory.GetFiles(Path.Combine(contentRoot, "wwwroot"), "*", SearchOption.AllDirectories).Max(f => File.GetLastWriteTimeUtc(f).Ticks).ToString(); } catch { return "0"; } }

MusicLink.Log = Log;
MusicLink.Changed += () => { var j = MusicLink.Json; foreach (var ws in clients.Keys) _ = Send(ws, j); };
app.Map("/ext", async ctx =>
{
    // The middleware has already refused anything but Sidekick's own extension on this route.
    if (!ctx.WebSockets.IsWebSocketRequest || !ctx.Request.Headers.Origin.ToString().StartsWith("chrome-extension://", StringComparison.Ordinal)) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    _ = Task.Run(async () => { while (ws.State == WebSocketState.Open) { await Task.Delay(20000); try { using var c = new CancellationTokenSource(3000); await ws.SendAsync(Encoding.UTF8.GetBytes("{\"t\":\"ping\"}"), WebSocketMessageType.Text, true, c.Token); } catch { break; } } });
    await MusicLink.Attach(ws);
});
app.MapGet("/music/now-art", async (long? v) => (v is null || v == MusicLink.NowArtVersion()) && await MusicLink.NowArtBytes() is { } b ? Results.Bytes(b, "image/jpeg") : Results.NotFound());
// ?v= (the item's artv): served only while the item's picture is still that one, so the page can tell when it changed.
app.MapGet("/music/art/{n:int}", async (int n, string? v) => await MusicLink.Art(n, v) is { } b ? Results.Bytes(b, "image/jpeg") : Results.NotFound());
app.MapGet("/debug/music", () => MusicLink.Json);
app.Map("/ws", async ctx =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    clients[ws] = new SemaphoreSlim(1, 1);
    Log("client connected");
    await Send(ws, JsonSerializer.Serialize(new { type = "hello", v = PageVersion() }));
    EvalVolume(); try { await Refresh(); } catch { }               // these are not kept fresh while nobody is connected
    try { EvalSound(); } catch { }                                 // nor is the sound (outputs, per-app levels, microphone)
    Lights.Poke();                                                  // the bulbs are asked now; their fresh state follows if it differs
    await Send(ws, pcJson);
    await Send(ws, volJson);
    await Send(ws, agentsJson);
    await Send(ws, noticesJson);
    await Send(ws, mapJson);
    if (scanFails >= 2 || scanHung) await Send(ws, "{\"type\":\"mapstale\",\"on\":true}");
    _ = EvalMap();
    await Send(ws, MediaOut());
    if (soundJson != "") await Send(ws, soundJson);
    if (Lights.Json != "") await Send(ws, Lights.Json);
    if (MusicLink.Json != "") await Send(ws, MusicLink.Json);
    if (limitsJson != "") await Send(ws, limitsJson);
    var buf = new byte[4096];
    try
    {
        while (ws.State == WebSocketState.Open)
        {
            var res = await ws.ReceiveAsync(buf, CancellationToken.None);
            if (res.MessageType == WebSocketMessageType.Close) break;
            if (!res.EndOfMessage || res.Count > 512) continue;
            // A message that is not the expected shape is dropped; it must never end the connection or reach an action.
            JsonDocument doc;
            try { doc = JsonDocument.Parse(buf.AsMemory(0, res.Count)); } catch { continue; }
            using var _doc = doc;
            if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            var a = doc.RootElement.TryGetProperty("a", out var aEl) && aEl.ValueKind == JsonValueKind.String ? aEl.GetString() ?? "" : "";
            var id = doc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var idv) ? idv : 0;
            if (a == "ping") { await Send(ws, $"{{\"type\":\"pong\",\"id\":{id}}}"); continue; }
            // Desk actions. Numbers only: a volume level, or a window id and tab position from the map we sent.
            if (a is "vol" or "mute" or "jump" or "win.min" or "win.desktop" or "dock" or "app" or "close" or "agent.go" or "desk" or "notice.go" or "notice.x" or "out" or "mic" or "light" or "light.name" or "light.id" or "m.play" or "m.open" or "m.close" or "m.refresh" or "limits.refresh")
            {
                // Each kind of action has its own lane: actions in one lane keep their order, lanes run side by side, so a
                // slow light or music request never holds up a touch elsewhere, the volume, or the link's pings.
                var root = doc.RootElement.Clone();
                if (a == "vol") await DeskAct(ws, root, a, id);
                else _ = Lane(a, () => DeskAct(ws, root, a, id), () => Send(ws, JsonSerializer.Serialize(new { type = "ack", id, ok = false, asked = false, pcMs = 0, level = (int?)null, note = "The PC was busy with something else; nothing was done" })));
                continue;
            }
            var mediaA = a; var mroot = doc.RootElement.Clone();
            _ = Lane("media", async () =>
            {
                var sw = Stopwatch.StartNew();
                var (ok, verify) = await Act(mediaA, Target(mroot));
                var mnote = !ok && Target(mroot).StartsWith("app:", StringComparison.Ordinal) && boundGone ? "That player is no longer playing anything" : "";
                await Send(ws, JsonSerializer.Serialize(new { type = "ack", id, ok, pcMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1), note = mnote }));
                _ = verify.ContinueWith(async v => { if (v.Result == false) await Send(ws, $"{{\"type\":\"noeffect\",\"id\":{id},\"a\":\"{mediaA}\"}}"); });
            }, () => Send(ws, JsonSerializer.Serialize(new { type = "ack", id, ok = false, pcMs = 0, note = "The PC was busy with something else; nothing was done" })));
        }
    }
    catch { }
    finally { clients.TryRemove(ws, out _); Log("client disconnected"); }
});

// ---- Lanes: one queue per kind of action (see the /ws loop).
string LaneOf(string a) => a switch
{
    "light" or "light.name" or "light.id" or "light.scene" => "light",
    "m.play" or "m.open" or "m.close" or "m.refresh" => "music",
    "out" or "mic" or "mute" => "sound",
    "limits.refresh" => "limits",          // a Codex read takes ~1.5 s: never in front of a window touch
    "media" => "media",
    _ => "desk",
};
async Task Lane(string a, Func<Task> work, Func<Task>? dropped = null)
{
    var l = lanes.GetOrAdd(LaneOf(a), _ => new SemaphoreSlim(1, 1));
    // An action that could not start within 5 s is dropped, not run late: by then he has moved on (and the page has
    // already told him it did not happen).
    if (!await l.WaitAsync(TimeSpan.FromSeconds(5))) { Log($"ACTION {a} dropped: waited too long behind another"); if (dropped is not null) try { await dropped(); } catch { } return; }
    try { await work(); } catch (Exception e) { Log("ACTION failed: " + e.GetType().Name); } finally { l.Release(); }
}
static JsonElement root0(JsonDocument d) => d.RootElement.Clone();
// Which player a media action is for: "ytm" (the Music page's YouTube Music) or the one Sidekick picks.
static string Target(JsonElement r) => r.TryGetProperty("to", out var t) && t.ValueKind == JsonValueKind.String && (t.GetString() == "ytm" || (t.GetString() ?? "").StartsWith("app:", StringComparison.Ordinal) && (t.GetString() ?? "").Length < 300) ? t.GetString() ?? "" : "";
async Task DeskAct(WebSocket ws, JsonElement root, string a, int id)
{
        int Num(string name, int dflt) => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n) ? n : dflt;
        long Big(string name) => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n) ? n : 0;
        var swd = Stopwatch.StartNew();
        string note = "";
        // while the window scan is stuck, nothing is done to a window named from a list that may be old
        if (scanHung && a is "jump" or "close" or "win.min" or "dock" or "app") { await Send(ws, JsonSerializer.Serialize(new { type = "ack", id, ok = false, asked = false, pcMs = 0, level = (int?)null, note = "The window list is not updating; try again in a moment" })); return; }
        async Task<bool> LimitsRefresh()
        {
            var tool = root.TryGetProperty("tool", out var tEl) ? (tEl.ValueKind == JsonValueKind.String ? Logic.RefreshTool(tEl.GetString()) : null) : Logic.RefreshTool(null);
            if (tool == "codex") { note = await RefreshCodex(); return note == ""; }
            if (tool != "claude") { note = "Nothing was done"; return false; }
            if (Logic.RefreshRefusal(DateTime.Now, claudeAskedAt, lastRealClaude.at, ClaudeRanSince(), PcResting(), !clients.IsEmpty, MapFresh()) is { } nope) { note = nope; return false; }
            claudeAskNow = true; return true;
        }
        async Task<bool> Mic()
        {
            var (mute, form) = Logic.MicWish(Num("mute", -1), Num("on", -1));
            Log($"MIC asked by the {form} form: {(mute is null ? "refused" : mute.Value ? "mute" : "unmute")}");
            if (mute is null) { note = "Nothing was done"; return false; }
            return await Task.Run(() => Sound.SetMicMute(mute.Value));
        }
        async Task<bool> LightSet(int b, bool? on, int dim, int k, int hue, int scene) { var ok = await Lights.Set(b, on, dim, k, hue, scene); note = Lights.Note; return ok; }
        string? how = a == "close" ? await Task.Run(() => Desk.Close(Big("win"), Num("tab", -1), Num("th", 0), Num("rid", 0))) : null;
        // a launcher touch ("app" or "dock" without "another"): decided now, from the window really in front (Desk.AppTap).
        // With another:1 (a long press's "New window", an Edge profile's row): one more window, never a minimise or restore.
        // "app" with edge:1 (no n): the aggregate Edge key, decided the same way over every Edge browser window.
        if (a is "app" or "dock")
        {
            int dn = Num("n", -1);
            // edge:1 = the one aggregate Edge key: all Edge browser windows of every profile (Desk.EdgeTap)
            if (a == "app" && Num("edge", 0) == 1) { var (h, why) = await Task.Run(Desk.EdgeTap); how = h; note = why; }
            else if (Num("another", 0) == 1) { how = await Task.Run(() => Desk.DockTap(dn, true)); if (how is null) note = "No new window can be opened for that"; }
            else { var (h, why) = await Task.Run(() => Desk.AppTap(dn)); how = h; note = why; }
        }
        bool done = a switch
        {
            "close" => how == "closed",
            "agent.go" => await Task.Run(async () =>
            {
                (string kind, string key) t; int[] pids = Array.Empty<int>();
                lock (agentGate) { if (!agentTargets.TryGetValue(Num("k", int.MinValue), out t)) return false; if (t.kind == "claude" && claude.TryGetValue(t.key, out var cs)) pids = cs.Pids; }
                if (t.kind == "chatgpt")
                {
                    string ctitle; long cid;
                    lock (agentGate) { if (!long.TryParse(t.key, out cid) || !chatgpt.TryGetValue(cid, out var ct)) return false; ctitle = ct.Title; }
                    // To the tab only when exactly one tab has that title; otherwise to the window of the first, and the
                    // card stays as a quiet line (we cannot know he reached the right one).
                    // The extension knows the very tab that reported this answer: it makes that tab the active one in its
                    // window, then this agent brings that window forward. Titles are only the fallback (they change, and
                    // two tabs can share one), used when the extension is not connected.
                    bool wentC = false, exact = false;
                    if (MusicLink.Connected && await MusicLink.AskExt("tab", "focus", new { key = cid }, 4000) is { } fr && fr.TryGetProperty("title", out var ftEl))
                    {
                        var ftitle = Desk.Clean(ftEl.GetString() ?? "");
                        await Task.Delay(250);
                        // The gated scan (never two at once); a scan already running may predate the switch, so look up to 3 times.
                        List<DeskWindow> wins = Desk.Last(), cands = new();
                        for (int tries = 0; tries < 3 && cands.Count == 0; tries++)
                        {
                            await EvalMap(); wins = Desk.Last();
                            cands = wins.Where(w => w.Proc == "msedge" && (w.Title == ftitle || w.Tabs.Any(x => x.Selected && x.Title == ftitle))).ToList();
                            if (cands.Count == 0) await Task.Delay(300);
                        }
                        if (cands.Count == 1) { wentC = Desk.Jump(cands[0].Id, -1); exact = wentC; }
                        else if (cands.Count == 0 && wins.Find(w => w.Front) is { Proc: "msedge" } fw2 && fw2.Title == ftitle) { wentC = true; exact = true; }
                        Log($"AGENT chatgpt: exact tab {(exact ? "opened" : "activated in Edge, but its window was not found to bring forward")}");
                    }
                    if (!wentC) (wentC, exact) = Desk.JumpToTabTitled(ctitle);
                    if (!wentC) note = "That ChatGPT tab could not be found";
                    // Touching the card and landing on its exact tab is seeing the answer (the page's own "in view" report
                    // would say the same, but a page left over from an extension reload cannot send it). Inexact: quiet line.
                    if (wentC) lock (agentGate) if (chatgpt.TryGetValue(cid, out var c2) && c2.State == "done") { if (exact) chatgpt.Remove(cid); else c2.Seen = true; }
                    return wentC;
                }
                if (t.kind == "codex") return Desk.JumpToProcess("chatgpt", "codex");
                var win = Desk.WindowForPids(pids);            // the window this very session runs in; no guessing
                bool went = win != 0 && Desk.Jump(win, -1);
                // In the Claude app, go on to that exact session (its sidebar entry has the session's title).
                // The session's own entry, found through the app's record of it (nested sessions carry their parent's title).
                if (went && Desk.Last().Find(v => v.Id == win) is { Proc: "claude" })
                {
                    var regTitle = ClaudeApp.Sessions().TryGetValue(t.key, out var reg) && reg.Title != "" ? reg.Title : (claude.TryGetValue(t.key, out var cn) ? cn.Name ?? "" : "");
                    var (opened, where) = ClaudeApp.OpenSession(win, t.key, regTitle);
                    if (!opened) note = where;
                }
                if (went && note == "") lock (agentGate) if (claude.TryGetValue(t.key, out var cs2) && cs2.State is "done" or "needs" && !cs2.Seen)
                {   // Touching the card is him saying "I know". In a plain console holding only this session, finished ->
                    // cleared. In a shared window (the Claude app, Windows Terminal) it becomes the quiet "finished" line,
                    // as visiting does: he reached the window, not necessarily this session.
                    if (cs2.State == "done" && Alone(win)) { cs2.State = "idle"; cs2.At = DateTime.Now; } else cs2.Seen = true;
                    Log($"AGENT claude {cs2.Name}: acknowledged on the iPad");
                }
                return went;
            }),
            "desk" => await Task.Run(() => Desk.JumpToDesktop(Num("n", -1))),
            // A notice is addressed by its number; what it opens is the file the PC itself saw arrive, shown in its folder.
            "notice.go" => await Task.Run(() =>
            {
                int k = Num("k", -1); var path = Notices.PathOf(k);
                if (path is null) return false;
                // Explorer reads "/select,<path>" itself and does not accept the argument quoted as a whole, which is
                // what the argument-list form does to a path with a space: it then ignored it and opened Documents
                // So: one argument string, the path alone in quotes.
                // If the file has gone since (moved, opened and deleted), open the Downloads folder itself.
                bool there = File.Exists(path) && !path.Contains('"');
                var args = there ? "/select,\"" + path + "\"" : "\"" + Path.GetDirectoryName(path) + "\"";
                var folders = Desk.FolderWindows();
                try { Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = false })?.Dispose(); } catch { return false; }
                bool raised = Desk.RaiseFolderWindow(Path.GetFileName(Path.GetDirectoryName(path)) ?? "", folders);
                Log($"NOTICE download opened: {(there ? "the file shown in its folder" : "the file is gone, its folder opened")}; window in front: {raised}");
                Notices.Dismiss(k); return raised;
            }),
            "notice.x" => Notices.Dismiss(Num("k", -1)),
            "out" => await Task.Run(() => Sound.SetOutput(Num("n", -1))),
            // mute:1 mutes, mute:0 unmutes (the explicit form); the legacy on keeps its old
            // meaning (on:1 -> mute). Which form arrived is logged.
            "mic" => await Mic(),
            "light" => await LightSet(Num("b", -1), Num("on", -1) switch { 0 => false, 1 => true, _ => null }, Num("dim", -1), Num("k", -1), Num("hue", -1), Num("scene", 0)),
            "light.name" => Lights.Name(Num("b", -1), root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() ?? "" : ""),
            "light.id" => await Lights.Identify(Num("b", -1)),
            "m.play" => await PlayChosen(ws, id, Num("n", -1)),
            "m.open" => await MusicLink.Open(Num("n", -1)),
            "m.close" => Ok(MusicLink.Close),
            "m.refresh" => Ok(() => _ = MusicLink.Refresh(force: false)),
            // Accepted -> asked within 5 s (the page keeps its indicator until the reading changes); declined -> ok:false with
            // the reason as the note, so the page stops its indicator at once.
            // tool: "claude" (absent = claude, the page before the field) or "codex" (read now: free, about 1.5 s)
            "limits.refresh" => await LimitsRefresh(),
            "vol" => Num("v", -1) is >= 0 and <= 100 && Desk.SetVolume(Num("v", 0)),
            "mute" => Desk.ToggleMute(),
            "jump" => await Task.Run(() => Desk.Jump(Big("win"), Num("tab", -1), Num("th", 0), Num("rid", 0))),
            "win.min" => await Task.Run(() => { var okm = Desk.MinimizeFront(Big("win")); if (!okm) note = "That window is not the one in front any more"; return okm; }),
            "win.desktop" => Desk.ToggleDesktop(),
            "app" or "dock" => how is not null,
            _ => false,
        };
        // A volume change is answered with the level the PC is actually at, so the fader can never keep a level that did not arrive.
        await Send(ws, JsonSerializer.Serialize(new { type = "ack", id, ok = done, asked = how == "asked", how = a is "app" or "dock" ? how ?? "" : null, pcMs = swd.ElapsedMilliseconds, level = a == "vol" ? Desk.Volume()?.level : null, note }));
        if (a != "vol") Log($"DESK {a} ok={done} in {swd.ElapsedMilliseconds} ms");
        if (a is "notice.go" or "notice.x" or "light" or "light.name" or "light.id" or "m.play" or "m.open" or "m.close" or "m.refresh" or "limits.refresh") return;
        if (a is "out" or "mic") { EvalSound(); return; }
        EvalVolume();
        // Look now, and once more when Windows and Edge have finished moving things.
        if (done && a is "jump" or "dock" or "app" or "agent.go" or "desk" or "win.min") SendMap(Desk.Last());      // what we already know, at once
        if (a == "agent.go") { EvalAgents(); SaveAgents(); }
        if (a is "jump" or "win.min" or "win.desktop" or "dock" or "app" or "close" or "agent.go" or "desk") { _ = EvalMap(); _ = Task.Delay(450).ContinueWith(_ => EvalMap()); }
        return;
}

static bool Ok(Action a) { a(); return true; }
// A chosen piece of music counts as played only when Windows' media session then shows a different title (or the
// chosen one) within 8 s. Otherwise the iPad is told YouTube Music did not respond.
async Task<bool> PlayChosen(WebSocket ws, int id, int n)
{
    string before = mediaTitles.Values.FirstOrDefault(v => v != "") ?? "";
    string Now() { try { using var d = JsonDocument.Parse(mediaJson); return d.RootElement.TryGetProperty("title", out var t) ? t.GetString() ?? "" : ""; } catch { return ""; } }
    var was = Now();
    var (ok, title, video) = await MusicLink.Play(n);
    if (!ok) return false;
    int mine = Interlocked.Increment(ref playSeq);
    _ = Task.Run(async () =>
    {
        for (int i = 0; i < 32; i++)
        {
            await Task.Delay(250);
            if (mine != playSeq) return;                         // a later choice superseded this one
            // A song: it counts when YouTube Music says that very song is playing.
            if (video != "") { if (MusicLink.NowVideo == video && MusicLink.NowPlaying) { Log("MUSIC chosen song is playing"); return; } if (i < 31) continue; }
            bool playing = false, ytm = false; var now = "";
            try { using var d = JsonDocument.Parse(mediaJson); var r = d.RootElement; now = r.TryGetProperty("title", out var tt) ? tt.GetString() ?? "" : ""; playing = r.TryGetProperty("playing", out var pl) && pl.ValueKind == JsonValueKind.True; ytm = r.TryGetProperty("app", out var ap) && (ap.GetString() ?? "").Contains("youtube", StringComparison.OrdinalIgnoreCase) || r.TryGetProperty("music", out var mu) && mu.ValueKind == JsonValueKind.True; } catch { }
            if (playing && ytm && now != "" && ((title != "" && now.Contains(title, StringComparison.OrdinalIgnoreCase)) || now != was)) { Log("MUSIC chosen music is playing"); return; }
        }
        Log("MUSIC chosen music: no change seen in 8 s");
        await Send(ws, $"{{\"type\":\"noeffect\",\"id\":{id},\"a\":\"m.play\"}}");
    });
    return true;
}

// ---- Link supervisor --------------------------------------------------------------------------
// Keeps the SSH reverse tunnel to the iPad up without anyone starting it: finds the iPad (last known
// address, else by its MAC on the local network), brings the Sidekick shell to the front, opens the
// tunnel, and starts over whenever the tunnel ends (laptop slept, Wi-Fi dropped, iPad rebooted).
// Only a host presenting the iPad's pinned SSH host key is accepted, whatever its address.
int tunnelPort = 0; bool knocked = false;      // the PC-side port of the last tunnel that really was up; whether we have already knocked for it
var stateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidekick");
var ipFile = Path.Combine(stateDir, "ipad-ip.txt");
var knownHosts = Path.Combine(stateDir, "known_hosts");
// The iPad's hardware address (for finding it again when DHCP moves it), from local configuration only:
// SIDEKICK_IPAD_MAC, else %LOCALAPPDATA%\Sidekick\ipad-mac.txt, written as aa-bb-cc-dd-ee-ff. Without it the saved
// address is the only one tried.
string ReadSetting(string env, string file) { var v = Environment.GetEnvironmentVariable(env); if (string.IsNullOrWhiteSpace(v)) try { var f = Path.Combine(stateDir, file); if (File.Exists(f)) v = File.ReadAllText(f); } catch { } return (v ?? "").Trim(); }
var IpadMac = ReadSetting("SIDEKICK_IPAD_MAC", "ipad-mac.txt").ToLowerInvariant().Replace(':', '-');
var sshKey = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "sidekick_ipad_ed25519");
string linkState = "starting";
string lastGoodIp = "";
DateTime lastSweep = DateTime.MinValue;      // the address sweep runs at most every two minutes, and only on the iPad's own network
Process? tunnel = null;
// Put this process in a kill-on-close job so the ssh tunnel can never outlive the agent, even if the agent is killed.
// (Observed 2026-11-11: a force-killed agent left its tunnel running, which would block the next agent's tunnel.)
KillChildrenWithParent.Enable();

void SetLink(string s) { if (s != linkState) { linkState = s; Log("LINK " + s); } }

// Recovery after a network loss (decided standard: the screen back within about 10 s of the PC having a network again).
// While the link is down, attempts use a short connect timeout and, for the first minute, almost no pause between them;
// and the moment Windows reports a change of network, any wait or doomed attempt is cut short and a fresh one starts.
DateTime downSince = DateTime.MinValue;
var netKick = new CancellationTokenSource();
bool LinkUp() => linkState.StartsWith("up", StringComparison.Ordinal);
System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) =>
{
    if (LinkUp()) return;                         // a healthy tunnel is left alone; its own keep-alive notices a real loss
    Log("LINK Windows reports a network change: trying again now");
    var old = netKick; netKick = new CancellationTokenSource(); try { old.Cancel(); } catch { }
};
async Task Wait(int ms) { try { await Task.Delay(ms, netKick.Token); } catch (OperationCanceledException) { } }
bool Fresh() => downSince != DateTime.MinValue && (DateTime.UtcNow - downSince).TotalSeconds < 60;

ProcessStartInfo Ssh(string ip, params string[] tail)
{
    var psi = new ProcessStartInfo("ssh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
    foreach (var a in new[] { "-i", sshKey, "-o", "IdentitiesOnly=yes", "-o", "BatchMode=yes", "-o", LinkUp() || downSince == DateTime.MinValue ? "ConnectTimeout=5" : "ConnectTimeout=4",
        "-o", "HostKeyAlgorithms=+ssh-rsa", "-o", "HostKeyAlias=sidekick-ipad", "-o", "UserKnownHostsFile=" + knownHosts,
        "-o", "StrictHostKeyChecking=yes", "-o", "LogLevel=ERROR" }) psi.ArgumentList.Add(a);
    foreach (var a in tail) psi.ArgumentList.Add(a);
    return psi;
}

async Task<(int rc, string err)> RunSsh(string ip, int timeoutMs, params string[] remote)
{
    using var p = Process.Start(Ssh(ip, new[] { "root@" + ip }.Concat(remote).ToArray()))!;
    var err = p.StandardError.ReadToEndAsync(); _ = p.StandardOutput.ReadToEndAsync();
    // A network change cuts an attempt short only while the link is down (an attempt begun before the network came back
    // is doomed); the wake-up launches made while the link is up are never cut.
    using var cts = LinkUp() ? new CancellationTokenSource(timeoutMs) : CancellationTokenSource.CreateLinkedTokenSource(netKick.Token);
    if (!LinkUp()) cts.CancelAfter(timeoutMs);
    try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { try { p.Kill(); } catch { } return (-1, "timed out or cut short"); }
    return (p.ExitCode, (await err).Trim().ReplaceLineEndings(" "));
}

var gwFile = Path.Combine(stateDir, "home-router.txt");
// The hardware address of the router this PC is using now ("" if it cannot be told).
async Task<string> GatewayMac()
{
    try
    {
        var gw = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses).Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any));
        if (gw is null) return "";
        using var p = Process.Start(new ProcessStartInfo("arp", "-a " + gw) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        var text = await p.StandardOutput.ReadToEndAsync();
        var m = System.Text.RegularExpressions.Regex.Match(text, System.Text.RegularExpressions.Regex.Escape(gw.ToString()) + @"\s+([0-9a-f]{2}(-[0-9a-f]{2}){5})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : "";
    }
    catch { return ""; }
}

async Task<string?> ArpLookup()
{
    try
    {
        using var p = Process.Start(new ProcessStartInfo("arp", "-a") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        var text = await p.StandardOutput.ReadToEndAsync();
        if (IpadMac == "") return null;
        var m = System.Text.RegularExpressions.Regex.Match(text, @"(\d+\.\d+\.\d+\.\d+)\s+" + System.Text.RegularExpressions.Regex.Escape(IpadMac), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }
    catch { return null; }
}

// Ping every address on the /24 networks this PC is on so the ARP table is fresh, then look the MAC up.
async Task<string?> FindIpad()
{
    var pings = new List<Task>();
    foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
    {
        if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
        if (nic.NetworkInterfaceType is not (System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 or System.Net.NetworkInformation.NetworkInterfaceType.Ethernet)) continue;
        foreach (var ua in nic.GetIPProperties().UnicastAddresses)
        {
            if (ua.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || ua.PrefixLength != 24) continue;
            var b = ua.Address.GetAddressBytes();
            if (!(b[0] == 192 && b[1] == 168) && b[0] != 10) continue;   // home ranges only; skips WSL/Docker virtual networks
            for (int i = 1; i < 255; i++)
            {
                if (i == b[3]) continue;
                var target = new System.Net.IPAddress(new[] { b[0], b[1], b[2], (byte)i });
                pings.Add(Task.Run(async () => { try { using var ping = new System.Net.NetworkInformation.Ping(); await ping.SendPingAsync(target, 400); } catch { } }));
            }
        }
    }
    await Task.WhenAll(pings);
    return await ArpLookup();
}

_ = Task.Run(async () =>
{
    // The first address to try: SIDEKICK_IPAD, else the one saved when the iPad last answered (ipad-ip.txt).
    string ip = ReadSetting("SIDEKICK_IPAD", "ipad-ip.txt");
    if (ip == "" && IpadMac == "") { SetLink($"off: no iPad address configured (set SIDEKICK_IPAD or write it to {ipFile})"); return; }
    if (ip == "") ip = "0.0.0.0";   // unknown yet: the first attempt fails at once and the MAC sweep finds it
    if (!File.Exists(knownHosts)) { SetLink($"off: {knownHosts} is missing (the iPad's pinned host key)"); return; }
    while (true)
    {
        try
        {
            // Reach the iPad and bring the shell to the front. ssh exits 255 when it cannot connect or the host key is wrong.
            if (!LinkUp() && downSince == DateTime.MinValue) downSince = DateTime.UtcNow;
            var (rc, err) = await RunSsh(ip, Fresh() ? 6000 : 9000, "/usr/local/bin/sklaunch");
            if (rc == 255 || rc == -1)
            {
                SetLink($"iPad not reachable at {ip} ({err})");
                string? found = null;
                bool home = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Any(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.LastIndexOf('.') > 0 && u.Address.ToString().StartsWith(ip[..(ip.LastIndexOf('.') + 1)], StringComparison.Ordinal));
                // The same address range is not the same network: at a cafe or a friend's place the same 192.168.x.y is somebody else's.
                // Home is where the router is the one seen when the iPad last connected. Elsewhere: no sweep, no knocking;
                // only the saved address is tried, once every 5 minutes. The pinned host key decides whether whatever answers
                // there is the iPad; if it is, this router becomes home (a new router at home must not strand the link).
                var gwNow = await GatewayMac(); string gwHome = ""; try { if (File.Exists(gwFile)) gwHome = File.ReadAllText(gwFile).Trim(); } catch { }
                if (gwHome != "" && gwNow != "" && gwNow != gwHome) { SetLink("away from home (another network): trying only the saved address, every 5 minutes"); await Wait(300000); continue; }
                // Long without the iPad (it is off, or away): sweep every 10 minutes and try every 60 s, not every few seconds.
                double gone = downSince == DateTime.MinValue ? 0 : (DateTime.UtcNow - downSince).TotalMinutes;
                if (home && (DateTime.UtcNow - lastSweep).TotalSeconds > (gone > 10 ? 600 : 120)) { lastSweep = DateTime.UtcNow; found = await FindIpad(); }
                if (found is not null && found != ip) { Log($"LINK iPad's MAC seen at {found}, was {ip}"); ip = found; continue; }
                await Wait(Fresh() ? 1000 : gone > 10 ? 60000 : 3000);
                continue;
            }
            try { File.WriteAllText(ipFile, ip); var gw = await GatewayMac(); if (gw != "" && gw != (File.Exists(gwFile) ? File.ReadAllText(gwFile).Trim() : "")) { File.WriteAllText(gwFile, gw); Log("LINK the iPad answered behind this router: it is now home"); } } catch { }
            lastGoodIp = ip;
            var t = Process.Start(Ssh(ip, "-N", "-o", "ExitOnForwardFailure=yes", "-o", "ServerAliveInterval=5", "-o", "ServerAliveCountMax=2",
                "-R", $"127.0.0.1:{Port}:127.0.0.1:{Port}", "root@" + ip))!;
            tunnel = t;
            var terr = t.StandardError.ReadToEndAsync(); _ = t.StandardOutput.ReadToEndAsync();
            var sw = Stopwatch.StartNew();
            var upNote = $"up: iPad at {ip}" + (rc != 0 ? $" (shell launch returned {rc}: {err})" : "");
            _ = Task.Delay(1500).ContinueWith(_ =>
            {
                try
                {
                    if (tunnel == t && !t.HasExited)
                    {
                        if (downSince != DateTime.MinValue) upNote += $"; back {(DateTime.UtcNow - downSince).TotalSeconds:F0} s after the link went down";
                        SetLink(upNote); downSince = DateTime.MinValue;
                        var lp = Proc.LocalPortOf(t.Id, 22); if (lp > 0) { tunnelPort = lp; knocked = false; }
                    }
                }
                catch { }
            });
            await t.WaitForExitAsync();
            var why = (await terr).Trim().ReplaceLineEndings(" ");
            SetLink($"down: tunnel ended after {sw.Elapsed.TotalSeconds:F0} s, rc={t.ExitCode} {why}");
            if (downSince == DateTime.MinValue) downSince = DateTime.UtcNow;
            // After a network loss the iPad still holds the old tunnel's end and refuses the new one until its own timers
            // give up (measured 2026-11-12: over a minute). Its end lets go at once if it hears from the old connection's
            // address and port: one connection attempt from that same port does it, and changes nothing on the iPad.
            if (why.Contains("remote port forwarding failed") && tunnelPort > 0 && !knocked)
            {
                knocked = true; Log($"LINK the iPad still holds the old tunnel: knocking from its port to let it go");
                try
                {
                    using var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                    s.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Socket, System.Net.Sockets.SocketOptionName.ReuseAddress, true);
                    s.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Any, tunnelPort));
                    using var cts = new CancellationTokenSource(1500);
                    try { await s.ConnectAsync(new System.Net.IPEndPoint(System.Net.IPAddress.Parse(ip), 22), cts.Token); } catch { }
                }
                catch (Exception e) { Log("LINK knock not possible: " + e.GetType().Name); }
                tunnel = null; t.Dispose();
                await Task.Delay(400);
                continue;
            }
            tunnel = null; t.Dispose();
            await Wait(sw.Elapsed.TotalSeconds < 5 && !Fresh() ? 3000 : 500);   // slow down only if it keeps failing at once
        }
        catch (Exception e) { SetLink("error: " + e.Message); await Wait(5000); }
    }
});
app.MapGet("/debug/link", () => DateTime.Now.ToString("HH:mm:ss.fff") + " " + linkState);
// An appliance comes back by itself. If the page has gone (the Home button was pressed, the shell crashed) while the PC
// is in use and the tunnel is up, bring Sidekick to the front again: once per loss, after 20 s, so a deliberate exit
// (or the iPad put to sleep by hand) is overridden once and then respected until the PC next wakes it.
_ = Task.Run(async () =>
{
    DateTime? lostAt = null; bool tried = false; int tries = 0;
    while (true)
    {
        await Task.Delay(5000);
        try
        {
            bool resting = pcJson.Contains("\"rest\":true");
            if (!clients.IsEmpty || resting || !linkState.StartsWith("up")) { lostAt = null; if (!clients.IsEmpty) { tried = false; tries = 0; } continue; }
            lostAt ??= DateTime.Now;
            if (tried && lastWakeRc != 0 && tries < 3) { tried = false; lostAt = DateTime.Now; }      // the launch itself failed: that is not his choice, try again
            if (tried || (DateTime.Now - lostAt.Value).TotalSeconds < 20) continue;
            tries++;
            tried = true; Log("RELAUNCH: tunnel up, PC in use, no page for 20 s: bringing Sidekick to the front");
            wakeIpad?.Invoke();
        }
        catch { }
    }
});
wakeIpad = () =>
{
    if (lastGoodIp == "") return;
    var sw = Stopwatch.StartNew();
    lastWakeRc = -2;
    _ = RunSsh(lastGoodIp, 9000, "/usr/local/bin/sklaunch").ContinueWith(t => { lastWakeRc = t.Result.rc; Log($"WAKE iPad: rc={t.Result.rc} in {sw.ElapsedMilliseconds} ms {t.Result.err}"); });
};

Log($"Sidekick probe agent on http://127.0.0.1:{Port}");
app.Run();

/// One ChatGPT tab, as Sidekick's extension reported it. State: "working" (generating) or "done" (finished out of view).
sealed class ChatTab { public string Title = "", State = ""; public DateTime At, Heard; public bool Seen; }
/// The last report accepted for one ChatGPT tab: its sequence number and when.
sealed class ChatSeq { public long Seq; public DateTime At; }
/// What agents-chatgpt.json holds: the cards, and the last accepted sequence number per tab.
sealed class ChatStore { public Dictionary<long, ChatTab> Tabs = new(); public Dictionary<long, ChatSeq> Seqs = new(); }

/// What the agent has heard from the ChatGPT extension, for /debug/agents. Counts and names of controls; no titles.
sealed class ExtensionSeen
{
    public DateTime Heard = DateTime.MinValue; public int Posts, Refused, Preflights, Sent = -1, Failed = -1;
    public string Version = "", Selector = "", Controls = "";
    public string Describe()
    {
        lock (this)
        {
            if (Heard == DateTime.MinValue && Refused == 0 && Preflights == 0) return "ChatGPT extension: never heard from since the agent started";
            return $"ChatGPT extension: last heard {(Heard == DateTime.MinValue ? "never" : $"{(DateTime.Now - Heard).TotalSeconds:F0} s ago")}" + (Version != "" ? $" (version {Version})" : "") +
                $"; posts received {Posts}, refused {Refused}, pre-flights {Preflights}" +
                (Sent >= 0 ? $"; the extension counts {Sent} sent, {Failed} failed" : "") +
                (Selector != "" ? $"; last selector: {Selector}" : "") + (Selector == "none" ? $"; controls on the page: {(Controls == "" ? "none found" : Controls)}" : "");
        }
    }
}

static class KillChildrenWithParent
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int len);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION Basic; public IO_COUNTERS Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    public static void Enable()
    {
        var job = CreateJobObject(IntPtr.Zero, null);   // handle is deliberately never closed: it closes when this process ends
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.Basic.LimitFlags = 0x2000;                 // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9, ref info, System.Runtime.InteropServices.Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
        AssignProcessToJobObject(job, System.Diagnostics.Process.GetCurrentProcess().Handle);
    }
}

static class PcState
{
    public static volatile bool DisplayOff;

    // --- time since the last input (keyboard, mouse, touch) in this session
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    public static long IdleMs()
    {
        var li = new LASTINPUTINFO { cbSize = 8 };
        if (!GetLastInputInfo(ref li)) return -1;
        return (uint)Environment.TickCount - li.dwTime;          // both wrap at 49.7 days; the unsigned difference does not
    }

    // --- session lock, read from the terminal-services session info
    [System.Runtime.InteropServices.DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);
    [System.Runtime.InteropServices.DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);

    public static bool SessionLocked() => LockState() == "locked";
    /// "locked" | "unlocked" | "unknown" (the query failed or Windows said neither), read now from this process's own
    /// session (Logic.LockState). The GUI test gate fails closed on anything but "unlocked".
    public static string LockState()
    {
        const int WTSSessionInfoEx = 25;
        if (!WTSQuerySessionInformation(IntPtr.Zero, System.Diagnostics.Process.GetCurrentProcess().SessionId, WTSSessionInfoEx, out var buf, out _) || buf == IntPtr.Zero) return Logic.LockState(false, 0, 0);
        try
        {
            // WTSINFOEXW: DWORD Level; then WTSINFOEX_LEVEL1_W { ULONG SessionId; WTS_CONNECTSTATE_CLASS SessionState; LONG SessionFlags; ... }
            int level = System.Runtime.InteropServices.Marshal.ReadInt32(buf, 0);
            int flags = System.Runtime.InteropServices.Marshal.ReadInt32(buf, 16);   // the level-1 data is 8-byte aligned: SessionId at 8, SessionState at 12, SessionFlags at 16
            return Logic.LockState(true, level, flags);   // WTS_SESSIONSTATE_LOCK = 0, UNLOCK = 1, UNKNOWN = -1
        }
        finally { WTSFreeMemory(buf); }
    }

    // --- console display on/off, delivered by the power manager to a callback (no window needed)
    delegate int NotifyCallback(IntPtr context, int type, IntPtr setting);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SubscribeParams { public NotifyCallback Callback; public IntPtr Context; }
    [System.Runtime.InteropServices.DllImport("powrprof.dll")]
    static extern int PowerSettingRegisterNotification(ref Guid setting, int flags, ref SubscribeParams recipient, out IntPtr handle);
    static NotifyCallback? keepAlive; static IntPtr reg;

    public static void Start()
    {
        var consoleDisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        keepAlive = (_, type, setting) =>
        {
            // POWERBROADCAST_SETTING: GUID (16) + DWORD DataLength (4) + data. Data: 0 = off, 1 = on, 2 = dimmed.
            if (type == 0x8013 && setting != IntPtr.Zero)
            {
                // Only record the value here and return at once. Doing real work inside this power callback
                // (session query, file log, network send) is the suspected cause of Windows closing the agent
                // with hang type "Quiesce" when leaving Modern Standby (2026-11-11 13:15). A poll picks it up.
                // Two settings arrive here; the GUID at the start of POWERBROADCAST_SETTING says which.
                var which = System.Runtime.InteropServices.Marshal.PtrToStructure<Guid>(setting);
                if (which == acdcPowerSource) AcChanged = true;          // plugged in / unplugged: the 300 ms poll runs the power check
                else DisplayOff = System.Runtime.InteropServices.Marshal.ReadInt32(setting, 20) == 0;
            }
            return 0;
        };
        var p = new SubscribeParams { Callback = keepAlive };
        PowerSettingRegisterNotification(ref consoleDisplayState, 2 /* DEVICE_NOTIFY_CALLBACK */, ref p, out reg);
        // GUID_ACDC_POWER_SOURCE: the laptop's charger plugged in or pulled (freshness audit 2026-11-16: was read every 60 s).
        var ac = acdcPowerSource; var p2 = new SubscribeParams { Callback = keepAlive };
        PowerSettingRegisterNotification(ref ac, 2, ref p2, out regAc);
    }
    static readonly Guid acdcPowerSource = new("5D3E9A59-E9D5-4B00-A6BD-FF34FF516548");
    static IntPtr regAc;
    /// Set by the power callback when the power source changes; taken (and cleared) by the poll.
    public static volatile bool AcChanged;
}
