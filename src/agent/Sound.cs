// Sound: the PC's audio outputs, which one is in use, switching it, per-app levels, and the microphone.
// Everything here is Windows' Core Audio (documented), except switching the default output, which uses the
// IPolicyConfig interface that Windows' own sound settings use (undocumented; the same call SoundSwitch,
// AudioDeviceCmdlets and SoundVolumeView make). A switch is always read back: it counts only if Windows then reports
// that device as the default.
// The iPad names an output or an app session only by a number from the last snapshot it was sent.
using System.Runtime.InteropServices;

static class Sound
{
    public static Action<string> Log = _ => { };

    public sealed record Output(int N, string Id, string Name, bool Default);
    public sealed record AppLevel(int N, string Key, string App, int Pid, int Level, bool Muted, bool Active);
    public sealed record Mic(string Name, bool Muted, string[] UsedBy);

    static readonly object gate = new();
    static List<Output> outputs = new();
    static List<AppLevel> apps = new();
    static readonly Dictionary<string, int> outputNumbers = new(), appNumbers = new();
    static int nextOut = 1, nextApp = 1;

    // ------------------------------------------------------------------ reading
    public static (List<Output> outs, List<AppLevel> apps, Mic? mic) Read()
    {
        var outs = new List<Output>(); var levels = new List<AppLevel>(); Mic? mic = null;
        var en = (IMMDeviceEnumerator2)new MMDeviceEnumeratorCo();
        try
        {
            string defId = "";
            if (en.GetDefaultAudioEndpoint(0, 1, out var def) == 0 && def is not null) { try { def.GetId(out defId); } finally { Marshal.FinalReleaseComObject(def); } }
            if (en.EnumAudioEndpoints(0, 1 /* active */, out var col) == 0 && col is not null)
            {
                try
                {
                    col.GetCount(out var count);
                    for (uint i = 0; i < count; i++)
                    {
                        if (col.Item(i, out var dev) != 0 || dev is null) continue;
                        try
                        {
                            dev.GetId(out var id); var name = FriendlyName(dev);
                            lock (gate) { if (!outputNumbers.TryGetValue(id, out var n)) outputNumbers[id] = n = nextOut++; outs.Add(new Output(n, id, name, id == defId)); }
                            if (id == defId) levels = Sessions(dev);
                        }
                        finally { Marshal.FinalReleaseComObject(dev); }
                    }
                }
                finally { Marshal.FinalReleaseComObject(col); }
            }
            // The microphone Windows uses by default, whether it is muted, and which apps hold it open right now.
            if (en.GetDefaultAudioEndpoint(1, 0, out var cap) == 0 && cap is not null)
            {
                try
                {
                    var name = FriendlyName(cap); bool muted = false;
                    try { var iid = typeof(IAudioEndpointVolume2).GUID; cap.Activate(ref iid, 23, IntPtr.Zero, out var o); var ev = (IAudioEndpointVolume2)o; try { ev.GetMute(out muted); } finally { Marshal.FinalReleaseComObject(ev); } } catch { }
                    var users = Sessions(cap).Where(s => s.Active).Select(s => s.App).Distinct().ToArray();
                    mic = new Mic(name, muted, users);
                }
                finally { Marshal.FinalReleaseComObject(cap); }
            }
        }
        catch (Exception e) { Log("SOUND read failed: " + e.GetType().Name); }
        finally { Marshal.FinalReleaseComObject(en); }
        lock (gate) { outputs = outs; apps = levels; }
        return (outs, levels, mic);
    }

    static string FriendlyName(IMMDevice2 dev)
    {
        try
        {
            if (dev.OpenPropertyStore(0, out var ps) != 0 || ps is null) return "";
            try
            {
                var key = new PropertyKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
                if (ps.GetValue(ref key, out var pv) != 0) return "";
                try { return pv.vt == 31 && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) ?? "" : ""; }
                finally { PropVariantClear(ref pv); }
            }
            finally { Marshal.FinalReleaseComObject(ps); }
        }
        catch { return ""; }
    }

    // The sessions on one endpoint, one row per app (several sessions of one app are one row: Edge, for example).
    static List<AppLevel> Sessions(IMMDevice2 dev)
    {
        var rows = new Dictionary<string, AppLevel>();
        try
        {
            var iid = typeof(IAudioSessionManager2).GUID;
            if (dev.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0) return new();
            var mgr = (IAudioSessionManager2)o;
            try
            {
                if (mgr.GetSessionEnumerator(out var se) != 0 || se is null) return new();
                try
                {
                    se.GetCount(out var n);
                    for (int i = 0; i < n; i++)
                    {
                        if (se.GetSession(i, out var sc) != 0 || sc is null) continue;
                        try
                        {
                            if (sc.IsSystemSoundsSession() == 0) continue;          // S_OK means it IS the system sounds session
                            sc.GetProcessId(out var pid); sc.GetState(out var state);
                            if (pid == 0 || state == 2 /* expired */) continue;
                            var app = AppOf((int)pid); if (app == "") continue;
                            var vol = (ISimpleAudioVolume2)sc; vol.GetMasterVolume(out var lv); vol.GetMute(out var mu);
                            var key = app.ToLowerInvariant();
                            int num; lock (gate) { if (!appNumbers.TryGetValue(key, out num)) appNumbers[key] = num = nextApp++; }
                            var row = new AppLevel(num, key, app, (int)pid, (int)Math.Round(lv * 100), mu, state == 1);
                            if (!rows.TryGetValue(key, out var have) || (row.Active && !have.Active)) rows[key] = row;
                        }
                        catch { }
                        finally { Marshal.FinalReleaseComObject(sc); }
                    }
                }
                finally { Marshal.FinalReleaseComObject(se); }
            }
            finally { Marshal.FinalReleaseComObject(mgr); }
        }
        catch { }
        return rows.Values.OrderByDescending(r => r.Active).ThenBy(r => r.App).ToList();
    }

    static readonly Dictionary<int, string> appNames = new();
    static string AppOf(int pid)
    {
        lock (appNames) if (appNames.TryGetValue(pid, out var known)) return known;
        string name = "";
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            var proc = p.ProcessName.ToLowerInvariant();
            name = proc switch
            {
                "msedge" => "Edge", "chrome" => "Chrome", "spotify" => "Spotify", "discord" => "Discord", "ms-teams" or "teams" => "Teams",
                "whatsapp.root" or "whatsapp" => "WhatsApp", "claude" => "Claude", "vlc" => "VLC", "zoom" => "Zoom",
                _ => Describe(p) ?? (proc.Length > 0 ? char.ToUpperInvariant(proc[0]) + proc[1..] : proc),
            };
        }
        catch { }
        lock (appNames) { if (appNames.Count > 400) appNames.Clear(); appNames[pid] = name; }
        return name;
    }
    static string? Describe(System.Diagnostics.Process p)
    {
        try { var d = p.MainModule?.FileVersionInfo.FileDescription; return string.IsNullOrWhiteSpace(d) || d.Length > 28 ? null : d.Trim(); } catch { return null; }
    }

    // ------------------------------------------------------------------ acting (numbers only, from the last snapshot)
    /// Make output n Windows' default for every role (what the sound settings' output picker does). Read back.
    public static bool SetOutput(int n)
    {
        Output? o; lock (gate) o = outputs.Find(x => x.N == n);
        if (o is null) return false;
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClient();
            try { for (int role = 0; role < 3; role++) pc.SetDefaultEndpoint(o.Id, role); }
            finally { Marshal.FinalReleaseComObject(pc); }
        }
        catch (Exception e) { Log("SOUND switch failed: " + e.GetType().Name); return false; }
        var after = Read().outs.Find(x => x.Default);
        bool ok = after?.Id == o.Id;
        Log($"SOUND output switched to output {n}: {(ok ? "confirmed" : "NOT confirmed")}");
        return ok;
    }

    /// Set one app's level (0..100) or toggle its mute, on the default output. Read back.
    public static bool SetApp(int n, int level, bool toggleMute)
    {
        AppLevel? a; lock (gate) a = apps.Find(x => x.N == n);
        if (a is null || level is < -1 or > 100) return false;
        bool done = false;
        Each(a.Key, vol =>
        {
            var g = Guid.Empty;
            if (toggleMute) { vol.GetMute(out var m); vol.SetMute(!a.Muted, ref g); }
            else vol.SetMasterVolume(level / 100f, ref g);
            done = true;
        });
        return done;
    }

    static void Each(string appKey, Action<ISimpleAudioVolume2> act)
    {
        var en = (IMMDeviceEnumerator2)new MMDeviceEnumeratorCo();
        try
        {
            if (en.GetDefaultAudioEndpoint(0, 1, out var dev) != 0 || dev is null) return;
            try
            {
                var iid = typeof(IAudioSessionManager2).GUID;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0) return;
                var mgr = (IAudioSessionManager2)o;
                try
                {
                    if (mgr.GetSessionEnumerator(out var se) != 0 || se is null) return;
                    try
                    {
                        se.GetCount(out var count);
                        for (int i = 0; i < count; i++)
                        {
                            if (se.GetSession(i, out var sc) != 0 || sc is null) continue;
                            try { sc.GetProcessId(out var pid); if (pid != 0 && AppOf((int)pid).ToLowerInvariant() == appKey) act((ISimpleAudioVolume2)sc); }
                            catch { }
                            finally { Marshal.FinalReleaseComObject(sc); }
                        }
                    }
                    finally { Marshal.FinalReleaseComObject(se); }
                }
                finally { Marshal.FinalReleaseComObject(mgr); }
            }
            finally { Marshal.FinalReleaseComObject(dev); }
        }
        catch (Exception e) { Log("SOUND app level failed: " + e.GetType().Name); }
        finally { Marshal.FinalReleaseComObject(en); }
    }

    /// Mute or unmute the default microphone (the device, as Windows' own mic mute does). Read back.
    public static bool SetMicMute(bool mute)
    {
        var en = (IMMDeviceEnumerator2)new MMDeviceEnumeratorCo();
        try
        {
            if (en.GetDefaultAudioEndpoint(1, 0, out var cap) != 0 || cap is null) return false;
            try
            {
                var iid = typeof(IAudioEndpointVolume2).GUID; cap.Activate(ref iid, 23, IntPtr.Zero, out var o); var ev = (IAudioEndpointVolume2)o;
                try { var g = Guid.Empty; ev.SetMute(mute, ref g); ev.GetMute(out var now); Log($"SOUND microphone {(now ? "muted" : "live")}"); return now == mute; }
                finally { Marshal.FinalReleaseComObject(ev); }
            }
            finally { Marshal.FinalReleaseComObject(cap); }
        }
        catch (Exception e) { Log("SOUND mic failed: " + e.GetType().Name); return false; }
        finally { Marshal.FinalReleaseComObject(en); }
    }

    // ------------------------------------------------------------------ watching (freshness audit 2026-11-16)
    // Windows tells us when the default output or microphone changes, a device comes, goes or changes state
    // (IMMNotificationClient), and when the default output's or microphone's own level or mute changes
    // (IAudioEndpointVolumeCallback). The callbacks arrive on Windows' audio threads and must return at once without
    // calling back into Core Audio: they only ask for Changed to be raised ~150 ms later on the thread pool, where the
    // endpoints watched are also moved to the new defaults. A poll in Program.cs stays as the safety net.
    public static event Action? Changed;
    static IMMDeviceEnumerator2? watchEn;
    static readonly DeviceWatcher deviceWatcher = new();
    static readonly VolumeWatcher volumeWatcher = new();
    static IAudioEndpointVolume2? watchOut, watchMic;
    static string watchOutId = "", watchMicId = "";
    static int kicked;
    static readonly object watchGate = new();

    public static void Watch()
    {
        try
        {
            lock (watchGate)
            {
                watchEn = (IMMDeviceEnumerator2)new MMDeviceEnumeratorCo();
                int hr = watchEn.RegisterEndpointNotificationCallback(deviceWatcher);
                Log(hr == 0 ? "SOUND watching device changes" : $"SOUND device notifications refused (0x{hr:x8})");
            }
            Rewatch();
        }
        catch (Exception e) { Log("SOUND watch failed: " + e.GetType().Name); }
    }
    static void Kick()
    {
        if (Interlocked.Exchange(ref kicked, 1) == 1) return;
        _ = Task.Delay(150).ContinueWith(_ =>
        {
            kicked = 0;
            try { Rewatch(); } catch { }
            try { Changed?.Invoke(); } catch { }
        });
    }
    /// Keep the level/mute notification on the CURRENT default output and microphone.
    static void Rewatch()
    {
        lock (watchGate)
        {
            if (watchEn is null) return;
            Follow(0, 1, ref watchOut, ref watchOutId);
            Follow(1, 0, ref watchMic, ref watchMicId);
        }
    }
    static void Follow(int flow, int role, ref IAudioEndpointVolume2? held, ref string heldId)
    {
        string id = "";
        IMMDevice2? dev = null;
        try
        {
            if (watchEn!.GetDefaultAudioEndpoint(flow, role, out dev) == 0 && dev is not null) dev.GetId(out id);
            if (id == heldId && held is not null) return;
            if (held is not null) { try { held.UnregisterControlChangeNotify(volumeWatcher); } catch { } try { Marshal.FinalReleaseComObject(held); } catch { } held = null; }
            heldId = id;
            if (dev is null || id == "") return;
            var iid = typeof(IAudioEndpointVolume2).GUID;
            if (dev.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0) return;
            held = (IAudioEndpointVolume2)o;
            if (held.RegisterControlChangeNotify(volumeWatcher) != 0) Log("SOUND level notifications refused for the " + (flow == 0 ? "output" : "microphone"));
        }
        catch (Exception e) { Log("SOUND rewatch failed: " + e.GetType().Name); }
        finally { if (dev is not null) Marshal.FinalReleaseComObject(dev); }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    sealed class DeviceWatcher : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string id, int state) { Kick(); return 0; }
        public int OnDeviceAdded(string id) { Kick(); return 0; }
        public int OnDeviceRemoved(string id) { Kick(); return 0; }
        public int OnDefaultDeviceChanged(int flow, int role, string? id) { Kick(); return 0; }
        public int OnPropertyValueChanged(string id, PropertyKey key) => 0;      // names, formats: not worth a read
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    sealed class VolumeWatcher : IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr data) { Kick(); return 0; }
    }
    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
    }
    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolumeCallback { [PreserveSig] int OnNotify(IntPtr data); }

    // ------------------------------------------------------------------ COM
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant pv);
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator2
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection2? devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice2? device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice2? device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection2 { [PreserveSig] int GetCount(out uint n); [PreserveSig] int Item(uint i, out IMMDevice2? device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice2
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore2? store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore2 { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetAt(int i, out PropertyKey k); [PreserveSig] int GetValue(ref PropertyKey k, out PropVariant v); }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume2
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback n); [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback n); int GetChannelCount(out int c);
        int SetMasterVolumeLevel(float db, ref Guid ctx); int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        int GetMasterVolumeLevel(out float db); int GetMasterVolumeLevelScalar(out float level);
        int SetChannelVolumeLevel(int ch, float db, ref Guid ctx); int SetChannelVolumeLevelScalar(int ch, float level, ref Guid ctx);
        int GetChannelVolumeLevel(int ch, out float db); int GetChannelVolumeLevelScalar(int ch, out float level);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx); int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr a, int b, out IntPtr c);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr a, int b, out IntPtr c);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? e);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetSession(int i, out IAudioSessionControl2? s); }
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name); [PreserveSig] int SetDisplayName(string n, ref Guid g);
        [PreserveSig] int GetIconPath(out IntPtr p); [PreserveSig] int SetIconPath(string p, ref Guid g);
        [PreserveSig] int GetGroupingParam(out Guid g); [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid c);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n); [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id); [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume2
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx); [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx); [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigClient { }
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, IntPtr f); [PreserveSig] int GetDeviceFormat(string id, bool def, IntPtr f); [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, IntPtr a, IntPtr b); [PreserveSig] int GetProcessingPeriod(string id, bool def, IntPtr a, IntPtr b);
        [PreserveSig] int SetProcessingPeriod(string id, IntPtr p); [PreserveSig] int GetShareMode(string id, IntPtr m); [PreserveSig] int SetShareMode(string id, IntPtr m);
        [PreserveSig] int GetPropertyValue(string id, IntPtr k, IntPtr v); [PreserveSig] int SetPropertyValue(string id, IntPtr k, IntPtr v);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(string id, bool visible);
    }
}
