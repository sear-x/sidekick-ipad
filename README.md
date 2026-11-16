# Sidekick

**A 2012 iPad mini, turned into a calm control surface for one Windows desk.**

Sidekick stands beside the keyboard and takes the small, constant interruptions off the main screen: which AI job needs an answer, what is playing, which window you were in, the room's lights, the microphone before a call. One touch each, without leaving what you are doing.

<p align="center">
  <img src="docs/images/home.png" width="19%" alt="Home: what needs you, the player, what is left of the AI allowance">
  <img src="docs/images/music.png" width="19%" alt="Music: YouTube Music's player and queue">
  <img src="docs/images/desk.png" width="19%" alt="Desk: every desktop's windows in one list">
  <img src="docs/images/lights.png" width="19%" alt="Lights: room switch, brightness, warm white, colour, each light">
  <img src="docs/images/rest.png" width="19%" alt="Rest: the time, the work, the song">
</p>
<p align="center"><sub>Real screenshots from the device (768 × 1024). The jobs and the chat on Home are made-up test data; rows that showed private window titles were removed from Home, Desk and Lights.</sub></p>

## One instrument

Content sits on the screen; only what you touch is a key, and every key is the same object. The colour of the song that is playing washes the top of the screen on every page, dims when you pause and fades out when you stop. Amber means something wants you, blue is where you are, green is sound now, red is muted.

**Home — what wants you, and what is playing.** Claude Code sessions that ask a question (amber), ChatGPT answers that finished while you were elsewhere, Codex jobs, downloads and devices: each a touch away from the exact session or tab, nested Claude sessions included. "Back to" offers the two places you just left. The player is the page's main object; under it, one quiet line each for what is left of the Claude and Codex allowance, and when it comes back if it runs low.

**Music — YouTube Music, properly.** The app's own artwork in its own shape, the queue, your picks and your playlists, with Play and Shuffle. One touch plays inside the app without a reload. Going to YouTube Music on the PC is one explicit line under the artist; touching the player never moves the PC.

**Desk — every window, by desktop.** One list, desktops in their real order, the one the PC is on marked in place. A window is its app's real icon (a web app shows its own icon, not the browser's) and the tab you were reading; touch it to go there, touch a desktop's heading to switch to it. The window in front carries Minimise and a two-touch Close.

**The deck, always at the foot:** your apps (a touch opens, brings back the window you last used, or minimises the one in front; a long press lists its windows or a new one), Show desktop, Home · Music · Desk, the sound key (drag for volume, touch for outputs and the microphone; the microphone itself appears there while a call uses it or it is muted), and the room's lights.

**Lights.** The room switch remembers which lights were on and brings back exactly those. Brightness, Warm with a warm-to-cold strip, a continuous colour strip, and each light with its own switch and brightness. Off means off: only a switch turns lights on. Local network only; every change is confirmed by the bulbs.

**Rest.** When the PC sleeps or you step away, the iPad becomes a clock that says whether you can stay away (what is working, what finished, what needs you) and, while music plays, shows the song large in the middle of the room, in its colour.

## Built to be trusted

- **Nothing moves under a finger.** Every region has one fixed rectangle per orientation; lists are updated in place, row by row, and wait while you touch or scroll them. A press lights the control itself, not a coloured slab.
- **No stale actions.** Every touch names the window, tab or track it was drawn for, by numbers the PC issued; the PC checks again and refuses if anything changed. A picture is shown only when it is known to belong to the song on screen.
- **It comes back by itself.** The agent starts at sign-in and a scheduled check restarts it within five minutes if it ever stops; the PC brings the iPad shell to the front whenever the tunnel connects, including after the PC wakes.
- **Tested without disturbing you.** A simulated PC and a headless browser run the page through real sequences (minimise then restore, a song change while art loads, rows arriving under a finger); tests that must move real windows run only when you have agreed to that run, and stop if you touch the PC.
- **Local only.** Nothing listens beyond `127.0.0.1`; the iPad reaches the PC through an SSH tunnel with key authentication and a pinned host key. Web pages cannot reach the agent: it checks `Host`, `Origin` and `Sec-Fetch-Site`, and accepts the browser extension only by its pinned id.

## How it works

```
 iPad mini 1 (iOS 8.4.1)                       Windows PC
 ┌────────────────────────────┐  SSH reverse   ┌───────────────────────────────────────────┐
 │ native shell (Objective-C, │ ◄───tunnel──── │ Sidekick agent (C#, .NET 10)              │
 │ UIWebView): full screen,   │   key auth     │ 127.0.0.1:5757  HTTP + WebSocket          │
 │ stays awake, starts at     │                │  · media sessions (Windows GSMTC)         │
 │ boot                       │                │  · windows, tabs, desktops (UI Automation)│
 │ the page: HTML/CSS/ES5     │                │  · sound, outputs, microphone (Core Audio)│
 └────────────────────────────┘                │  · WiZ lights (UDP, LAN only)             │
                                               │  · Claude Code hooks, Codex sessions      │
              Edge extension ── WebSocket ──►  │  · ChatGPT + YouTube Music (extension)    │
                                               └───────────────────────────────────────────┘
```

- **The agent** ([`src/agent`](src/agent)) owns every capability and serves the page. It keeps the tunnel up and repairs it when the Wi-Fi drops.
- **The iPad** ([`src/ipad-shell`](src/ipad-shell), [`src/agent/wwwroot`](src/agent/wwwroot)) runs a small native shell around one page in plain ES5: an A5 CPU, 512 MB and iOS 8's WebKit mean no CSS variables, no grid, no modern JavaScript, and every interaction still has to feel instant. The page measures itself on the device: a geometry audit of every state, and a probe that proves the layout does not shift over time.
- **The Edge extension** ([`extension`](extension)) tells the agent when a ChatGPT answer is being written (from network timing, never the content) and reads YouTube Music's own queue, picks and playlists.

The design and the reasons behind it: [`docs/DESIGN.md`](docs/DESIGN.md).

## Status

In daily use on one desk. This is the fourth design generation, built in November 2026.

Sidekick was built with AI coding agents, mainly Claude Code. I decided what it should do, used each version on the iPad every day and judged what had to change; the agents wrote, tested and reviewed the code.

This repository is the public edition: the source, tests, design note and screenshots, published with a fresh history. The day-to-day development record stays private.

## Running it

Sidekick is built for one specific iPad and PC; it is not a package to install as-is. What it needs: Windows 11 with the .NET 10 SDK and Node.js, Microsoft Edge, and a first-generation iPad mini that can run a native shell over SSH (it uses a jailbroken iOS 8.4.1 and a [Theos](https://theos.dev) build).

- **Configure:** copy `config/dock.example.json` to `config/dock.json` and list your apps. Tell the agent where the iPad is with `SIDEKICK_IPAD` (its address) and, optionally, `SIDEKICK_IPAD_MAC` so it can find the iPad again when DHCP moves it; `SIDEKICK_ROOM` picks the WiZ room.
- **Agent:** `scripts\agent.ps1 restart | status`; `autostart-on` starts it at sign-in and keeps it running (`autostart-off` undoes both).
- **iPad:** `scripts/install-ipad-key.ps1` authorises the PC's key; `scripts/ipad-shell.sh build | install | launch` builds and installs the shell.
- **Extension:** load `extension/` unpacked in Edge (see [`extension/README.md`](extension/README.md)).
- **Checks** (see [`scripts/dev/README.md`](scripts/dev/README.md)):

  ```
  dotnet run --project tests/logic          # the agent's pure decisions
  node scripts/dev/page-test.mjs            # the page, headless, against a simulated PC
  node scripts/dev/gui-gate.test.mjs        # the gate that keeps GUI suites off a PC in use
  ```

  The real-PC GUI suites and the on-device picture script are there too; they run only with explicit agreement.
