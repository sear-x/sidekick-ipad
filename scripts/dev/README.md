# scripts/dev

What each script touches, and when it may run. "PC GUI" = opens windows or takes the foreground on the PC: such a suite
runs ONLY with `--owner-ok`, after the person using the PC has agreed to that run (their
input and the agent's own injected input cannot be told apart reliably, so no idle reading can show that nobody is
using the PC). Without `--owner-ok` the gate refuses at once (exit 3). During an agreed run the gate stays as a
best-effort safety net, checked before every disruptive step (`checkpoint`): a locked session, a resting PC, or any
input that is not within 400 ms after the agent's own injected input (`/debug/pc` `synthAt`) stops the suite; it then
closes only the windows it created (by window id: `expectNew` remembers the ids before it opens one), takes no focus
back, and exits 4. An agent that does not answer is no evidence either way.

| Script | Touches | When | Command |
|---|---|---|---|
| `sim/sim-agent.mjs` (+ `sim/scenarios/*.mjs`) | nothing (a local server on 127.0.0.1) | any time | `node scripts/dev/sim/sim-agent.mjs [--port 5858] [--scenario default]` |
| `page-test.mjs` | nothing (headless Edge, own temp profile, hidden) | any time | `node scripts/dev/page-test.mjs [--keep] [--only text]` |
| `gui-gate.mjs` | nothing (reads `/debug/pc`) | imported by the three GUI suites (`guiGate`, `checkpoint`, `watchMap`, `expectNew`, `onAbort`); its decision is the pure `decide()` | — |
| `gui-gate.test.mjs` | nothing (made-up readings) | any time | `node scripts/dev/gui-gate.test.mjs` |
| `desk-test.mjs` | PC GUI (Edge test window, volume ±1, front window) | only with the user's agreement | `node scripts/dev/desk-test.mjs --owner-ok` |
| `agent-status-test.mjs` | PC GUI (Edge, Explorer, a file in Downloads; made-up sessions in the agent) | only with the user's agreement | `node scripts/dev/agent-status-test.mjs [--restart] --owner-ok` |
| `state-shots.mjs` | the iPad only (made-up agent state for ~a minute, page-side made-up states, screenshots) | any time | `node scripts/dev/state-shots.mjs [shots/vNN]` |
| `sleep-test.sh` | the iPad only (forced rest, SSH reads) | any time; takes 20 min | `scripts/dev/sleep-test.sh [minutes]` (Git Bash) |
| `media-repro.ps1` | the PC's sound (pauses / resumes real playback) | when nobody is listening | `powershell -File scripts/dev/media-repro.ps1` |
| `edge-tabs.ps1` | nothing (reads Edge via UI Automation); `-SelectTitle` switches a tab: PC GUI | read-only any time | `powershell -File scripts/dev/edge-tabs.ps1 [-Tree]` |
| `edge-windows.ps1` | nothing (reads Edge windows) | any time | `powershell -File scripts/dev/edge-windows.ps1 [-Titles]` |
| `recon-apps.ps1` | nothing (reads Start apps, Edge profiles) | any time | `powershell -File scripts/dev/recon-apps.ps1` |
| `sdk-symbols.sh` | nothing (reads the iOS SDK in WSL) | any time | `wsl bash scripts/dev/sdk-symbols.sh` |

Notes
- `state-shots.mjs` writes to `probe-log/shots/<folder>` (default `shots/states`); it shows the stress artwork in `fixtures/art/` (letterbox, wide, messy, white, tall, dark square). Picture sets are local and git-ignored: keep the sets you need, remove the rest.
- `page-test.mjs` prints PASS / FAIL / XFAIL (a test marked as expected to fail) / XPASS; it exits 1 on an
  unexpected FAIL. Selectors live in one `SEL` block at its top. It stops if headless Edge shows any window.
- The simulator's control API: `GET /sim/actions`, `GET /sim/reports`, `GET /sim/state`, `POST /sim/send`,
  `POST /sim/scenario {"name":"empty"}`, `POST /sim/reset`, `POST /sim/opts {"declineRefresh":true}` (until the next reset). It models the launcher rule of DESIGN §7.1.
- Every child process these scripts start is hidden (`windowsHide`); a GUI suite's own Edge/console windows are what
  the gate exists for.
