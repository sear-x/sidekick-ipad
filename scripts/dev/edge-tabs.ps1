# Feasibility probe: can Edge's open tabs be listed (and one selected) from outside, through UI Automation?
#   edge-tabs.ps1                 list windows and tabs with timing (read-only; InPrivate windows are skipped)
#   edge-tabs.ps1 -Tree           also print the upper levels of the first window's UI tree (to learn its structure)
#   edge-tabs.ps1 -SelectTitle X  select the first tab whose title contains X, in a window whose title contains -InWindow
param([switch]$Tree, [string]$SelectTitle, [string]$InWindow = '')
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]; $CT = [System.Windows.Automation.ControlType]
$TS = [System.Windows.Automation.TreeScope]; $Walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker

function Get-EdgeWindows {
  $cond = New-Object System.Windows.Automation.AndCondition(
    (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window)),
    (New-Object System.Windows.Automation.PropertyCondition($A::ClassNameProperty, 'Chrome_WidgetWin_1')))
  $A::RootElement.FindAll($TS::Children, $cond) | Where-Object {
    try { (Get-Process -Id $_.Current.ProcessId).ProcessName -eq 'msedge' -and $_.Current.Name -notmatch 'InPrivate' -and $_.Current.Name } catch { $false } }
}
# Breadth-first search that never descends into web page content (Document), so it stays fast.
function Find-Tabs($win, [int]$maxDepth = 9) {
  $found = New-Object System.Collections.ArrayList; $q = New-Object System.Collections.Queue; $q.Enqueue(@($win, 0)); $seen = 0
  while ($q.Count) {
    $e, $d = $q.Dequeue(); $c = $Walker.GetFirstChild($e)
    while ($c) {
      $seen++
      $t = $c.Current.ControlType
      if ($t -eq $CT::TabItem) { [void]$found.Add($c) }
      elseif ($t -ne $CT::Document -and $d -lt $maxDepth) { $q.Enqueue(@($c, ($d + 1))) }
      $c = $Walker.GetNextSibling($c)
    }
  }
  $script:nodes = $seen; return $found
}
function Show-Tree($e, $depth, $max) {
  if ($depth -gt $max) { return }
  $c = $Walker.GetFirstChild($e)
  while ($c) {
    $n = $c.Current.Name; if ($n.Length -gt 30) { $n = $n.Substring(0, 30) }
    ('  ' * $depth) + $c.Current.ControlType.ProgrammaticName.Replace('ControlType.', '') + " [$($c.Current.ClassName)] '$n'"
    if ($c.Current.ControlType -ne $CT::Document) { Show-Tree $c ($depth + 1) $max }
    $c = $Walker.GetNextSibling($c)
  }
}

$sw = [Diagnostics.Stopwatch]::StartNew(); $wins = @(Get-EdgeWindows); "edge windows: $($wins.Count)  ($($sw.ElapsedMilliseconds) ms)"
$i = 0
foreach ($w in $wins) {
  $i++; $sw.Restart(); $tabs = @(Find-Tabs $w); $ms = $sw.ElapsedMilliseconds
  $sel = @($tabs | Where-Object { try { $_.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected } catch { $false } })
  $wt = $w.Current.Name; if ($wt.Length -gt 50) { $wt = $wt.Substring(0, 50) }
  "window $i  '$wt'  tabs: $($tabs.Count)  selected: $($sel.Count)  nodes walked: $nodes  time: $ms ms"
  if ($Tree -and $i -eq 1) { Show-Tree $w 1 5 }
  if ($SelectTitle -and $w.Current.Name -like "*$InWindow*") {
    $t = $tabs | Where-Object { $_.Current.Name -like "*$SelectTitle*" } | Select-Object -First 1
    if ($t) { $sw.Restart(); $t.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); "selected tab containing '$SelectTitle' in $($sw.ElapsedMilliseconds) ms" }
  }
}
