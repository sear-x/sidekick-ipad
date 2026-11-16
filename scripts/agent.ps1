# Sidekick agent control (the PC side: media, PC state, and the tunnel to the iPad).
#   agent.ps1 status          running? link? PC state? autostart?
#   agent.ps1 start           start the supervisor (hidden), which starts the agent and restarts it if it ever exits
#   agent.ps1 stop            stop supervisor and agent (the tunnel to the iPad ends with the agent)
#   agent.ps1 restart         stop, rebuild, start
#   agent.ps1 autostart-on    bring Sidekick back by itself: HKCU Run value + Scheduled Task "Sidekick Agent"
#   agent.ps1 autostart-off   remove both
#   agent.ps1 ensure          (the task's action, at sign-in and every 5 min) start the supervisor if it is missing and
#                             restore the Run value if something removed it; both noted in probe-log\supervisor.log
#   agent.ps1 supervise       (internal) the supervisor loop itself; log in probe-log\supervisor.log
param([Parameter(Mandatory)][ValidateSet('start','stop','restart','status','autostart-on','autostart-off','supervise','ensure')][string]$Action)

$root   = Split-Path $PSScriptRoot -Parent
$proj   = Join-Path $root 'src\agent'
$exe    = Join-Path $proj 'bin\Release\net10.0-windows10.0.19041.0\Sidekick.Agent.exe'
$suplog = Join-Path $root 'probe-log\supervisor.log'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runVal = 'SidekickAgent'
$runCmd = 'conhost.exe --headless powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" supervise' -f $PSCommandPath
$task   = 'Sidekick Agent'
$hold   = Join-Path $root 'probe-log\maintenance'   # while stop/restart work, ensure stays out of the way (10 min at most)

function Get-Supervisor { Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -match 'agent\.ps1"? supervise' } }
function Stop-All { Get-Supervisor | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
                    Get-Process Sidekick.Agent -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 700 }
function Build-Agent { dotnet build $proj -c Release -nologo -v q | Select-Object -Last 3 | Out-Host; return ($LASTEXITCODE -eq 0) }
function Hold($on) { if ($on) { Set-Content $hold (Get-Date -Format o) } else { Remove-Item $hold -ErrorAction SilentlyContinue } }
function Held { (Test-Path $hold) -and ((Get-Date) - (Get-Item $hold).LastWriteTime).TotalMinutes -lt 10 }
function Get-Autostart { (Get-ItemProperty $runKey -Name $runVal -ErrorAction SilentlyContinue).$runVal }
function Ask($path) { try { (Invoke-WebRequest "http://127.0.0.1:5757$path" -UseBasicParsing -TimeoutSec 3).Content } catch { 'no answer' } }
function Get-Task { Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue }
function Start-Supervisor {
    # Started through WMI, so the supervisor is nobody's child: a terminal, tool session or scheduled-task instance that
    # runs this (and is later closed, killing its own process tree) does not take Sidekick down with it.
    # Through conhost --headless: on Windows 11 a console program started without a console is otherwise given a visible
    # Windows Terminal window, which -WindowStyle Hidden cannot hide.
    $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $runCmd; CurrentDirectory = $proj }
    if ($r.ReturnValue -ne 0) { Start-Process conhost.exe -WindowStyle Hidden -ArgumentList ('--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" supervise' -f $PSCommandPath) }
}
function Set-Task {
    # Runs as him, only while he is signed in (the agent needs his desktop: media, windows, UI Automation); no elevation.
    $act = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument ('--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File "{0}" ensure' -f $PSCommandPath) -WorkingDirectory $root
    $me  = "$env:USERDOMAIN\$env:USERNAME"
    $t1  = New-ScheduledTaskTrigger -AtLogOn -User $me
    $t2  = New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Minutes 5)
    $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
             -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 2) -Hidden
    $pr  = New-ScheduledTaskPrincipal -UserId $me -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $task -Action $act -Trigger $t1,$t2 -Settings $set -Principal $pr `
        -Description 'Sidekick: keeps the iPad agent running (start if missing, restore its Run value). Undo: scripts\agent.ps1 autostart-off. Ledger W10.' -Force | Out-Null
}
function Note($s) { Add-Content $suplog ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $s) }

switch ($Action) {
  'supervise' {
      # One supervisor at a time. Start the agent hidden, wait for it to exit, note why, start it again.
      $mutex = New-Object System.Threading.Mutex($false, 'Sidekick.AgentSupervisor')
      if (-not $mutex.WaitOne(0)) { return }
      New-Item -ItemType Directory -Force (Split-Path $suplog) | Out-Null
      Note 'supervisor started'
      while ($true) {
          Get-Process Sidekick.Agent -ErrorAction SilentlyContinue | Stop-Process -Force   # never two agents
          if (-not (Test-Path $exe)) { Note "agent exe missing: $exe"; Start-Sleep 30; continue }
          $p = Start-Process $exe -WorkingDirectory $proj -WindowStyle Hidden -PassThru
          $t0 = Get-Date
          $p.WaitForExit()
          $ran = [int]((Get-Date) - $t0).TotalSeconds
          Note "agent exited after $ran s (exit code $($p.ExitCode)); restarting"
          Start-Sleep -Seconds $(if ($ran -lt 10) { 15 } else { 2 })   # slow down only if it dies at once
      }
  }
  'start'   { if (Get-Supervisor) { 'already running' } else {
                if (-not (Test-Path $exe)) { $null = Build-Agent }
                Start-Supervisor; 'started' } }
  'ensure'  { # Quiet and quick: never builds, never stops anything. Only acts when the task is installed, i.e. autostart is on.
              if (-not (Get-Task) -or (Held)) { return }
              if (-not (Get-Autostart) -and (Get-Task)) { Set-ItemProperty $runKey -Name $runVal -Value $runCmd; Note 'ensure: Run value SidekickAgent was missing; restored' }
              if (-not (Get-Supervisor) -and (Test-Path $exe)) { Note 'ensure: supervisor was not running; starting it'; Start-Supervisor } }
  'stop'    { Stop-All; 'stopped (back within 5 minutes by the scheduled task, if autostart is on; autostart-off stops it for good)' }
  'restart' { Hold $true; try { Stop-All; if (-not (Build-Agent)) { 'BUILD FAILED: the previous agent is started again' }; & $PSCommandPath start } finally { Hold $false } }
  'status'  { "supervisor: $(if (Get-Supervisor) { 'running' } else { 'not running' })"
              "agent:      $(if (Get-Process Sidekick.Agent -ErrorAction SilentlyContinue) { 'running' } else { 'not running' })"
              "link: $(Ask '/debug/link')"; "pc:   $(Ask '/debug/pc')"
              $a = Get-Autostart; if ($a) { "autostart: on -> $a" } else { 'autostart: off' }
              $t = Get-Task; if ($t) { "task:      $($t.State) (last run $((Get-ScheduledTaskInfo -TaskName $task).LastRunTime))" } else { 'task:      not installed' }
              if (Test-Path $suplog) { 'last supervisor notes:'; Get-Content $suplog -Tail 3 } }
  'autostart-on'  { if (-not (Test-Path $exe)) { $null = Build-Agent }; Set-ItemProperty $runKey -Name $runVal -Value $runCmd; Set-Task
                    "autostart on -> $(Get-Autostart)"; "task: $(if (Get-Task) { 'installed' } else { 'FAILED to install' })" }
  'autostart-off' { Hold $true; Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue
                    Remove-ItemProperty $runKey -Name $runVal -ErrorAction SilentlyContinue
                    Start-Sleep -Seconds 3; Remove-ItemProperty $runKey -Name $runVal -ErrorAction SilentlyContinue; Hold $false   # an ensure already running may have put it back
                    if ((Get-Autostart) -or (Get-Task)) { 'FAILED: value or task still present' } else { 'autostart off (Run value and task removed)' } }
}
