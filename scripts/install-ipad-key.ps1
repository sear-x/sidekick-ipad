# Authorises this PC's Sidekick SSH key for root on the iPad (undone by remove-ipad-key.ps1).
# You will be asked for the iPad's root password once; it is typed into ssh directly and stored nowhere.
param([string]$IpadHost = $env:SIDEKICK_IPAD)
if (-not $IpadHost) { $f = Join-Path $env:LOCALAPPDATA 'Sidekick\ipad-ip.txt'; if (Test-Path $f) { $IpadHost = (Get-Content $f -Raw).Trim() } }
if (-not $IpadHost) { throw 'The iPad address is not known: pass -IpadHost or set SIDEKICK_IPAD.' }

$pub = Join-Path $env:USERPROFILE '.ssh\sidekick_ipad_ed25519.pub'
if (-not (Test-Path $pub)) { throw "Public key not found: $pub" }

$remote = 'mkdir -p /var/root/.ssh && chmod 700 /var/root/.ssh && cat >> /var/root/.ssh/authorized_keys && chmod 600 /var/root/.ssh/authorized_keys && echo KEY-INSTALLED'
# cmd's pipe passes the file bytes through unchanged (PowerShell's would re-encode them).
cmd /c "type `"$pub`" | ssh -o HostKeyAlgorithms=+ssh-rsa root@$IpadHost `"$remote`""
