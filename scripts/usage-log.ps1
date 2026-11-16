# Sidekick usage log control. Local only; see src/usagelog/Program.cs for exactly what is recorded.
#   usage-log.ps1 status          running? autostart on? where is the data?
#   usage-log.ps1 start           start logging now
#   usage-log.ps1 stop            stop logging (autostart, if on, starts it again at next sign-in)
#   usage-log.ps1 show            print today's records
#   usage-log.ps1 autostart-on    start the logger at every Windows sign-in (HKCU Run value)
#   usage-log.ps1 autostart-off   remove that
#   usage-log.ps1 delete          stop, remove autostart, and delete every record
param([Parameter(Mandatory)][ValidateSet('start','stop','show','delete','status','autostart-on','autostart-off')][string]$Action)

$root   = Split-Path $PSScriptRoot -Parent
$data   = Join-Path $env:LOCALAPPDATA 'Sidekick\usage'
$exe    = Join-Path $root 'src\usagelog\bin\Release\net10.0-windows\Sidekick.UsageLog.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runVal = 'SidekickUsageLog'

function Stop-Log { Get-Process Sidekick.UsageLog -ErrorAction SilentlyContinue | Stop-Process -Force }
function Build-Log { if (-not (Test-Path $exe)) { dotnet build (Join-Path $root 'src\usagelog') -c Release -nologo -v q | Out-Null } }
function Get-Autostart { (Get-ItemProperty $runKey -Name $runVal -ErrorAction SilentlyContinue).$runVal }
function Remove-Autostart { Remove-ItemProperty $runKey -Name $runVal -ErrorAction SilentlyContinue }

switch ($Action) {
  'start'  { Build-Log; Start-Process $exe; "started; writing to $data" }
  'stop'   { Stop-Log; 'stopped' }
  'status' { if (Get-Process Sidekick.UsageLog -ErrorAction SilentlyContinue) { 'running' } else { 'not running' }
             $a = Get-Autostart; if ($a) { "autostart: on -> $a" } else { 'autostart: off' }
             "data: $data" }
  'show'   { Get-Content (Join-Path $data ("usage-{0:yyyy-MM-dd}.jsonl" -f (Get-Date))) -ErrorAction SilentlyContinue }
  'autostart-on'  { Build-Log; Set-ItemProperty $runKey -Name $runVal -Value ('"{0}"' -f $exe); "autostart on -> $(Get-Autostart)" }
  'autostart-off' { Remove-Autostart; if (Get-Autostart) { 'FAILED: value still present' } else { 'autostart off' } }
  'delete' { Stop-Log; Remove-Autostart; Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue; 'stopped, autostart removed, data deleted' }
}
