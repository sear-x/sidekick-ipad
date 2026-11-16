# Dev tool: drives the probe agent the same way the iPad does (WebSocket actions) and prints
# Windows' own view of every media session around each action. Audible: it pauses/resumes real playback.
param([int[]]$PauseSeconds = @(1, 5, 15), [string]$Base = '127.0.0.1:5757')

$ws = [System.Net.WebSockets.ClientWebSocket]::new()
$ws.ConnectAsync([Uri]"ws://$Base/ws", [Threading.CancellationToken]::None).Wait()
$script:id = 0
function Act($a) {
  $script:id++
  $b = [Text.Encoding]::UTF8.GetBytes("{`"a`":`"$a`",`"id`":$($script:id)}")
  $ws.SendAsync([ArraySegment[byte]]::new($b), 'Text', $true, [Threading.CancellationToken]::None).Wait()
}
function Snap($label) { "--- $label"; (Invoke-WebRequest "http://$Base/debug/sessions" -UseBasicParsing).Content }

Snap 'start'
foreach ($sec in $PauseSeconds) {
  Act 'playpause'; Start-Sleep -Milliseconds 800; Snap "after toggle #1 (expect paused), then wait ${sec}s"
  Start-Sleep -Seconds $sec; Snap "after waiting ${sec}s"
  Act 'playpause'; Start-Sleep -Milliseconds 1200; Snap 'after toggle #2 (expect playing)'
  Start-Sleep -Seconds 2
}
$ws.Dispose()
