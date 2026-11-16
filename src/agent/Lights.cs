// Lights: one room (SIDEKICK_ROOM, see RoomId) and its WiZ bulbs, each one on its own or all together: on/off, brightness, white (kelvin, within
// what each bulb can do), colour (a hue, at full saturation) and WiZ's own scenes. Other rooms are not shown: he asked
// for his room only, done well.
// Local UDP only (port 38899, the bulbs' own protocol): no cloud, no account, nothing installed. A bulb answers a
// broadcast "getPilot" with its state; "getSystemConfig" says which room it belongs to and what it is (moduleName: "RGB"
// = colour); "getModelConfig" gives its white range (cctRange). Names live only in WiZ's cloud, so the room is found by
// the name he gave it on the iPad (%LOCALAPPDATA%\Sidekick\lights.json) and each bulb can be named the same way
// (lights-names.json). Every change is read back from the bulbs (a reading taken after the change) before it counts.
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

static class Lights
{
    public static Action<string> Log = _ => { };
    public static event Action? Changed;

    sealed class Bulb
    {
        public string Ip = "", Mac = "", Module = ""; public long Room; public bool On; public int Dim = 100, Temp, R = -1, G = -1, B = -1, Scene;
        public int KMin = 2700, KMax = 6500; public bool Caps; public DateTime Seen, PilotAt;
        public int Missed;                                           // polls in a row it has not answered (Logic.BulbMissed)
        public bool Colour => Module.Contains("RGB", StringComparison.OrdinalIgnoreCase);
    }
    static readonly object gate = new();
    static readonly Dictionary<string, Bulb> bulbs = new();          // by MAC
    static Dictionary<long, string> names = new();                   // room id -> name he gave it
    static Dictionary<string, string> bulbNames = new();             // bulb MAC -> name he gave it
    static Dictionary<string, long> members = new();                 // bulb MAC -> room, remembered (a bulb switched off at the wall still belongs)
    static readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidekick");
    static readonly string file = Path.Combine(dir, "lights.json"), membersFile = Path.Combine(dir, "lights-bulbs.json"), bulbNamesFile = Path.Combine(dir, "lights-names.json"), ipsFile = Path.Combine(dir, "lights-ips.json");
    static Dictionary<string, string> ips = new();                   // bulb MAC -> last address it answered from (a bulb that rarely answers a broadcast can still be asked directly)
    // WiZ's own scenes worth having in a room with a desk (the bulbs' scene numbers): six, so the direct controls stay first.
    public static readonly (int id, string name)[] Scenes = { (15, "Focus"), (16, "Relax"), (6, "Cozy"), (18, "TV time"), (14, "Night light"), (3, "Sunset") };
    static UdpClient? udp;
    static string json = "";
    public static string Json { get { lock (gate) return json; } }

    public static void Start(Func<bool> wanted)
    {
        try { if (File.Exists(file)) names = JsonSerializer.Deserialize<Dictionary<long, string>>(File.ReadAllText(file)) ?? new(); } catch { }
        try { if (File.Exists(membersFile)) members = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(membersFile)) ?? new(); } catch { }
        try { if (File.Exists(bulbNamesFile)) bulbNames = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(bulbNamesFile)) ?? new(); } catch { }
        try { if (File.Exists(ipsFile)) ips = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ipsFile)) ?? new(); } catch { }
        try { udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true }; } catch (Exception e) { Log("LIGHTS no socket: " + e.GetType().Name); return; }
        _ = Task.Run(Receive);
        _ = Task.Run(async () =>
        {
            bool first = true; var lastDiscover = DateTime.MinValue;
            while (true)
            {
                // A full search (broadcast) every 30 s; in between, his room's bulbs are asked directly (getPilot, a read)
                // every 1.5 s while an iPad is connected, so a change made at the wall or in WiZ's app shows within ~2 s
                // (was 5 s). Measured: one of the room's bulbs answers a broadcast 2 times in 20 but
                // a direct question 16 in 20, so broadcast alone made it look "not answering" most of the time.
                try
                {
                    if (wanted() || first)
                    {
                        if ((DateTime.UtcNow - lastDiscover).TotalSeconds >= 30) { lastDiscover = DateTime.UtcNow; await Discover(); }
                        await AskMine(); Publish();
                    }
                }
                catch { }
                first = false;
                try { await kick.WaitAsync(Logic.LightsPollEvery(wanted())); } catch { }
            }
        });
    }
    static readonly SemaphoreSlim kick = new(0, 1);
    /// Ask the bulbs now (an iPad has just connected): the fresh state follows within a second if it differs.
    public static void Poke() { try { kick.Release(); } catch (SemaphoreFullException) { } }

    // The room: the one named in SIDEKICK_ROOM; else the first one named on the iPad; else the one with the most bulbs.
    static long RoomId()
    {
        var want = Environment.GetEnvironmentVariable("SIDEKICK_ROOM") ?? "";
        var named = want == "" ? 0 : names.FirstOrDefault(kv => kv.Value.Equals(want, StringComparison.OrdinalIgnoreCase)).Key;
        if (named != 0) return named;
        if (names.Count > 0) return names.Keys.First();
        return members.GroupBy(m => m.Value).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
    }
    // His room's bulbs in a fixed order (by MAC), numbered 1, 2, ... for the iPad.
    static List<Bulb> Mine()
    {
        var id = RoomId();
        foreach (var b in bulbs.Values) if (b.Room == 0 && b.Mac != "" && members.TryGetValue(b.Mac, out var mr)) b.Room = mr;
        var macs = members.Where(m => m.Value == id).Select(m => m.Key).Concat(bulbs.Values.Where(b => b.Room == id).Select(b => b.Mac)).Distinct().OrderBy(m => m).ToList();
        return macs.Select(m => bulbs.TryGetValue(m, out var b) ? b : (bulbs[m] = new Bulb { Mac = m, Room = id, Ip = ips.TryGetValue(m, out var ip) ? ip : "", Seen = DateTime.UtcNow })).ToList();
    }

    static async Task Discover()
    {
        foreach (var bcast in Broadcasts())
        {
            await Send(new IPEndPoint(bcast, 38899), "{\"method\":\"getPilot\",\"params\":{}}");
            await Send(new IPEndPoint(bcast, 38899), "{\"method\":\"getSystemConfig\",\"params\":{}}");
        }
        await Task.Delay(900);
        // A broadcast answer can be lost: ask a bulb whose room or abilities are not known yet directly.
        List<(string ip, bool room)> ask; lock (gate) ask = bulbs.Values.Where(b => b.Ip != "" && (b.Room == 0 || !b.Caps)).Select(b => (b.Ip, b.Room == 0)).ToList();
        foreach (var (ip, room) in ask) await Send(new IPEndPoint(IPAddress.Parse(ip), 38899), room ? "{\"method\":\"getSystemConfig\",\"params\":{}}" : "{\"method\":\"getModelConfig\",\"params\":{}}");
        if (ask.Count > 0) await Task.Delay(500);
        lock (gate) foreach (var k in bulbs.Where(b => (DateTime.UtcNow - b.Value.Seen).TotalMinutes > 2).Select(b => b.Key).ToList()) bulbs.Remove(k);   // gone quiet: not claimed
    }
    static async Task AskMine()
    {
        List<Bulb> mine; lock (gate) mine = Mine().Where(b => b.Ip != "").ToList();
        var asked = DateTime.UtcNow;
        for (int t = 0; t < 3; t++)
        {
            List<Bulb> need; lock (gate) need = mine.Where(b => b.PilotAt < asked).ToList();      // not answered during this poll yet
            if (need.Count == 0) break;
            foreach (var b in need) { await SendTo(b, "{\"method\":\"getPilot\",\"params\":{}}"); if (b.Module == "") await SendTo(b, "{\"method\":\"getSystemConfig\",\"params\":{}}"); else if (!b.Caps) await SendTo(b, "{\"method\":\"getModelConfig\",\"params\":{}}"); }
            await Task.Delay(250);
        }
        // Not answered in this whole poll (three asks over ~0.75 s): one more miss; two in a row and it shows "not answering".
        lock (gate) foreach (var b in mine) if (b.PilotAt < asked) b.Missed = Logic.BulbMissed(b.Missed, false);
    }
    // The /24 broadcast address of each home network this PC is on (the same rule the iPad search uses).
    static IEnumerable<IPAddress> Broadcasts()
    {
        foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is not (System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 or System.Net.NetworkInformation.NetworkInterfaceType.Ethernet)) continue;
            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.PrefixLength != 24) continue;
                var b = ua.Address.GetAddressBytes();
                if (!(b[0] == 192 && b[1] == 168) && b[0] != 10) continue;
                yield return new IPAddress(new byte[] { b[0], b[1], b[2], 255 });
            }
        }
    }
    static async Task Send(IPEndPoint to, string msg) { try { var d = Encoding.UTF8.GetBytes(msg); if (udp is not null) await udp.SendAsync(d, d.Length, to); } catch { } }
    static Task SendTo(Bulb b, string msg) => b.Ip == "" ? Task.CompletedTask : Send(new IPEndPoint(IPAddress.Parse(b.Ip), 38899), msg);

    static async Task Receive()
    {
        while (udp is not null)
        {
            try
            {
                var r = await udp.ReceiveAsync();
                using var doc = JsonDocument.Parse(r.Buffer);
                var o = doc.RootElement;
                if (!o.TryGetProperty("result", out var res) || res.ValueKind != JsonValueKind.Object) continue;
                var method = o.TryGetProperty("method", out var m) ? m.GetString() : "";
                var mac = res.TryGetProperty("mac", out var mc) ? mc.GetString() ?? "" : "";
                lock (gate)
                {
                    // the bulb's own MAC first (an address can be handed to another bulb); its address only when the reply has no MAC
                    var b = (mac != "" && bulbs.TryGetValue(mac, out var bb) ? bb : null) ?? (mac == "" ? bulbs.Values.FirstOrDefault(x => x.Ip == r.RemoteEndPoint.Address.ToString()) : null);
                    if (b is null) { if (mac == "") continue; b = bulbs[mac] = new Bulb { Mac = mac }; }
                    b.Ip = r.RemoteEndPoint.Address.ToString();
                    if (b.Mac != "" && (!ips.TryGetValue(b.Mac, out var was0) || was0 != b.Ip)) { ips[b.Mac] = b.Ip; try { File.WriteAllText(ipsFile, JsonSerializer.Serialize(ips)); } catch { } }
                    int I(string n, int d) => res.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : d;
                    if (method == "getPilot")
                    {
                        b.Seen = b.PilotAt = DateTime.UtcNow; b.Missed = Logic.BulbMissed(b.Missed, true);
                        b.On = res.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.True;
                        b.Dim = I("dimming", b.Dim); b.Temp = I("temp", 0); b.R = I("r", -1); b.G = I("g", -1); b.B = I("b", -1); b.Scene = I("sceneId", 0);
                    }
                    else if (method == "getSystemConfig")
                    {
                        b.Room = res.TryGetProperty("roomId", out var rm) && rm.ValueKind == JsonValueKind.Number ? rm.GetInt64() : 0;
                        if (res.TryGetProperty("moduleName", out var mn) && mn.ValueKind == JsonValueKind.String) b.Module = mn.GetString() ?? "";
                        if (b.Room != 0 && b.Mac != "" && (!members.TryGetValue(b.Mac, out var was) || was != b.Room)) { members[b.Mac] = b.Room; try { File.WriteAllText(membersFile, JsonSerializer.Serialize(members)); } catch { } }
                    }
                    else if (method == "getModelConfig")
                    {
                        // cctRange: [min, ..., max] kelvin this bulb can make
                        if (res.TryGetProperty("cctRange", out var cr) && cr.ValueKind == JsonValueKind.Array && cr.GetArrayLength() >= 2)
                        {
                            var ks = cr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).Where(x => x is >= 1000 and <= 10000).ToList();
                            if (ks.Count >= 2) { b.KMin = ks.Min(); b.KMax = ks.Max(); }
                        }
                        b.Caps = true;
                    }
                }
            }
            catch (ObjectDisposedException) { return; }
            catch { }
        }
    }

    static void Publish()
    {
        string j;
        lock (gate)
        {
            var id = RoomId(); var mine = Mine();
            int n = 0;
            var list = mine.Select(b => new
            {
                i = ++n, name = bulbNames.TryGetValue(b.Mac, out var nm) ? nm : "Light " + n, answering = Answering(b), on = Answering(b) && b.On,
                dim = b.Dim, mode = b.Scene != 0 ? "scene" : b.R >= 0 && b.Temp == 0 ? "colour" : "white", k = b.Temp, hue = Hue(b),
                scene = b.Scene == 0 ? "" : Scenes.FirstOrDefault(x => x.id == b.Scene).name ?? "a WiZ scene", swatch = Swatch(b),
                colour = b.Colour, kmin = b.KMin, kmax = b.KMax,
            }).ToArray();
            var scenes = Scenes.Select(x => new { id = x.id, name = x.name }).ToArray();
            j = JsonSerializer.Serialize(new { type = "lights", room = id == 0 ? null : new { name = names.TryGetValue(id, out var rn) ? rn : "", total = list.Length, answering = list.Count(x => x.answering), on = list.Count(x => x.on) }, bulbs = list, scenes });
            if (j == json) return;
            json = j;
        }
        Changed?.Invoke();
    }
    static int Hue(Bulb b)
    {
        if (b.R < 0 || b.G < 0 || b.B < 0 || b.Temp != 0) return -1;
        double r = b.R / 255.0, g = b.G / 255.0, bl = b.B / 255.0, mx = Math.Max(r, Math.Max(g, bl)), mn = Math.Min(r, Math.Min(g, bl)), d = mx - mn;
        if (d < 0.05) return -1;
        double h = mx == r ? ((g - bl) / d) % 6 : mx == g ? (bl - r) / d + 2 : (r - g) / d + 4;
        return (int)Math.Round((h * 60 + 360) % 360);
    }
    static (int r, int g, int b) Rgb(int hue)
    {   // full saturation and value
        double h = hue / 60.0, x = 1 - Math.Abs(h % 2 - 1);
        (double r, double g, double b) = h < 1 ? (1.0, x, 0.0) : h < 2 ? (x, 1.0, 0.0) : h < 3 ? (0.0, 1.0, x) : h < 4 ? (0.0, x, 1.0) : h < 5 ? (x, 0.0, 1.0) : (1.0, 0.0, x);
        return ((int)Math.Round(r * 255), (int)Math.Round(g * 255), (int)Math.Round(b * 255));
    }
    /// A colour for the bulb's swatch on the iPad: its own colour, or its white's warmth.
    static string Swatch(Bulb b)
    {
        if (!Answering(b) || !b.On) return "";
        if (b.Temp == 0 && b.R >= 0 && b.G >= 0 && b.B >= 0 && b.R + b.G + b.B > 0) return $"#{b.R:x2}{b.G:x2}{b.B:x2}";
        int t = b.Temp > 0 ? b.Temp : 3000;
        return t < 2600 ? "#ff9a3c" : t < 3000 ? "#ffb15a" : t < 3800 ? "#ffcf8f" : t < 4800 ? "#ffe6c6" : t < 5800 ? "#f4f1ea" : "#e6edff";
    }

    // ------------------------------------------------------------------ acting
    static bool Answering(Bulb b) => Logic.BulbAnswering(b.Missed, (DateTime.UtcNow - b.PilotAt).TotalSeconds);
    public static string Note = "";

    /// Bulb b (1, 2, ...) or every bulb in his room (b = 0): on/off, brightness 10..100, white k (kelvin, within each
    /// bulb's range), colour hue 0..359, or a scene. True only if every bulb asked then reports that state.
    public static async Task<bool> Set(int target, bool? on, int dim, int k, int hue, int scene)
    {
        List<Bulb> mine; lock (gate) mine = Mine();
        if (target < 0 || target > mine.Count) return false;
        bool adjusting = dim != -1 || k != -1 || hue != -1 || scene != 0;
        // Off means off: brightness, white, colour and scenes never switch a light on,
        // for the room or a single light, whatever the page sent (a drag released after the lights went off elsewhere, a
        // stale page, a queued adjustment). Only an explicit on does. A single light that is not answering keeps its own note.
        if (target == 0 || Answering(mine[target - 1]))
        {
            List<bool> lit; lock (gate) lit = (target == 0 ? mine : new List<Bulb> { mine[target - 1] }).Where(Answering).Select(b => b.On).ToList();
            if (Logic.LightsRefusal(on, adjusting, lit) is { } why) { Note = why; Log($"LIGHTS {(target == 0 ? "room" : "light " + target)}: refused ({why})"); return false; }
        }
        var asked = target == 0 ? Group(mine, on, adjusting) : new List<Bulb> { mine[target - 1] };
        var room = asked.Where(Answering).ToList(); int silent = asked.Count - room.Count;
        Note = silent == 0 ? "" : silent == 1 && target == 0 ? "1 light did not answer (switched off at the wall?)" : silent == 1 ? "That light did not answer (switched off at the wall?)" : silent + " lights did not answer (switched off at the wall?)";
        if (room.Count == 0) return false;
        if (scene != 0 && !Scenes.Any(x => x.id == scene)) return false;
        if (dim != -1 && dim is < 10 or > 100) return false;
        if (hue != -1 && (hue is < 0 or > 359 || room.Any(b => !b.Colour))) return false;
        if (k != -1 && k is < 2200 or > 6500) return false;
        var sentAt = DateTime.UtcNow;
        string Msg(Bulb b)
        {
            var p = new Dictionary<string, object>();
            if (on is not null) p["state"] = on.Value;
            // an adjustment carries no "state": it never switches a light on by itself (only an explicit on, above, does)
            if (dim != -1) p["dimming"] = dim;
            if (k != -1) p["temp"] = Math.Clamp(k, b.KMin, b.KMax);
            if (hue != -1) { var (r, g, bl) = Rgb(hue); p["r"] = r; p["g"] = g; p["b"] = bl; }
            if (scene != 0) p["sceneId"] = scene;
            return JsonSerializer.Serialize(new { method = "setPilot", @params = p });
        }
        bool Done(Bulb b)
        {
            if (b.PilotAt <= sentAt) return false;
            bool want = on ?? true;
            if (on is not null || dim != -1 || k != -1 || hue != -1 || scene != 0) if (b.On != want) return false;
            if (dim != -1 && Math.Abs(b.Dim - dim) > 2) return false;
            if (k != -1 && Math.Abs(b.Temp - Math.Clamp(k, b.KMin, b.KMax)) > 150) return false;
            if (hue != -1) { var h = Hue(b); if (h < 0 || Math.Min(Math.Abs(h - hue), 360 - Math.Abs(h - hue)) > 25) return false; }
            if (scene != 0 && b.Scene != scene) return false;
            return true;
        }
        // send, then read the bulbs every 150 ms; send again (UDP can lose it) if they have not taken it after ~0.9 s
        for (int attempt = 0; attempt < 3; attempt++)
        {
            sentAt = DateTime.UtcNow;
            foreach (var b in room) await SendTo(b, Msg(b));
            for (int look = 0; look < 6; look++)
            {
                await Task.Delay(150);
                foreach (var b in room) await SendTo(b, "{\"method\":\"getPilot\",\"params\":{}}");
                await Task.Delay(60);
                bool all; lock (gate) all = room.All(Done);
                if (all) { Publish(); Log($"LIGHTS {(target == 0 ? "room" : "light " + target)}: done ({room.Count} bulb(s))"); return true; }
            }
        }
        Publish(); Log($"LIGHTS {(target == 0 ? "room" : "light " + target)}: not every bulb confirmed");
        return false;
    }

    // ------------------------------------------------------------------ the room as a group (group
    // controls must not destroy a light he deliberately turned off). The rule, everywhere the room is controlled at once:
    //   room off      remembers which lights were on, then turns every light off;
    //   room on       turns on the lights that were on before the room went off (every light if that is unknown; if none
    //                 of them answers now, still only those, so the action reports that they did not answer);
    //   brightness, white, colour (and scenes)   act on the lights that are on now; if none is on they are refused ("The
    //                 lights are off"): only an explicit on switches lights on.
    // A single light is always just that light. The remembered set lives on this PC (lights-last-on.json).
    static readonly string lastOnFile = Path.Combine(dir, "lights-last-on.json");
    static HashSet<string>? lastOn;
    static List<Bulb> Group(List<Bulb> mine, bool? on, bool adjusting)
    {
        if (lastOn is null) { try { lastOn = File.Exists(lastOnFile) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(lastOnFile)) : null; } catch { } lastOn ??= new(); }
        var answering = mine.Where(Answering).ToList();
        var lit = answering.Where(b => b.On).ToList();
        // No remembered arrangement: all lights. A remembered one whose lights are not answering: nothing (never the lights he left off).
        List<Bulb> Remembered() { if (lastOn is null || lastOn.Count == 0) return mine; var m = mine.Where(b => lastOn.Contains(b.Mac)).ToList(); var a = m.Where(Answering).ToList(); return a.Count > 0 ? a : m.Count > 0 ? m : mine; }
        if (on == false && !adjusting)
        {
            if (lit.Count > 0) { lastOn = lit.Select(b => b.Mac).ToHashSet(); try { File.WriteAllText(lastOnFile, JsonSerializer.Serialize(lastOn)); } catch { } }
            return mine;
        }
        if (on == true) return lit.Count > 0 ? lit : Remembered();     // an explicit on (with or without a setting to switch on at)
        return lit;                                                     // an adjustment: only the lights that are on (none: refused in Set)
    }

    /// Name bulb b (letters, digits, spaces, hyphens; at most 20), or with b = 0 the room. Kept on this PC.
    public static bool Name(int target, string name)
    {
        name = new string(name.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-').ToArray()).Trim();
        if (name.Length > 20) name = name[..20];
        lock (gate)
        {
            var mine = Mine();
            if (target < 0 || target > mine.Count) return false;
            if (target == 0)
            {
                var id = RoomId(); if (id == 0) return false;
                if (name == "") names.Remove(id); else names[id] = name;
                try { File.WriteAllText(file, JsonSerializer.Serialize(names)); } catch { return false; }
            }
            else
            {
                var mac = mine[target - 1].Mac;
                if (name == "") bulbNames.Remove(mac); else bulbNames[mac] = name;
                try { File.WriteAllText(bulbNamesFile, JsonSerializer.Serialize(bulbNames)); } catch { return false; }
            }
        }
        Publish(); return true;
    }

    /// Flash bulb b (or the room, b = 0) so he can see which is which: two quick dips, then exactly as it was
    /// (its colour, white or scene too).
    public static async Task<bool> Identify(int target)
    {
        List<Bulb> mine; lock (gate) mine = Mine();
        if (target < 0 || target > mine.Count) return false;
        var room = (target == 0 ? mine : new List<Bulb> { mine[target - 1] }).Where(Answering).ToList(); if (room.Count == 0) return false;
        var before = room.Select(b => (b, b.On, b.Dim, b.Temp, b.R, b.G, b.B, b.Scene)).ToList();
        for (int i = 0; i < 2; i++)
        {
            foreach (var b in room) await SendTo(b, "{\"method\":\"setPilot\",\"params\":{\"state\":true,\"dimming\":100}}");
            await Task.Delay(450);
            foreach (var b in room) await SendTo(b, "{\"method\":\"setPilot\",\"params\":{\"state\":true,\"dimming\":10}}");
            await Task.Delay(450);
        }
        foreach (var (b, on, dim, temp, r, g, bl, scene) in before)
        {
            object p = !on ? new { state = false } : scene != 0 ? new { state = true, dimming = dim, sceneId = scene } : temp > 0 ? new { state = true, dimming = dim, temp } : r >= 0 ? (object)new { state = true, dimming = dim, r, g, b = bl } : new { state = true, dimming = dim };
            await SendTo(b, JsonSerializer.Serialize(new { method = "setPilot", @params = p }));
        }
        return true;
    }
}
