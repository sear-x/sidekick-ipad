# Sidekick (Edge extension)

Connects Edge to the Sidekick agent on this PC. It talks only to `127.0.0.1:5757`.

**ChatGPT** (`chatgpt.com` tabs): tells Sidekick when an answer is being generated and when it finished, so the iPad can show a working line and, if you were elsewhere, a card. Two independent signals: the answer's network stream (a `POST /backend-api/…/conversation` request, seen with `webRequest`: its path, method and timing only, never its body or headers), and the page's own controls (a stop button, a busy marker). When you touch that answer's card on the iPad, it brings that exact tab to the front. It sends the tab's title and yes/no values, plus which signal it saw and the names of the composer's controls, so a change in ChatGPT shows in the agent's log. Nothing from the conversation.

**YouTube Music** (`music.youtube.com`, including the installed app window): lets you choose what to play from the iPad. A script inside the page reads your own picks (the home page's shelves), your library playlists, a playlist's songs and the queue (titles, subtitles, art addresses) using the page's own session, and plays what you choose through the app's own navigation (no reload, nothing interrupted). It also tells Sidekick which song is playing and where its art is, so the iPad can show it sharply. It remembers which tab is YouTube Music for as long as Edge runs (session storage), so Edge stopping and restarting the extension's background worker loses nothing. No cookie, token or credential leaves the page.

**Is it working?** The icon (pin it from the puzzle-piece menu) shows **on** when its last ChatGPT report reached the agent and **!** when it did not. On the PC: `http://127.0.0.1:5757/debug/agents` (ChatGPT) and `/debug/music` (YouTube Music); the agent's log has `CHATGPT` and `MUSIC` lines.

**Install (once, in the Edge profile you use ChatGPT and YouTube Music in: your main one).**
1. `edge://extensions`, turn on **Developer mode**.
2. **Load unpacked** → this folder (`extension/` in your clone).
3. Reload ChatGPT tabs and YouTube Music.

**After any change to these files:** press **Reload** on the extension in `edge://extensions`, then reload ChatGPT and YouTube Music. Edge keeps running the old copy until then.

**Only this extension is trusted.** The agent accepts it by its id (`config/extension.json`). Loading it from another folder changes the id; add the new id there.

**Remove.** `edge://extensions` → Sidekick → Remove.
