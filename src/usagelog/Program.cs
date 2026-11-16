// Sidekick usage log: a temporary, local-only record of what is in the foreground,
// used to decide which contexts deserve Sidekick controls.
//
// Records, only when it changes: time, foreground process name, window title (max 100 chars),
// and for Edge the site host (never the path or query). While an InPrivate window is in front, nothing is written at all
// (no marker, no timestamp); that time simply appears as a continuation of the previous record.
// Writes to %LOCALAPPDATA%\Sidekick\usage\usage-YYYY-MM-DD.jsonl. Nothing is sent anywhere. No keystrokes, no content.
// Stop: scripts\usage-log.ps1 stop      Delete data: scripts\usage-log.ps1 delete
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;

static class Program
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "Sidekick.UsageLog", out var first);
        if (!first) return;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sidekick", "usage");
        Directory.CreateDirectory(dir);
        string last = "";
        while (true)
        {
            try
            {
                var rec = Sample();
                var key = rec is null ? last : JsonSerializer.Serialize(rec);   // null = InPrivate: write nothing at all
                if (rec is not null && key != last)
                {
                    last = key;
                    var line = JsonSerializer.Serialize(new { t = DateTime.Now.ToString("s"), rec.proc, rec.title, rec.host, rec.idle });
                    File.AppendAllText(Path.Combine(dir, $"usage-{DateTime.Now:yyyy-MM-dd}.jsonl"), line + "\n");
                }
            }
            catch { }
            Thread.Sleep(1000);
        }
    }

    record Rec(string proc, string? title, string? host, bool idle);

    static Rec? Sample()
    {
        var li = new LASTINPUTINFO { cbSize = 8 };
        GetLastInputInfo(ref li);
        bool idle = unchecked((uint)Environment.TickCount - li.dwTime) > 120_000;

        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return new Rec("none", null, null, idle);
        GetWindowThreadProcessId(h, out var pid);
        string proc;
        try { proc = Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); } catch { proc = "unknown"; }
        var sb = new StringBuilder(512);
        GetWindowText(h, sb, sb.Capacity);
        var title = sb.ToString();

        if (proc == "msedge")
        {
            if (title.Contains("InPrivate", StringComparison.OrdinalIgnoreCase)) return null;
            return new Rec(proc, Trim(title), EdgeHost(h), idle);
        }
        return new Rec(proc, Trim(title), null, idle);
    }

    static string Trim(string s) => s.Length > 100 ? s[..100] : s;

    static IntPtr cachedWin; static AutomationElement? cachedBar;

    static string? EdgeHost(IntPtr h)
    {
        try
        {
            if (h != cachedWin || cachedBar is null)
            {
                var root = AutomationElement.FromHandle(h);
                cachedBar = root.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "view_1022")))
                    ?? root.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.NameProperty, "Address and search bar")));
                cachedWin = h;
            }
            if (cachedBar is null) return null;
            if ((bool)cachedBar.GetCurrentPropertyValue(AutomationElement.HasKeyboardFocusProperty)) return null; // being typed in
            var v = ((ValuePattern)cachedBar.GetCurrentPattern(ValuePattern.Pattern)).Current.Value?.Trim();
            if (string.IsNullOrEmpty(v) || v.Contains(' ')) return null;
            if (!v.Contains("://")) v = "https://" + v;
            return Uri.TryCreate(v, UriKind.Absolute, out var u) && u.Host.Contains('.') ? u.Host.ToLowerInvariant() : (u?.Scheme is "edge" ? "edge://" + u.Host : null);
        }
        catch { cachedBar = null; return null; }
    }
}
