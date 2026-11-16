# Feasibility probe: every Edge window on every virtual desktop, with its tabs (read-only; InPrivate skipped).
# Prints counts and timings; add -Titles to print tab titles too.
param([switch]$Titles)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class EW {
  public delegate bool EP(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EP f, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
  public class Win { public IntPtr H; public string Title; public bool Cloaked; public bool Minimized; public uint Pid; }
  public static List<Win> Edge(){ var r=new List<Win>(); EnumWindows((h,l)=>{
      if(!IsWindowVisible(h)) return true; var c=new StringBuilder(64); GetClassName(h,c,64); if(c.ToString()!="Chrome_WidgetWin_1") return true;
      var t=new StringBuilder(300); GetWindowText(h,t,300); if(t.Length==0) return true; uint pid; GetWindowThreadProcessId(h,out pid);
      try { if(System.Diagnostics.Process.GetProcessById((int)pid).ProcessName!="msedge") return true; } catch { return true; }
      int cloaked; DwmGetWindowAttribute(h,14,out cloaked,4);
      r.Add(new Win{H=h,Title=t.ToString(),Cloaked=cloaked!=0,Minimized=IsIconic(h),Pid=pid}); return true; }, IntPtr.Zero); return r; } }
'@
$A = [System.Windows.Automation.AutomationElement]; $CT = [System.Windows.Automation.ControlType]; $Walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
function Find-Tabs($win, [int]$maxDepth = 9) {
  $found = New-Object System.Collections.ArrayList; $q = New-Object System.Collections.Queue; $q.Enqueue(@($win, 0))
  while ($q.Count) { $e, $d = $q.Dequeue(); $c = $Walker.GetFirstChild($e)
    while ($c) { $t = $c.Current.ControlType
      if ($t -eq $CT::TabItem) { [void]$found.Add($c) } elseif ($t -ne $CT::Document -and $d -lt $maxDepth) { $q.Enqueue(@($c, ($d + 1))) }
      $c = $Walker.GetNextSibling($c) } }
  return $found }
$all = [EW]::Edge() | Where-Object { $_.Title -notmatch 'InPrivate' }
"edge windows found by handle: $(@($all).Count)   on another virtual desktop (cloaked): $(@($all | Where-Object Cloaked).Count)   minimized: $(@($all | Where-Object Minimized).Count)"
foreach ($w in $all) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  try { $el = $A::FromHandle($w.H); $tabs = @(Find-Tabs $el) } catch { $tabs = @(); $err = $_.Exception.Message }
  $more = if ($w.Title -match ' and (\d+) more pages?') { [int]$Matches[1] + 1 } else { 1 }
  "  window: cloaked=$($w.Cloaked) minimized=$($w.Minimized)  title says $more tab(s)  UI Automation found $($tabs.Count)  ($($sw.ElapsedMilliseconds) ms)"
  if ($Titles) { $tabs | ForEach-Object { $n = $_.Current.Name; if ($n.Length -gt 60) { $n = $n.Substring(0,60) }; "      $n" } }
}
