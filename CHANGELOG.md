# AI Hub update log

Every update, newest first. AI Hub shows this list under "What's new" (sidebar), and opens it by itself after an
update. Format: `## <version> · <date> · <title>`, then `### New`, `### Changed` and `### Fixed` with one `- ` line
per item. Add the entry in the same commit as the change.

## 9 · 2026-12-31 · A new agent for each new task

### Changed
- A task given from the Tasks panel or the phone starts a brand new agent instead of going to the chat's main
  agent. It starts with a small memory instead of the main agent's long history, on the same model and effort as the
  main agent, and can ask the main agent for context. When the chat is at its agent limit, the main agent takes it.
- Agents hand any new, separate task to a fresh helper with a complete brief and a model that does the job well,
  and keep only follow-ups on their own work. Running agents get this rule once.
- A message you send to an agent still continues that agent, so follow-ups keep its memory.

### New
- Local API: `task {chat, text}` gives a task to a chat.

## 8 · 2026-12-31 · Agents compact more often

### Changed
- Claude agents compact their memory at 130k tokens and GPT agents at 100k, instead of 160k, so each step sends
  less. A setting still at an old default moves once; a value you chose yourself is kept.

### Fixed
- "Autocompact is thrashing": when an agent's memory fills up again right after each compaction, the hub raises
  that agent's limit by 80k and restarts it to carry on, instead of stopping with an error.

## 7 · 2026-12-31 · Update log and messages to several agents

### New
- Update log: "What's new" in the sidebar lists the new things and fixes of every update. It opens by itself after
  an update, and the update banner shows what the next update brings before you install it.
- A mention that opens a sentence or a clause addresses that agent too: `@Researcher send your notes to the
  designer, @Designer pick an idea` now goes to both agents. Each one is told who else got the message.

### Changed
- The message limit between two agents is 30 per prompt by default (was 12). Your own saved setting is kept.

### Fixed
- `@A ..., @B ...`: the second agent did not get the message (it was only named as a reference).

## 6 · 2026-12-31 · Token counts, smaller agent memory, skills, task lists

### New
- Tokens used by each chat and each agent, with the full breakdown (input, cache, output, cost) and the memory an
  agent sends with each step. Older runs are counted from their logs.
- Agents compact their memory at 160k tokens (Claude and GPT) and keep at most 12,000 characters of a command's
  output. Both limits are in Settings.
- Skills: agents save what they work out as project skills (`.claude/skills`) and read them back later
  (`skill_list`, `skill_read`, `skill_save`).
- A task list for each chat: a message that asks for work becomes a task; agents add sub tasks and live progress.
  Also on the phone.
- Plan usage bar (5 hour and weekly limits of Claude and ChatGPT).
- Running agents get the new hub rules once, on their next message.

### Changed
- The message limit between two agents counts per prompt: each message of yours starts it again.
- `list_agents` shows only the agents at work, the parent and the helpers (`all=true` lists every one).

### Fixed
- GPT token counts were far too high (Codex reports running totals).

## 5 · 2026-12-30 · Phone, notifications, messages only

### New
- Phone companion through your own relay server: pair with a 6 digit code, then read and answer chats live.
- Notifications: a bell with the messages for you; a click jumps to the message.
- "Messages only" hides tool, status and spawn lines (desktop and phone).
- Check for updates, with a progress window, then a restart into the new build.

### Changed
- `@all` goes only to the agents at work (running, queued, starting or paused).

## 4 · 2026-12-30 · Pause, updates that keep agents running, media viewer

### New
- Pause and Resume every agent of a project; a pause survives a restart.
- Updating or restarting AI Hub no longer stops agents.
- Full window image viewer (zoom, pan) and a video and audio player.
- Agent chips: show all, only working ones, or hide them.
- Send now: start your message at once, even when the agent is busy or queued.
- Background Blender tools run in parallel, one per file, with file claims.

### Fixed
- More agents could run than the limit allowed.
- Background Blender hung on Windows; Blender is found without PATH.
- The updater could not find the source folder from the single file app.

## 3 · 2026-12-29 · Windows, macOS and Linux

### New
- AI Hub runs on Windows, macOS and Linux (Avalonia on .NET 10), with build and update scripts for each.

## 2 · 2026-12-29 · Fast chats, cancel unread messages

### New
- A message an agent has not read yet can be cancelled.

### Changed
- Long chats and big file previews load much faster.

## 1 · 2026-12-29 · First version

### New
- Claude and GPT agents working together in projects and chats, with messages, helpers, shared Studio and
  Blender control, and self-update from git.
