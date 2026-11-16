# Read-only look at what could be launched or recognised: Start-menu apps matching a few names, Edge profiles,
# and which Edge tab names carry a status suffix right now (audio, sleeping). Prints names only.
"== Start apps (name -> AppID) matching tools named in the brief/feedback"
Get-StartApps | Where-Object { $_.Name -match 'Codex|WhatsApp|YouTube|Edge|Claude|ChatGPT|Terminal|Spotify|Notion|Code$|File Explorer|ShareX' } | Sort-Object Name | ForEach-Object { "  {0}  ->  {1}" -f $_.Name, $_.AppID }
"== Edge profiles"
$ls = Join-Path $env:LOCALAPPDATA 'Microsoft\Edge\User Data\Local State'
if (Test-Path $ls) { $j = Get-Content $ls -Raw | ConvertFrom-Json; $j.profile.info_cache.PSObject.Properties | ForEach-Object { "  dir '{0}'  shown as '{1}'" -f $_.Name, $_.Value.name } }
"== Edge tab-name suffixes in use right now"
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]; $CT = [System.Windows.Automation.ControlType]; $Walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$cond = New-Object System.Windows.Automation.PropertyCondition($A::ClassNameProperty, 'Chrome_WidgetWin_1')
foreach ($w in $A::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)) {
  if ($w.Current.Name -match 'InPrivate') { continue }
  $q = New-Object System.Collections.Queue; $q.Enqueue(@($w, 0))
  while ($q.Count) { $e, $d = $q.Dequeue(); $c = $Walker.GetFirstChild($e)
    while ($c) { $t = $c.Current.ControlType
      if ($t -eq $CT::TabItem) { $n = $c.Current.Name; if ($n -match '( - (Memory usage - [\d.,]+ ?[KMG]B|[A-Z][a-z]+( [a-z]+){0,3}))+$') { "  suffix: '" + ($Matches[0]) + "'" } }
      elseif ($t -ne $CT::Document -and $d -lt 9) { $q.Enqueue(@($c, ($d + 1))) }
      $c = $Walker.GetNextSibling($c) } } }
