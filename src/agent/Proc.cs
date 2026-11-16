// Which program is this, and whose child is it? Used to find the exact window a coding-agent session lives in:
// the session's own process posted the event, so its ancestors lead to the terminal or app window that hosts it.
// Read-only queries about processes owned by the same user; nothing is opened for writing or changed.
using System.Runtime.InteropServices;

static class Proc
{
    /// The process on this PC that owns the other end of a loopback connection to us (it connected FROM localPort).
    public static int PidForLocalPort(int localPort, int ourPort)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2 /* AF_INET */, 5 /* TCP_TABLE_OWNER_PID_ALL */, 0);
        var buf = Marshal.AllocHGlobal(size + 4096);
        try
        {
            size += 4096;
            if (GetExtendedTcpTable(buf, ref size, false, 2, 5, 0) != 0) return 0;
            int n = Marshal.ReadInt32(buf);
            for (int i = 0; i < n; i++)
            {
                var row = buf + 4 + i * 24;      // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid
                int lp = Port(Marshal.ReadInt32(row + 8)), rp = Port(Marshal.ReadInt32(row + 16));
                if (lp == localPort && rp == ourPort) return Marshal.ReadInt32(row + 20);
            }
        }
        catch { }
        finally { Marshal.FreeHGlobal(buf); }
        return 0;
    }
    /// The local port of the connection a process of ours holds to a given remote port (its SSH link), or 0.
    public static int LocalPortOf(int pid, int remotePort)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
        var buf = Marshal.AllocHGlobal(size + 4096);
        try
        {
            size += 4096;
            if (GetExtendedTcpTable(buf, ref size, false, 2, 5, 0) != 0) return 0;
            int n = Marshal.ReadInt32(buf);
            for (int i = 0; i < n; i++)
            {
                var row = buf + 4 + i * 24;
                if (Marshal.ReadInt32(row + 20) == pid && Port(Marshal.ReadInt32(row + 16)) == remotePort) return Port(Marshal.ReadInt32(row + 8));
            }
        }
        catch { }
        finally { Marshal.FreeHGlobal(buf); }
        return 0;
    }
    static int Port(int raw) => ((raw & 0xff) << 8) | ((raw >> 8) & 0xff);      // network byte order in the low word

    public static int Parent(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return 0;
        try
        {
            var info = new PROCESS_BASIC_INFORMATION();
            return NtQueryInformationProcess(h, 0, ref info, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _) == 0 ? (int)info.InheritedFromUniqueProcessId.ToInt64() : 0;
        }
        catch { return 0; }
        finally { CloseHandle(h); }
    }

    /// pid, its parent, grandparent ... (at most 12 steps), stopping at the system's own processes.
    public static int[] Chain(int pid)
    {
        var chain = new List<int>();
        for (int i = 0; i < 12 && pid > 4 && !chain.Contains(pid); i++) { chain.Add(pid); pid = Parent(pid); }
        return chain.ToArray();
    }

    /// The program file a process runs, or "".
    public static string ImagePath(int pid)
    {
        if (pid <= 0) return "";
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try { var sb = new System.Text.StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : ""; }
        finally { CloseHandle(h); }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder name, ref int size);

    public static bool Alive(int pid)
    {
        if (pid <= 0) return false;
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return false;
        try { return GetExitCodeProcess(h, out var code) && code == 259 /* STILL_ACTIVE */; }
        finally { CloseHandle(h); }
    }

    /// When the process started (a file time), or 0. A process number alone is not an identity: Windows hands numbers out again.
    public static long Started(int pid)
    {
        if (pid <= 0) return 0;
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return 0;
        try { return GetProcessTimes(h, out long c, out _, out _, out _) ? c : 0; }
        finally { CloseHandle(h); }
    }
    /// Still the very process we met: alive, and started at the same moment.
    public static bool Same(int pid, long born) => Alive(pid) && (born == 0 || Started(pid) == born);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_BASIC_INFORMATION { public IntPtr Reserved1, PebBaseAddress, Reserved2a, Reserved2b, UniqueProcessId, InheritedFromUniqueProcessId; }
    [DllImport("iphlpapi.dll", SetLastError = true)] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, int reserved);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int infoClass, ref PROCESS_BASIC_INFORMATION info, int len, out int retLen);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
}

/// One Claude Code session as Sidekick knows it. Kept in memory and in %LOCALAPPDATA%\Sidekick\agents.json so a restart
/// of the agent does not forget that something is waiting. Holds no prompt or output: a folder name, a state, times,
/// process ids, and the path of the session's transcript (only its last-modified time is ever read).
sealed class ClaudeSession
{
    public string Id { get; set; } = ""; public string Name { get; set; } = "";
    public string State { get; set; } = "working";     // working | needs | done | idle (nothing to show)
    public string Doing { get; set; } = "";             // what kind of step last finished, e.g. "ran a command"
    public DateTime At { get; set; }                    // since when it has been in this state
    public DateTime Last { get; set; }                  // last event received
    public int[] Pids { get; set; } = Array.Empty<int>();
    public long Born { get; set; }                      // when Pids[0] started: tells this process from a later one given the same number
    public bool Seen { get; set; }                      // the owner has been to its window since it finished / asked: no longer loud
    public string Transcript { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public int Seq;
}
