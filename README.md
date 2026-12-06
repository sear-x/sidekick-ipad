# Sidekick

A 2012 first-generation iPad mini (`iOS 8.4.1`) repurposed into a local-only, fixed-layout desk control surface for a Windows 11 workstation.

<p align="center">
  <img src="docs/images/home.png" width="19%" alt="Home: active prompts, media player, and quota status">
  <img src="docs/images/music.png" width="19%" alt="Music: YouTube Music artwork and queue">
  <img src="docs/images/desk.png" width="19%" alt="Desk: virtual desktops and open windows">
  <img src="docs/images/lights.png" width="19%" alt="Lights: room toggle, brightness, warmth, and colour controls">
  <img src="docs/images/rest.png" width="19%" alt="Rest: ambient clock, work summary, and active track">
</p>
<p align="center"><sub>Captured directly on device (768 x 1024). Sample prompts on Home are synthetic test fixtures and private window titles were removed from Home, Desk, and Lights.</sub></p>

Sidekick offloads constant desktop context switches—pending CLI prompts, media playback, virtual desktop navigation, lighting controls, and microphone mute state—onto a dedicated touch panel beside the keyboard.

## Surface Views

- **Home:** Surfaces items requesting attention (pending Claude Code prompts, completed ChatGPT responses, Codex jobs, downloads, and connected devices) above the primary media player and concise session allowance indicators. Includes quick-jump `Back to` targets for your two most recent windows.
- **Music:** Displays YouTube Music's own artwork, playback controls, queue, picks, and playlists directly inside the app without reloading tabs or stealing desktop focus.
- **Desk:** Lists every virtual desktop in Windows order with live app icons (including distinct web-app favicons), active browser tab titles, one-touch window focus, Minimize, and two-step Close.
- **Persistent Footer Deck:** Pinned app dock (focus/restore/minimize, or long-press for per-app window picker), Show Desktop, view switcher (`Home`, `Music`, `Desk`), volume slider / output + microphone selector (highlighting mic active or muted state), and `Lights` toggle.
- **Lights:** Local LAN UDP controller for WiZ bulbs remembering prior room states, brightness, warm-to-cold temperature, continuous colour hue, and per-bulb switches with hardware confirmation.
- **Rest:** Low-glare ambient display when idle or while music plays—showing time, work summary, and track artwork tinted by album colour.

## Engineering Guarantees

- **Zero Layout Shift Under Touch:** Regions occupy locked per-orientation coordinates; rows update in place and defer reordering while fingers touch or scroll a list.
- **Stale-Action Rejection:** Every interactive payload carries generation IDs issued by the PC agent so outdated taps against closed windows or changing tracks are safely ignored, and album art is shown only when verified for the active song.
- **Self-Healing Connection:** Agent auto-starts at Windows sign-in, restarts if stopped, repairs dropped Wi-Fi SSH tunnels, and brings the iPad shell forward upon wake/reconnect.
- **Local-Only Boundary:** Nothing listens beyond `127.0.0.1`; iPad traffic crosses an SSH reverse tunnel using key authentication and a pinned host key. HTTP/WebSocket handlers validate `Host`, `Origin`, `Sec-Fetch-Site`, and pinned extension IDs.
- **Non-Intrusive Verification:** Headless browser suites run the ES5 UI against a simulated agent; hardware window-focus tests run only behind an explicit safety gate (`gui-gate.mjs`) that aborts immediately on local input.

## Architecture

```
 iPad mini 1 (iOS 8.4.1)                       Windows 11 Workstation
 +----------------------------+  SSH reverse   +------------------------------------------+
 | Objective-C UIWebView      | <---tunnel---- | Sidekick Agent (C#, .NET 10)             |
 | shell: fullscreen, awake,  |   key auth     | 127.0.0.1:5757  HTTP + WebSocket         |
 | launch on boot             |                |  - Media sessions (Windows GSMTC)        |
 |                            |                |  - Windows, tabs, desktops (UI Automation)
 | UI: HTML / CSS / plain ES5 |                |  - Audio volume, outputs, mic (CoreAudio)|
 +----------------------------+                |  - WiZ lighting (UDP, LAN only)          |
                                               |  - Claude Code hooks, Codex sessions     |
           Edge Extension ----- WebSocket ---> |  - ChatGPT timing & YouTube Music bridge |
                                               +------------------------------------------+
```

| Component | Path | Notes |
|---|---|---|
| Windows Agent | [`src/agent`](src/agent) | C# .NET 10 daemon owning Windows APIs, LAN bulbs, and tunnel supervision |
| iPad Native Shell & Web UI | [`src/ipad-shell`](src/ipad-shell), [`src/agent/wwwroot`](src/agent/wwwroot) | Minimal Objective-C host + pure ES5 frontend built for iOS 8 WebKit / 512 MB A5 RAM with on-device geometry self-audits |
| Edge Browser Extension | [`extension`](extension) | Reports ChatGPT response completion timing (never prompt content) and YouTube Music queue/playlists |
| Usage Logger & Design Doc | [`src/usagelog`](src/usagelog), [`docs/DESIGN.md`](docs/DESIGN.md) | Session telemetry helper and full architectural rationale |

## Requirements and Setup

Built for a dedicated Windows 11 desk and jailbroken first-generation iPad mini (`iOS 8.4.1`, [Theos](https://theos.dev) toolchain):

1. **Prerequisites:** Windows 11 with `.NET 10 SDK`, `Node.js`, Microsoft Edge, and an SSH-accessible iOS 8.4.1 device.
2. **Configuration:** Copy `config/dock.example.json` to `config/dock.json` and configure pinned apps. Set environment variables `SIDEKICK_IPAD` (host/IP), `SIDEKICK_IPAD_MAC` (for DHCP recovery), and `SIDEKICK_ROOM` (WiZ room name).
3. **Windows Agent:** Manage via `scripts\agent.ps1 restart | status` (and `autostart-on` / `autostart-off` for sign-in scheduling).
4. **iPad Shell:** Authorize keys with `scripts/install-ipad-key.ps1`, then build and deploy via `scripts/ipad-shell.sh build | install | launch`.
5. **Edge Extension:** Load `extension/` unpacked in Microsoft Edge (see [`extension/README.md`](extension/README.md)).

### Verification

```bash
dotnet run --project tests/logic          # Pure agent decision logic suite (210 checks)
node scripts/dev/page-test.mjs            # Headless ES5 UI suite against simulated PC agent
node scripts/dev/gui-gate.test.mjs        # Safety gate preventing GUI tests during active user input
```

See [`scripts/dev/README.md`](scripts/dev/README.md) for device capture and gated desktop integration scripts.

## Status

Fourth design generation, built and verified on a Windows 11 desk and 2012 iPad mini. Published as a clean public source release (`src/`, tests, screenshots, and [`docs/DESIGN.md`](docs/DESIGN.md)).
