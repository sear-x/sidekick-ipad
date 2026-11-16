// Things the PC knows that are worth a line on the iPad only at the moment they matter:
// a download that just finished, headphones about to go flat, the laptop running on its battery.
// Plus two small facts about windows: is the one in front full-screen, and which virtual desktop is current.
using System.Runtime.InteropServices;

/// Every keyboard event this agent injects goes through here, so the time of the last one is known (/debug/pc synthAt):
/// the GUI test gate can tell the agent's own input from the user's. Marked before and
/// after each event, so a reader never sees the input without its mark.
static class Synth
{
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    static long at;
    /// ms since the Unix epoch of the last injected input; 0 if none since the agent started.
    public static long At => Interlocked.Read(ref at);
    static void Mark() => Interlocked.Exchange(ref at, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    public static void Key(byte vk, uint flags) { Mark(); keybd_event(vk, 0, flags, UIntPtr.Zero); Mark(); }
}

static class Win
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cb; public RECT mon, work; public uint flags; }
    [StructLayout(LayoutKind.Sequential)] struct SYSTEM_POWER_STATUS { public byte AC, BatteryFlag, Percent, Saver; public int Life, FullLife; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

    public static string LastRects = "";
    /// The window covers its whole monitor exactly (a full-screen video or game; a maximised window does not).
    public static bool IsFull(IntPtr h)
    {
        try
        {
            if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return false;
            var mi = new MONITORINFO { cb = Marshal.SizeOf<MONITORINFO>() };
            var mon = MonitorFromWindow(h, 2 /* nearest */);
            if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return false;
            LastRects = $"window {r.L},{r.T},{r.R},{r.B}  monitor {mi.mon.L},{mi.mon.T},{mi.mon.R},{mi.mon.B}";
            // Two pixels of slack: on a scaled display the two rectangles are rounded separately.
            return Math.Abs(r.L - mi.mon.L) <= 2 && Math.Abs(r.T - mi.mon.T) <= 2 && Math.Abs(r.R - mi.mon.R) <= 2 && Math.Abs(r.B - mi.mon.B) <= 2;
        }
        catch { return false; }
    }

    /// The virtual desktop Windows says is showing now (it is right even when that desktop has no window on it).
    public static Guid? CurrentDesktop()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");
            return k?.GetValue("CurrentVirtualDesktop") is byte[] raw && raw.Length == 16 ? new Guid(raw) : null;
        }
        catch { return null; }
    }

    /// Move a number of desktops right (+) or left (-) the way the keyboard does: Ctrl+Win+arrow. These keys go to
    /// Windows itself, never to a program. Used only for a desktop with no window on it, which has nothing to bring forward.
    public static void StepDesktops(int steps)
    {
        byte arrow = steps > 0 ? (byte)0x27 : (byte)0x25;
        for (int i = 0; i < Math.Min(Math.Abs(steps), 12); i++)
        {
            Synth.Key(0x11, 0); Synth.Key(0x5B, 0);
            Synth.Key(arrow, 1); Synth.Key(arrow, 3);
            Synth.Key(0x5B, 2); Synth.Key(0x11, 2);
            Thread.Sleep(220);
        }
    }

    /// (running on its battery, percent) for this PC, or null when it has no battery or will not say.
    public static (bool onBattery, int percent)? Power()
    {
        try { return GetSystemPowerStatus(out var s) && s.Percent <= 100 && (s.BatteryFlag & 128) == 0 ? (s.AC == 0, s.Percent) : null; }
        catch { return null; }
    }
}

sealed class Notice
{
    public int K; public string Key = "", Kind = "", Text = "", Sub = "", Path = ""; public bool Warn; public DateTime At;
}

/// A short list of things to say once. Each has a key (so it is updated, not repeated), can be dismissed from the iPad,
/// and a dismissed warning stays away until the condition has cleared and come back.
static class Notices
{
    static readonly object gate = new();
    static readonly List<Notice> list = new();
    static readonly HashSet<string> dismissed = new();
    static int next = 1;
    public static event Action? Changed;
    public static Action<string> Log = _ => { };

    public static void Set(string key, string kind, string text, string sub, bool warn, string path = "")
    {
        bool changed = false;
        lock (gate)
        {
            if (dismissed.Contains(key)) return;
            var n = list.Find(x => x.Key == key);
            if (n is null) { list.Insert(0, new Notice { K = next++, Key = key, Kind = kind, Text = text, Sub = sub, Warn = warn, Path = path, At = DateTime.Now }); changed = true; Log($"NOTICE {kind} shown"); }
            else if (n.Sub != sub || n.Text != text) { n.Sub = sub; n.Text = text; changed = true; }
            while (list.Count(x => x.Kind == "download") > 3) list.Remove(list.Last(x => x.Kind == "download"));
        }
        if (changed) Changed?.Invoke();
    }
    /// The condition is over: remove it, and forget that it was dismissed.
    public static void Clear(string key)
    {
        bool changed; lock (gate) { dismissed.Remove(key); changed = list.RemoveAll(x => x.Key == key) > 0; }
        if (changed) Changed?.Invoke();
    }
    public static void ClearKind(string kind)
    {
        bool changed; lock (gate) changed = list.RemoveAll(x => x.Kind == kind) > 0;
        if (changed) Changed?.Invoke();
    }
    public static bool Dismiss(int k)
    {
        bool changed;
        lock (gate) { var n = list.Find(x => x.K == k); if (n is null) return false; if (n.Kind != "download") dismissed.Add(n.Key); changed = list.Remove(n); }
        if (changed) Changed?.Invoke();
        return true;
    }
    /// Notices made up by tests and the picture script (key "test:...") go by themselves.
    public static void ExpireTests(TimeSpan age)
    {
        bool changed; lock (gate) changed = list.RemoveAll(x => x.Key.StartsWith("test:", StringComparison.Ordinal) && DateTime.Now - x.At > age) > 0;
        if (changed) Changed?.Invoke();
    }
    public static string? PathOf(int k) { lock (gate) return list.Find(x => x.K == k && x.Kind == "download")?.Path; }
    public static object[] Snapshot()
    {
        lock (gate)
        {
            list.RemoveAll(x => x.Kind == "download" && (DateTime.Now - x.At).TotalMinutes > 10);       // old news
            return list.Select(x => (object)new { k = x.K, kind = x.Kind, text = x.Text, sub = x.Sub, warn = x.Warn }).ToArray();
        }
    }

    // ---- downloads: a file that has just finished arriving in the Downloads folder
    static readonly string[] Partial = { ".crdownload", ".tmp", ".part", ".partial", ".download", ".opdownload" };
    static readonly HashSet<string> privateParts = new(StringComparer.OrdinalIgnoreCase);
    static FileSystemWatcher? watcher;
    public static void StartDownloads(Func<string> frontTitle)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!Directory.Exists(dir)) return;
        bool Private() { try { return frontTitle().Contains("InPrivate", StringComparison.OrdinalIgnoreCase); } catch { return false; } }
        bool IsPartial(string p) => Partial.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase);
        void Arrived(string path, string? was)
        {
            // Started from an InPrivate window, or one is in front as it lands: say nothing about it, ever.
            if (was is not null) { bool priv; lock (gate) priv = privateParts.Remove(was); if (priv) return; }
            if (IsPartial(path)) { if (Private()) lock (gate) privateParts.Add(path); return; }
            if (Private()) { Log("NOTICE a download arrived while a private window was in front: not shown"); return; }
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500);
                try
                {
                    var f = new FileInfo(path);
                    if (!f.Exists || f.Length == 0 || (f.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Directory)) != 0) { Log("NOTICE a new file was not a finished download (empty, hidden or gone)"); return; }
                    var name = f.Name.Length > 70 ? f.Name[..67] + "..." : f.Name;
                    var size = f.Length >= 1 << 30 ? $"{f.Length / (double)(1 << 30):0.0} GB" : f.Length >= 1 << 20 ? $"{f.Length / (double)(1 << 20):0.0} MB" : $"{Math.Max(1, f.Length / 1024)} KB";
                    Set("dl:" + path, "download", name, "Downloaded · " + size, false, path);
                }
                catch { }
            });
        }
        void Watch()
        {
            try
            {
                try { watcher?.Dispose(); } catch { }
                watcher = new FileSystemWatcher(dir) { NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = false };
                watcher.Created += (_, e) => Arrived(e.FullPath, null);
                watcher.Renamed += (_, e) => Arrived(e.FullPath, e.OldFullPath);
                // A broken or overflowing watcher reports nothing ever again: start a new one (freshness audit 2026-11-16).
                watcher.Error += (_, e) => { Log("NOTICE downloads watcher error: " + e.GetException().GetType().Name + "; starting it again"); _ = Task.Delay(1000).ContinueWith(_ => Watch()); };
                watcher.EnableRaisingEvents = true;
                Log("NOTICE watching the Downloads folder (names are shown on the iPad, never written to a log)");
            }
            catch (Exception e) { Log("NOTICE downloads watcher failed: " + e.GetType().Name); _ = Task.Delay(30000).ContinueWith(_ => Watch()); }
        }
        Watch();
    }
}

/// Battery levels Windows already holds for connected Bluetooth devices (the number shown in Settings > Bluetooth).
/// Read through the device list; nothing is paired, connected or changed.
static class Devices
{
    /// The name of the sound output Windows is using right now, e.g. "Headphones (Example BT)". "" if it will not say.
    public static async Task<string> OutputName()
    {
        try
        {
            var id = Windows.Media.Devices.MediaDevice.GetDefaultAudioRenderId(Windows.Media.Devices.AudioDeviceRole.Default);
            if (string.IsNullOrEmpty(id)) return "";
            return (await Windows.Devices.Enumeration.DeviceInformation.CreateFromIdAsync(id)).Name ?? "";
        }
        catch { return ""; }
    }
    const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2", ConnectedKey = "{83DA6326-97A6-4088-9453-A1923F573B29} 15";
    public static async Task<List<(string name, int percent, bool connected)>> Batteries()
    {
        var found = new List<(string, int, bool)>();
        try
        {
            var all = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync("", new[] { BatteryKey, ConnectedKey }, Windows.Devices.Enumeration.DeviceInformationKind.Device);
            foreach (var d in all)
            {
                if (!d.Properties.TryGetValue(BatteryKey, out var b) || b is null) continue;
                int pct = Convert.ToInt32(b);
                bool on = d.Properties.TryGetValue(ConnectedKey, out var c) && c is bool cb && cb;
                var name = d.Name ?? "";
                foreach (var tail in new[] { " Hands-Free AG", " Avrcp Transport", " Stereo", " Hands-Free" }) if (name.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) name = name[..^tail.Length];
                if (name == "" || pct < 0 || pct > 100) continue;
                int i = found.FindIndex(x => x.Item1 == name);
                if (i < 0) found.Add((name, pct, on)); else found[i] = (name, Math.Min(found[i].Item2, pct), found[i].Item3 || on);
            }
        }
        catch { }
        return found;
    }
}
