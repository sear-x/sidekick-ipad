// Music choice: the link from the iPad to the YouTube Music app, through Sidekick's Edge extension.
// The extension (extension/ytm-main.js) reads the app's own data with the app's own session and plays through the
// app's own navigation; it hands this agent only titles, subtitles, art addresses and the app's play targets.
// The iPad sees numbers (issued here per item) and titles; it can ask to play or open item n, nothing else.
// A play counts as done only when Windows' media session then shows something new (checked by the caller).
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

static class MusicLink
{
    public static Action<string> Log = _ => { };
    public static event Action? Changed;

    sealed record Item(int N, string Title, string Sub, string Art, string Play, string Open, string Video);
    static readonly object gate = new();
    static readonly Dictionary<int, Item> items = new();
    static readonly Dictionary<string, int> numberOf = new();   // an item's identity (what it plays / opens) -> its number, kept across refreshes
    static int nextItem = 1;
    static int Number(string key) { if (!numberOf.TryGetValue(key, out var n)) { numberOf[key] = n = nextItem++; if (numberOf.Count > 5000) numberOf.Clear(); } return n; }
    public static string NowVideo = "", NowArt = "", NowTitle = ""; public static bool NowPlaying;
    static WebSocket? ext; static readonly SemaphoreSlim sendLock = new(1, 1);
    static readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement?>> waiting = new();
    static int nextReq = 1;
    static bool ytmOpen; static DateTime extSince = DateTime.MinValue, picksAt = DateTime.MinValue;
    static object? shelves, library, open, queue; static string openTitle = "", why = "", readError = "", lastQueue = "";
    static HashSet<int> live = new(), lastLive = new();                       // the numbers in the snapshot the iPad was last sent: only these act
    static string json = "";
    public static string Json { get { lock (gate) return json; } }
    public static bool Connected => ext is { State: WebSocketState.Open };

    // ------------------------------------------------------------------ the extension's socket
    public static async Task Attach(WebSocket ws)
    {
        var old = ext; ext = ws; extSince = DateTime.Now;
        try { old?.Abort(); } catch { }
        Log("MUSIC extension connected");
        Publish();
        var buf = new byte[1 << 20];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                int n = 0; ValueWebSocketReceiveResult r;
                do { r = await ws.ReceiveAsync(buf.AsMemory(n), CancellationToken.None); n += r.Count; }
                while (!r.EndOfMessage && n < buf.Length);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (!r.EndOfMessage) continue;               // too large: dropped
                try { using var doc = JsonDocument.Parse(buf.AsMemory(0, n)); Handle(doc.RootElement.Clone()); } catch { }
            }
        }
        catch { }
        // What was read stays: Edge restarts the extension's worker every so often and it is back within a second.
        finally { if (ext == ws) { ext = null; ytmOpen = false; Log("MUSIC extension disconnected"); Publish(); } }
    }

    static void Handle(JsonElement m)
    {
        var t = m.TryGetProperty("t", out var te) ? te.GetString() : "";
        if (t == "hello") { _ = Refresh(force: true); return; }
        if (t == "ytm-present") { ytmOpen = m.TryGetProperty("present", out var p) && p.ValueKind == JsonValueKind.True; Publish(); if (ytmOpen) _ = Refresh(force: true); return; }
        if (t == "ytm-state")
        {
            ytmOpen = true;
            if (m.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.Object) { SetQueue(s); Publish(); }
            return;
        }
        if (t == "r" && m.TryGetProperty("req", out var rq0) && rq0.TryGetInt32(out var id0) && waiting.TryRemove(id0, out var tcs0))
        {   // a reply about Edge's tabs: says nothing about YouTube Music
            tcs0.TrySetResult(m.TryGetProperty("ok", out var ok0) && ok0.ValueKind == JsonValueKind.True && m.TryGetProperty("data", out var d0) ? d0 : null);
            return;
        }
        if (t == "ytm-r" && m.TryGetProperty("req", out var rq) && rq.TryGetInt32(out var id) && waiting.TryRemove(id, out var tcs))
        {
            bool ok = m.TryGetProperty("ok", out var oe) && oe.ValueKind == JsonValueKind.True;
            if (!ok) { why = m.TryGetProperty("why", out var w) ? w.GetString() ?? "" : ""; if (why.Contains("not open")) ytmOpen = false; }
            else ytmOpen = true;
            tcs.TrySetResult(ok && m.TryGetProperty("data", out var d) ? d : null);
        }
    }

    static Task<JsonElement?> Ask(string op, object? args = null, int timeoutMs = 12000) => AskExt("ytm", op, args, timeoutMs);
    /// A request to the extension: t = "ytm" (the YouTube Music page) or "tab" (Edge's own tabs).
    public static async Task<JsonElement?> AskExt(string t, string op, object? args = null, int timeoutMs = 12000)
    {
        var ws = ext; if (ws is null || ws.State != WebSocketState.Open) return null;
        int id = Interlocked.Increment(ref nextReq);
        var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting[id] = tcs;
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { t, req = id, op, args = args ?? new { } }));
        await sendLock.WaitAsync();
        try { using var cts = new CancellationTokenSource(3000); await ws.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token); }
        catch { waiting.TryRemove(id, out _); return null; }
        finally { sendLock.Release(); }
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        waiting.TryRemove(id, out _);
        return done == tcs.Task ? tcs.Task.Result : null;
    }

    // ------------------------------------------------------------------ what the iPad can see
    static Item Add(JsonElement x)
    {
        string S(string n) => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var play = x.TryGetProperty("play", out var p) && p.ValueKind == JsonValueKind.Object ? p.GetRawText() : "";
        lock (gate)
        {
            var it = new Item(Number(play + "|" + S("open")), Desk.Clean(S("title")), Desk.Clean(S("sub")), S("art"), play, S("open"), S("video"));
            items[it.N] = it;
            return it;
        }
    }
    // artv: a short version of the item's picture; the page asks /music/art/{n}?v=artv
    static object View(Item i) => new { n = i.N, title = i.Title, sub = i.Sub, art = i.Art != "", artv = Logic.ArtVersion(i.Art), play = i.Play != "", open = i.Open != "" };
    static object[] List(JsonElement arr, int max) => arr.ValueKind != JsonValueKind.Array ? Array.Empty<object>() : arr.EnumerateArray().Take(max).Select(Add).Select(View).ToArray();

    static void SetQueue(JsonElement s)
    {
        var raw = s.GetRawText(); if (raw == lastQueue) return; lastQueue = raw;
        int cur = s.TryGetProperty("cur", out var c) && c.TryGetInt32(out var ci) ? ci : -1;
        int offset = s.TryGetProperty("offset", out var of) && of.TryGetInt32(out var ofi) && ofi > 0 ? ofi : 0;   // where this window of the queue starts
        NowVideo = s.TryGetProperty("now", out var nv) ? nv.GetString() ?? "" : "";
        NowArt = s.TryGetProperty("nowArt", out var na) ? na.GetString() ?? "" : "";
        NowPlaying = s.TryGetProperty("playing", out var np) && np.ValueKind == JsonValueKind.True;
        var list = s.TryGetProperty("list", out var l) ? l.GetString() ?? "" : "";
        if (!s.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        // the title of the song the art belongs to, so the iPad shows that art only beside that song
        NowTitle = cur >= 0 && cur < arr.GetArrayLength() && arr[cur].TryGetProperty("title", out var ct) ? Desk.Clean(ct.GetString() ?? "") : "";
        // A queue entry is played as that song within the list that is playing.
        var rows = arr.EnumerateArray().Take(60).Select((x, i) =>
        {
            var video = x.TryGetProperty("video", out var v) ? v.GetString() ?? "" : "";
            var ep = JsonSerializer.Serialize(new { watchEndpoint = list == "" ? (object)new { videoId = video } : new { videoId = video, playlistId = list, index = i + offset } });
            var art = x.TryGetProperty("art", out var ar) ? ar.GetString() ?? "" : "";
            Item it;
            lock (gate) { it = new Item(Number("q|" + list + "|" + video + "|" + i), Desk.Clean(x.TryGetProperty("title", out var t) ? t.GetString() ?? "" : ""), Desk.Clean(x.TryGetProperty("sub", out var su) ? su.GetString() ?? "" : ""), art, ep, "", video); items[it.N] = it; }
            return new { n = it.N, title = it.Title, sub = it.Sub, art = art != "", artv = Logic.ArtVersion(art), cur = i == cur };
        }).ToArray();
        queue = new { cur, items = rows };
    }

    // Picks and playlists are read in the background (when the extension connects, every 10 minutes, and when Music is
    // opened and the last good read is over 2 minutes old), so opening Music shows them at once. A failed read keeps what
    // was read before and tries again by itself; only a good read counts as fresh.
    static int refreshing;
    public static async Task Refresh(bool force)
    {
        if (!force && (DateTime.Now - picksAt).TotalSeconds < 120) return;
        if (Interlocked.Exchange(ref refreshing, 1) == 1) return;
        try
        {
            for (int attempt = 0; attempt < 5 && Connected; attempt++)
            {
                if (attempt > 0) await Task.Delay(attempt == 1 ? 1500 : 4000 * attempt);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var pT = Ask("picks"); var lT = Ask("library");
                var p = await pT; var lib = await lT;
                if (p is { } pj && pj.TryGetProperty("shelves", out var sh) && sh.ValueKind == JsonValueKind.Array)
                    shelves = sh.EnumerateArray().Take(8).Select(s => new { title = s.TryGetProperty("title", out var t) ? Desk.Clean(t.GetString() ?? "") : "", items = s.TryGetProperty("items", out var its) ? List(its, 12) : Array.Empty<object>() }).ToArray();
                if (lib is { } lj && lj.TryGetProperty("items", out var li)) library = List(li, 40);
                readError = p is null && shelves is null ? "YouTube Music did not hand over your picks" : "";
                var st = await Ask("state");
                if (st is { } sj) SetQueue(sj);
                Log($"MUSIC picks {(p is null ? "unavailable" : "read")}, library {(lib is null ? "unavailable" : "read")} in {sw.ElapsedMilliseconds} ms{(p is null || lib is null ? " (" + why + ")" : "")}");
                Publish();
                if (p is not null && lib is not null) { picksAt = DateTime.Now; return; }
            }
        }
        finally { refreshing = 0; }
    }
    static MusicLink() { _ = Task.Run(async () => { while (true) { await Task.Delay(TimeSpan.FromMinutes(10)); try { if (Connected) await Refresh(force: true); } catch { } } }); }

    static void Publish()
    {
        string j;
        lock (gate)
        {
            j = JsonSerializer.Serialize(new
            {
                type = "music",
                ext = Connected, ytm = Connected && ytmOpen, why = Connected ? (ytmOpen ? "" : "YouTube Music is not open") : "the Sidekick extension is not connected", readError,
                shelves, library, queue, open = open is null ? null : new { title = openTitle, items = open },
                now = new { video = NowVideo, title = NowTitle, art = NowArt == "" ? 0 : (uint)NowArt.GetHashCode() % 1000000, playing = NowPlaying },
            });
            if (j == json) return;
            json = j;
            var nowLive = new HashSet<int>(System.Text.RegularExpressions.Regex.Matches(j, "\"(?:n|playAll|shuffle)\":(\\d+)").Select(m => int.Parse(m.Groups[1].Value)));
            var keep = new HashSet<int>(nowLive); keep.UnionWith(lastLive);
            foreach (var k in items.Keys.Where(k => !keep.Contains(k)).ToList()) items.Remove(k);
            live = keep; lastLive = nowLive;
        }
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ actions (numbers only)
    /// Ask YouTube Music to play item n. True when the page started it (the caller then checks the media session).
    public static async Task<(bool ok, string title, string video)> Play(int n)
    {
        Item? it; lock (gate) { if (!live.Contains(n)) return (false, "", ""); items.TryGetValue(n, out it); }
        if (it is null || it.Play == "") return (false, "", "");
        using var doc = JsonDocument.Parse(it.Play);
        var r = await Ask("play", new { endpoint = doc.RootElement });
        bool ok = r is { } rj && rj.TryGetProperty("started", out var s) && s.ValueKind == JsonValueKind.True;
        Log($"MUSIC play item: {(ok ? "asked of YouTube Music" : "refused or no answer")}");
        return (ok, it.Title, it.Video);
    }
    /// Open item n (a playlist or album): its songs become the "open" list.
    public static async Task<bool> Open(int n)
    {
        Item? it; lock (gate) { if (!live.Contains(n)) return false; items.TryGetValue(n, out it); }
        if (it is null || it.Open == "") return false;
        var r = await Ask("open", new { id = it.Open });
        if (r is not { } rj || !rj.TryGetProperty("items", out var arr)) return false;
        var pl = rj.TryGetProperty("playlist", out var p) ? p.GetString() ?? "" : "";
        // Each song is played within its playlist, so what follows it is the rest of that playlist.
        var rows = arr.EnumerateArray().Take(200).Select((x, i) =>
        {
            var song = Add(x);
            if (pl != "" && song.Video != "") { var ep = JsonSerializer.Serialize(new { watchEndpoint = new { videoId = song.Video, playlistId = pl, index = i } }); lock (gate) items[song.N] = song with { Play = ep }; }
            return new { n = song.N, title = song.Title, sub = song.Sub };
        }).ToArray();
        // The whole list, from the top; and shuffled: the playlist's own Shuffle button when the page found it (extension
        // 1.3), else the same request with YouTube Music's shuffle parameter (what its web player sends for "Shuffle").
        string whole = pl == "" ? "" : JsonSerializer.Serialize(new { watchPlaylistEndpoint = new { playlistId = pl } });
        string mixed = rj.TryGetProperty("shuffle", out var sh) && sh.ValueKind == JsonValueKind.Object ? sh.GetRawText()
                     : pl == "" ? "" : JsonSerializer.Serialize(new { watchPlaylistEndpoint = new { playlistId = pl, @params = "wAEB8gECKAE%3D" } });
        Log($"MUSIC open: shuffle from {(sh.ValueKind == JsonValueKind.Object ? "the playlist's own button" : mixed == "" ? "nowhere" : "the known parameter")}");
        Item all, shuf; lock (gate) { all = new Item(nextItem++, it.Title, "", it.Art, whole, "", ""); items[all.N] = all; shuf = new Item(nextItem++, it.Title, "", it.Art, mixed, "", ""); items[shuf.N] = shuf; }
        lock (gate) { open = new { list = rows, playAll = whole == "" ? 0 : all.N, shuffle = mixed == "" ? 0 : shuf.N, art = it.Art != "" ? it.N : 0, artv = Logic.ArtVersion(it.Art) }; openTitle = it.Title; }
        Publish();
        return true;
    }
    public static void Close() { lock (gate) { open = null; openTitle = ""; } Publish(); }

    // ------------------------------------------------------------------ art: fetched here, made small and JPEG for the iPad
    static readonly ConcurrentDictionary<string, byte[]> art = new();
    /// Item n's picture; with `v` (its artv), only while the item's picture is still that one (else null: 404).
    public static async Task<byte[]?> Art(int n, string? v = null)
    {
        Item? it; lock (gate) items.TryGetValue(n, out it);
        if (it is null || it.Art == "") return null;
        if (!string.IsNullOrEmpty(v) && v != Logic.ArtVersion(it.Art)) return null;
        return await ArtOf(it.Art, 240);
    }
    /// The song playing now in YouTube Music, large, in its own shape (letterbox bars trimmed).
    public static long NowArtVersion() => NowArt == "" ? 0 : (uint)NowArt.GetHashCode() % 1000000;
    public static Task<byte[]?> NowArtBytes() => NowArt == "" ? Task.FromResult<byte[]?>(null) : ArtOf(NowArt, 480);
    static async Task<byte[]?> ArtOf(string url, uint size)
    {
        var key = size + "|" + url;
        if (art.TryGetValue(key, out var hit)) return hit;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || !(u.Host.EndsWith(".googleusercontent.com") || u.Host.EndsWith(".ggpht.com") || u.Host.EndsWith(".ytimg.com"))) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var raw = await http.GetByteArrayAsync(u);
            var jpg = await Jpeg(raw, size);
            if (jpg is null) return null;
            if (art.Count > 400) art.Clear();
            art[key] = jpg;
            return jpg;
        }
        catch { return null; }
    }
    /// Letterbox bars at the top and bottom, in source pixels; (0,0) when there are none. The rule is Logic.Letterbox: a
    /// dark picture (a dark album cover) is never trimmed.
    static async Task<(uint top, uint bottom)> Letterbox(Windows.Graphics.Imaging.BitmapDecoder dec)
    {
        try
        {
            var pd = await dec.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore, new Windows.Graphics.Imaging.BitmapTransform(), Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
            var px = pd.DetachPixelData();
            var (t, b) = Logic.Letterbox(px, (int)dec.PixelWidth, (int)dec.PixelHeight);
            return ((uint)t, (uint)b);
        }
        catch { return (0, 0); }
    }
    public static async Task<byte[]?> Jpeg(byte[] raw, uint size)
    {
        try
        {
            using var src = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await src.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(raw)); src.Seek(0);
            var dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(src);
            using var dst = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateForTranscodingAsync(dst, dec);
            // The picture's own shape (a landscape thumbnail stays landscape; nothing is cropped to a square
            // or squeezed). Only YouTube's black letterbox bars (a 16:9 video in a 4:3 thumbnail) are trimmed off.
            var (top, bottom) = await Letterbox(dec);
            uint ch = dec.PixelHeight - top - bottom;
            double k = Math.Min(1.0, (double)size / Math.Max(dec.PixelWidth, ch));
            uint sw = (uint)Math.Max(1, dec.PixelWidth * k), sh = (uint)Math.Max(1, dec.PixelHeight * k);
            uint bt = (uint)(top * k), bh = (uint)Math.Max(1, Math.Min(sh - bt, ch * k));
            enc.BitmapTransform.ScaledWidth = sw; enc.BitmapTransform.ScaledHeight = sh;
            enc.BitmapTransform.Bounds = new Windows.Graphics.Imaging.BitmapBounds { X = 0, Y = bt, Width = sw, Height = bh };
            enc.BitmapTransform.InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant;
            await enc.FlushAsync();
            // Transcoding keeps the source format; re-encode as JPEG for iOS 8 (it draws neither WebP nor AVIF).
            dst.Seek(0);
            var dec2 = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(dst);
            var px = await dec2.GetPixelDataAsync();
            using var outS = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var e2 = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId, outS);
            e2.SetPixelData(dec2.BitmapPixelFormat, dec2.BitmapAlphaMode, dec2.PixelWidth, dec2.PixelHeight, 96, 96, px.DetachPixelData());
            await e2.FlushAsync();
            var bytes = new byte[outS.Size]; outS.Seek(0);
            await outS.ReadAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes), (uint)bytes.Length, Windows.Storage.Streams.InputStreamOptions.None);
            return bytes;
        }
        catch { return null; }
    }
}
