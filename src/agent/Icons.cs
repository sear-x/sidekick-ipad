// Icons and product names, the way the PC's shell draws and names things (DESIGN §7.2, §10).
//  - All shell image work runs on one dedicated STA thread, one request at a time (the shell's image factory failed when
//    several windows of one app asked at once, and it is an STA component).
//  - Every icon found is kept on disk (%LOCALAPPDATA%\Sidekick\icons\<hash>.png, keyed by the shell name it came from: an
//    AppUserModelID or a program path) and in memory; the cache is read at start, so icons are there before the first scan.
//  - A window's identity: (1) a dock entry that matches it -> that entry's app; (2) the window's own AppUserModelID (PWAs,
//    Store apps) -> the shell's icon and name for that ID; (3) its program file -> that file's icon and description.
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

static class Icons
{
    public static Action<string> Log = _ => { };
    static readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidekick", "icons");
    static readonly ConcurrentDictionary<string, byte[]> mem = new();          // key -> png
    static readonly BlockingCollection<Action> work = new();

    static Icons()
    {
        var t = new Thread(() => { foreach (var a in work.GetConsumingEnumerable()) { try { a(); } catch { } } }) { IsBackground = true, Name = "Sidekick shell icons" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }
    /// Run on the shell thread.
    public static Task<T> OnShell<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        work.Add(() => { try { tcs.SetResult(f()); } catch (Exception e) { tcs.SetException(e); } });
        return tcs.Task;
    }

    public static string Key(string parsingName) { unchecked { ulong h = 14695981039346656037; foreach (char c in parsingName.ToLowerInvariant()) { h ^= c; h *= 1099511628211; } return h.ToString("x16"); } }
    public static string Version(byte[] png) { unchecked { uint h = 2166136261; foreach (var b in png) { h ^= b; h *= 16777619; } return (h ^ (uint)png.Length).ToString("x8"); } }
    /// The URL the page uses for an icon: changes when the picture does, so the page may cache it for good.
    public static string Url(string parsingName, byte[] png) => "/ico/" + Key(parsingName) + "?v=" + Version(png);
    public static byte[]? ByKey(string key) => mem.TryGetValue(key, out var b) ? b : null;

    /// Read every icon kept on disk (start-up).
    public static void Warm()
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            int n = 0;
            foreach (var f in Directory.GetFiles(dir, "*.png")) { try { var b = File.ReadAllBytes(f); if (b.Length > 100) { mem[Path.GetFileNameWithoutExtension(f)] = b; n++; } } catch { } }
            Log($"ICON {n} icons read from the cache");
        }
        catch { }
    }
    /// Already known (memory or disk), without asking the shell.
    public static byte[]? Known(string parsingName) => mem.TryGetValue(Key(parsingName), out var b) ? b : null;

    /// The icon for a shell name: known, else drawn by the shell (one attempt; null on failure, nothing remembered).
    public static async Task<byte[]?> Get(string parsingName, int size = 96)
    {
        if (Known(parsingName) is { } hit) return hit;
        var png = await OnShell(() => Draw(parsingName, size));
        if (png is null) return null;
        var key = Key(parsingName);
        mem[key] = png;
        try { Directory.CreateDirectory(dir); var tmp = Path.Combine(dir, key + ".tmp"); File.WriteAllBytes(tmp, png); File.Move(tmp, Path.Combine(dir, key + ".png"), true); } catch { }
        return png;
    }

    /// The shell's display name for an app ID ("YouTube Music"), or null. Runs on the shell thread.
    public static Task<string?> AppName(string aumid) => OnShell(() =>
    {
        try
        {
            var iid = typeof(IShellItem).GUID;
            ShellItemFromParsingName(@"shell:AppsFolder\" + aumid, IntPtr.Zero, ref iid, out var item);
            try { item.GetDisplayName(0 /* SIGDN_NORMALDISPLAY */, out var p); var s = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p); return string.IsNullOrWhiteSpace(s) ? null : s; }
            finally { Marshal.FinalReleaseComObject(item); }
        }
        catch { return (string?)null; }
    });

    // Drawn on the shell thread: the shell's image for the item, icon only, as a PNG (WPF's encoder, synchronous).
    static byte[]? Draw(string parsingName, int size)
    {
        IntPtr hbm = IntPtr.Zero; IShellItemImageFactory? factory = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out factory);
            if (factory.GetImage(new SIZE { cx = size, cy = size }, 0x4 /* icon only */ | 0x1 /* bigger ok */, out hbm) != 0 || hbm == IntPtr.Zero) return null;
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32 };
            var px = new byte[size * size * 4];
            var dc = GetDC(IntPtr.Zero);
            try { if (GetDIBits(dc, hbm, 0, (uint)size, px, ref bi, 0) == 0) return null; } finally { ReleaseDC(IntPtr.Zero, dc); }
            bool any = false; for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { any = true; break; }
            if (!any) return null;                                           // fully transparent: not an icon
            var src = System.Windows.Media.Imaging.BitmapSource.Create(size, size, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null, px, size * 4);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
            using var ms = new MemoryStream(); enc.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
        finally { if (hbm != IntPtr.Zero) DeleteObject(hbm); if (factory is not null) Marshal.FinalReleaseComObject(factory); }
    }

    // ------------------------------------------------------------------ a window's AppUserModelID
    /// The window's own AppUserModelID (set by PWAs and some programs on the window), else that of the packaged app that
    /// owns it (a Store app hosted by ApplicationFrameHost: the app's own core window inside the frame). "" when none.
    public static string WindowAumid(IntPtr h, int pid, string proc)
    {
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(h, ref iid, out var ps) == 0 && ps is not null)
            {
                try
                {
                    var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                    var pv = new PROPVARIANT();
                    if (ps.GetValue(ref key, out pv) == 0)
                    {
                        string? s = pv.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.p) : null;
                        PropVariantClear(ref pv);
                        if (!string.IsNullOrEmpty(s)) return s;
                    }
                }
                finally { Marshal.FinalReleaseComObject(ps); }
            }
        }
        catch { }
        int owner = pid;
        if (proc == "applicationframehost")
        {
            owner = 0;
            EnumChildWindows(h, (c, _) => { GetWindowThreadProcessId(c, out var cp); if (cp != pid) { owner = (int)cp; return false; } return true; }, IntPtr.Zero);
            if (owner == 0) return "";
        }
        return PackagedAumid(owner);
    }
    static string PackagedAumid(int pid)
    {
        var hp = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid); if (hp == IntPtr.Zero) return "";
        try { uint len = 512; var sb = new StringBuilder((int)len); return GetApplicationUserModelId(hp, ref len, sb) == 0 ? sb.ToString() : ""; }
        finally { CloseHandle(hp); }
    }

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv); void GetParent(out IShellItem ppsi); void GetDisplayName(uint sigdn, out IntPtr name); }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore { [PreserveSig] int GetCount(out uint c); [PreserveSig] int GetAt(uint i, out PROPERTYKEY k); [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItemImageFactory item);
    [DllImport("shell32.dll", EntryPoint = "SHCreateItemFromParsingName", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void ShellItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItem item);
    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid riid, out IPropertyStore ps);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint len, StringBuilder name);
}
