#!/usr/bin/env bash
# Install or remove the Sidekick home-screen web clip on the iPad. Run from Git Bash on the PC.
#   scripts/ipad-webclip.sh install | remove | status
# Touches only /var/mobile/Library/WebClips/sidekick-probe.webclip and resprings SpringBoard (killall; sbreload fails on this iOS).
set -u
STATE="$(cygpath -u "$LOCALAPPDATA" 2>/dev/null || echo "$LOCALAPPDATA")/Sidekick"
IPAD="${SIDEKICK_IPAD:-$(grep -o "[0-9.]*" "$STATE/ipad-ip.txt" 2>/dev/null | head -1)}"
[ -n "$IPAD" ] || { echo "The iPad address is not known: set SIDEKICK_IPAD." >&2; exit 2; }
S="ssh -i $HOME/.ssh/sidekick_ipad_ed25519 -o IdentitiesOnly=yes -o BatchMode=yes -o ConnectTimeout=8 -o HostKeyAlgorithms=+ssh-rsa -o LogLevel=ERROR root@$IPAD"
CLIP=/var/mobile/Library/WebClips/sidekick-probe.webclip

case "${1:-status}" in
install)
  $S "mkdir -p $CLIP && cat > $CLIP/Info.plist && chown -R mobile:mobile $CLIP && chmod 755 $CLIP && chmod 644 $CLIP/Info.plist && killall SpringBoard; ls -la $CLIP" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>ClassicMode</key><false/>
	<key>FullScreen</key><true/>
	<key>IconIsPrecomposed</key><false/>
	<key>IconIsScreenShotBased</key><false/>
	<key>RemovalDisallowed</key><false/>
	<key>ScaleNeedsUpdate</key><false/>
	<key>Title</key><string>Sidekick</string>
	<key>URL</key><string>http://127.0.0.1:5757/</string>
</dict>
</plist>
EOF
  ;;
remove)
  $S "rm -rf $CLIP && killall SpringBoard; ls -la /var/mobile/Library/WebClips/"
  ;;
status)
  $S "ls -la /var/mobile/Library/WebClips/; echo; echo -n 'icon on home screen (IconState mentions it): '; grep -c sidekick-probe /var/mobile/Library/SpringBoard/IconState.plist"
  ;;
esac
