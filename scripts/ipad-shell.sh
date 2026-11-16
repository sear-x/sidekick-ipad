#!/usr/bin/env bash
# Build, install, launch or remove the Sidekick native shell on the iPad.
# Run from Git Bash on the PC.   scripts/ipad-shell.sh build | install | launch | blanktest | remove | status
# Installs as dpkg package local.sidekick.shell: /Applications/Sidekick.app and /usr/local/bin/sklaunch. Nothing runs at boot.
set -u
# The iPad's address as the agent last found it (it moves with DHCP), and the host key the agent pinned for it.
STATE="$(cygpath -u "$LOCALAPPDATA" 2>/dev/null || echo "$LOCALAPPDATA")/Sidekick"
IPAD="${SIDEKICK_IPAD:-$(grep -o "[0-9.]*" "$STATE/ipad-ip.txt" 2>/dev/null | head -1)}"
KEY="$HOME/.ssh/sidekick_ipad_ed25519"
OPTS="-i $KEY -o IdentitiesOnly=yes -o BatchMode=yes -o ConnectTimeout=8 -o HostKeyAlgorithms=+ssh-rsa -o HostKeyAlias=sidekick-ipad -o UserKnownHostsFile=$STATE/known_hosts -o StrictHostKeyChecking=yes -o LogLevel=ERROR"
S="ssh $OPTS root@$IPAD"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/src/ipad-shell/packages"
DEB=local.sidekick.shell_0.0.1_iphoneos-arm.deb

case "${1:-status}" in
build)
  W="$(wsl wslpath -a "$(cygpath -w "$ROOT")")"
  wsl -- bash -lc 'export THEOS=~/theos; mkdir -p ~/sk-build && rsync -a --delete --exclude .theos --exclude packages '"$W"'/src/ipad-shell/ ~/sk-build/ && cd ~/sk-build && find . -path ./.theos -prune -o -type f -print0 | xargs -0 sed -i "s/\r$//" && rm -rf packages && make clean package 2>&1 | grep -v "built for iOS Simulator" | tail -6 && mkdir -p '"$W"'/src/ipad-shell/packages && cp packages/*.deb '"$W"'/src/ipad-shell/packages/'
  ls -la "$OUT"
  ;;
install)
  scp $OPTS -O "$OUT/$DEB" "root@$IPAD:/var/root/$DEB" && \
  $S "dpkg -i /var/root/$DEB && rm /var/root/$DEB && chmod 755 /Applications/Sidekick.app && chmod 644 /Applications/Sidekick.app/Info.plist /Applications/Sidekick.app/offline.html && uicache; echo uicache rc=\$?; ls -la /Applications/Sidekick.app /usr/local/bin/sklaunch"
  ;;
launch)
  $S "/usr/local/bin/sklaunch local.sidekick.shell; echo sklaunch rc=\$?"
  ;;
remove)
  $S "killall Sidekick 2>/dev/null; dpkg -r local.sidekick.shell; uicache; ls -d /Applications/Sidekick.app /usr/local/bin/sklaunch 2>&1"
  ;;
blanktest)
  # Owner-watched experiment: display off for 8 s, then on again.
  $S "/usr/local/bin/skscreen off; sleep 8; /usr/local/bin/skscreen on"
  ;;
status)
  $S "dpkg -s local.sidekick.shell 2>&1 | grep -E 'Status|Version|not installed'; ls -d /Applications/Sidekick.app /usr/local/bin/sklaunch 2>&1"
  ;;
esac
