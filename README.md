# AI Announce

[![build](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/actions/workflows/build.yml/badge.svg)](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

Always-on-top Windows overlay listing every running Claude Code, Codex and agy (Antigravity CLI) session: what each one is doing, which agents and shells it has going, and a ✋ when one needs you. It shows on every virtual desktop. CPU, RAM and GPU memory sit in the header. An optional [Android app](#phone-app) does the same from your phone.

Windows 10/11 only. Unofficial; not affiliated with Anthropic, OpenAI or Google. It watches the CLIs you already run (`claude`, `codex`, `agy`), so install and sign in to those yourself.

**[Download the installer](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/releases/latest/download/AIAnnounce-win-x64.msi)** and run it. No admin needed. Other options are under [Install](#install).

![AI Announce with a demo set of sessions](docs/overlay.png)

## Install

1. Download **[AIAnnounce-win-x64.msi](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/releases/latest/download/AIAnnounce-win-x64.msi)** from the [latest release](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/releases/latest).
2. Run it. It installs for your Windows account only, with no admin prompt, adds AI Announce to the Start menu, and starts the overlay.
3. If Windows says it protected your PC, click **More info → Run anyway**. The installer isn't code-signed yet.

A newer MSI upgrades it in place. Uninstall from Settings → Apps.

Rather not install? The latest release also has:

- [`AIAnnounce-win-x64-self-contained.zip`](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/releases/latest/download/AIAnnounce-win-x64-self-contained.zip): the same program as a portable exe. No .NET install needed.
- [`AIAnnounce-win-x64-framework-dependent.zip`](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/releases/latest/download/AIAnnounce-win-x64-framework-dependent.zip): much smaller, needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) or newer.

Unzip somewhere permanent before pinning it or turning on Start with Windows: both point at the exe where it sits. [`SHA256SUMS.txt`](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/releases/latest/download/SHA256SUMS.txt) lists checksums for all three files.

## Privacy

- Session monitoring reads files the CLIs already write on your machine. Nothing about your sessions leaves it.
- **Plan usage** reads each CLI's saved login and asks that provider for your quota numbers: `api.anthropic.com` for Claude, `chatgpt.com` for Codex, `daily-cloudcode-pa.googleapis.com` for Gemini through agy. Each token goes to its own provider only and is never refreshed, logged or saved by this app. Switch **Plan usage** off in the `⋯` menu and none of that happens.
- **Phone access** is off until you turn it on. Then the PC listens for paired phones on one port (47861 by default), over TLS. Only your local network and Tailscale can connect unless you also turn on [internet access](#from-anywhere). See [Phone app](#phone-app).
- There's no telemetry and no other network traffic. The one exception is **Look up my public IP** in the internet access window, which asks `api.ipify.org` for your public address, and only when you click it.
- Pause and Play type a short prompt into each session (see below). That's a real turn, so it uses tokens. Nothing else in the app does.

## What it shows

- **Sessions.** One row per live `claude.exe`, Codex TUI and `agy`: name, project, state (`working`, `idle`, `needs you`, `asked`, `paused`), time in that state. Each row has its provider icon and a small activity dot. agy sessions use the Gemini sparkle, reflecting their Gemini-only use. Sessions waiting on you sort to the top.
- **Agents.** Each running subagent with its type, description, and the tool it's on right now.
- **Shells.** Foreground Bash/PowerShell commands, background shells (`run_in_background`, or a command auto-backgrounded after its timeout), long-running watcher loops.
- **✋ Needs you.** Amber row, pulsing hand, and a toast when a session is blocked on you: permission prompt (shows the command or file), `AskUserQuestion` (shows the question), plan approval, MCP input. Also when Claude ended its last reply with a question.
- **✔ Finished.** A toast when a working session settles idle, so you know its turn is done: "✔ Docs site finished", with how long it worked. Click it to jump to that terminal. The toast is silent by default; turn on **Play a sound** under **When a session finishes** for a short two-note chime that's distinct from the needs-you sound. Brief wake-ups don't count, a turn that ends on a question gets the needs-you alert instead, and sessions you paused or stopped from the overlay aren't announced.
- **CPU, RAM, VRAM.** A strip under the title: whole-machine CPU load, RAM used/total, and used/total VRAM for the first NVIDIA GPU (via NVML), each with a bar that turns amber past 70% and red past 90%. Hover the header for exact MiB and GPU load %. No NVIDIA GPU, no VRAM cell.
- **Plan usage.** Separate Claude, Codex, and Gemini (agy) rows show session and weekly quotas **used**, with reset countdowns. agy usage comes exclusively from Gemini model quotas; Claude/GPT, non-Gemini, and shared account totals are excluded. Claude's row adds a model-specific weekly limit, such as Fable's, when your plan has one: Session, Week and Fable wk side by side on 5-hour plans, Week and Fable wk on plans without a 5-hour window. Bars turn yellow at 70% and red at 90%. Hover for the source, freshness, exact reset times, and any further model limits; click to refresh. A dash means the window is not reported or its data is unavailable. Weekly-only Codex plans do not invent a session limit. Passed resets are marked until fresh data arrives.
- **Taskbar button.** A pinnable, provider-neutral network icon, also used in the tray and header. Its progress bar is the usage limit closest to running out, it gets a ✋ badge while a session needs you, and hovering it shows the overlay as the thumbnail. Clicking it shows or hides the overlay.

- **Update tag and ↻ restart.** Sessions running an older Claude Code build than the newest one installed get a blue `update` tag. When such a session is idle and was started from a shell (pwsh, Windows PowerShell, cmd, bash), a ↻ button sits on the right of its row. It exits Claude and types `claude --resume <session id>` into that same shell. The conversation picks up where it was, on the new build, in the same tab; your other launch flags are kept. Right-click any idle session for **Restart session**, or use **Restart idle sessions on old builds** in the `⋯` menu to cycle them all (staggered 1.5 s apart).
- **Pause / Play.** Pause interrupts currently working sessions (including sessions with active agents), sends an instruction to stop and wait (a short prompt, so it costs a turn), then turns into Play. While AI Announce runs, it interrupts tracked sessions that start working again. Play continues only the sessions this button paused; previously idle sessions stay idle. The paused list survives an overlay restart. Pending approvals are never answered automatically: resolve one in its terminal and click Play again. Unreachable sessions stay in the list for retry. Also available in the overlay and tray menus.
- **⛔ Pause at usage limit.** Pick a percentage for any limit a provider reports (Claude's Session, Week or Fable wk, Codex's windows, Gemini's) under **Pause at usage limit** in the `⋯` menu. When that limit reaches it, every working session of that provider is paused the same way the Pause button does it, you get a toast and the Windows stop sound, and the overlay turns red with a banner naming the limit. Switch accounts, then press **▶ Play** to resume them all; Play also refreshes usage so the new account's numbers come in. The red stays until the limit reads below your setting again, or until you click the banner. It fires once per crossing: pressing Play on the same full account doesn't get you paused again, and neither does restarting the overlay. Claude's usage is checked every 3 minutes, so leave yourself some margin below 100%.
- **■ Emergency stop.** The red square in the header appears while anything is working. Click it, then click **Stop N?** within 3 seconds. Every working session gets Esc, exactly as if you'd pressed it in that terminal. Sessions with background agents also get `ctrl+x ctrl+k` twice (Claude's stop-all-agents keys), and any stopped session that wakes up again in the next 10 seconds gets one more Esc. Also in the `⋯` and tray menus.

Click a session to jump to it. The overlay finds the exact Windows Terminal window hosting that session and selects its tab.

### How restart and stop type into a session

Keys go straight into the session's console input buffer (`AttachConsole` + `WriteConsoleInput`). That's the same thing as typing in that terminal, without focusing or even seeing it. Checked against a live 2.1.316 session:

- Esc stops a running turn within about a second. An interrupted prompt goes back into the input box, same as by hand.
- Exit is `ctrl+c` (empties a half-typed draft), then `/exit`, then Enter. `ctrl+l` is wired to clear-screen rather than clear-input, and `ctrl+d` didn't exit.
- The stop-agents chord is only sent when a session actually has agents running. With none running it "disarms artifact auto-replies", and that notice arrives as a message that starts a fresh turn.
- A restart is skipped if the session stopped being idle between your click and the keys, and abandoned if Claude hasn't exited 20 seconds later.

Background shells (`run_in_background` commands, dev servers, watchers) keep running through an emergency stop, as they would if you pressed Esc yourself.

Pause is cooperative: it interrupts the turn and asks the agent to stop its agents and wait. Claude also receives its stop-all-agents shortcut when agents are present. Play continues the existing conversation; it does not relaunch the CLI or restore an agent process. Independent background shells are not suspended by Windows and can continue until their owning agent stops them. While the overlay is closed, it cannot re-interrupt a session that wakes itself up. Paused targets are stored in `%LOCALAPPDATA%\AIAnnounce\paused-sessions.json`; creation time and conversation ID prevent typing into a replacement process or a different conversation.

### Codex and agy

Both get the same rows, ✋ alerts, toasts and click-to-jump as Claude sessions. Restart (↻) and the `update` tag stay Claude-only. The emergency stop sends them Esc, which interrupts a turn in both, and skips Claude's stop-agents chord.

- **Codex.** Each terminal `codex` is a row. `codex exec` runs aren't: they're other agents calling Codex, and they already show as a shell under the session that ran them. Running commands show as shell rows. ✋ covers command, edit, permission and network approvals plus questions Codex asks with its question tool, and `asked` works off the reply a turn ended on.
- **agy.** Each interactive `agy` is a row (`agy --print` runs are skipped, same reason). Subagents it starts show as agent rows while they work. ✋ covers tool approvals, `ask_question`, and a subagent stuck waiting on you.

agy leaves its shell's title on the tab, so there's no tab name to match. Clicking an agy row retitles that console for a moment, selects the tab showing the new title, and puts the old title back. A renamed tab ignores console titles, so then only the window comes forward.

### Pinning it

Windows doesn't let apps pin themselves; the old pin verb is gone and the modern API is restricted to apps Microsoft whitelists. Pinning takes one click from you: with the app running, right-click its AI Announce button on the taskbar and pick **Pin to taskbar**. After that the pin starts the app if it isn't running and toggles the overlay if it is.

## How it knows

Session monitoring reads files the CLIs already write. Gemini quotas can also use agy's optional, documented status-line feed:

| What | Source |
|---|---|
| live sessions; busy / idle / waiting and why | `~/.claude/sessions/<pid>.json` (Claude rewrites `status` and `waitingFor` on every change) |
| question text, permission target, agent launches, background tasks, AI tab title | tail of `~/.claude/projects/<project>/<session>.jsonl` |
| agent progress | `<session>/subagents/agent-*.meta.json` and `agent-*.jsonl` |
| shells | `bash.exe` / `pwsh` children of each `claude.exe` (Claude's tool shells carry a recognizable command line) |
| Claude plan usage | `GET https://api.anthropic.com/api/oauth/usage` every 3 minutes, falling back to `cachedUsageUtilization` in `~/.claude.json` |
| Claude Session and Week, with the status-line feed on | the `rate_limits` object Claude Code passes to its status-line command, saved by `AIAnnounce.exe --claude-statusline`; the endpoint is then asked every 15 minutes, for model limits like Fable's |
| Codex plan usage | Authenticated Codex account usage, falling back to the latest `token_count.rate_limits` in local rollouts, checked every 15 seconds |
| Gemini plan usage through agy | Optional agy status-line quota feed, or a read-only OAuth request to `https://daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary`; only Gemini buckets/groups are displayed |
| Codex sessions | `codex.exe` processes that aren't a subcommand like `exec` or `app-server` |
| which Codex thread a terminal shows | its console title, `<thread name> \| <project>`, matched against `~/.codex/session_index.jsonl` (`codex resume <id>` and the rollout opened at startup cover a thread with no name yet) |
| Codex turns, commands, questions, last reply | `~/.codex/sessions/YYYY/MM/DD/rollout-*-<thread id>.jsonl`, followed from the start |
| Codex approvals | the bottom of the TUI's screen, read only once an open turn has written nothing for a few seconds: approvals never reach the rollout |
| agy sessions | `agy.exe` processes without `--print` |
| which conversation an agy shows | `~/.gemini/antigravity-cli/log/cli-<start time>.log`: its first line names the pid, later lines each conversation it opens |
| agy steps, approvals, questions, subagents | `~/.gemini/antigravity-cli/conversations/<id>.db`, read-only through the SQLite that ships with Windows (`winsqlite3.dll`); each step has a status: running, waiting on you, done |
| agy titles | `~/.gemini/antigravity-cli/annotations/<id>.pbtxt` |

Liveness is checked against the process creation time Claude records, so a recycled PID never shows up as a session. Codex and agy rows are their processes, checked the same way.

Codex runs its agent in a shared `app-server` daemon on newer builds, so commands are children of the daemon, not of the terminal. That's why Codex shells come from the rollout, not from the process tree.

Plan usage needs your Claude login, so the app reads the OAuth access token from `~/.claude/.credentials.json`. It's sent to `api.anthropic.com` and nowhere else, never written to the log, and never refreshed by this app: refreshing rotates the token underneath your running Claude sessions. If the token has expired, the overlay shows Claude Code's cached numbers until one of your sessions refreshes it.

Codex and agy also own their authentication: this app never refreshes or rotates their tokens. Codex tokens go only to `chatgpt.com`; agy tokens go only to `daily-cloudcode-pa.googleapis.com`, the host used by Antigravity CLI (the plain `cloudcode-pa.googleapis.com` route can return HTTP 403 for these requests). Network refreshes run every three minutes. One unavailable provider does not hide the others. agy credentials must be accessible to the Windows user running the overlay; a restricted or different logon session can show unavailable data.

These are internal formats of all three CLIs, and an update can change them. Checked against Claude Code 2.1.316, Codex 0.166.0 and agy 1.4.12. `--dump` prints exactly what the app parses, so start there if something looks off.

## Using it

Launching it again while it runs just brings the overlay back if it was hidden.

- The **–** button at the top right hides the overlay. The tray icon or the taskbar button brings it back.
- Drag anywhere to move; it snaps to screen edges. Double-click the header to collapse it to one line.
- Right-click, or the `⋯` button: hide idle sessions, notifications and sounds (separately for **When a session needs you** and **When a session finishes**), opacity, taskbar button, start with Windows, plan usage, pause at usage limit, Claude usage from status line, refresh usage, reset position. Turning a sound on plays it once.
- Right-click a session: go to terminal, open in chat window, open folder, copy session ID, dismiss its ✋, restart it, close it.
- Tray icon: left-click toggles the overlay. The menu lists sessions that need you.

Settings and a small log live in `%LOCALAPPDATA%\AIAnnounce`. Uninstalling leaves that folder in place; delete it to drop your settings too. Uninstall does remove the Start with Windows entry and puts back agy's previous status line if you connected Gemini usage, as long as both point at the copy being removed.

For unavailable quotas, open **Usage details...** from the overlay or tray menu, click **Refresh**, then **Copy details**. The report distinguishes Windows credential errors, missing or expired agy tokens, network failures, HTTP errors and unrecognized Gemini quota responses. It contains quota data and diagnostic messages, never tokens or server response bodies. The running overlay also saves it to `%LOCALAPPDATA%\AIAnnounce\usage-status.txt`.

If Google's direct quota endpoint rejects the app, click **Connect Gemini usage** in Usage details. This configures agy's [documented status-line command](https://antigravity.google/docs/cli/statusline), preserving its built-in display with `stack_with_default`. To activate it immediately in an existing agy session, paste the displayed `/statusline ...` command into agy, then run `/usage`. Reopening agy also loads the setting. The helper receives agy's quota data and saves only parsed Gemini limits in `%LOCALAPPDATA%\AIAnnounce\gemini-usage.json`. The overlay reads this every 15 seconds without credential access or additional Google requests. Data older than three minutes is labeled cached. Other model quotas, account details and conversation metadata are discarded. Existing custom status-line commands are left unchanged, and settings are backed up to `settings.json.before-aiannounce` before connection. Use `/statusline delete` in agy to disconnect. A separate status file records only when the helper ran, a result code and the quota bucket count, so diagnostics can distinguish an unstarted command from missing quota data.

Claude rate limits are reported as HTTP 429, with the next retry time. The back-off belongs to the login that got the 429: after `/login` to another account the overlay notices within about 15 seconds and asks for the new account's numbers right away, and the old account's numbers are dropped rather than shown as the new one's. Last known limits and retry timing are saved locally so restarting the overlay preserves cached usage and respects the cooldown.

Claude's usage endpoint rate-limits hard and can ask for an hour's wait. **Claude usage from status line** in the `⋯` menu avoids it for Session and Week: it sets `statusLine` in `~/.claude/settings.json` to `"<path to AIAnnounce.exe>" --claude-statusline`. Claude Code then runs that on every status-line update and hands it the same 5-hour and weekly percentages it got from its last reply's headers. That makes no extra request, so it can't be rate-limited. The helper saves only those two windows and prints them as each session's status line, e.g. `Session 42% · Week 12%`. Model limits such as Fable wk aren't in that data, so they still come from the endpoint. If you already have your own status line, it's left alone and the feed isn't connected. Your settings are backed up to `settings.json.before-aiannounce` the first time, and turning the feed off (or uninstalling) puts the previous status line back.

`AIAnnounce.exe --usage` attaches to the calling console when needed, or opens the usage details window if no console is available. `AIAnnounce.exe --usage-report report.txt` also writes the report to the named file. When scripting in PowerShell, pipe `--usage` to `Out-Host` to wait for the GUI executable's output.

Overlay and tray dropdowns, including nested menus such as Opacity, keep themselves above other topmost windows while open.

Diagnostics print to the console you run them from, or to a pipe:

```
AIAnnounce.exe --dump                  parsed sessions, agents, shells, GPU
AIAnnounce.exe --usage                 all providers' quotas and availability (no credentials)
AIAnnounce.exe --tabs                  Windows Terminal tabs as UI Automation sees them
AIAnnounce.exe --focus <pid>           jump to that session's tab
AIAnnounce.exe --render out.png [--demo] [--paused]   paint the overlay to a PNG
AIAnnounce.exe --write-icon assets/AIAnnounce.ico     rebuild the neutral application icon
AIAnnounce.exe --stop <pid>            emergency-stop one session
AIAnnounce.exe --restart <pid>         exit and resume one idle session
AIAnnounce.exe --screen <pid>          print what that session's console shows, its title, and any Codex approval prompt on it (read-only)
AIAnnounce.exe --type <pid> "text{enter}{esc}{ctrl+c}{pause:300}"   raw key injection
AIAnnounce.exe --bench                 time one poll and one process snapshot
```

A poll costs ~2 ms. The expensive part is the process snapshot (~17 ms with ~900 processes), so new shells are picked up every 2 s while a session is busy and every 6 s otherwise. In practice the overlay sits around 2% of one core and ~60 MB private memory.

## Chat window

**Chat window** in the overlay or tray menu (or `AIAnnounce.exe --chat`) opens the phone app's conversation view on the PC, with every live session as a tab, like Windows Terminal's.

- Claude's replies render their Markdown: headings, lists, code, quotes and real tables.
- Tool calls and their output fold into one line, such as "3 steps · Bash, Read". Click to open it.
- Pictures and videos a session makes or names show inline. Click one for a full-window viewer, then use ← → to step through, the wheel to zoom and drag to pan.
- When a session asks you something, the question card sits above the message box with its options and pictures. Pick one and click Send, or double-click it. The terminal's own screen and keys are one click away.
- The message box types into the session's terminal. While Claude works, what you send waits in its queue for the end of the turn.
- **Terminal** jumps to the session's Windows Terminal tab. **Stop**, **Restart** and **Close** do what they do on the phone. Ctrl+Tab and Ctrl+1–9 switch tabs.

### Model presets

A preset is a name and the slash commands it types. The defaults are **Fable** (`/model fable`, `/effort high`) and **Opus** (`/model opus`, `/effort max`). Each Claude session shows its model and effort, with a button per preset: in the chat window's header, above the message box on the phone, and under **Model** on a session's right-click menu. A click types that preset's commands into the session, in order. It only works while the session is idle, so it never interrupts a turn. The button whose `/model` (and `/effort`, once the session has run one) matches the session is lit.

Change them in **Model presets…** in the overlay's menu, one per line:

```
Fable: /model fable; /effort high
Opus: /model opus; /effort max
Quick: /model sonnet; /effort low
```

They're kept in `settings.json` on the PC. The phone only sends a preset's name, so it can't type commands of its own. Claude Code saves `/model`, and some `/effort` levels, as your default for new sessions, exactly as it does when you type them yourself.

The sessions keep running in Windows Terminal; the window is another view of them, and closing it changes nothing. It uses the WebView2 runtime that comes with Windows 11 (on Windows 10, install it from microsoft.com/edge/webview2). The page is built into the exe, loads nothing from the internet and never treats a reply as HTML. Links in replies open in your browser. It works whether or not phone access is on.

## Phone app

An Android app in [`android/`](android/) runs the overlay from your phone. It shows the same sessions, usage and alerts, and it can answer them.

- **Alerts.** A notification when a session needs you, finishes, or hits a usage limit you set a pause for. Permission prompts get **Allow** and **Deny** buttons, and questions get **Reply**. The phone must be unlocked to use either.
- **Chat.** Every session's conversation, paged back to the start. Images and videos the chat mentions or returns open full screen, streamed from the PC.
- **Controls.** Answer keys (numbers, y/n, arrows, Tab, Enter, Esc), a message box, Stop, Restart, Pause/Play, Stop all, pause-at percentages, Refresh usage, and the desktop alert switches.
- **Claude logins.** While phone access is on, every Claude login you sign in to on the PC (`claude /login`) is kept, encrypted. Switch between them from the phone, then restart idle Claude sessions so they pick the new one up. Each session resumes its conversation.
- **Sound.** Snooze everything for an hour, 8 hours or until you turn it back on. Go silent. Turn each kind of alert on or off, pick its sound, and choose whether it vibrates.
- **Widget.** Who needs you, how many sessions are working, your tightest limits, and a Pause/Play button.

### Set it up

Get **[AIAnnounce-android.apk](https://github.com/C-Squared-Solutions-LLC/AIAnnounce/releases/latest/download/AIAnnounce-android.apk)** from the latest release onto the phone and open it (Android 10 or newer). Android asks you to allow your browser or Files app to install apps; the app isn't on Google Play.

1. On the PC, right-click the overlay → **Phone access → Allow phone access**. Windows asks once whether AI Announce may accept connections. Allow it on private networks.
2. **Phone access → Pair a phone…** shows a QR code, good for 10 minutes.
3. Install the APK on the phone, open it and scan the code. **Copy pairing link** on the PC works too: paste it into the app instead.

**Several PCs.** Pair each one: on the phone, **Settings → Pair another PC**, then scan that PC's code. Every PC keeps its own link and they stay connected together, so alerts come from all of them and each opens on its own PC. Home shows a chip per PC, with how many of its sessions need you; tap one to switch. **Unpair from <PC>** in Settings removes just that one.

### From anywhere

Two ways, and you can use both:

- **Tailscale** (no router changes, works without a static IP): install [Tailscale](https://tailscale.com) on the PC and the phone and sign both in to the same account. The QR code lists the PC's Tailscale address first, so the phone reaches it over the tailnet on cellular or someone else's Wi-Fi.
- **Port forwarding** (your own firewall, no third party): **Phone access → Internet access (port forwarding)…**. Forward TCP 47861 on the router to the PC's LAN address, port 47861, enter the public address (a dynamic DNS name, or your IP if it's static), and turn it on. Pair, or pair again, while the phone is at home. Its pairing code then includes the public address, and the phone falls back to it when the LAN and Tailscale addresses don't answer.

  Two PCs behind one router can't forward the same port. Give each its own in the **Port** field of that window (say 47861 and 47862) and forward each port to its PC. Saving moves phone access to the new port at once. Phones paired before the change pair again, which replaces that PC's entry on the phone.

With port forwarding on, the port is reachable from the internet, so the PC holds it to a few rules:

- Pairing never works from the internet. It only works from the local network or Tailscale, so a token can't be obtained from outside.
- While internet access is off, connections from outside your network and tailnet are dropped before TLS starts, even if the router forwards the port.
- One address can hold at most 8 connections, so a slow or hostile client can't lock the phone out.
- Ten bad tokens from one address in ten minutes block it for ten minutes. A flood of addresses can't wipe out a running block.

### Security

- The PC makes its own certificate, an ECDSA P-256 key kept in your Windows certificate store. The QR code carries a hash of that key, and the phone trusts nothing else: a different certificate is refused even when a public CA signed it.
- Pairing hands the phone a random 256-bit token, and only on the local network or Tailscale. The PC keeps only its SHA-256, and the phone keeps it encrypted with a key that never leaves the Android Keystore. Ten bad tokens or codes from one address in ten minutes block that address for a while.
- Remove a phone from the PC with **Phone access → Paired phones → Remove**, or from the phone with **Unpair this phone**. Either one revokes its token.
- Saved Claude logins sit in your Windows profile, encrypted with DPAPI. Tokens never go to the phone. The phone only says which saved login to switch to.
- The app asks for your fingerprint or screen lock when it opens and again after a minute away. By default it hides itself from screenshots and the Recents screen.
- What the phone types is logged on the PC as a character count, not the text.

### Build the app

Needs JDK 17 or newer and the Android SDK (Android Studio brings both).

```powershell
cd android
.\gradlew assembleDebug        # -> app\build\outputs\apk\debug\app-debug.apk
.\gradlew assembleRelease      # signed with the key in %USERPROFILE%\.aiannounce\signing, if there is one
```

The release key lives outside the repo: `keystore.properties` and the keystore in `~/.aiannounce/signing/`, or wherever `AIANNOUNCE_SIGNING_DIR` points. CI signs with the `ANDROID_KEYSTORE_*` secrets and attaches `AIAnnounce-android.apk` to a release only when they're set.

## Notes

- Windows holds back toasts while a fullscreen app or Do Not Disturb is active; they land silently in the Notification Center. The overlay still flags the session. Turn on **Play a sound** for an audible cue.
- Tab switching works in Windows Terminal and in Aalixer Terminal Manager (which selects its own tab when asked over its focus pipe). Other hosts (VS Code, conhost) get their window raised.
- `CLAUDE_CONFIG_DIR` is honored; `--claude-dir <path>` overrides it.

## Build from source

Needs the .NET 10 SDK or newer and nothing else; the installer's WiX toolset comes from NuGet.

```powershell
.\build.ps1            # -> dist\AIAnnounce.exe (framework-dependent; close the app first)
.\build.ps1 -Release   # -> artifacts\: the MSI and both zips, as CI builds them
```

A release is cut by pushing a version tag: `git tag v1.2.7 && git push origin v1.2.7`. Tags must be `vX.Y.Z`, the only form an MSI version takes. CI runs the checks, builds, and attaches the MSI and zips to the release.

## Verification

`dotnet run --project tests/AIAnnounce.Tests.csproj -c Release` checks quota parsing, pause/resume, uninstall cleanup and the phone server (pinning, pairing, tokens, chat paging, media, login switching) without sending input to real sessions. `cd android && .\gradlew testDebugUnitTest` checks the app's side of the protocol. CI runs both on every push. `--render --demo` covers provider icons, quotas, alerts, and controls; add `--paused` to preview Play.

`node tests/chat/markdown.test.js` checks the chat window's Markdown parser against the phone's cases. `... -- --remote-demo <folder> <port> --chat <out>` opens the chat window on the made-up PC, clicks through it and saves a screenshot per step to `<out>`.

To try the app without your real sessions, `dotnet run --project tests/AIAnnounce.Tests.csproj -c Release -- --remote-demo <folder>` serves a made-up PC on loopback port 47861 and writes its pairing link to `<folder>\link.txt`. An Android emulator reaches it at 10.0.2.2.

Protocol references: [Codex rate-limit fields](https://learn.chatgpt.com/docs/app-server) and [agy quota/status-line schema](https://antigravity.google/docs/cli/statusline). Authenticated endpoints and local client formats are internal integrations and may change with client updates.

## Trademarks

Claude, Codex, OpenAI, Gemini and Antigravity are trademarks of their owners (Anthropic, OpenAI and Google). They're named here, and their icons appear in the overlay, only to show which tool a session belongs to. None of them endorses this project.

## License

[MIT](LICENSE)
