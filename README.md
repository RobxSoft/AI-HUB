# AI Hub

A desktop app for Windows and macOS (and Linux) where Claude and ChatGPT agents work side by side. It is built with
Avalonia on .NET 10: `dist\AIHub.exe` on Windows, `dist/AI Hub.app` on a Mac.

![AI Hub: a chat where a Claude agent and its GPT helper build a page, with the task list on the right](docs/screenshots/main.png)

*A chat of the project "Weather page": the Claude agent Lead spawned a GPT helper (Stylist) for the CSS, shared the
result, and kept the chat's task list (right) up to date. The bottom right shows how much of the Claude and GPT plan
limits is used.*

- **Projects -> chats -> agents.** Each project has a folder where its agents work and save results. Each chat
  has its own agents and one combined timeline showing every agent's messages, tool use, inter-agent messages,
  spawns and shared files.
- **No API keys.** Agents run through the CLIs you are already logged in to:
  Claude via `claude -p` (Claude Code), GPT via `codex exec` (Codex CLI with your ChatGPT login).
- **Shared MCP tools.** The hub keeps ONE connection to each MCP server you configure and forwards every agent's
  calls to it (`<server>__<tool>`). A "single writer" switch serializes calls for servers that only accept one
  client or one action at a time (Roblox Studio, Blender, ...).
- **Agents talk to each other and spawn helpers** through the hub's own MCP tools.
- **Images and files:** attach files (button, drag and drop, or paste a screenshot with Ctrl+V / Cmd+V) to a task or message. Agents
  can pass files to each other and show results to you with `share_file`.
- **Image viewer and media player:** click a picture to open it over the whole window: wheel to zoom at the cursor,
  drag to move, double-click (or 0 / 1) for fit / actual size, Left / Right for the other pictures and videos of the
  chat, Esc to close. Videos and sounds play in the same viewer (libvlc, bundled on Windows and macOS; on Linux
  install VLC): play / pause (Space), seek, volume, speed, loop, Shift+Left / Right to jump 5 s.
- **Drag and drop:** dragging files over the window shows where they go ("Drop to attach", the names, the target).
- **Agent chips:** the row above the chat shows only the agents that are working by default; switch to All, or
  Hide the row (remembered).
- **Chat status in the sidebar:** each chat shows "working" (pulsing) while its agents run, "new" when an agent sent
  you something you have not seen, and "done" when its agents finished while you were elsewhere. Opening the chat
  clears it.
- **Live preview:** the "Files and live preview" panel lists the project's files (newest first) and renders
  images, Markdown, text and code, reloading automatically when an agent changes the file.
- **Long chats and big files stay fast.** The chat and large previews are virtualized lists: only what is on screen
  is built. A message over 6 KB shows its start and a "Show the whole message" button. Markdown over 20 KB and
  text over 256 KB are previewed in pieces. Set `AIHUB_PERF=1` to log the time of every chat or preview opening
  (slow ones over 120 ms are always logged).

## Run

Windows: double-click `dist\AIHub.exe`. macOS: open `dist/AI Hub.app` (or drag it to Applications; updates go to
the copy in the AI Hub folder). Linux: run `dist/AIHub`.

Requirements: `claude` (Claude Code) and `codex` (Codex CLI) installed and logged in, and the .NET 10 runtime
(included with the SDK used to build it). On Windows Codex is started through its `codex.js`, so Node.js is needed.
On macOS and Linux AI Hub reads your login shell's PATH at start, so `claude`, `codex` and `node` installed with
Homebrew, npm or the Claude installer (`~/.local/bin`) are found even when the app is opened from Finder.

Type a task in the composer, pick **New Claude agent** or **New GPT agent** in the "To" menu, and press Enter.
To talk to an existing agent, choose it in the same menu or click its chip above the chat. A finished agent is
resumed (same session) with your message.

A message to a busy agent waits in its inbox until the agent reads it (at the end of its current run, or when it
calls `read_inbox`). Until then the message shows **Not read yet · Cancel**: Cancel takes it back, so the agent never
sees it, and the bubble fades with "Cancelled before it was read". Sent to several agents at once, it is taken back
from those that have not read it yet.

## What's new (update log)

"What's new" in the sidebar lists the new things, changes and fixes of every update, from `CHANGELOG.md` (built into
the app). It opens by itself after an update, and the update banner has a "What's new" button that shows what the next
update brings before you install it. Each change adds its entry to `CHANGELOG.md` in the same commit.

## Task list of each chat

<img src="docs/screenshots/tasks-panel.png" width="420" align="right" alt="Tasks tab: a task split into sub tasks and sub sub tasks, each with its owner and progress">

Every chat has its own task list (the **Tasks** tab of the right panel, and the Tasks button on the phone).

- **Giving a task adds it.** A message you send to a chat lands in its list as a task for the agent that gets
  it (short replies like "ok" do not). The **Give this chat a task** box (and the phone) starts a brand new agent for
  the task, on the same model and effort as the chat's main agent, so it begins with a small memory instead of a long
  history; it can ask the main agent for context. When the chat is at its agent limit, the main agent takes it.
- **Agents keep it up to date** with the hub tools `todo_list`, `todo_add` (with a `parent` for sub tasks, sub sub
  tasks and so on), `todo_update` (status todo / doing / done / blocked / skipped, progress, note) and
  `todo_remove`. Main agents split each task before they start, and hand open tasks nobody owns to a fresh
  helper instead of doing them in their own long conversation. A message that was only a question is removed by the agent.
- **Live progress.** The list updates as agents work, on the PC and the phone. A task with sub tasks shows the
  average of theirs. Click a status icon to start, finish or reopen a task; right-click for blocked, skip, add a sub
  task, copy or remove. **Clear finished** removes the finished top-level tasks.

<br clear="right">

## Messages for you, and messages only

<img src="docs/screenshots/notifications.png" width="380" align="right" alt="The bell list: messages agents sent you, newest first">

- **The bell** in the chat header counts the messages for you that you have not read: what agents send to
  "user", and the answers of agents you started, in every chat. Click it for the list; click a message to open its
  chat at that message (it is outlined for a moment). A pop-up shows at the bottom right when one arrives in a chat
  you are not looking at. Read on the PC is read on the phone, and the other way round.
- **Messages only** (chat header) hides the agents' tool steps, status lines and helper starts, and keeps the
  conversation.

<br clear="right">

## Tokens and plan usage

<img src="docs/screenshots/agents-panel.png" width="420" align="right" alt="Agent tab: tokens of the chat and of each agent and helper">

- **Tokens per chat and per agent.** The **Agent** tab shows the tokens the chat used (all its agents and helpers)
  and those of each agent; hover a number for the breakdown: fresh input, read from the prompt cache, written to the
  cache, output, number of runs, and for Claude what the runs would cost at API prices. Selecting an agent shows its
  own breakdown. The counts come from what Claude Code and Codex report at the end of each run, and are kept with
  the chat. Runs from before this counter are counted once from the logs folder.
- Most of an agent's tokens are usually **cache reads**: every tool call sends the whole conversation again, read
  back from the cache at a fraction of the price of fresh input.
- **Fewer tokens.** Agents compact their memory at 130k tokens (Claude) and 100k (GPT) (Claude Code's `CLAUDE_CODE_AUTO_COMPACT_WINDOW`, Codex's
  `model_auto_compact_token_limit`) instead of letting it grow to several hundred thousand, and keep at most 12,000
  characters of a command's output. Both are in Settings. Agents are told to filter output, open images only when
  needed, never poll, and hand separate work to a fresh helper on the smallest model that can do it. The Agent tab
  shows each agent's memory (tokens sent with every step).
- **Skills.** When an agent works out something that will help again, it saves it with `skill_save` as a skill of the
  project (`.claude/skills/<name>/SKILL.md`, the format Claude Code loads by itself). Every agent of the project sees
  the list (`skill_list`, `skill_read` for GPT agents) and only opens a skill when it needs it.
- **Plan usage.** The status bar shows how much of the Claude and GPT limits (5 hours, week) is used, with the reset
  time on hover; yellow from 80 %, red from 95 %. It is read from what the CLIs already report (no extra request),
  updates when an agent of that kind runs, and shows on the phone's home screen too.

![Plan usage in the status bar](docs/screenshots/usage-bar.png)

<br clear="right">

## Pausing a project (turning the computer off)

**Pause project** (in the chat header, or right-click the project in the sidebar) stops every agent of the project
where it is and keeps anything of the project from starting: messages to its agents wait. The pause is saved, so it
holds across a restart of AI Hub or of the computer; the project shows **paused** in the sidebar.
**Resume project** restarts the agents that were working or had messages waiting, on their same session. Each is
told it was paused (and, if its run was cut, to check what it was in the middle of) and gets the messages that came
meanwhile. Closing AI Hub while agents work asks **Pause and quit** (they continue on the next launch, after Resume)
or **Stop and quit**. Control API: `POST /api/<token>/pause {project}` and `/resume {project}` (id or name).

## @mentions and other chats

Type `@` in the message box for a list of agents (this chat first, then every other chat; arrows + Enter or Tab).
- Mentions that **open** the message are the recipients: `@Pip @Pop check the build` goes to both, shown once as
  "You -> Pip, Pop". `@all` = the agents of the chat that are working (or queued or paused); with none of them the message
  is refused. They win over the To button.
- A mention that opens a sentence or a clause addresses that agent too: `@Pip check the build, @Pop fix what Pip finds`
  goes to both, and each is told who else got it.
- Other mentions **inside** the text point an agent out: `@Pip ask @KeepDorm how the beds were made` goes to Pip only,
  with a note naming KeepDorm, its model, status, chat and task, so Pip can `send_message` / `ask` it.
- The To button lists the agents of every chat. Agents can message an agent of another chat by its exact name; the
  message shows in both chats.

## Choosing the model

When you start a new agent, the model button next to the name picks its model (Default = the Settings default or
the CLI's). Claude: Opus 5.6, Fable 5.2, Opus 5.5, Sonnet 5.6, Haiku 5.5. GPT: the models of your ChatGPT plan, read
live from Codex's `~/.codex/models_cache.json`. Agents can pick one too: `spawn_agent(..., model)` (an id, a label or a
short name such as `haiku`), and so can the control API (`start {..., model}`). The model is saved with the agent,
used for every resumed run, and shown on its chip next to the Claude or GPT mark.

## Reasoning effort

The model button also picks the effort (low, medium, high, xhigh, max). GPT agents default to high, because the hub
starts Codex with `--ignore-user-config` (without it Codex fell back to its own default, low). Claude agents default to
Claude Code's own level. Change an existing agent's effort in its panel: it applies from its next run. Agents can set
it with `spawn_agent(..., effort)`, and the control API with `start {effort}` or `effort {name, effort}`.

## Hub tools every agent gets (MCP server "hub")

| tool | what it does |
|---|---|
| `list_agents` | agents in the same chat and their status |
| `send_message(to, text, files?)` | message an agent (or `user`), optionally with file paths |
| `read_inbox` | get and clear pending messages |
| `ask(to, question, files?, timeout_s?)` | send a question and wait for the reply; wakes the target if it is idle |
| `spawn_agent(kind, name, task)` | start a `claude` or `gpt` helper in the same chat |
| `wait_for_agent(name, timeout_s?)` | wait until an agent finishes its run and return its final output |
| `share_file(path, caption?)` | show a file to the user in the chat with a live preview |
| `skill_list`, `skill_read(name)`, `skill_save(name, description, body)` | the project's skills: know-how agents saved |
| `todo_list`, `todo_add(title, parent?)`, `todo_update(id, status?, progress?, note?)`, `todo_remove(id)` | the chat's task list (see "Task list of each chat") |

How messaging works with one-shot CLI runs: a message to a running agent waits in its inbox (it reads it with
`read_inbox`, or the hub resumes it with the message when its run ends). A message to a finished agent resumes
its session right away (`claude --resume <id>` / `codex exec resume <id>`). A spawned helper's final answer is sent
to its parent automatically.

## Taking the hand on Studio / Blender

On a single-writer server one agent at a time has the hand: the first agent to use one of its tools takes it when
nobody holds it; every other agent gets "Not your turn" with the holder's name until the holder calls
`release_control(server, give_to?)`, finishes its run, is stopped, or makes no call for 10 minutes. Agents also
get `control_status` and `take_control(server)`. From outside the hub (a person or another Claude Code session
driving Studio): `POST /api/<token>/control {"server":"Roblox_Studio","hold":true}` (and `hold:false` to free it;
`force:true` overrides an agent). Every change is posted in the chat.

**Parallel files (Blender).** A single-writer server's background tools (names ending in `_for_cli`, or taking a
`blend_file`) do not need the hand: they open their own background Blender on the file they are given, so every
agent can build its own `.blend` at the same time. The hub runs them on up to 4 extra server processes per server
and points them at the newest installed Blender when `BLENDER_PATH` is not set. To share work, agents get
`claim_file(path, note?, shared?)` (others' background calls on that file are refused), `wait_file(path)` (waits
until the file is released), `release_file(path, give_to?, note?)` and `file_status`. Claims end with the run.

## Safety limits (Settings)

- max agents running at once (default 4; extra runs queue)
- max spawn depth (default 2)
- max agents per chat per session (default 12)
- max messages between any two agents (default 30), which stops two AIs from ping-ponging forever. It counts per
  prompt: each message you send starts it again (a checkbox counts it over the whole session instead)
- Stop per agent (agent panel, or right-click its chip) and "Stop all agents". These kill only processes AI Hub
  started, by PID, with their child processes.
- Claude permission mode (default `auto`: Claude Code's safety check lets normal work through, such as running
  node or Blender, and blocks risky commands. `acceptEdits` refuses every shell command that is not read-only;
  settings that still had it were moved to `auto` once. Refused tool calls are listed in red at the end of a run) and the GPT/Codex sandbox (default `workspace-write`, using Codex's unelevated
  sandbox on Windows).

## Configure MCP servers

Settings -> Shared MCP servers -> Add server:

- **stdio**: Command (`node`, `npx`, `uvx`, a full path to a program or a `.js` file), one argument per line,
  optional `KEY=VALUE` environment lines.
- **http**: URL of a streamable-HTTP MCP endpoint (`header:Name=Value` lines add HTTP headers).
- **Single writer**: turn on for Roblox Studio, Blender and anything else that must see one call at a time.

Example for testing: Command `node`, Arguments `<AI Hub folder>\test\echo-mcp.js`.

Data folder: `%APPDATA%\AI-Hub` on Windows, `~/Library/Application Support/AI-Hub` on macOS, `~/.config/AI-Hub` on
Linux. Settings are saved in `settings.json` there (or `settings.json` next to the program, if present). Projects
and chats are in `projects.json` and `chats/`; logs in `logs/<session>/` (one `.log` per agent with the raw CLI
events, plus `hub.log` and `messages.log`).

The agents only see the hub. Your own Claude Code MCP servers are not loaded (`--strict-mcp-config`), and your
`~/.codex/config.toml` is not read (`--ignore-user-config`; the Codex login is still used). Nothing in your
Claude or Codex configuration is modified.

## Your chats on your phone (relay)

Follow and answer your chats from your phone, from anywhere, while the PC is on. AI Hub connects out to a
relay server; the phone opens the same address. Nothing is opened on the PC or the router.

1. In AI Hub, click **Phone** (sidebar), enter the relay address and press **Connect**. It checks the relay,
   then links this AI Hub to it.
2. Press **Link a phone**: a 6-digit code shows for 5 minutes.
3. On the iPhone, open the relay address in Safari, tap Share > **Add to Home Screen**, open **AI Hub** from the
   Home Screen and enter the code. The phone stays linked until it is removed in the Phone window.

<p>
<img src="docs/screenshots/phone-window.png" width="420" alt="The Phone window: relay address, connected, and a 6-digit code to link a phone">
</p>

The phone lists projects and chats with live agent status and the plan usage, shows each chat live (pictures
included), sends messages (to the agent picked in "To", or `@name`), pauses and resumes projects, and has **Send
now** and **Cancel** on messages not read yet. It has the same **Messages only** switch, **Working / All** to see
only the agents at work or all of them (with their tokens), the bell with the messages for you, and each chat's
**Tasks** (add a task or a sub task, start, finish, block or remove one). When AI Hub is closed it shows "PC offline".

<p>
<img src="docs/screenshots/phone-home.png" width="250" alt="Phone: projects, chats and plan usage">
<img src="docs/screenshots/phone-chat.png" width="250" alt="Phone: a chat with its agents and their tokens">
<img src="docs/screenshots/phone-tasks.png" width="250" alt="Phone: the task list of a chat">
</p>

One relay serves many AI Hubs (each friend connects their own AI Hub and links their own phone), and AI Hub
remembers its link with every relay it used, so switching between relays keeps them.

**Running a relay** (`relay/`, Node 18+, no dependencies). On an Ubuntu/Debian server whose domain name points at
it (an OVH VPS name such as `vps-xxxx.vps.ovh.net` works):

```bash
git clone <this repo> && cd AI-HUB/relay
sudo ./install.sh your.domain.example
```

It installs the relay as the `aihub-relay` service on 127.0.0.1:4100 (data in `/var/lib/aihub-relay`), adds an
nginx site for that domain with a free Let's Encrypt certificate, and leaves other nginx sites alone. Run it
again to update. Traffic is HTTPS; the relay stores only hashed keys, never chat content.

## Install

Needs git and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

Windows:

```powershell
winget install Microsoft.DotNet.SDK.10        # or the installer from dotnet.microsoft.com
git clone <repository url> AI-Hub
cd AI-Hub
powershell -ExecutionPolicy Bypass -File build.ps1
.\dist\AIHub.exe
```

macOS:

```bash
brew install --cask dotnet-sdk                # or the installer from dotnet.microsoft.com
git clone <repository url> AI-Hub
cd AI-Hub
bash build.sh
open "dist/AI Hub.app"
```

Linux: the same as macOS with your package manager's `dotnet-sdk-10.0`, then `./dist/AIHub`.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1            # Windows -> dist\AIHub.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -Out C:\somewhere\AIHub.exe
```

```bash
bash build.sh                                                 # macOS -> dist/AIHub and dist/AI Hub.app; Linux -> dist/AIHub
bash build.sh --out /somewhere/AIHub
```

The build scripts use the first `dotnet` that has a .NET 10 SDK (on PATH, or the usual install folders, including a
per-user install in `%LOCALAPPDATA%\Microsoft\dotnet` or `~/.dotnet`). Output is one file next to the scripts, not
tracked by git. To build for another system from this one: `dotnet publish AIHub.csproj -c Release -r osx-arm64`
(or `osx-x64`, `linux-x64`, `win-x64`); a Mac build made on Windows still has to be signed on the Mac, so build
there with `build.sh`.

## Updates

AI Hub updates itself from the git remote of the folder it was built in.

- **On launch** it fetches the remote in the background. When the branch has new commits, an **Update available**
  card appears at the bottom of the sidebar (hover the button to see the changes).
- **Update and restart does not stop the agents.** AI Hub pulls (`git pull --ff-only`) and builds the new version
  into `dist/AIHub.next` while it stays open (`update.ps1 -BuildOnly` / `update.sh --build-only`). If the build
  fails nothing changes. Then it lets go of the running agents, closes, and the script swaps the new build in and
  starts it with the same arguments. Agent CLIs run detached from AI Hub and write to files under
  `run/live` in the data folder, so they keep working through the restart; the new AI Hub takes the same port and
  token, finds them again and reads on where the old one stopped. Queued agents and unread messages are kept too.
  A normal quit still stops the agents (or pauses them: "Pause and quit").
- **By hand:** `powershell -ExecutionPolicy Bypass -File update.ps1` or `bash update.sh` (close AI Hub first);
  `-CheckOnly` / `--check-only` only shows what is waiting.
- **Log:** `update.log` in the data folder. Turn the launch check off in Settings > Updates.
- Local edits to tracked files that clash with the update stop the pull; commit or stash them first.

## Layout

- `AIHub.csproj`: the .NET 10 project (Avalonia 11)
- `src/core/`: everything that is not UI and runs the same on every system
  - `Hub.cs`: agents, messaging, scheduling, CLI runners and output parsing, the hub MCP endpoint
  - `MiniHttp.cs`: a tiny HTTP server on 127.0.0.1 (random port; a random token in the URL)
  - `Downstream.cs`: MCP client for the shared servers (stdio and http), with the single-writer lock
  - `Store.cs`: projects, chats and timelines; `Json.cs`: the JSON reader and writer
  - `Util.cs`: paths, processes and PATH lookup per system; `Updater.cs`: the launch update check
- `src/app/`: the Avalonia UI: `App.axaml` (theme), `MainWindow.cs`, `SettingsWindow.cs`, `Dialogs.cs`,
  `V.cs` (view helpers, vector icons, Markdown), `LazyList.cs` (virtualized list)
- `build.ps1` / `build.sh`: build; `update.ps1` / `update.sh`: pull, rebuild, restart
- `test/echo-mcp.js`: a dummy MCP server (echo, add, counter); `test/shot.ps1`: Windows screenshot helper

For scripting and tests there is a local control API on the same port (token from `runtime.json` in the data
folder): `POST /api/<token>/start {kind,name,task,files?,chat?}`, `/send {to,text,files?}`, `/stop {name?}`, `/cancel {id}` (a user message not read yet),
`GET /api/<token>/state`, `/ui {op, arg}` (ops: focus, chat, scroll (0..1 or end), preview, files, settings,
target, models, compose, submit, update-check). Run with `--settings <file> --data <dir>` to use an isolated test profile.
