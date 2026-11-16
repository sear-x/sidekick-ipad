#!/usr/bin/env bash
# Rest → iPad auto-lock → reachability → wake, measured from the PC. Run from Git Bash.
#   scripts/dev/sleep-test.sh [minutes-to-stay-resting, default 20]
# Forces the rest state through the agent's test switch (the PC is not locked), then every 30 s records:
# whether the page is still connected, whether SSH answers, and how long SSH took. Ends by waking the iPad.
MIN="${1:-20}"
STATE="$(cygpath -u "$LOCALAPPDATA" 2>/dev/null || echo "$LOCALAPPDATA")/Sidekick"
IPAD="${SIDEKICK_IPAD:-$(grep -o "[0-9.]*" "$STATE/ipad-ip.txt" 2>/dev/null | head -1)}"
[ -n "$IPAD" ] || { echo "The iPad address is not known: set SIDEKICK_IPAD." >&2; exit 2; }
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
L="$ROOT/probe-log/agent-$(date +%Y-%m-%d).log"
S="ssh -i $HOME/.ssh/sidekick_ipad_ed25519 -o IdentitiesOnly=yes -o BatchMode=yes -o ConnectTimeout=6 -o HostKeyAlgorithms=+ssh-rsa -o LogLevel=ERROR root@$IPAD"
n0=$(wc -l < "$L")
echo "$(date +%H:%M:%S) rest forced: $(curl -s -m 3 'http://127.0.0.1:5757/debug/rest?on=1')"
end=$(( $(date +%s) + MIN*60 ))
while [ "$(date +%s)" -lt "$end" ]; do
  sleep 30
  t0=$(date +%s%N); r=$($S 'echo ok' 2>&1 | tail -1); ms=$(( ($(date +%s%N)-t0)/1000000 ))
  conn=$(tail -n +$((n0+1)) "$L" | grep -E "client (dis)?connected" | tail -1 | cut -c1-8,14-)
  echo "$(date +%H:%M:%S) ssh: ${r:-no answer} (${ms} ms) | link: $(curl -s -m 2 http://127.0.0.1:5757/debug/link | cut -c14-45) | last page event: ${conn:-none}"
done
echo "$(date +%H:%M:%S) rest released: $(curl -s -m 3 'http://127.0.0.1:5757/debug/rest?on=0')"
sleep 12
echo "== agent log during test"; tail -n +$((n0+1)) "$L" | grep -E "client|LINK|PC |WAKE"
echo "== battery reports during test"; grep '"native"' "$ROOT/probe-log/reports-$(date +%Y-%m-%d).jsonl" | tail -4
