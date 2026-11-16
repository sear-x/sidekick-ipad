# Undo of install-ipad-key.ps1: removes the Sidekick key from root's authorized_keys on the iPad.
# Uses the key itself, so run it while key access still works (otherwise use the root password and delete the line by hand).
param([string]$IpadHost = $env:SIDEKICK_IPAD)
if (-not $IpadHost) { $f = Join-Path $env:LOCALAPPDATA 'Sidekick\ipad-ip.txt'; if (Test-Path $f) { $IpadHost = (Get-Content $f -Raw).Trim() } }
if (-not $IpadHost) { throw 'The iPad address is not known: pass -IpadHost or set SIDEKICK_IPAD.' }

$key = Join-Path $env:USERPROFILE '.ssh\sidekick_ipad_ed25519'
$remote = "grep -v 'sidekick@pc' /var/root/.ssh/authorized_keys > /var/root/.ssh/ak.tmp; cat /var/root/.ssh/ak.tmp > /var/root/.ssh/authorized_keys; rm /var/root/.ssh/ak.tmp; echo KEY-REMOVED"
ssh -i $key -o IdentitiesOnly=yes -o HostKeyAlgorithms=+ssh-rsa root@$IpadHost $remote
