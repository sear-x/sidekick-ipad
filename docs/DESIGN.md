# Sidekick design (generation 4)

What the current build is and why. Section numbers are cited from code comments (`DESIGN §7.1` and so on).

Earlier generations established the foundation that stays: one fixed rectangle per region per orientation in `sk.css`, every destination always laid out, lists patched by identity (`SK.patch`), artwork tracked by identity and version, a stall reporter, and an on-device layout probe.

## 1. The problem generation 4 solved
Generation 3 still read as "a web dashboard on an old iPad":
1. **Everything was the same object.** Cards, rows, buttons and keys were all the same dark rounded rectangle, so a "needs you" card, a notice and a launcher key looked like siblings. No hierarchy.
2. **Words explained instead of form.** Suffixes like "· go there" and "opens the session" did the work that shape and position should do.
3. **It was static.** Every change snapped; panels popped into the middle of the screen; nothing showed where a thing came from.
4. **The deck was a toolbox, not a control surface.** Five equal keys whose use differed by an order of magnitude (the touch counters showed the launcher and lights used daily, the microphone almost never).

## 2. Direction
**One instrument with a living surface.** (a) *Content sits on the surface, controls are keys*: text and pictures are drawn straight on the canvas with no box; only what a finger acts on is a key, and keys are one consistent object. (b) *The surface reflects what is happening*: the canvas takes the colour of the music, a waiting question warms the top edge, idle is calm black. (c) *Motion only where the hardware can keep it smooth*: every planned animation was measured on the A5 and most were cut (§8).

Kept: Home · Music · Desk, the deck and panels. All three destinations are used, so what changed is what each surface is made of and how it moves, not the information architecture.

## 3. Visual language
- **Two kinds of thing.** *Content* (text, art, icons, meters) on the canvas, grouped by alignment and space, never boxed. *Keys*: surface `#161c23`, radius 14, one step lighter when pressed. The only filled content surface is the amber "needs you" card.
- **Canvas** `#07090b`. An ambient gradient tinted by the current artwork's dominant colour (computed by the agent per art version) crossfades on change and is off when nothing plays. An amber glow along the top edge while anything needs you.
- **Type**: Avenir Next 500/600. Display 96 (clocks 150/168), title 28, heading 22, body 20, secondary 17, caption 15. Sentence case, never all-caps.
- **Colour meanings**: amber wants you, blue is you / your finger / where you are, green is sound now, red is muted.
- **Wording**: no instructional suffixes; a state is said once.

## 4. The frame and the deck
- Top bar 52 px: time and date left, status right.
- **Deck: two rows of 64 px keys, 168 px tall in both orientations** (was 232 in portrait).
  - **Row 1, the PC**: the launcher (app icons), then a Show desktop key. No separate Minimise key: touching the app in front minimises it.
  - **Row 2, the room and the sound**: the `Home · Music · Desk` segment (its selection slides); the **Sound key**, one capsule with the speaker (touch = mute), the volume fill dragged anywhere and the output's name; the **Room key**, a bulb (room on/off, lit in the lights' colour) and a tune glyph (opens Lights).
  - **Microphone**: no permanent key. It appears inside the Sound capsule only when it matters: red while muted, green while a call uses it.
- **Launcher states**: closed (icon only), open (grey dot), in front (blue bar), minimised (ring dot), several windows (the dot doubles).

## 5. Panels rise from the deck
- One sheet component anchored to the deck's top edge (portrait) or above the key that opened it (landscape). It fades in when it opens and closes at once.
- **Sound**: outputs as a choice list (device glyph inferred from the name, battery, the current one checked) and the microphone as one switch row, with "used by Teams" when Windows says so.
- **Lights**: room name and a large switch; a brightness slider; the white strip with a **Warm** key at its warm end; the colour strip; then each light with its own switch and slider.
- **App windows (long press)**: a popover above the app's key listing its windows in recent-use order, then "New window".
- Empty, loading and error states share one pattern: a glyph, one line, and the one action if there is one. Never a blank panel.

## 6. Destinations
- **Home**: the attention column (the amber card for a question; rows for working, finished and notices), "Back to" with real app icons, the player, and one line each for the Claude and Codex allowance. Touching the player opens Music on the iPad; **it never moves the PC.** With nothing running, playing or waiting, a large calm clock.
- **Music**: the artwork's colour fills the destination; Up next updates in place. One explicit key goes to YouTube Music on the PC. Playlists have Play and Shuffle.
- **Desk**: one list grouped by desktop (the PC's current desktop marked "Here"), because 1–4 desktops with a handful of windows each fit one list better than a desktop selector. A window is one row: its real app icon, the selected tab's title, a tab count that expands in place. The window in front carries Minimise and a two-step Close. Nothing scrolls by itself.
- **Rest**: when the PC is locked or idle. The clock stays the hero; one status line says whether you can stay away ("2 working · 1 finished while you were away"); the song sits at the foot while music plays. Dimmer still at night.

## 7. Behaviour
### 7.1 Launcher lifecycle
A touch on an app's key is decided by the agent at that moment, from the real foreground window, not from the page's copy of the map: if the foreground window belongs to the app, minimise it; else, if the app has windows, bring its most recently used one to the front (restoring it and switching desktop as needed); else open the app. "In front" means foreground **and not minimised**: Windows can leave a just-minimised window as the foreground window, which made a second touch minimise again.

### 7.2 Icons and product identity
Every window and dock entry gets its icon from one function, in order: a dock entry that matches the window; the window's AppUserModelID (PWAs and Store apps) via the shell; the program file's icon; the app's first letter. The same identity is used in the launcher, Desk, Back to and the long-press list. All shell image work runs on one STA thread with a disk cache warmed at start.

### 7.3 The player never moves the PC
The artwork and words open Music on the iPad. The explicit YouTube Music key and the launcher are the only ways to go to the player on the PC.

### 7.4 Allowance freshness and cost
Claude's remaining allowance is read with a tiny model call, so it is asked only when it can have changed: at most every 4 minutes while a Claude Code session is busy (or the Claude app or claude.ai is in front), once shortly after a turn ends, and never when nothing has run since the last reading. The page shows the reading's age only when Claude ran after it. Each read's token cost is logged. Codex is read from its app server, which is free.

### 7.5 Nested Claude sessions
The agent maps a hook's session id to the Claude app's own record of that session (title and parent), expands the parent chain if it is collapsed, and invokes exactly one sidebar entry, or none. If it cannot open it, Claude comes to the front and the iPad says where to find it.

## 8. Motion
Opacity and transform only, nothing animates geometry or shadows, and nothing starts while a finger is on a list. Every motion was planned, then measured on the A5 with a frame-timing probe (target: at least 90 % of frames within 20 ms and none over 50 ms). An animation that failed twice was cut, not tuned. The code for the cut ones stays behind switches (`SK.MOTION` in `base.js`).

| What | Result on the A5 | Ships |
|---|---|---|
| Panel opens by fading in | 100 % of frames within 20 ms | yes |
| A new row fades in place | 90 %, longest frame 34–37 ms | yes |
| Music colour on the canvas | level changes fade over 700 ms, a new song's colour over 1000 ms | yes |
| Panel closing fade | one 50–60 ms frame | no, it closes at once |
| Destination slide | 70–92 %, long frames | no |
| Segment selection slide | long first frame | no |
| Song art crossfade with rising words | passed alone, not with the rest | no |
| Pulsing "working" dot | not needed: working asks nothing of you | no, a steady dot |

An element gets its own layer only while it animates, and never more than two full-screen layers exist at once (512 MB).

## 9. Verification
1. **Simulated agent** (`scripts/dev/sim/`): a dependency-free Node server that serves the page and speaks the agent's WebSocket protocol from scenario files, records every action the page sends and models the launcher rule of §7.1. Never touches Windows.
2. **Headless page tests** (`scripts/dev/page-test.mjs`): Edge headless with its own temporary profile, driven over the DevTools protocol at both iPad sizes with touch events. Tests are sequences: minimise then restore, a track change during an art load, rows arriving while a list is touched, a player touch that must send no PC action. Blink is not the iPad's WebKit, so looks and timing are judged on the device.
3. **Agent logic tests** (`tests/logic`): the pure decisions (launcher rule, session matching, allowance ask policy, battery matching) live in `src/agent/Logic.cs` and are tested without touching Windows.
4. **Real-PC GUI suites** run only with `--owner-ok`, the explicit agreement of the person using the PC, because their input and the suite's injected input cannot be told apart reliably. During a run the gate in `scripts/dev/gui-gate.mjs` stops the suite on a lock, rest, or any input that is not the suite's own, then closes only the windows the suite created.
5. **iPad runs** (state pictures, the layout probe, the motion probe) change only the iPad, for about a minute.

## 10. What an independent critique changed
The direction was checked against a critique written without seeing it. Where both agreed (keep the three destinations; microphone out of the deck except when live; output name inside the volume capsule; the player never moves the PC; AppUserModelID icons; headless simulation plus gated GUI tests; opacity and transform motion only), that was taken as confirmation. Adopted from it:
- "In front" = foreground and not minimised (§7.1).
- Icons on one STA thread with a warmed disk cache; the launcher retries a failed icon instead of falling back to a letter for good (§7.2).
- The allowance is also spent outside Claude Code, so a Claude window or claude.ai tab in front counts as activity (§7.4).
- Desk headings use the desktop names Windows stores.
- Less noise: the iPad battery shows only at 20 % or less; "needs you" is encoded once; playlist rows drop the owner's own name.
- Progress bars move by `scaleX` on a promoted layer, not by width every second.
- A touch does what its object shows, and its result is visible within 300 ms.

Rejected: a now-playing strip in the deck (Home's player already does this, and the deck would grow a row); hiding the colour strips behind "More"; blanking the backlight at rest (a dark screen cannot be woken by touch on this device); a 2 × 2 desktop grid (window titles need the width).
