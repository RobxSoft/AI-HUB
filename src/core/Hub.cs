using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AIHub
{
    public class OutLine { public string Text; public string Kind; public DateTime Time = DateTime.Now; }

    public class Msg
    {
        public int Id; public string From, To, Text, ChatId; public DateTime Time = DateTime.Now;
        public bool ExpectsReply; public int InReplyTo; public string Note = "";
        public List<string> Files = new List<string>();
    }

    public class Agent
    {
        public string Name, Kind, Parent, Task, SessionId, Status = "queued", LastResult = "", LastError = "";
        public string ChatId, Folder;
        public string Model = "";     // CLI model id; "" = the default from Settings / the CLI
        public string Effort = "";    // GPT reasoning effort; "" = Settings default (high)
        public List<string> PendingImages = new List<string>();
        public int Depth, Runs, Pid;
        public Process Proc;
        public LiveRun Live;           // the current run (detached: it survives an update restart of AI Hub)
        public bool StopRequested, RunHadError;
        public string PrevStatus = "done";   // status before a message queued it (restored if that message is cancelled)
        public bool RunForParent;      // this run serves the parent (first run, or woken by a parent message) => auto-report back
        public readonly List<OutLine> Output = new List<OutLine>();
        public readonly List<Msg> Inbox = new List<Msg>();
        public readonly HashSet<int> DeliveredThisRun = new HashSet<int>();
        public readonly HashSet<string> MessagedThisRun = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public string PendingPrompt;   // first-run prompt; null => build from inbox (resume)
        // pause of its project: ResumePending = Resume restarts it; Interrupted = its run was cut by the pause;
        // ForParent = that run was for its parent (the result still goes back to it); CarryText = unread messages
        // carried over a restart of AI Hub
        public bool ResumePending, Interrupted, ForParent, PauseRequested;
        public List<int> SendNowIds;   // "Send now": the run is being cut so these messages are read first
        public bool StartNow;          // "Send now" on a waiting agent: it starts even when maxConcurrent agents run
        public string CarryText;
        public LogFile Log;
        public DateTime Created = DateTime.Now;
        public TokenCount Tokens;      // tokens of every run (Tokens.cs)
        public bool TokScanned = true; // false = runs of earlier sessions still to be counted from the logs
        public int Brief;              // version of the hub rules this agent was told (Hub.BriefVersion)
        public int CompactExtra;       // tokens added to this agent's Claude compaction limit after it thrashed
        public bool ThrashRetry;       // this run ended with "Autocompact is thrashing": restart it with a higher limit
        public int Context;            // tokens the last model call carried (Claude: from each message's usage)
        public TokenCount CodexLast;   // Codex reports running totals per thread: the last one seen, and its thread
        public string CodexThread;
        public string KindLabel { get { return (Kind == "claude" ? "Claude" : "GPT") + " · " + ModelLabel; } }
        public string ModelLabel { get { return Models.Label(Kind, Model) + " · " + EffortLabel; } }
        public string EffortLabel { get { return Effort != "" ? Effort : (Kind == "gpt" ? "high" : "default effort"); } }
        public bool Active { get { return Status == "running" || Status == "queued"; } }
    }

    class AskWaiter
    {
        public string Asker, Target; public int MsgId;
        public readonly ManualResetEvent Done = new ManualResetEvent(false);
        public string Answer;
    }

    class AgentWaiter
    {
        public string Waiter, Target;
        public readonly ManualResetEvent Done = new ManualResetEvent(false);
    }

    public partial class Hub
    {
        public Settings Cfg;
        public string Token { get; private set; }
        int preferredPort;   // the port of the AI Hub this one replaces, when it left agents running
        public int Port { get { return http == null ? 0 : http.Port; } }
        public readonly string LogDir;
        public LogFile HubLogFile, MsgLogFile;

        public event Action<Agent> AgentChanged;
        public event Action<Agent, OutLine> AgentOutput;
        public event Action<Msg> MessagePosted;
        public event Action<string> HubLog;
        public event Action<string, ChatItem> ChatItemAdded;
        public event Action<string, ChatItem> ChatItemChanged;   // an item changed in place (cancelled message)
        public event Action<List<int>> MessagesRead;              // these message ids left an inbox (delivered to the agent)
        public readonly string SessionTag = Guid.NewGuid().ToString("N").Substring(0, 10);   // message ids are only unique within one launch
        public event Action<string, string> UiCommand;   // local API -> window (focus agent, preview file)
        public void RaiseUi(string op, string arg) { var h = UiCommand; if (h != null) h(op, arg); }
        public Companion Companion;   // phone link through a relay (null until the window starts it)
        public readonly Store Store;

        static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };
        public static bool IsImage(string p) { return ImageExt.Contains((Path.GetExtension(p) ?? "").ToLowerInvariant()); }

        public ChatItem AddItem(string chatId, string type, string agent, string to, string text, IEnumerable<string> files = null, List<int> msgs = null)
        {
            if (chatId == null) return null;
            var it = new ChatItem { type = type, agent = agent, to = to, text = text ?? "" };
            if (msgs != null && msgs.Count > 0) { it.msgs = msgs.ToList(); it.session = SessionTag; }
            if (files != null) it.files.AddRange(files);
            Store.Add(chatId, it);
            var h = ChatItemAdded; if (h != null) h(chatId, it);
            return it;
        }

        public List<Agent> AgentsOf(string chatId) { lock (L) return agents.Where(a => a.ChatId == chatId).ToList(); }

        List<AgentRecord> Snapshot(string chatId)
        {
            lock (L)
                return agents.Where(a => a.ChatId == chatId).Select(a => new AgentRecord
                {
                    name = a.Name, kind = a.Kind, parent = a.Parent, depth = a.Depth, task = a.Task, sessionId = a.SessionId,
                    status = a.Status, runs = a.Runs, lastResult = a.LastResult, model = a.Model, effort = a.Effort,
                    tokens = Tokens.Of(a), tokScanned = a.TokScanned, brief = a.Brief, compactExtra = a.CompactExtra, codexLast = a.CodexLast, codexThread = a.CodexThread,
                    resumePending = a.Status == "paused" && a.ResumePending,
                    interrupted = a.Status == "paused" && a.Interrupted,
                    forParent = a.Status == "paused" && a.ForParent,
                    pendingPrompt = a.Status == "paused" || (Detached && a.Status == "queued") ? a.PendingPrompt : null,
                    carry = CarryOf(a),
                    queuedAtRestart = Detached && a.Status == "queued",
                    livePid = Detached && a.Live != null ? a.Live.Pid : 0,   // only an update restart leaves runs going
                    liveStart = a.Live != null ? a.Live.StartTicks : 0,
                    liveIn = a.Live != null ? a.Live.InPath : null, liveOut = a.Live != null ? a.Live.OutPath : null, liveErr = a.Live != null ? a.Live.ErrPath : null,
                    liveOutPos = a.Live != null ? a.Live.OutPos : 0, liveErrPos = a.Live != null ? a.Live.ErrPos : 0,
                    liveForParent = a.Live != null && a.RunForParent }).ToList();
        }

        readonly List<Agent> reattached = new List<Agent>();   // runs left going by the previous AI Hub (followed from Start)

        Msg CarryMsg(Agent a, string carry)
        {
            var m = new Msg { Id = nextMsgId++, From = "hub", To = a.Name, ChatId = a.ChatId, Files = new List<string>(),
                Text = "Messages for you that came before AI Hub restarted (you had not read them yet):\n\n" + carry };
            messages.Add(m);
            return m;
        }

        void LoadAgents()
        {
            lock (L)
            {
                foreach (var kv in Store.LoadedAgents)
                {
                    var proj = Store.ProjectOfChat(kv.Key);
                    foreach (var r in kv.Value)
                    {
                        if (agents.Any(x => x.Name.Equals(r.name, StringComparison.OrdinalIgnoreCase))) continue;
                        var a = new Agent
                        {
                            Name = r.name, Kind = r.kind, Parent = r.parent ?? "user", Depth = r.depth, Task = r.task ?? "", SessionId = r.sessionId,
                            Runs = r.runs, LastResult = r.lastResult ?? "", Model = r.model ?? "", Effort = r.effort ?? "", ChatId = kv.Key, Folder = proj != null ? proj.folder : Cfg.workDir,
                            Status = (r.status == "running" || r.status == "queued") ? "stopped" : (r.status ?? "done"),
                            Tokens = r.tokens ?? new TokenCount(), TokScanned = r.tokScanned, Brief = r.brief, CompactExtra = r.compactExtra, CodexLast = r.codexLast, CodexThread = r.codexThread
                        };
                        bool projPaused = proj != null && proj.paused;
                        LiveRun live = r.livePid > 0 ? LiveRun.Attach(r.livePid, r.liveStart, r.liveIn, r.liveOut, r.liveErr, r.liveOutPos, r.liveErrPos) : null;
                        if (live != null)
                        {
                            // left running by the AI Hub this one replaces: read on where it stopped
                            a.Status = "running"; a.Live = live; a.Proc = live.Proc; a.Pid = live.Pid; a.RunForParent = r.liveForParent; a.Created = DateTime.Now;
                            a.Log = new LogFile(Path.Combine(LogDir, a.Name + ".log"));
                            agents.Add(a); reattached.Add(a);
                            if (!string.IsNullOrEmpty(r.carry)) a.Inbox.Add(CarryMsg(a, r.carry));
                            continue;
                        }
                        if (r.queuedAtRestart && !projPaused)
                        {
                            a.Status = "queued"; a.PendingPrompt = r.pendingPrompt;
                            if (!string.IsNullOrEmpty(r.carry)) a.Inbox.Add(CarryMsg(a, r.carry));
                            if (a.PendingPrompt != null || a.Inbox.Count > 0) { a.Log = new LogFile(Path.Combine(LogDir, a.Name + ".log")); agents.Add(a); queue.Add(a); continue; }
                            a.Status = "done";
                        }
                        if (a.Status == "paused" && !projPaused) a.Status = "stopped";
                        if (a.Status == "paused")
                        {
                            a.ResumePending = r.resumePending; a.Interrupted = r.interrupted; a.ForParent = r.forParent;
                            a.PendingPrompt = r.pendingPrompt; a.CarryText = r.carry;
                        }
                        else if (projPaused && (r.status == "running" || r.status == "queued"))
                        { a.Status = "paused"; a.ResumePending = true; a.Interrupted = r.status == "running"; }   // AI Hub closed while it worked
                        a.Log = new LogFile(Path.Combine(LogDir, a.Name + ".log"));
                        a.Created = DateTime.MinValue;
                        agents.Add(a);
                    }
                }
            }
            // run files no live run reads any more (a run killed while AI Hub quit leaves them behind)
            try
            {
                var keep = new HashSet<string>(reattached.Where(x => x.Live != null).SelectMany(x => new[] { x.Live.InPath, x.Live.OutPath, x.Live.ErrPath }), StringComparer.OrdinalIgnoreCase);
                var dir = Path.Combine(Util.AppDataDir, "run", "live");
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir)) if (!keep.Contains(Path.GetFullPath(f))) try { File.Delete(f); } catch { }
            }
            catch { }
        }

        /// <summary>Turn a path an agent gives into an absolute path inside its project folder (or as given if absolute).</summary>
        static string ResolvePath(Agent a, string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            p = p.Trim().Trim('"');
            if (!Path.IsPathRooted(p)) p = Path.Combine(a.Folder ?? "", p);
            try { return Path.GetFullPath(p); } catch { return null; }
        }

        static string FilesBlock(IEnumerable<string> files)
        {
            var l = files == null ? new List<string>() : files.ToList();
            if (l.Count == 0) return "";
            return "\n\nAttached files (open them with your file-reading tools):\n" + string.Join("\n", l.Select(f => "- " + f));
        }

        readonly object L = new object();

        // ---------------------------------------------------------------- control of single-writer servers
        // One agent at a time "has the hand" on a single-writer server (Roblox Studio, Blender): the first agent to use
        // it takes it when nobody holds it; every other agent is told who holds it until the holder releases it, hands
        // it over, finishes its run, is stopped, or makes no call for LeaseIdleMinutes. "user" holds it from outside
        // the hub (control API "control"), e.g. while a person or another tool drives Studio.
        class Lease { public string Owner; public DateTime Since; public DateTime LastUse; }
        readonly Dictionary<string, Lease> leases = new Dictionary<string, Lease>(StringComparer.OrdinalIgnoreCase);
        const double LeaseIdleMinutes = 10;

        Downstream FindServer(string name)
        {
            return downstreams.FirstOrDefault(d => string.Equals(d.Cfg.name, name, StringComparison.OrdinalIgnoreCase));
        }

        // The current holder of a server, or null (expired leases are dropped). Call under L.
        Lease LeaseOf(string server)
        {
            Lease l;
            if (!leases.TryGetValue(server, out l)) return null;
            bool idle = l.Owner != "user" && (DateTime.Now - l.LastUse).TotalMinutes >= LeaseIdleMinutes;
            var owner = l.Owner == "user" ? null : Find(l.Owner);
            bool gone = l.Owner != "user" && (owner == null || owner.StopRequested);
            if (idle || gone) { leases.Remove(server); Log("Control of " + server + " freed (" + l.Owner + (idle ? " idle" : " gone") + ")"); return null; }
            return l;
        }

        string LeaseLine(string server, Lease l)
        {
            if (l == null) return server + ": free (the next agent that uses it takes the hand)";
            var who = l.Owner == "user" ? "the user (outside the hub)" : "agent " + l.Owner;
            return server + ": held by " + who + " since " + l.Since.ToString("HH:mm:ss") + ", last call " + (int)(DateTime.Now - l.LastUse).TotalSeconds + " s ago";
        }

        // Takes the hand for caller if free or already theirs; else returns the refusal text.
        string TryTake(string server, string caller, bool touch)
        {
            bool taken = false;
            try { lock (L) {
                var l = LeaseOf(server);
                if (l != null && l.Owner != caller)
                {
                    var how = l.Owner == "user"
                        ? "The user is driving it outside the hub; wait, or ask the user."
                        : "Ask " + l.Owner + " (ask / send_message) to hand it over with release_control(server, give_to), or wait: it frees when " + l.Owner + " finishes its run or after " + LeaseIdleMinutes + " min without a call.";
                    return "Not your turn: " + LeaseLine(server, l) + ". " + how;
                }
                if (l == null) { l = new Lease { Owner = caller, Since = DateTime.Now, LastUse = DateTime.Now }; leases[server] = l; taken = true; }
                else if (touch) l.LastUse = DateTime.Now;
                return null;
            } }
            finally { if (taken) { Log(caller + " took control of " + server); ControlChanged(server); } }
        }

        void ReleaseAllOf(string owner)
        {
            List<string> freed;
            lock (L)
            {
                freed = leases.Where(kv => kv.Value.Owner == owner).Select(kv => kv.Key).ToList();
                foreach (var k in freed) leases.Remove(k);
            }
            foreach (var k in freed) { Log("Control of " + k + " released (" + owner + " run ended)"); ControlChanged(k); }
            ReleaseClaimsOf(owner);
        }

        void ControlChanged(string server)
        {
            // Shown in every chat that has agents, so the user sees who drives Studio
            string line;
            lock (L) line = LeaseLine(server, leases.ContainsKey(server) ? leases[server] : null);
            foreach (var chat in Agents.Select(x => x.ChatId).Distinct().ToList()) AddItem(chat, "status", "hub", null, "Control - " + line);
        }

        string ControlReport()
        {
            var sb = new StringBuilder();
            lock (L) foreach (var d in downstreams.Where(x => x.Cfg.singleWriter)) sb.AppendLine(LeaseLine(d.Cfg.name, LeaseOf(d.Cfg.name)));
            return sb.Length == 0 ? "No single-writer servers are configured." : sb.ToString().TrimEnd();
        }
        readonly List<Agent> agents = new List<Agent>();
        readonly List<Msg> messages = new List<Msg>();
        readonly List<Agent> queue = new List<Agent>();
        readonly List<AskWaiter> askWaiters = new List<AskWaiter>();
        readonly List<AgentWaiter> agentWaiters = new List<AgentWaiter>();
        readonly Dictionary<string, int> pairCount = new Dictionary<string, int>();
        List<Downstream> downstreams = new List<Downstream>();
        MiniHttp http;
        int nextMsgId = 1;

        public Hub(Settings s)
        {
            Cfg = s;
            LogDir = Path.Combine(Util.AppDataDir, "logs", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(LogDir);
            HubLogFile = new LogFile(Path.Combine(LogDir, "hub.log"));
            MsgLogFile = new LogFile(Path.Combine(LogDir, "messages.log"));
            Store = new Store(Util.AppDataDir);
            Todos.Init(Store);
            Store.AgentSnapshot = Snapshot;
            Token = Guid.NewGuid().ToString("N");
            Environment.SetEnvironmentVariable("MCP_TOOL_TIMEOUT", "1900000");   // inherited by every agent CLI
            Environment.SetEnvironmentVariable("MCP_TIMEOUT", "60000");
            Store.Load(Cfg.workDir);
            if (Store.LoadedAgents.Values.Any(l => l.Any(r => r.livePid > 0)))
            {
                // agents were left running by the AI Hub this one replaces: keep its token and port so their hub URL works
                try
                {
                    var rt = J.Obj(J.Parse(File.ReadAllText(Path.Combine(Util.AppDataDir, "runtime.json"))));
                    var t = J.S_(rt, "token"); if (!string.IsNullOrEmpty(t)) Token = t;
                    object po; if (rt.TryGetValue("port", out po)) preferredPort = Convert.ToInt32(po);
                }
                catch { }
            }
            LoadAgents();
        }

        public void Start()
        {
            Tokens.BackfillLater(this);
            http = new MiniHttp(Handle);
            if (preferredPort > 0) { try { http.Start(preferredPort); } catch { http = new MiniHttp(Handle); http.Start(Cfg.port); } }
            else http.Start(Cfg.port);
            Log("Hub MCP server listening on http://127.0.0.1:" + Port + "/mcp/<token>/<agent>");
            File.WriteAllText(Path.Combine(Util.AppDataDir, "runtime.json"),
                J.Str(J.D("port", Port, "token", Token, "pid", Process.GetCurrentProcess().Id, "logDir", LogDir)));
            StartDownstreams();
            foreach (var a in reattached)
            {
                Log("Reattached to " + a.Name + " (pid " + a.Pid + (a.Live.Proc == null ? ", ended meanwhile" : "") + ")");
                Out(a, "AI Hub restarted; this run kept going" + (a.Live.Proc == null ? " and ended meanwhile" : ""), "info");
                FollowRun(a, a.Live);
            }
            reattached.Clear();
            if (queue.Count > 0) Pump();
        }

        public void Log(string s)
        {
            HubLogFile.Write(s);
            var h = HubLog; if (h != null) h(s);
        }

        // ---------------------------------------------------------------- downstream MCP servers
        void StartDownstreams()
        {
            var list = new List<Downstream>();
            foreach (var sc in Cfg.servers)
            {
                if (!sc.enabled || string.IsNullOrWhiteSpace(sc.name)) continue;
                var d = new Downstream(sc.Clone(), Log);
                list.Add(d);
                d.StartAsync();
            }
            downstreams = list;
        }

        public void ApplySettings(Settings s)
        {
            Cfg = s;
            var old = downstreams;
            foreach (var d in old) d.Stop();
            StopFileWorkers();
            StartDownstreams();
            Log("Settings applied. Downstream servers restarted (" + downstreams.Count + "). Running agents keep their old tool list until their next run.");
            Pump();
        }

        public List<Downstream> Downstreams { get { return downstreams; } }

        static string SafeToolName(string server, string tool)
        {
            var sb = new StringBuilder();
            foreach (var c in server + "__" + tool) sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
            var s = sb.ToString();
            return s.Length > 64 ? s.Substring(0, 64) : s;
        }

        // ---------------------------------------------------------------- agents (public API used by UI)
        public List<Agent> Agents { get { lock (L) return agents.ToList(); } }
        public List<Msg> Messages { get { lock (L) return messages.ToList(); } }
        public List<OutLine> OutputOf(Agent a) { lock (L) return a.Output.ToList(); }
        public Agent Find(string name)
        {
            if (name == null) return null;
            lock (L) return agents.FirstOrDefault(a => a.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        static string CleanName(string n)
        {
            var sb = new StringBuilder();
            foreach (var c in (n ?? "").Trim()) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '-');
            var s = sb.ToString().Trim('-');
            if (s.Length > 32) s = s.Substring(0, 32);
            return s;
        }

        public Agent StartAgent(string chatId, string kind, string name, string task, string parent, int depth, List<string> files, string model, out string error, string effort = null, string extra = null)
        {
            error = null;
            files = files ?? new List<string>();
            var proj = Store.ProjectOfChat(chatId);
            if (proj == null) { error = "Unknown chat."; return null; }
            kind = (kind ?? "").Trim().ToLowerInvariant();
            if (kind == "chatgpt" || kind == "codex" || kind == "openai") kind = "gpt";
            if (kind != "claude" && kind != "gpt") { error = "kind must be \"claude\" or \"gpt\""; return null; }
            if (string.IsNullOrWhiteSpace(task)) { error = "task is empty"; return null; }
            TodoItem todo = null; string terr;
            if ((parent ?? "user") == "user" && LooksLikeTask(task)) todo = Todos.Add(chatId, task, 0, null, "", "user", out terr);
            Agent a;
            lock (L)
            {
                if (depth > Cfg.maxDepth) { error = "Spawn depth limit reached (max depth " + Cfg.maxDepth + "). Do the work yourself."; goto failed; }
                if (agents.Count(x => x.ChatId == chatId && x.Created > DateTime.MinValue && x.Status != "stopped") >= Cfg.maxAgents) { error = "Agent limit reached (" + Cfg.maxAgents + " agents in this chat this session). Reuse an existing agent via send_message."; goto failed; }
                var baseName = CleanName(name);
                if (baseName.Length == 0) baseName = kind + "-" + (agents.Count + 1);
                if (baseName.Equals("user", StringComparison.OrdinalIgnoreCase)) baseName = "user-agent";
                var n = baseName; int k = 2;
                while (agents.Any(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) n = baseName + "-" + (k++);
                a = new Agent { Name = n, Kind = kind, Parent = parent ?? "user", Depth = depth, Task = task.Trim(), ChatId = chatId, Folder = proj.folder, Model = Models.Resolve(kind, model), Effort = Models.NormEffort(effort) };
                a.Log = new LogFile(Path.Combine(LogDir, n + ".log"));
                a.PendingPrompt = Preamble(a) + "\n\nYour task:\n" + a.Task + FilesBlock(files) + TaskNote(todo) + (extra ?? "");
                a.PendingImages = files.Where(IsImage).ToList();
                agents.Add(a);
                queue.Add(a);
                a.Status = "queued";
            }
            if (todo != null) Todos.Update(chatId, todo.id, null, null, null, null, a.Name, out terr);
            Log("Agent " + a.Name + " (" + a.KindLabel + ") created by " + a.Parent + ", depth " + depth);
            Out(a, "Task: " + a.Task + FilesBlock(files), "user");
            if (a.Parent == "user") AddItem(chatId, "user", a.Name, a.Name, a.Task, files);
            else AddItem(chatId, "spawn", a.Parent, a.Name, a.Task, files);
            Store.MarkDirty(chatId);
            Changed(a);
            Pump();
            return a;
        failed:
            if (todo != null) Todos.Remove(chatId, todo.id, out terr);
            return null;
        }

        // The project's own brief (AGENTS.md, CLAUDE.md): every agent is told to read it first, so Claude and GPT
        // agents start from the same knowledge of the project
        static string ProjectBriefLine(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "";
            var names = new[] { "AGENTS.md", "CLAUDE.md" };
            var found = names.Where(n => File.Exists(Path.Combine(folder, n))).Select(n => Path.Combine(folder, n)).ToList();
            if (found.Count == 0) return "";
            return "IMPORTANT: before anything else, read " + string.Join(" and ", found) +
                " (the project brief: the owner's rules, how the work is done, what is open) and follow it, including the files it tells you to read.\n";
        }

        string Preamble(Agent a)
        {
            var parentLine = a.Parent == "user"
                ? "You were started by the user."
                : "You were spawned by agent \"" + a.Parent + "\". When you finish, your final answer is sent to it automatically; you can also message it with send_message.";
            return "[AI Hub] You are agent \"" + a.Name + "\" (" + (a.Kind == "claude" ? "Claude" : "GPT / ChatGPT") + "), one of several AI agents (Claude and GPT) working together in AI Hub on the user's PC. " + parentLine + "\n" +
                "Your MCP server \"hub\" gives you these tools:\n" +
                "- list_agents: the other agents and their status.\n" +
                "- send_message(to, text): message another agent by name, or \"user\".\n" +
                "- read_inbox: get messages sent to you. Call it when you need input, and before you finish.\n" +
                "- ask(to, question, timeout_s): message an agent and wait for its reply.\n" +
                "- spawn_agent(kind \"claude\" or \"gpt\", name, task): start a helper agent; wait_for_agent(name) waits for its result.\n" +
                "- share_file(path, caption): show a file you made (image, page, document, code) to the user in the chat with a live preview. send_message and ask also take files: [paths] to pass files to another agent.\n" +
                "Your working folder is the project folder: " + a.Folder + " . Save your work results there.\n" +
                ProjectBriefLine(a.Folder) +
                "- Shared tools from other MCP servers are on the hub too, named <server>__<tool>.\n" +
                "- Single-writer servers (Roblox Studio, Blender): one agent at a time has the hand. Using one of their tools takes it if nobody holds it; if someone does, you are told who: ask them, or wait. control_status shows holders; release_control(server, give_to?) gives it back or hands it over. It is released when your run ends.\n" +
                "- Blender's background tools (names ending in _for_cli) do not need the hand: every agent can build its own .blend in parallel. claim_file the files you build; to use a file another agent builds, wait_file(path) until it is released, or ask them to share it. release_file(path, give_to?, note?) when a file is done.\n" +
                "- Task list: this chat has a shared task list the user watches live (desktop and phone). todo_list shows it; todo_add(title, parent?) adds a task or a sub task (sub tasks can have sub tasks); todo_update(id, status todo|doing|done|blocked|skipped, progress 0-100, note) reports progress; todo_remove(id) deletes one. " +
                (a.Parent == "user"
                    ? "You are a main agent of this chat: what the user asks you is added to the list for you. Break each task into sub tasks before you start, set them doing/done as you go and give progress, so the user sees where you are. When an open task nobody owns is separate from your work, start a fresh helper for it (spawn_agent, a complete task) and set it as the owner with todo_update, instead of doing it in your own conversation.\n"
                    : "Your parent agent may give you a task from the list: keep its status and progress up to date with todo_update.\n") +
                "- Skills: reusable know-how of this project, saved by agents. " + (a.Kind == "claude" ? "Yours load like any Claude Code skill (.claude/skills); skill_list / skill_read also show them." : "skill_list lists them, skill_read(name) opens one.") + " Check them before you start. When you work out something that will help again (a procedure, the right settings, a fix that took several tries, a gotcha), save it right away with skill_save(name, description, body): exact steps and commands, short. Improve a skill that was wrong or incomplete (same name).\n" +
                (a.Kind == "gpt" ? SkillIndexLine(a.Folder) : "") +
                "- Tokens: every step re-sends your whole conversation, so keep it lean. Filter long command output (tail, grep, a one-line summary) and make scripts print only what you need; read the part of a file you need; look at an image only when you must, at 1024 px or less, and never open the same one twice. Do not poll: ask and wait_for_agent wait for you. \n" +
                "- New tasks go to new agents: a task that is separate from the work already in your conversation goes to a fresh helper (spawn_agent), never into your own conversation. Keep for yourself only follow-ups on work you did. Write the helper's task so it needs nothing else: the goal, the files and decisions so far, the owner's rules that apply, and what done looks like. Give it the model that does the job well (never a weaker one for modelling, art, design or tricky code): " + ModelAdvice() + "\n" +
                "Rules: when another agent asks you something, answer it with send_message to that agent. Keep messages short and concrete. Do not chat back and forth without need (there is a message limit). When your task is done, give your final answer as plain text.";
        }

        // Raise when the preamble gains a rule that agents already running must hear (they get BriefUpdate once)
        public const int BriefVersion = 3;
        string BriefUpdate(Agent a)
        {
            bool old = a.Brief < 2;   // rules of version 2 (skills, tokens, list_agents) were already told to agents at 2
            return "[AI Hub] New hub rules (read once):\n" + (old ?"- Skills: reusable know-how of this project. skill_list / skill_read(name) show them; check them before a task. When you work out something that will help again (a procedure, the right settings, a fix that took several tries, a gotcha), save it with skill_save(name, description, body).\n" + 
                "- Tokens: every step re-sends your whole conversation. Filter long command output (tail, grep, a summary line), read only the part of a file you need, look at images only when you must (1024 px or less, never twice), do not poll. \n" : "") +
                "- New tasks go to new agents: a task separate from the work already in your conversation goes to a fresh helper (spawn_agent), never into your own conversation; keep only follow-ups on your own work. Give the helper a complete task (goal, files, decisions so far, rules that apply, what done looks like) and the model that does the job well (never weaker for modelling, art, design or tricky code): " + ModelAdvice() + "\n" +
                "- Task list: an open task nobody owns that is separate from your work goes to a fresh helper too (set it as the owner), not into your own conversation.\n" +
                (old ? "- list_agents now shows the agents that matter (working ones, your parent, your helpers); all=true lists every one." : "");
        }

        static string SkillIndexLine(string folder) { var i = Skills.Index(folder, 40); return i == "" ? "" : "  Skills here:" + i.Replace("\n", "\n  ") + "\n"; }

        static string ModelAdvice()
        {
            return "a quick lookup, a check or a simple edit needs a small model or low effort (e.g. Claude Haiku, or GPT at low effort); normal code a mid model (e.g. Sonnet, medium effort); keep the strongest models and xhigh/max effort for hard design, modelling, art and tricky bugs.";
        }

        public string WhereOf(string chatId)
        {
            var p = Store.ProjectOfChat(chatId); var c = Store.Chat(chatId);
            return (p != null ? p.name : "?") + " · " + (c != null ? c.name : "?");
        }

        // "@A @B do this, ask @C" => recipients A and B (the mentions that open the message), C is a reference.
        // "@all" at the start = every ACTIVE agent of the chat (working, queued, starting or paused; owner, 30 Dec).
        // Returns false when the message used @all but no agent of the chat is active.
        public static bool ActiveForAll(Agent a) { return a.Status == "running" || a.Status == "queued" || a.Status == "starting" || a.Status == "paused"; }
        public bool ParseMentions(string text, string chatId, out List<Agent> recipients, out List<Agent> refs)
        {
            recipients = new List<Agent>(); refs = new List<Agent>();
            bool usedAll = false;
            var all = Agents;
            Func<string, Agent> find = n => all.FirstOrDefault(a => a.ChatId == chatId && a.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                                         ?? all.FirstOrDefault(a => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            var lead = System.Text.RegularExpressions.Regex.Match(text ?? "", @"^\s*(@[\w.-]+[\s,]*)+");
            int leadEnd = 0;
            if (lead.Success)
            {
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(lead.Value, @"@([\w.-]+)"))
                {
                    var n = m.Groups[1].Value;
                    if (n.Equals("all", StringComparison.OrdinalIgnoreCase)) { usedAll = true; foreach (var a in all.Where(x => x.ChatId == chatId && ActiveForAll(x))) if (!recipients.Contains(a)) recipients.Add(a); leadEnd = m.Index + m.Length; continue; }
                    var f = find(n); if (f == null) break;
                    if (!recipients.Contains(f)) recipients.Add(f);
                    leadEnd = m.Index + m.Length;
                }
            }
            // "@A do this, @B do that": a mention that opens a sentence or a clause (after . , ; : ! ? or a new line)
            // addresses that agent too, so both get the message (a friend's report, 31 Dec). "ask @C" stays a reference.
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "", @"(?:[.,;:!?\n]|^)[ \t]*@([\w.-]+)(?=[\s,:]+\S)"))
            {
                if (m.Index < leadEnd) continue;
                var n = m.Groups[1].Value.TrimEnd('.', '-');
                if (n.Equals("all", StringComparison.OrdinalIgnoreCase)) continue;
                var f = find(n);
                if (f != null && !recipients.Contains(f)) recipients.Add(f);
            }
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "", @"(?<![\w@])@([\w.-]+)"))
            {
                if (m.Index < leadEnd) continue;
                if (recipients.Any(r => r.Name.Equals(m.Groups[1].Value.TrimEnd('.', '-'), StringComparison.OrdinalIgnoreCase))) continue;
                var f = find(m.Groups[1].Value.TrimEnd('.', '-'));
                if (f != null && !refs.Contains(f)) refs.Add(f);
            }
            return !(usedAll && recipients.Count == 0);
        }

        public string RefsNote(List<Agent> refs, Agent forAgent, string chatId)
        {
            var list = refs.Where(r => r != forAgent).ToList();
            if (list.Count == 0) return "";
            var sb = new System.Text.StringBuilder("\n\n[hub] Agents the user mentioned (reach them with send_message or ask, to = the name):");
            foreach (var r in list)
                sb.Append("\n- " + r.Name + " (" + r.KindLabel + ", " + r.Status + (r.ChatId != (forAgent != null ? forAgent.ChatId : chatId) ? ", in the other chat \"" + WhereOf(r.ChatId) + "\"" : "") + ")" + (r.Task.Length > 0 ? ": " + Util.Trunc(r.Task.Replace("\n", " "), 160) : ""));
            return sb.ToString();
        }

        // One message to several agents (any chat); shown once in the chat the user typed in
        // A message of the user that asks for work becomes a task of the chat's task list. Very short replies ("ok",
        // "yes") do not; the agent removes the task itself when the message turns out to be only a question.
        public static bool LooksLikeTask(string text)
        {
            var t = (text ?? "").Trim();
            return t.Length >= 15 || t.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length >= 3;
        }

        static string TaskNote(TodoItem t)
        {
            return t == null ? "" : "\n\n[hub] This was added to the chat's task list as task #" + t.id + ". Break it into sub tasks with todo_add(parent " + t.id +
                "), and keep their status and progress up to date with todo_update while you work. If this message is only a question or a reply, not work, remove it with todo_remove(" + t.id + ").";
        }

        /// <summary>The user's message counts as a new prompt: the message limit between two agents starts again (unless
        /// the settings count it over the whole session).</summary>
        void NewPrompt(IEnumerable<Agent> to)
        {
            if (Cfg.pairLimitTotal) return;
            lock (L)
            {
                var chats = new HashSet<string>(to.Select(x => x.ChatId));
                var names = new HashSet<string>(agents.Where(x => chats.Contains(x.ChatId)).Select(x => x.Name.ToLowerInvariant()));
                foreach (var k in pairCount.Keys.ToList()) { var p = k.Split('|'); if (names.Contains(p[0]) || names.Contains(p[1])) pairCount.Remove(k); }
            }
        }

        /// <summary>The main agent of a chat: an agent the user started, preferably one at work, else the latest.</summary>
        public Agent MainAgentOf(string chatId)
        {
            lock (L)
                return agents.Where(x => x.ChatId == chatId && x.Parent == "user" && x.Status != "stopped" && x.Status != "error")
                    .OrderByDescending(x => x.Active).ThenByDescending(x => x.Created).FirstOrDefault();
        }

        /// <summary>A task given to a chat (Tasks panel, phone): it goes to the chat's main agent like a message, or waits
        /// in the list when the chat has no agent yet.</summary>
        public TodoItem GiveTask(string chatId, string text, out string error)
        {
            error = null;
            text = (text ?? "").Trim();
            if (text.Length == 0) { error = "Write the task first."; return null; }
            var main = MainAgentOf(chatId);
            if (main == null) return Todos.Add(chatId, text, 0, null, "", "user", out error);
            // a new task starts a brand new agent (owner, 31 Dec): it begins with a small memory instead of the main
            // agent's long history. Same kind, model and effort as the main agent, so the work is as good.
            string serr;
            var fresh = StartAgent(chatId, main.Kind, "", text, "user", 0, null, main.Model, out serr, main.Effort,
                "\n\n[hub] You are a new agent for this one task, given from the chat's task list. The chat's main agent is " + main.Name +
                ": ask it (ask tool) for context you lack instead of guessing, and look at the chat's task list and list_agents for what the others are doing. When you are done, give your final answer as plain text.");
            if (fresh == null)
            {
                // e.g. the chat is at its agent limit: the main agent takes it, as before
                SendFromUserTo(new List<Agent> { main }, text, new List<string>(), chatId, new List<Agent>(), out error, true);
                if (error == null && serr != null) Log("New task went to " + main.Name + ": " + serr);
            }
            return Todos.Of(chatId).LastOrDefault(x => x.parent == 0);
        }

        public void SendFromUserTo(List<Agent> to, string text, List<string> files, string fromChat, List<Agent> refs, out string error, bool forceTask = false)
        {
            error = null;
            var sent = new List<string>();
            var ids = new List<int>();
            NewPrompt(to);
            TodoItem task = null; string terr;
            if (to.Count > 0 && (forceTask || LooksLikeTask(text)))
                task = Todos.Add(fromChat, text, 0, null, string.Join(", ", to.Select(x => x.Name)), "user", out terr);
            foreach (var a in to)
            {
                string err;
                var others = to.Where(x => x != a).Select(x => x.Name).ToList();
                var co = others.Count == 0 ? "" : "\n\n[hub] The user sent this same message to " + string.Join(", ", others) +
                    " as well. Each of you does the part addressed to you; reach the others with send_message (to = the name) when you need to.";
                var m = PostMessage("user", a.Name, text + TaskNote(a.ChatId == fromChat ? task : null) + co + RefsNote(refs ?? new List<Agent>(), a, fromChat), 0, false, files, a.ChatId, false, out err);
                if (err != null) { error = (error == null ? "" : error + "\n") + a.Name + ": " + err; continue; }
                sent.Add(a.Name); ids.Add(m.Id);
                if (a.ChatId != fromChat) AddItem(a.ChatId, "user", a.Name, a.Name, "(sent from " + WhereOf(fromChat) + ") " + text, files, new List<int> { m.Id });
            }
            if (sent.Count > 0) AddItem(fromChat, "user", sent[0], string.Join(", ", sent), text, files, ids);
        }

        // ---------------------------------------------------------------- cancelling a message nobody has read yet
        /// <summary>The agents that have not read this item's message yet (empty when it was read, cancelled, or is not a user message).</summary>
        public List<string> UnreadBy(ChatItem it)
        {
            var res = new List<string>();
            if (it == null || it.msgs == null || it.session != SessionTag) return res;
            lock (L)
                foreach (var a in agents)
                    if (a.Inbox.Any(m => it.msgs.Contains(m.Id))) res.Add(a.Name);
            return res;
        }

        /// <summary>"Send now": the agents that have not read this message yet stop their current run and start again at
        /// once with it (and a note that their previous step was cut). Agents waiting for a free slot move to the front.
        /// Returns the agents it applies to.</summary>
        public List<string> SendNow(ChatItem it, out string error)
        {
            error = null;
            var done = new List<string>();
            if (it == null || it.msgs == null || it.session != SessionTag) { error = "This message was already read."; return done; }
            var kill = new List<Agent>(); var bumped = new List<Agent>();
            lock (L)
            {
                foreach (var a in agents)
                {
                    if (!a.Inbox.Any(m => it.msgs.Contains(m.Id))) continue;
                    if (a.Status == "paused") { error = a.Name + "'s project is paused: resume it first."; continue; }
                    done.Add(a.Name);
                    if (a.Proc != null && a.Status == "running")
                    {
                        if (a.SendNowIds == null) a.SendNowIds = new List<int>();
                        a.SendNowIds.AddRange(it.msgs);
                        a.ForParent = a.ForParent || a.RunForParent;
                        kill.Add(a);
                    }
                    else if (queue.Remove(a)) { queue.Insert(0, a); a.StartNow = true; bumped.Add(a); }
                }
            }
            foreach (var a in kill) { Log("Send now: interrupting " + a.Name + " (pid " + a.Pid + ")"); Out(a, "Interrupted by the user to read a new message now.", "info"); Util.KillTree(a.Pid); }
            foreach (var a in bumped) { Log("Send now: starting " + a.Name + " now (even over the limit of " + Cfg.maxConcurrent + " running)"); Changed(a); }
            if (bumped.Count > 0) Pump();
            return done;
        }

        /// <summary>Takes the item's unread messages back out of the inboxes. Returns the agents they were cancelled for.</summary>
        public List<string> CancelItem(ChatItem it, out string error)
        {
            error = null;
            var cancelled = new List<string>();
            var changedAgents = new List<Agent>();
            if (it == null || it.msgs == null || it.session != SessionTag) { error = "This message can no longer be cancelled."; return cancelled; }
            lock (L)
            {
                foreach (var a in agents)
                {
                    int n = a.Inbox.RemoveAll(m => it.msgs.Contains(m.Id));
                    if (n == 0) continue;
                    cancelled.Add(a.Name); changedAgents.Add(a);
                    // nothing left to wake it for: take it out of the queue and put its status back
                    if (a.Inbox.Count == 0 && a.Status == "queued" && a.PendingPrompt == null && a.Proc == null)
                    {
                        queue.Remove(a);
                        a.Status = string.IsNullOrEmpty(a.PrevStatus) || a.PrevStatus == "queued" || a.PrevStatus == "running" ? "done" : a.PrevStatus;
                    }
                }
            }
            if (cancelled.Count == 0) { error = it.cancelledFor != null && it.cancelledFor.Count > 0 ? "It was already cancelled." : "Too late: it was already read."; return cancelled; }
            foreach (var a in changedAgents) { Out(a, "The user cancelled message #" + string.Join(", #", it.msgs) + " before you read it.", "info"); Changed(a); }
            Log("User cancelled message #" + string.Join(", #", it.msgs) + " for " + string.Join(", ", cancelled));
            MsgLogFile.Write("cancelled #" + string.Join(", #", it.msgs) + " for " + string.Join(", ", cancelled));
            // mark every copy of the item (the chat it was typed in and the recipients' chats)
            foreach (var chat in Store.Projects.SelectMany(p => p.chats).Select(c => c.id).ToList())
            {
                foreach (var x in Store.ItemsOf(chat).Where(x => x.session == SessionTag && x.msgs != null && x.msgs.Intersect(it.msgs).Any()))
                {
                    if (x.cancelledFor == null) x.cancelledFor = new List<string>();
                    foreach (var n in cancelled) if (!x.cancelledFor.Contains(n)) x.cancelledFor.Add(n);
                    Store.MarkDirty(chat);
                    var h = ChatItemChanged; if (h != null) h(chat, x);
                }
            }
            return cancelled;
        }

        public void SetEffort(Agent a, string effort)
        {
            if (a == null) return;
            a.Effort = Models.NormEffort(effort);
            Store.MarkDirty(a.ChatId);
            Changed(a);
        }

        public void SendFromUser(string to, string text, List<string> files, out string error)
        {
            var a = Find(to);
            if (a == null) { error = "No agent named " + to; return; }
            // the same path as the window and the phone: a new prompt (message limits start again) and a task
            SendFromUserTo(new List<Agent> { a }, text, files ?? new List<string>(), a.ChatId, new List<Agent>(), out error);
        }

        // ---------------------------------------------------------------- pausing a whole project
        // Pause: every agent of the project stops now (its CLI session is kept) and nothing of the project starts
        // until Resume, even across a restart of AI Hub (the pause is saved). Resume restarts the agents that were
        // working or had messages waiting, each told that it was paused and to check what it was in the middle of.
        bool IsPaused(string chatId)
        {
            var p = Store.ProjectOfChat(chatId);
            return p != null && p.paused;
        }

        public bool IsProjectPaused(string projectId)
        {
            lock (Store.L) { var p = Store.Projects.FirstOrDefault(x => x.id == projectId); return p != null && p.paused; }
        }

        string CarryOf(Agent a)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(a.CarryText)) parts.Add(a.CarryText);
            if (a.Inbox.Count > 0) parts.Add(FormatMsgs(a.Inbox));
            return parts.Count == 0 ? null : string.Join("\n\n", parts);
        }

        /// <summary>Pauses every agent of the project. Returns how many were working or waiting.</summary>
        public int PauseProject(string projectId)
        {
            Project proj; lock (Store.L) proj = Store.Projects.FirstOrDefault(p => p.id == projectId);
            if (proj == null) return 0;
            Store.SetPaused(projectId, true);
            var chats = new HashSet<string>(proj.chats.Select(c => c.id));
            var kill = new List<Agent>(); var held = new List<Agent>();
            lock (L)
            {
                foreach (var a in agents.Where(x => chats.Contains(x.ChatId)))
                {
                    bool working = a.Status == "running" || a.Status == "queued" || a.Inbox.Count > 0 || a.PendingPrompt != null;
                    if (!working) continue;
                    queue.Remove(a);
                    a.ResumePending = true;
                    if (a.Proc != null) { a.PauseRequested = true; a.Interrupted = true; a.ForParent = a.ForParent || a.RunForParent; kill.Add(a); }
                    a.Status = "paused";
                    held.Add(a);
                }
            }
            foreach (var a in kill) { Log("Pausing " + a.Name + " (pid " + a.Pid + ")"); Out(a, "Paused by the user: run stopped, it continues on Resume.", "info"); Util.KillTree(a.Pid); }
            foreach (var a in held) { ReleaseAllOf(a.Name); Changed(a); }
            foreach (var c in chats) { AddItem(c, "status", "hub", null, "Project paused" + (held.Count > 0 ? ": " + held.Count + " agent" + (held.Count == 1 ? "" : "s") + " will continue on Resume" : "")); Store.MarkDirty(c); }
            Log("Project " + proj.name + " paused (" + held.Count + " agents held)");
            try { Store.Flush(); } catch { }
            return held.Count;
        }

        /// <summary>Resumes the project's paused agents. Returns how many were restarted.</summary>
        public int ResumeProject(string projectId)
        {
            Project proj; lock (Store.L) proj = Store.Projects.FirstOrDefault(p => p.id == projectId);
            if (proj == null) return 0;
            Store.SetPaused(projectId, false);
            var chats = new HashSet<string>(proj.chats.Select(c => c.id));
            var restarted = new List<Agent>(); var released = new List<Agent>();
            lock (L)
            {
                foreach (var a in agents.Where(x => chats.Contains(x.ChatId) && x.Status == "paused"))
                {
                    if (!a.ResumePending) { a.Status = "done"; released.Add(a); continue; }
                    if (a.PendingPrompt == null)
                    {
                        var text = "The user paused this project (for example to turn the computer off) and has now resumed it." +
                            (a.Interrupted ? " Your previous run was stopped in the middle of its work: first check the state of whatever you were changing (files, Blender, Studio), then" : "") +
                            (a.Interrupted ? " continue" : " Continue") + " your task where you left off." +
                            (!string.IsNullOrEmpty(a.CarryText) ? "\n\nMessages for you that you had not read yet when the project was paused or that came while it was paused:\n\n" + a.CarryText : "");
                        var m = new Msg { Id = nextMsgId++, From = "hub", To = a.Name, Text = text, ChatId = a.ChatId, Files = new List<string>() };
                        messages.Add(m);
                        a.Inbox.Insert(0, m);
                    }
                    else if (!string.IsNullOrEmpty(a.CarryText))
                        a.PendingPrompt += "\n\nMessages for you that came while the project was paused:\n\n" + a.CarryText;
                    a.CarryText = null; a.ResumePending = false; a.Interrupted = false;
                    a.StopRequested = false; a.Status = "queued";
                    if (!queue.Contains(a)) queue.Add(a);
                    restarted.Add(a);
                }
            }
            foreach (var a in released.Concat(restarted)) { Changed(a); Store.MarkDirty(a.ChatId); }
            foreach (var c in chats) AddItem(c, "status", "hub", null, "Project resumed" + (restarted.Count > 0 ? ": " + string.Join(", ", restarted.Select(a => a.Name)) + " continue" + (restarted.Count == 1 ? "s" : "") : ""));
            Log("Project " + proj.name + " resumed (" + restarted.Count + " agents restarted)");
            Pump();
            return restarted.Count;
        }

        public void Stop(string name) { Stop(name, false); }

        void Stop(string name, bool keepPause)
        {
            Agent a = Find(name); if (a == null) return;
            int pid = 0;
            lock (L)
            {
                a.StopRequested = true;
                queue.Remove(a);
                if (a.Proc != null) pid = a.Pid;
                else if (a.Active) a.Status = "stopped";
                if (a.Status == "paused" && !keepPause) { a.Status = "stopped"; a.ResumePending = false; a.CarryText = null; }
            }
            if (pid > 0) { Log("Stopping " + a.Name + " (pid " + pid + ")"); Util.KillTree(pid); }
            ReleaseAllOf(a.Name);
            Changed(a);
        }

        public void StopAll()
        {
            foreach (var a in Agents) Stop(a.Name);
        }

        public void Shutdown()
        {
            if (!Detached) foreach (var a in Agents) Stop(a.Name, true);   // agents of a paused project stay paused for the next launch
            try { Store.Flush(); } catch { }
            StopFileWorkers();
            foreach (var d in downstreams) d.Stop();
            if (http != null) http.Stop();
        }

        // ---------------------------------------------------------------- messaging
        Msg PostMessage(string from, string to, string text, int inReplyTo, bool expectsReply, List<string> files, string chatId, out string error)
        {
            return PostMessage(from, to, text, inReplyTo, expectsReply, files, chatId, true, out error);
        }

        Msg PostMessage(string from, string to, string text, int inReplyTo, bool expectsReply, List<string> files, string chatId, bool showItem, out string error)
        {
            error = null;
            Msg m; Agent target; bool resume = false;
            to = (to ?? "").Trim();
            files = files ?? new List<string>();
            lock (L)
            {
                bool toUser = to.Equals("user", StringComparison.OrdinalIgnoreCase);
                target = toUser ? null : (agents.FirstOrDefault(a => a.ChatId == chatId && a.Name.Equals(to, StringComparison.OrdinalIgnoreCase))
                    ?? agents.FirstOrDefault(a => a.Name.Equals(to, StringComparison.OrdinalIgnoreCase)));   // agents of other chats by exact name
                if (!toUser && target == null) { error = "No agent named \"" + to + "\". Use list_agents (this chat) or ask the user for the exact name."; return null; }
                if (toUser) to = "user"; else to = target.Name;
                if (to.Equals(from, StringComparison.OrdinalIgnoreCase)) { error = "You cannot message yourself."; return null; }
                if (string.IsNullOrWhiteSpace(text)) { error = "Message text is empty."; return null; }
                if (from != "user" && to != "user")
                {
                    var key = string.Compare(from, to, StringComparison.OrdinalIgnoreCase) < 0 ? from.ToLowerInvariant() + "|" + to.ToLowerInvariant() : to.ToLowerInvariant() + "|" + from.ToLowerInvariant();
                    int c; pairCount.TryGetValue(key, out c);
                    if (c >= Cfg.maxMessagesPerPair)
                    {
                        error = "Message limit reached between " + from + " and " + to + " (" + Cfg.maxMessagesPerPair + (Cfg.pairLimitTotal ? " this session" : " for this prompt of the user") + "). Stop messaging and finish your task with what you have.";
                        Log("BLOCKED " + from + " -> " + to + ": pair limit");
                        return null;
                    }
                    pairCount[key] = c + 1;
                }
                m = new Msg { Id = nextMsgId++, From = from, To = to, Text = text, InReplyTo = inReplyTo, ExpectsReply = expectsReply, ChatId = chatId, Files = files };
                messages.Add(m);
                var sender = agents.FirstOrDefault(a => a.Name == from);
                if (sender != null) sender.MessagedThisRun.Add(to);

                var w = askWaiters.FirstOrDefault(x => x.Asker.Equals(to, StringComparison.OrdinalIgnoreCase) && x.Target.Equals(from, StringComparison.OrdinalIgnoreCase) && x.Answer == null);
                if (w != null)
                {
                    w.Answer = text; m.Note = "answer to ask #" + w.MsgId; askWaiters.Remove(w); w.Done.Set();
                }
                else if (target != null)
                {
                    target.Inbox.Add(m);
                    bool canWake = !target.StopRequested || from == "user";
                    if (!target.Active && canWake)
                    {
                        target.PrevStatus = target.Status;
                        target.StopRequested = false;
                        target.Status = "queued";
                        queue.Add(target);
                        resume = true;
                    }
                }
            }
            MsgLogFile.Write("#" + m.Id + " " + m.From + " -> " + m.To + (m.ExpectsReply ? " [ask]" : "") + (m.Note != "" ? " [" + m.Note + "]" : "") + ": " + m.Text.Replace("\n", "\\n"));
            var h = MessagePosted; if (h != null) h(m);
            if (showItem)
            {
                var ids = from == "user" ? new List<int> { m.Id } : null;
                AddItem(chatId, from == "user" ? "user" : "msg", from == "user" ? to : from, to, m.Text, files, ids);
                if (target != null && target.ChatId != chatId) AddItem(target.ChatId, from == "user" ? "user" : "msg", from == "user" ? to : from, to, "(from " + WhereOf(chatId) + ") " + m.Text, files, ids);
            }
            if (target != null) { Out(target, "Message #" + m.Id + " from " + from + ": " + m.Text + FilesBlock(files), "msg"); Changed(target); }
            if (resume) Pump();
            return m;
        }

        static string FormatMsgs(IEnumerable<Msg> list)
        {
            var sb = new StringBuilder();
            foreach (var m in list)
            {
                sb.Append("#").Append(m.Id).Append(" from ").Append(m.From);
                if (m.ExpectsReply) sb.Append(" (waiting for your reply: answer with send_message to ").Append(m.From).Append(")");
                sb.Append(":\n").Append(m.Text).Append(FilesBlock(m.Files)).Append("\n\n");
            }
            return sb.ToString().TrimEnd();
        }

        // ---------------------------------------------------------------- scheduling and runs
        void Pump()
        {
            while (true)
            {
                Agent next = null; string prompt = null; List<int> delivered = null; Agent held = null;
                lock (L)
                {
                    if (queue.Count == 0) return;
                    int running = agents.Count(a => a.Status == "running");
                    next = running < Cfg.maxConcurrent ? queue[0] : queue.FirstOrDefault(a => a.StartNow);
                    if (next == null) return;
                    queue.Remove(next); next.StartNow = false;
                    if (IsPaused(next.ChatId))
                    {
                        // its project is paused: it waits (with its messages) until the user resumes the project
                        next.ResumePending = true; next.Status = "paused"; held = next;
                    }
                    // the count and the start in one lock: two Pumps at once must not both see a free slot
                    else if (next.PendingPrompt != null) { prompt = next.PendingPrompt; next.PendingPrompt = null; next.DeliveredThisRun.Clear(); next.RunForParent = true; }
                    else
                    {
                        if (next.Inbox.Count == 0) { if (next.Status == "queued") next.Status = "done"; continue; }
                        var list = next.Inbox.ToList(); next.Inbox.Clear();
                        delivered = list.Select(m => m.Id).ToList();
                        next.DeliveredThisRun.Clear();
                        foreach (var m in list) { next.DeliveredThisRun.Add(m.Id); next.PendingImages.AddRange(m.Files.Where(IsImage)); }
                        next.RunForParent = list.Any(m => m.From == next.Parent) || next.ForParent;
                        next.ForParent = false;
                        prompt = "[AI Hub] New messages for you:\n\n" + FormatMsgs(list) +
                                 "\n\nHandle them. If a sender is waiting for a reply, answer with send_message to that sender. Then finish with a short final answer.";
                        if (next.SessionId == null) prompt = Preamble(next) + "\n\nYour original task was:\n" + next.Task + "\n\n" + prompt;
                        else if (next.Brief < BriefVersion) prompt = BriefUpdate(next) + "\n\n" + prompt;
                    }
                    if (held == null) next.Brief = BriefVersion;
                    if (held == null) next.Status = "running";
                }
                if (held != null) { Out(held, "Waiting: the project is paused.", "info"); Changed(held); continue; }
                if (delivered != null) { var h = MessagesRead; if (h != null) h(delivered); }
                StartRun(next, prompt);
            }
        }

        string McpUrl(Agent a) { return "http://127.0.0.1:" + Port + "/mcp/" + Token + "/" + Uri.EscapeDataString(a.Name); }

        static List<string> SplitArgs(string s)
        {
            var r = new List<string>(); if (string.IsNullOrWhiteSpace(s)) return r;
            var cur = new StringBuilder(); bool q = false, any = false;
            foreach (var c in s)
            {
                if (c == '"') { q = !q; any = true; continue; }
                if (char.IsWhiteSpace(c) && !q) { if (any || cur.Length > 0) r.Add(cur.ToString()); cur.Clear(); any = false; continue; }
                cur.Append(c);
            }
            if (any || cur.Length > 0) r.Add(cur.ToString());
            return r;
        }

        void StartRun(Agent a, string prompt)
        {
            bool resume = a.SessionId != null;
            List<string> args = new List<string>();
            string exe;
            var folder = string.IsNullOrEmpty(a.Folder) ? Cfg.workDir : a.Folder;
            Directory.CreateDirectory(folder);
            List<string> images;
            lock (L)
            {
                a.MessagedThisRun.Clear(); a.RunHadError = false; a.LastResult = ""; a.LastError = ""; a.Runs++;
                images = a.PendingImages.Where(File.Exists).Distinct().ToList(); a.PendingImages.Clear();
            }

            var env = new Dictionary<string, string>();
            if (a.Kind == "claude")
            {
                exe = Cfg.claudePath;
                var cfgFile = Path.Combine(Util.AppDataDir, "run", a.Name + ".mcp.json");
                Directory.CreateDirectory(Path.GetDirectoryName(cfgFile));
                File.WriteAllText(cfgFile, J.Str(J.D("mcpServers", J.D("hub", J.D("type", "http", "url", McpUrl(a))))));
                args.AddRange(new[] { "-p", "--output-format", "stream-json", "--verbose", "--strict-mcp-config", "--mcp-config", cfgFile, "--allowedTools", "mcp__hub", "Read" });
                if (Cfg.claudePermissionMode == "bypassPermissions") args.Add("--dangerously-skip-permissions");
                else { args.Add("--permission-mode"); args.Add(Cfg.claudePermissionMode); }
                var cm = !string.IsNullOrWhiteSpace(a.Model) ? a.Model : Cfg.claudeModel;
                if (!string.IsNullOrWhiteSpace(cm)) { args.Add("--model"); args.Add(cm.Trim()); }
                if (a.Effort != "") { args.Add("--effort"); args.Add(a.Effort); }
                if (resume) { args.Add("--resume"); args.Add(a.SessionId); }
                args.AddRange(SplitArgs(Cfg.claudeExtraArgs));
                env["CLAUDE_CODE_AUTO_COMPACT_WINDOW"] = Cfg.claudeCompactAt > 0 ? (Cfg.claudeCompactAt + a.CompactExtra).ToString() : null;
                env["BASH_MAX_OUTPUT_LENGTH"] = Cfg.toolOutputChars > 0 ? Cfg.toolOutputChars.ToString() : null;
                env["MAX_MCP_OUTPUT_TOKENS"] = Cfg.toolOutputChars > 0 ? Math.Max(8000, Cfg.toolOutputChars / 2).ToString() : null;
            }
            else
            {
                exe = Cfg.codexPath;
                args.Add("exec");
                if (resume) args.Add("resume");
                args.AddRange(new[] { "--json", "--skip-git-repo-check", "--ignore-user-config",
                    "-c", "mcp_servers.hub.url=\"" + McpUrl(a) + "\"",
                    "-c", "mcp_servers.hub.tool_timeout_sec=1900",
                    "-c", "mcp_servers.hub.startup_timeout_sec=60",
                    "-c", "mcp_servers.hub.default_tools_approval_mode=\"approve\"",
                    "-c", "approval_policy=\"never\"",
                    "-c", "sandbox_mode=\"" + Cfg.codexSandbox + "\"",
                    });
                if (Util.IsWindows) { args.Add("-c"); args.Add("windows.sandbox=\"unelevated\""); }
                if (Cfg.codexCompactAt > 0) { args.Add("-c"); args.Add("model_auto_compact_token_limit=" + Cfg.codexCompactAt); }
                if (Cfg.toolOutputChars > 0) { args.Add("-c"); args.Add("tool_output_token_limit=" + Math.Max(1000, Cfg.toolOutputChars / 4)); }
                if (!resume) { args.Add("-s"); args.Add(Cfg.codexSandbox); }
                var ge = a.Effort != "" ? a.Effort : (Models.NormEffort(Cfg.codexEffort) != "" ? Models.NormEffort(Cfg.codexEffort) : "high");
                args.Add("--effort"); args.Add(ge);
                var gm = !string.IsNullOrWhiteSpace(a.Model) ? a.Model : Cfg.codexModel;
                if (!string.IsNullOrWhiteSpace(gm)) { args.Add("-m"); args.Add(gm.Trim()); }
                args.AddRange(SplitArgs(Cfg.codexExtraArgs));
                foreach (var img in images) { args.Add("-i"); args.Add(img); }   // one -i per image: "exec resume" takes a single file per flag
                args.Add("--");
                if (resume) args.Add(a.SessionId);
                args.Add("-");
            }

            LiveRun live;
            try
            {
                var psi = Util.MakeStart(exe, args);
                psi.WorkingDirectory = folder;
                // Windows runs inherit AI Hub's own environment (LiveRun passes none): set it there, and on psi for macOS/Linux
                foreach (var kv in env) { Environment.SetEnvironmentVariable(kv.Key, kv.Value); if (kv.Value != null) psi.Environment[kv.Key] = kv.Value; else psi.Environment.Remove(kv.Key); }
                // the run is detached from AI Hub (it survives an update restart): prompt and output go through files
                var runDir = Path.Combine(Util.AppDataDir, "run", "live");
                Directory.CreateDirectory(runDir);
                live = LiveRun.Start(psi, prompt, Path.Combine(runDir, a.Name + "-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + a.Runs));
                bool pausedMeanwhile;
                lock (L) { a.Live = live; a.Proc = live.Proc; a.Pid = live.Pid; pausedMeanwhile = a.Status == "paused"; if (pausedMeanwhile) { a.PauseRequested = true; a.Interrupted = true; } }
                a.Log.Write("=== run " + a.Runs + " pid " + live.Pid + ": " + psi.FileName + " " + psi.Arguments);
                a.Log.Write("=== prompt:\n" + prompt);
                Log("Run " + a.Runs + " of " + a.Name + " started, pid " + live.Pid + (resume ? " (resume " + a.SessionId + ")" : ""));
                Out(a, (resume ? "Resumed" : "Started") + " run " + a.Runs + " (pid " + live.Pid + ")", "info");
                if (resume) Out(a, prompt, "user");
                FollowRun(a, live);
                if (pausedMeanwhile) Util.KillTree(live.Pid);   // the project was paused while this run was starting
            }
            catch (Exception ex)
            {
                lock (L) { a.Status = "error"; a.LastError = ex.Message; a.Proc = null; a.Pid = 0; }
                Out(a, "Could not start " + exe + ": " + ex.Message, "err");
                AddItem(a.ChatId, "error", a.Name, null, "Could not start " + exe + ": " + ex.Message);
                Log("Failed to start " + a.Name + ": " + ex.Message);
                Changed(a);
                Pump();
                return;
            }
            Changed(a);
        }

        void FollowRun(Agent a, LiveRun live)
        {
            live.Follow(line => OnLine(a, line),
                line => { if (line.Trim().Length > 0) { a.Log.Write("[stderr] " + line); Out(a, line, "dim"); } },
                code => { OnRunEnded(a, code); live.DeleteFiles(); });
        }

        // ---------------------------------------------------------------- restart without stopping the agents
        // An update restart: stop reading the runs (they keep going), save where each one was read up to, and close.
        // The next AI Hub takes the same port and token (the agents' hub URL stays valid) and reads on.
        public bool Detached { get; private set; }

        public void DetachForRestart()
        {
            List<Agent> live;
            lock (L) { Detached = true; live = agents.Where(x => x.Live != null).ToList(); }
            foreach (var a in live) a.Live.Detach();
            foreach (var c in agents.Select(x => x.ChatId).Distinct().ToList()) Store.MarkDirty(c);
            try { Store.Flush(); } catch { }
            Log("Detached from " + live.Count + " running agent(s) for a restart");
        }

        void OnRunEnded(Agent a, int exitCode)
        {
            bool notifyParent = false; string parent = null; string result;
            lock (L)
            {
                a.Proc = null; a.Pid = 0; a.Live = null;
                bool paused = a.PauseRequested; a.PauseRequested = false;
                var sendNow = a.SendNowIds; a.SendNowIds = null;
                if (sendNow != null && !paused && !a.StopRequested)
                {
                    // put the user's messages first, behind a note saying the run was cut for them
                    var first = a.Inbox.Where(m => sendNow.Contains(m.Id)).ToList();
                    foreach (var m in first) a.Inbox.Remove(m);
                    var note = new Msg { Id = nextMsgId++, From = "hub", To = a.Name, ChatId = a.ChatId, Files = new List<string>(),
                        Text = "The user stopped your previous run in the middle of its work to send you the message below right away. First check the state of whatever you were changing (files, Blender, Studio), then take the message into account and continue your task." };
                    messages.Add(note);
                    a.Inbox.InsertRange(0, new[] { note }.Concat(first));
                }
                bool thrash = a.ThrashRetry && !paused && !a.StopRequested; a.ThrashRetry = false;
                if (thrash)
                {
                    var note = new Msg { Id = nextMsgId++, From = "hub", To = a.Name, ChatId = a.ChatId, Files = new List<string>(),
                        Text = "Your memory filled up again right after each compaction, so your run stopped. The hub raised your memory limit to " +
                            (Cfg.claudeCompactAt + a.CompactExtra) / 1000 + "k tokens. Continue your task from where you were. Keep big content out of your memory: " +
                            "read files in parts, filter command output, look at an image only when you must, and do not open the same image twice." };
                    messages.Add(note);
                    a.Inbox.Insert(0, note);
                    a.RunHadError = false; a.LastError = "";
                }
                if (paused) a.Status = "paused";
                else if (a.StopRequested) a.Status = "stopped";
                else if (a.RunHadError || (exitCode != 0 && string.IsNullOrEmpty(a.LastResult))) a.Status = "error";
                else a.Status = "done";
                result = string.IsNullOrEmpty(a.LastResult) ? "(no final text" + (a.LastError != "" ? "; error: " + a.LastError : "") + ")" : a.LastResult;

                foreach (var w in askWaiters.Where(x => x.Target == a.Name && a.DeliveredThisRun.Contains(x.MsgId)).ToList())
                {
                    w.Answer = "(" + a.Name + " finished its run without calling send_message; this is its final output)\n" + result;
                    askWaiters.Remove(w); w.Done.Set();
                }
                bool parentWaiting = agentWaiters.Any(x => x.Target == a.Name && x.Waiter == a.Parent);
                foreach (var w in agentWaiters.Where(x => x.Target == a.Name).ToList()) { agentWaiters.Remove(w); w.Done.Set(); }

                if (!thrash && !paused && !a.StopRequested && a.RunForParent && a.Parent != "user" && !a.MessagedThisRun.Contains(a.Parent) && !parentWaiting)
                { notifyParent = true; parent = a.Parent; }

                if (!paused && !a.StopRequested && a.Inbox.Count > 0 && !queue.Contains(a)) { a.PrevStatus = a.Status; a.Status = "queued"; if (sendNow != null) { queue.Insert(0, a); a.StartNow = true; } else queue.Add(a); }
            }
            ReleaseAllOf(a.Name);
            a.Log.Write("=== run ended, exit code " + exitCode + ", status " + a.Status);
            Log(a.Name + " run " + a.Runs + " ended (exit " + exitCode + ", " + a.Status + ")");
            Out(a, "Run ended: " + a.Status + " (exit code " + exitCode + ")", a.Status == "error" ? "err" : "info");
            if (a.Status == "error") AddItem(a.ChatId, "error", a.Name, null, string.IsNullOrEmpty(a.LastError) ? "Run failed (exit code " + exitCode + "). See the agent panel for details." : a.LastError);
            else if (a.Inbox.Any(m => m.From == "hub" && m.Text.StartsWith("Your memory filled up again"))) AddItem(a.ChatId, "status", a.Name, null, "memory filled up right after compacting: limit raised to " + (Cfg.claudeCompactAt + a.CompactExtra) / 1000 + "k, continuing");
            else AddItem(a.ChatId, "status", a.Name, null, a.Status == "stopped" ? "stopped" : a.Status == "paused" ? "paused" : a.Status == "queued" && a.Inbox.Any(m => m.From == "hub" && m.Text.StartsWith("The user stopped your previous run")) ? "interrupted to read your message now" : "finished");
            Store.MarkDirty(a.ChatId);
            Changed(a);
            if (notifyParent)
            {
                string err;
                PostMessage(a.Name, parent, "[auto] " + a.Name + " finished (" + a.Status + "). Final output:\n" + result, 0, false, null, a.ChatId, out err);
            }
            Pump();
        }

        // ---------------------------------------------------------------- CLI output parsing
        void OnLine(Agent a, string line)
        {
            a.Log.Write(line);
            Dictionary<string, object> o = null;
            var t = line.TrimStart();
            if (t.StartsWith("{")) { try { o = J.Obj(J.Parse(t)); } catch { } }
            if (o == null) { Out(a, line, "dim"); return; }
            try { if (a.Kind == "claude") ParseClaude(a, o); else ParseCodex(a, o); }
            catch (Exception ex) { Out(a, "[parse error " + ex.Message + "] " + Util.Trunc(line, 300), "dim"); }
        }

        static string ContentText(object c)
        {
            if (c == null) return "";
            if (c is string) return (string)c;
            var arr = J.Arr(c);
            if (arr != null)
            {
                var sb = new StringBuilder();
                foreach (var it in arr) { var d = J.Obj(it); if (d != null && J.S_(d, "text") != null) sb.AppendLine(J.S_(d, "text")); else if (d != null) sb.AppendLine("[" + J.S_(d, "type") + "]"); }
                return sb.ToString().TrimEnd();
            }
            var o = J.Obj(c);
            if (o != null && J.Get(o, "content") != null) return ContentText(J.Get(o, "content"));
            return J.Str(c);
        }

        void ParseClaude(Agent a, Dictionary<string, object> o)
        {
            var type = J.S_(o, "type");
            var sid = J.S_(o, "session_id");
            if (sid != null && a.SessionId != sid) { lock (L) a.SessionId = sid; }
            if (type == "rate_limit_event") { Usage.FromClaude(o); return; }
            if (type == "system")
            {
                if (J.S_(o, "subtype") == "init")
                {
                    var servers = J.Arr(J.Get(o, "mcp_servers")) ?? new object[0];
                    var st = string.Join(", ", servers.Select(x => J.S_(J.Obj(x), "name") + "=" + J.S_(J.Obj(x), "status")));
                    Out(a, "Session " + sid + ", model " + J.S_(o, "model") + ", MCP: " + st, "info");
                }
                return;
            }
            if (type == "assistant")
            {
                var mu = J.Obj(J.Get(J.O(o, "message"), "usage"));
                if (mu != null) { long cx = 0; foreach (var k in new[] { "input_tokens", "cache_read_input_tokens", "cache_creation_input_tokens" }) { var v = J.Get(mu, k); if (v != null) try { cx += Convert.ToInt64(v); } catch { } } if (cx > 0) a.Context = (int)Math.Min(int.MaxValue, cx); }
                foreach (var it in J.Arr(J.Get(J.O(o, "message"), "content")) ?? new object[0])
                {
                    var c = J.Obj(it); if (c == null) continue;
                    var ct = J.S_(c, "type");
                    if (ct == "text") { Out(a, J.S_(c, "text"), "text"); AddItem(a.ChatId, "agent", a.Name, null, J.S_(c, "text")); }
                    else if (ct == "tool_use")
                    {
                        var tn = J.S_(c, "name") ?? "";
                        Out(a, "-> " + tn + " " + Util.Trunc(J.Str(J.Get(c, "input")), 600), "tool");
                        ToolItem(a, tn.StartsWith("mcp__hub__") ? tn.Substring(10) : tn.StartsWith("mcp__") ? tn.Substring(5) : tn, J.Obj(J.Get(c, "input")));
                    }
                }
                return;
            }
            if (type == "user")
            {
                foreach (var it in J.Arr(J.Get(J.O(o, "message"), "content")) ?? new object[0])
                {
                    var c = J.Obj(it); if (c == null || J.S_(c, "type") != "tool_result") continue;
                    bool err = J.B(c, "is_error", false);
                    Out(a, "<- " + Util.Trunc(ContentText(J.Get(c, "content")), 800), err ? "err" : "result");
                }
                return;
            }
            if (type == "result")
            {
                Tokens.Add(a, Tokens.FromClaude(o)); Store.MarkDirty(a.ChatId);
                bool isErr = J.B(o, "is_error", false);
                var r = J.S_(o, "result") ?? "";
                lock (L)
                {
                    a.LastResult = r; if (isErr) { a.RunHadError = true; a.LastError = r; }
                    // memory refilled right after each compaction: what stays after a compaction (system prompt, tools,
                    // summary) left too little room under the limit. Raise this agent's limit and restart it.
                    if (r.Contains("Autocompact is thrashing") && Cfg.claudeCompactAt > 0 && Cfg.claudeCompactAt + a.CompactExtra < 600000)
                    { a.CompactExtra += 80000; a.ThrashRetry = true; }
                }
                var cost = J.Get(o, "total_cost_usd");
                var denied = J.Arr(J.Get(o, "permission_denials")) ?? new object[0];
                if (denied.Length > 0)
                {
                    var lines = new List<string>();
                    foreach (var d in denied)
                    {
                        var dd = d as Dictionary<string, object>; if (dd == null) continue;
                        var inp = J.Get(dd, "tool_input") as Dictionary<string, object>;
                        var what = inp == null ? "" : (J.S_(inp, "command") ?? J.S_(inp, "file_path") ?? J.S_(inp, "url") ?? "");
                        lines.Add("- " + J.S_(dd, "tool_name") + ": " + Util.Trunc(what, 200));
                    }
                    Out(a, "Refused " + denied.Length + " tool call(s) for lack of permission (Claude permission mode: " + Cfg.claudePermissionMode + ". Settings > Claude permission mode \"auto\" lets normal commands through):\n" + string.Join("\n", lines), "err");
                }
                Out(a, "Final (" + J.S_(o, "subtype") + (cost != null ? ", est. $" + Convert.ToDouble(cost).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "") + "): " + r, isErr ? "err" : "final");
            }
        }

        void ParseCodex(Agent a, Dictionary<string, object> o)
        {
            var type = J.S_(o, "type") ?? "";
            if (type == "thread.started")
            {
                var tid = J.S_(o, "thread_id");
                if (tid != null) lock (L) a.SessionId = tid;
                Out(a, "Thread " + tid, "info");
                return;
            }
            if (type == "item.started" || type == "item.completed" || type == "item.updated")
            {
                var it = J.O(o, "item"); if (it == null) return;
                var itype = J.S_(it, "type") ?? J.S_(it, "item_type");
                bool done = type == "item.completed";
                switch (itype)
                {
                    case "agent_message":
                        if (done) { var txt = J.S_(it, "text") ?? ""; lock (L) a.LastResult = txt; Out(a, txt, "text"); AddItem(a.ChatId, "agent", a.Name, null, txt); }
                        break;
                    case "reasoning":
                        if (done) Out(a, "(thinking) " + Util.Trunc(J.S_(it, "text"), 400), "dim");
                        break;
                    case "mcp_tool_call":
                        if (type == "item.started")
                        {
                            Out(a, "-> " + J.S_(it, "server") + "." + J.S_(it, "tool") + " " + Util.Trunc(J.Str(J.Get(it, "arguments")), 600), "tool");
                            ToolItem(a, J.S_(it, "server") == "hub" ? J.S_(it, "tool") : J.S_(it, "server") + "." + J.S_(it, "tool"), J.Obj(J.Get(it, "arguments")));
                        }
                        else if (done)
                        {
                            var err = J.Get(it, "error");
                            if (err != null) Out(a, "<- error: " + (J.Obj(err) != null ? J.S_(J.Obj(err), "message") : J.Str(err)), "err");
                            else Out(a, "<- " + Util.Trunc(ContentText(J.Get(it, "result")), 800), "result");
                        }
                        break;
                    case "command_execution":
                        if (type == "item.started") { Out(a, "$ " + J.S_(it, "command"), "tool"); AddItem(a.ChatId, "tool", a.Name, null, "ran  " + Util.Trunc(J.S_(it, "command"), 160)); }
                        else if (done) Out(a, "exit " + J.S_(it, "exit_code") + ": " + Util.Trunc(J.S_(it, "aggregated_output"), 800), "result");
                        break;
                    case "error":
                        if (done) Out(a, J.S_(it, "message"), "err");
                        break;
                    default:
                        if (done) Out(a, "[" + itype + "] " + Util.Trunc(J.Str(it), 400), "dim");
                        break;
                }
                return;
            }
            if (type == "turn.completed")
            {
                { var tot = Tokens.FromCodex(o); if (tot != null) { Tokens.Add(a, Tokens.CodexTurn(a, tot, a.SessionId)); Store.MarkDirty(a.ChatId); } }
                var u = J.O(o, "usage");
                Out(a, "Final: " + a.LastResult + (u != null ? "   (tokens in " + J.S_(u, "input_tokens") + ", out " + J.S_(u, "output_tokens") + ")" : ""), "final");
                return;
            }
            if (type == "turn.failed" || type == "error")
            {
                var msg = J.S_(o, "message") ?? J.S_(J.O(o, "error"), "message") ?? J.Str(o);
                lock (L) { a.LastError = msg; if (type == "turn.failed") a.RunHadError = true; }
                Out(a, msg, "err");
                return;
            }
            if (type != "turn.started") Out(a, "[" + type + "]", "dim");
        }

        static readonly HashSet<string> QuietTools = new HashSet<string> { "send_message", "ask", "read_inbox", "list_agents", "spawn_agent", "wait_for_agent", "share_file" };

        /// <summary>A compact "used a tool" row in the chat (hub messaging tools are shown by their own items).</summary>
        void ToolItem(Agent a, string tool, Dictionary<string, object> input)
        {
            if (string.IsNullOrEmpty(tool) || QuietTools.Contains(tool)) return;
            string detail = "";
            if (input != null)
            {
                foreach (var k in new[] { "file_path", "path", "command", "pattern", "url", "text", "query" })
                    if (J.S_(input, k) != null) { detail = J.S_(input, k); break; }
                if (detail == "" && input.Count > 0) detail = J.Str(input);
            }
            AddItem(a.ChatId, "tool", a.Name, null, tool + (detail != "" ? "  " + Util.Trunc(detail.Replace("\n", " "), 140) : ""));
        }

        void Out(Agent a, string text, string kind)
        {
            var ol = new OutLine { Text = text ?? "", Kind = kind };
            lock (L) { a.Output.Add(ol); if (a.Output.Count > 5000) a.Output.RemoveRange(0, 500); }
            var h = AgentOutput; if (h != null) h(a, ol);
        }

        void Changed(Agent a) { var h = AgentChanged; if (h != null) h(a); }

        // ---------------------------------------------------------------- HTTP / MCP endpoint
        HttpResp Handle(HttpReq r)
        {
            var path = r.Path; int qi = path.IndexOf('?'); if (qi >= 0) path = path.Substring(0, qi);
            var seg = path.Trim('/').Split('/');
            if (seg.Length >= 3 && seg[0] == "mcp")
            {
                if (seg[1] != Token) return HttpResp.Code(403, "bad token");
                var agentName = Uri.UnescapeDataString(seg[2]);
                if (r.Method == "GET") return HttpResp.Code(405, "no SSE stream; use POST");
                if (r.Method == "DELETE") return HttpResp.Code(200, "");
                if (r.Method != "POST") return HttpResp.Code(405, "");
                return McpPost(agentName, r);
            }
            if (seg.Length >= 3 && seg[0] == "api")
            {
                if (seg[1] != Token) return HttpResp.Code(403, "bad token");
                return Api(seg[2], r);
            }
            return HttpResp.Code(404, "AI Hub");
        }

        HttpResp McpPost(string agentName, HttpReq r)
        {
            object parsed;
            try { parsed = J.Parse(r.BodyText); }
            catch { return HttpResp.Json(J.Str(J.D("jsonrpc", "2.0", "id", null, "error", J.D("code", -32700, "message", "parse error")))); }
            var batch = J.Arr(parsed);
            if (batch != null)
            {
                var outs = new List<object>();
                foreach (var b in batch) { var res = McpOne(agentName, J.Obj(b)); if (res != null) outs.Add(res); }
                if (outs.Count == 0) return HttpResp.Code(202, "");
                return HttpResp.Json(J.Str(outs.ToArray()));
            }
            var one = McpOne(agentName, J.Obj(parsed));
            if (one == null) return HttpResp.Code(202, "");
            return HttpResp.Json(J.Str(one));
        }

        Dictionary<string, object> McpOne(string agentName, Dictionary<string, object> m)
        {
            if (m == null) return null;
            var id = J.Get(m, "id");
            var method = J.S_(m, "method");
            if (method == null) return null;                 // a response from the client: ignore
            if (id == null) return null;                     // notification
            var p = J.O(m, "params") ?? J.D();
            try
            {
                object result;
                switch (method)
                {
                    case "initialize":
                        result = J.D("protocolVersion", J.S_(p, "protocolVersion") ?? "2025-06-18",
                            "capabilities", J.D("tools", J.D("listChanged", false)),
                            "serverInfo", J.D("name", "ai-hub", "version", "1.0.0"),
                            "instructions", "AI Hub: message other AI agents, spawn agents, and use shared MCP tools.");
                        Log("MCP initialize from " + agentName + " (" + J.S_(J.O(p, "clientInfo"), "name") + ")");
                        break;
                    case "ping": result = J.D(); break;
                    case "tools/list": result = J.D("tools", ToolList().ToArray()); break;
                    case "tools/call":
                        result = CallTool(agentName, J.S_(p, "name"), J.O(p, "arguments") ?? J.D());
                        break;
                    case "resources/list": result = J.D("resources", new object[0]); break;
                    case "prompts/list": result = J.D("prompts", new object[0]); break;
                    default:
                        return J.D("jsonrpc", "2.0", "id", id, "error", J.D("code", -32601, "message", "method not found: " + method));
                }
                return J.D("jsonrpc", "2.0", "id", id, "result", result);
            }
            catch (Exception ex)
            {
                return J.D("jsonrpc", "2.0", "id", id, "error", J.D("code", -32603, "message", ex.Message));
            }
        }

        static Dictionary<string, object> Schema(params object[] props)
        {
            // props: name, type, description, required(bool) ...
            var pr = new Dictionary<string, object>(); var req = new List<object>();
            for (int i = 0; i + 3 < props.Length; i += 4)
            {
                var n = (string)props[i]; var t = props[i + 1]; var d = (string)props[i + 2]; var rq = (bool)props[i + 3];
                var s = J.D("description", d);
                if (t is string[]) { s["type"] = "string"; s["enum"] = ((string[])t).Cast<object>().ToArray(); }
                else if ((string)t == "array") { s["type"] = "array"; s["items"] = J.D("type", "string"); }
                else s["type"] = t;
                pr[n] = s; if (rq) req.Add(n);
            }
            return J.D("type", "object", "properties", pr, "required", req.ToArray());
        }

        static Dictionary<string, object> Tool(string name, string desc, Dictionary<string, object> schema)
        { return J.D("name", name, "description", desc, "inputSchema", schema); }

        List<Dictionary<string, object>> ToolList()
        {
            var list = new List<Dictionary<string, object>>
            {
                Tool("list_agents", "The agents of your chat that matter now: working ones, your parent and your helpers (all=true for every agent of the chat).", Schema("all", "boolean", "List every agent of the chat, finished ones included", false)),
                Tool("skill_list", "Skills of this project: reusable know-how agents wrote down (name and when to use it). Check it before a task.", Schema()),
                Tool("skill_read", "Read one skill of this project (steps, commands, gotchas).", Schema("name", "string", "Skill name from skill_list", true)),
                Tool("skill_save", "Save (or improve) a skill: something you worked out that will help again - a procedure, a fix that took effort, a gotcha, the right settings. Same name = replace it.",
                    Schema("name", "string", "Short name: letters, digits, dashes (e.g. blender-bake-normals)", true, "description", "string", "One line: what it does and when to use it", true, "body", "string", "Markdown: the steps, exact commands or code, pitfalls, how to check it worked", true)),
                Tool("send_message", "Send a message to another agent by name (or to \"user\"). Agents of your chat are in list_agents; an agent of another chat can be reached by its exact name when the user mentions it. Use it to answer questions other agents ask you. Optional files: paths of images/files to pass along.",
                    Schema("to", "string", "Agent name, or \"user\"", true, "text", "string", "Message text", true, "files", "array", "Optional file paths (absolute or relative to the project folder)", false, "in_reply_to", "integer", "Optional id of the message you are answering", false)),
                Tool("read_inbox", "Return and clear the messages other agents or the user sent you.", Schema()),
                Tool("ask", "Send a question to another agent and wait for its reply (it answers with send_message). If that agent is idle, the hub wakes it up.",
                    Schema("to", "string", "Agent name", true, "question", "string", "Your question", true, "files", "array", "Optional file paths to attach", false, "timeout_s", "integer", "Seconds to wait (default 300, max 1800)", false)),
                Tool("share_file", "Show a file you created (image, HTML page, document, code...) to the user in the chat, with a live preview that refreshes when the file changes.",
                    Schema("path", "string", "File path (absolute or relative to the project folder)", true, "caption", "string", "Short description", false)),
                Tool("spawn_agent", "Start a new helper agent that runs in parallel. kind is \"claude\" or \"gpt\". Returns its name. Its final answer is sent to you automatically when it finishes; or call wait_for_agent.",
                    Schema("kind", new[] { "claude", "gpt" }, "Which AI to start", true, "name", "string", "Short name, e.g. researcher", true, "task", "string", "Full, self-contained task for the new agent", true,
                        "model", "string", "Optional model id (default: the hub's default). Available: " + Models.Catalog(), false,
                        "effort", new[] { "low", "medium", "high", "xhigh", "max" }, "Reasoning effort (GPT default high, Claude default its own). Use xhigh/max for modelling, art and hard problems.", false)),
                Tool("control_status", "Who has the hand on each single-writer server (Roblox Studio, Blender...). Only the holder can call that server's tools.", Schema()),
                Tool("take_control", "Take the hand on a single-writer server (e.g. Roblox_Studio) if nobody holds it. Using one of its tools does the same automatically.",
                    Schema("server", "string", "Server name, e.g. Roblox_Studio", true)),
                Tool("release_control", "Give back the hand on a server you hold, optionally straight to another agent (give_to). It is also released when your run ends.",
                    Schema("server", "string", "Server name", true, "give_to", "string", "Optional agent name to hand it to", false)),
                Tool("wait_for_agent", "Wait until an agent finishes its current run and return its final output.",
                    Schema("name", "string", "Agent name", true, "timeout_s", "integer", "Seconds to wait (default 600, max 1800)", false)),
            };
            list.Add(Tool("todo_list", "Show the task list of your chat (tree of tasks and sub tasks with id, status, progress, owner). The user watches it live.", Schema("open_only", "boolean", "Only tasks not finished yet", false)));
            list.Add(Tool("todo_add", "Add a task to your chat's task list, or a sub task under parent (any depth). Returns its id.",
                Schema("title", "string", "Short task title", true, "parent", "integer", "Id of the parent task (omit for a top-level task)", false, "note", "string", "Optional details", false, "owner", "string", "Agent doing it (default: you)", false)));
            list.Add(Tool("todo_update", "Update a task of your chat: status (todo, doing, done, blocked, skipped), progress 0-100, note, title or owner. Starting a sub task starts its parents.",
                Schema("id", "integer", "Task id", true, "status", new[] { "todo", "doing", "done", "blocked", "skipped" }, "New status", false, "progress", "integer", "Percent done, 0-100", false, "note", "string", "Short note on where it stands", false, "title", "string", "New title", false, "owner", "string", "Agent doing it", false)));
            list.Add(Tool("todo_remove", "Remove a task and its sub tasks from your chat's task list (for example a message that was not a task).", Schema("id", "integer", "Task id", true)));
            list.AddRange(FileTools());
            foreach (var d in downstreams)
            {
                d.Ready.WaitOne(20000);
                foreach (var t in d.Tools)
                {
                    var copy = new Dictionary<string, object>(t);
                    copy["name"] = SafeToolName(d.Cfg.name, J.S_(t, "name"));
                    bool bg = d.Cfg.singleWriter && IsFileTool(t);
                    copy["description"] = "[" + d.Cfg.name + (bg ? ", background: runs in parallel with other agents, no hand needed (claim_file the files you build)" : d.Cfg.singleWriter ? ", one agent at a time: the first to use it takes the hand (see control_status)" : ", shared") + "] " + (J.S_(t, "description") ?? "");
                    if (J.Get(copy, "inputSchema") == null) copy["inputSchema"] = J.D("type", "object");
                    list.Add(copy);
                }
            }
            return list;
        }

        static Dictionary<string, object> Text(string s, bool err = false)
        {
            return J.D("content", new object[] { J.D("type", "text", "text", s) }, "isError", err);
        }

        static List<string> FilesArg(Agent me, Dictionary<string, object> a, out string err)
        {
            err = null;
            var res = new List<string>();
            var arr = J.Arr(J.Get(a, "files"));
            if (arr == null && J.Get(a, "files") is string) arr = new object[] { J.Get(a, "files") };
            if (arr == null) return res;
            foreach (var o in arr)
            {
                var p = ResolvePath(me, o as string);
                if (p == null || !File.Exists(p)) { err = "File not found: " + o + " (project folder: " + me.Folder + ")"; return null; }
                res.Add(p);
            }
            return res;
        }

        Dictionary<string, object> CallTool(string caller, string name, Dictionary<string, object> a)
        {
            var me = Find(caller);
            if (me == null) return Text("Unknown agent " + caller, true);
            Log(caller + " called " + name + " " + Util.Trunc(J.Str(a), 300));
            string err;
            switch (name)
            {
                case "todo_list":
                    return Text(Todos.Text(me.ChatId, J.B(a, "open_only", false)));
                case "todo_add":
                    {
                        var t = Todos.Add(me.ChatId, J.S_(a, "title"), J.I(a, "parent", 0), J.S_(a, "note"), J.S_(a, "owner") ?? caller, caller, out err);
                        if (t == null) return Text(err, true);
                        return Text("Added task #" + t.id + (t.parent != 0 ? " under #" + t.parent : "") + ".");
                    }
                case "todo_update":
                    {
                        var pr = J.Get(a, "progress"); int? prog = pr == null ? (int?)null : J.I(a, "progress", 0);
                        var t = Todos.Update(me.ChatId, J.I(a, "id", 0), J.S_(a, "status"), prog, J.S_(a, "title"), J.S_(a, "note"), J.S_(a, "owner"), out err);
                        if (t == null) return Text(err, true);
                        return Text("Task #" + t.id + " is " + t.status + (t.progress >= 0 && t.status != "done" ? " (" + t.progress + "%)" : "") + ".");
                    }
                case "todo_remove":
                    {
                        int n = Todos.Remove(me.ChatId, J.I(a, "id", 0), out err);
                        if (err != null) return Text(err, true);
                        return Text("Removed " + n + " task" + (n == 1 ? "" : "s") + ".");
                    }
                case "list_agents":
                    {
                        var sb = new StringBuilder();
                        bool everyone = J.B(a, "all", false);
                        var chatAgents = AgentsOf(me.ChatId);
                        var shown = everyone ? chatAgents : chatAgents.Where(x => ActiveForAll(x) || x == me || x.Name == me.Parent || x.Parent == me.Name).ToList();
                        foreach (var x in shown)
                            sb.AppendLine(x.Name + " | " + x.KindLabel + " | " + x.Status + (x.Parent != "user" ? " | parent " + x.Parent : "") + (x.Name == caller ? " | (you)" : "") + " | " + Util.Trunc(x.Task.Replace("\n", " "), everyone ? 60 : 90));
                        if (!everyone && chatAgents.Count > shown.Count) sb.AppendLine("(" + (chatAgents.Count - shown.Count) + " finished agents not shown: all=true lists them)");
                        if (downstreams.Any(x => x.Cfg.singleWriter)) sb.AppendLine("Control: " + ControlReport().Replace("\n", " | "));
                        return Text(sb.ToString().TrimEnd());
                    }
                case "skill_list":
                    {
                        var idx = Skills.Index(me.Folder, 400);
                        return Text(idx == "" ? "No skill yet in this project. When you work something out that will help again, save it with skill_save." : "Skills of this project (skill_read to open one):" + idx);
                    }
                case "skill_read":
                    {
                        var body = Skills.Read(me.Folder, J.S_(a, "name"), out err);
                        return err != null ? Text(err, true) : Text(body);
                    }
                case "skill_save":
                    {
                        var path = Skills.Save(me.Folder, J.S_(a, "name"), J.S_(a, "description"), J.S_(a, "body"), me.Name, out err);
                        if (err != null) return Text(err, true);
                        Out(me, "Saved skill " + path, "info");
                        AddItem(me.ChatId, "status", me.Name, null, "saved the skill \"" + Skills.Slug(J.S_(a, "name")) + "\"");
                        return Text("Saved: " + path + ". Every agent of this project can use it now.");
                    }
                case "send_message":
                    {
                        var files = FilesArg(me, a, out err);
                        if (err != null) return Text(err, true);
                        var m = PostMessage(me.Name, J.S_(a, "to"), J.S_(a, "text"), J.I(a, "in_reply_to", 0), false, files, me.ChatId, out err);
                        return err != null ? Text(err, true) : Text("Sent (message #" + m.Id + " to " + m.To + ")" + (m.Note != "" ? ", delivered as " + m.Note : "") + ".");
                    }
                case "read_inbox":
                    {
                        List<Msg> list;
                        lock (L) { list = me.Inbox.ToList(); me.Inbox.Clear(); foreach (var m in list) me.DeliveredThisRun.Add(m.Id); }
                        if (list.Count > 0) { var h = MessagesRead; if (h != null) h(list.Select(m => m.Id).ToList()); }
                        return Text(list.Count == 0 ? "No new messages." : FormatMsgs(list));
                    }
                case "ask":
                    {
                        var to = J.S_(a, "to"); var q = J.S_(a, "question");
                        int timeout = Math.Max(5, Math.Min(1800, J.I(a, "timeout_s", 300)));
                        var target = Find(to);
                        if (target == null) return Text("No agent named \"" + to + "\". Use list_agents.", true);
                        if (target == me) return Text("You cannot ask yourself.", true);
                        var files = FilesArg(me, a, out err);
                        if (err != null) return Text(err, true);
                        AskWaiter w;
                        lock (L)
                        {
                            if (askWaiters.Any(x => x.Asker == target.Name && x.Target == me.Name))
                                return Text(target.Name + " is already waiting for an answer from you. Answer it with send_message instead of asking.", true);
                            w = new AskWaiter { Asker = me.Name, Target = target.Name, MsgId = -1 };
                            askWaiters.Add(w);
                        }
                        var m = PostMessage(me.Name, target.Name, q, 0, true, files, me.ChatId, out err);
                        if (err != null) { lock (L) askWaiters.Remove(w); return Text(err, true); }
                        lock (L) { if (w.Answer == null) w.MsgId = m.Id; }
                        bool ok = w.Done.WaitOne(TimeSpan.FromSeconds(timeout));
                        lock (L) askWaiters.Remove(w);
                        if (!ok || w.Answer == null) return Text("No reply from " + target.Name + " within " + timeout + " s. It may still answer later in your inbox (read_inbox).", true);
                        return Text("Reply from " + target.Name + ":\n" + w.Answer);
                    }
                case "spawn_agent":
                    {
                        var na = StartAgent(me.ChatId, J.S_(a, "kind"), J.S_(a, "name"), J.S_(a, "task"), me.Name, me.Depth + 1, null, J.S_(a, "model"), out err, J.S_(a, "effort"));
                        return err != null ? Text(err, true) : Text("Started agent \"" + na.Name + "\" (" + na.KindLabel + "). Its final answer will be sent to you as a message, or call wait_for_agent(\"" + na.Name + "\").");
                    }
                case "wait_for_agent":
                    {
                        var target = Find(J.S_(a, "name"));
                        if (target == null || target.ChatId != me.ChatId) return Text("No agent named \"" + J.S_(a, "name") + "\" in your chat.", true);
                        if (target == me) return Text("You cannot wait for yourself.", true);
                        int timeout = Math.Max(5, Math.Min(1800, J.I(a, "timeout_s", 600)));
                        AgentWaiter w = null;
                        lock (L)
                        {
                            if (target.Active) { w = new AgentWaiter { Waiter = me.Name, Target = target.Name }; agentWaiters.Add(w); }
                        }
                        if (w != null && !w.Done.WaitOne(TimeSpan.FromSeconds(timeout)))
                        {
                            lock (L) agentWaiters.Remove(w);
                            return Text(target.Name + " is still " + target.Status + " after " + timeout + " s.", true);
                        }
                        lock (L) me.MessagedThisRun.Add(target.Name);
                        return Text(target.Name + " is " + target.Status + ". Final output:\n" + (string.IsNullOrEmpty(target.LastResult) ? "(none)" : target.LastResult));
                    }
                case "control_status":
                    return Text(ControlReport());
                case "take_control":
                    {
                        var d = FindServer(J.S_(a, "server") ?? "");
                        if (d == null || !d.Cfg.singleWriter) return Text("No single-writer server named \"" + J.S_(a, "server") + "\". " + ControlReport(), true);
                        var refused = TryTake(d.Cfg.name, me.Name, true);
                        return refused != null ? Text(refused, true) : Text("You have the hand on " + d.Cfg.name + ". Release it with release_control when you are done (it is also released when your run ends).");
                    }
                case "release_control":
                    {
                        var d = FindServer(J.S_(a, "server") ?? "");
                        if (d == null) return Text("No server named \"" + J.S_(a, "server") + "\".", true);
                        var giveTo = J.S_(a, "give_to");
                        Agent next = string.IsNullOrEmpty(giveTo) ? null : Find(giveTo);
                        if (!string.IsNullOrEmpty(giveTo) && (next == null || next.ChatId != me.ChatId)) return Text("No agent named \"" + giveTo + "\" in your chat.", true);
                        lock (L)
                        {
                            var l = LeaseOf(d.Cfg.name);
                            if (l == null || l.Owner != me.Name) return Text("You do not hold " + d.Cfg.name + ". " + LeaseLine(d.Cfg.name, l), true);
                            if (next != null) { l.Owner = next.Name; l.Since = DateTime.Now; l.LastUse = DateTime.Now; }
                            else leases.Remove(d.Cfg.name);
                        }
                        Log(me.Name + " released " + d.Cfg.name + (next != null ? " to " + next.Name : ""));
                        ControlChanged(d.Cfg.name);
                        if (next != null) { string e2; PostMessage(me.Name, next.Name, "[auto] You now have the hand on " + d.Cfg.name + ".", 0, false, null, me.ChatId, out e2); }
                        return Text(next != null ? "Handed " + d.Cfg.name + " to " + next.Name + "." : "Released " + d.Cfg.name + ".");
                    }
                case "share_file":
                    {
                        var path = ResolvePath(me, J.S_(a, "path"));
                        if (path == null || !File.Exists(path)) return Text("File not found: " + J.S_(a, "path") + " (project folder: " + me.Folder + ")", true);
                        AddItem(me.ChatId, "file", me.Name, "user", J.S_(a, "caption") ?? "", new[] { path });
                        return Text("Shared " + path + " with the user (live preview in the chat).");
                    }
            }
            if (FileToolNames.Contains(name)) return FileToolCall(name, me, a);
            foreach (var d in downstreams)
            {
                foreach (var t in d.Tools)
                {
                    if (SafeToolName(d.Cfg.name, J.S_(t, "name")) != name) continue;
                    if (d.Cfg.singleWriter && IsFileTool(t))
                    {
                        var fr = CallFileTool(d, J.S_(t, "name"), a, me);
                        Log(caller + " <- " + d.Cfg.name + "." + J.S_(t, "name") + " (background): " + Util.Trunc(ContentText(J.Get(fr, "content")), 200));
                        return fr;
                    }
                    if (d.Cfg.singleWriter)
                    {
                        var refused = TryTake(d.Cfg.name, me.Name, true);
                        if (refused != null) return Text(refused, true);
                    }
                    var res = d.CallTool(J.S_(t, "name"), a, 1800 * 1000);
                    Log(caller + " <- " + d.Cfg.name + "." + J.S_(t, "name") + ": " + Util.Trunc(ContentText(J.Get(res, "content")), 200));
                    return res;
                }
            }
            return Text("Unknown tool: " + name, true);
        }

        // ---------------------------------------------------------------- local control API (for scripting / tests)
        HttpResp Api(string op, HttpReq r)
        {
            var b = J.Obj(r.Body.Length > 0 ? J.Parse(r.BodyText) : null) ?? J.D();
            string err = null;
            switch (op)
            {
                case "start":
                    {
                        var chat = J.S_(b, "chat") ?? Store.Projects.SelectMany(p => p.chats).Select(c => c.id).FirstOrDefault();
                        var fl = (J.Arr(J.Get(b, "files")) ?? new object[0]).Select(x => (string)x).ToList();
                        var a = StartAgent(chat, J.S_(b, "kind"), J.S_(b, "name"), J.S_(b, "task"), "user", 0, fl, J.S_(b, "model"), out err, J.S_(b, "effort"));
                        return HttpResp.Json(J.Str(J.D("ok", err == null, "error", err, "name", a != null ? a.Name : null)));
                    }
                case "send":
                    SendFromUser(J.S_(b, "to"), J.S_(b, "text"), (J.Arr(J.Get(b, "files")) ?? new object[0]).Select(x => (string)x).ToList(), out err);
                    return HttpResp.Json(J.Str(J.D("ok", err == null, "error", err)));
                case "effort":
                    {
                        var ag = Find(J.S_(b, "name"));
                        if (ag == null) return HttpResp.Json(J.Str(J.D("ok", false, "error", "no such agent")));
                        SetEffort(ag, J.S_(b, "effort"));
                        return HttpResp.Json(J.Str(J.D("ok", true, "effort", ag.Effort)));
                    }
                case "cancel":
                    {
                        // {id}: cancel the user's message #id if its recipients have not read it yet
                        int id = J.I(b, "id", 0);
                        var item = Store.Projects.SelectMany(p => p.chats).SelectMany(c => Store.ItemsOf(c.id))
                            .FirstOrDefault(x => x.type == "user" && x.session == SessionTag && x.msgs != null && x.msgs.Contains(id));
                        if (item == null) return HttpResp.Json(J.Str(J.D("ok", false, "error", "no message #" + id + " from the user in this session")));
                        string cerr; var who = CancelItem(item, out cerr);
                        return HttpResp.Json(J.Str(cerr != null ? J.D("ok", false, "error", cerr) : J.D("ok", true, "cancelledFor", who)));
                    }
                case "sendnow":
                    {
                        // {to, text}: send, then "Send now": recipients stop their current run and start again with it
                        SendFromUser(J.S_(b, "to"), J.S_(b, "text"), new List<string>(), out err);
                        if (err != null) return HttpResp.Json(J.Str(J.D("ok", false, "error", err)));
                        int last; lock (L) last = agents.SelectMany(x => x.Inbox).Where(m => m.From == "user").Select(m => m.Id).DefaultIfEmpty(0).Max();
                        var item = last == 0 ? null : Store.Projects.SelectMany(p => p.chats).SelectMany(c => Store.ItemsOf(c.id))
                            .FirstOrDefault(x => x.type == "user" && x.session == SessionTag && x.msgs != null && x.msgs.Contains(last));
                        if (item == null) return HttpResp.Json(J.Str(J.D("ok", true, "now", new string[0], "note", "already read")));
                        string nerr; var who = SendNow(item, out nerr);
                        return HttpResp.Json(J.Str(nerr != null ? J.D("ok", false, "error", nerr) : J.D("ok", true, "now", who)));
                    }
                case "task":
                    {
                        // {chat, text}: give a task to a chat, as the Tasks panel does (a new agent takes it)
                        var t = GiveTask(J.S_(b, "chat"), J.S_(b, "text"), out err);
                        return HttpResp.Json(J.Str(err != null ? J.D("ok", false, "error", err) : J.D("ok", true, "task", t != null ? t.id : 0, "owner", t != null ? t.owner : "")));
                    }
                case "ui":
                    { var h = UiCommand; if (h != null) h(J.S_(b, "op"), J.S_(b, "arg")); return HttpResp.Json(J.Str(J.D("ok", true))); }
                case "control":
                    {
                        // {server, hold:true|false}: hold for "user" (fails if an agent holds it, unless force:true), or free it
                        var d = FindServer(J.S_(b, "server") ?? "");
                        if (d == null || !d.Cfg.singleWriter) return HttpResp.Json(J.Str(J.D("ok", false, "error", "no single-writer server " + J.S_(b, "server"))));
                        bool hold = !(J.Get(b, "hold") is bool) || (bool)J.Get(b, "hold");
                        bool force = J.Get(b, "force") is bool && (bool)J.Get(b, "force");
                        string error = null;
                        lock (L)
                        {
                            var l = LeaseOf(d.Cfg.name);
                            if (hold)
                            {
                                if (l != null && l.Owner != "user" && !force) error = LeaseLine(d.Cfg.name, l);
                                else leases[d.Cfg.name] = new Lease { Owner = "user", Since = DateTime.Now, LastUse = DateTime.Now };
                            }
                            else if (l != null && (l.Owner == "user" || force)) leases.Remove(d.Cfg.name);
                        }
                        if (error == null) { Log("Control API: " + d.Cfg.name + (hold ? " held by user" : " freed")); ControlChanged(d.Cfg.name); }
                        return HttpResp.Json(J.Str(J.D("ok", error == null, "error", error, "control", ControlReport())));
                    }
                case "pause":
                case "resume":
                    {
                        // {project: id or name}
                        var key = J.S_(b, "project") ?? "";
                        Project pr; lock (Store.L) pr = Store.Projects.FirstOrDefault(p => p.id == key) ?? Store.Projects.FirstOrDefault(p => string.Equals(p.name, key, StringComparison.OrdinalIgnoreCase));
                        if (pr == null) return HttpResp.Json(J.Str(J.D("ok", false, "error", "No project " + key)));
                        int n = op == "pause" ? PauseProject(pr.id) : ResumeProject(pr.id);
                        var h = UiCommand; if (h != null) h("refresh", pr.id);
                        return HttpResp.Json(J.Str(J.D("ok", true, "agents", n)));
                    }
                case "stop":
                    if (J.S_(b, "name") == null) StopAll(); else Stop(J.S_(b, "name"));
                    return HttpResp.Json(J.Str(J.D("ok", true)));
                case "state":
                    {
                        object[] ag; lock (L) ag = Agents.Select(x => (object)J.D("name", x.Name, "chat", x.ChatId, "kind", x.Kind, "model", x.Model, "effort", x.Effort, "status", x.Status, "parent", x.Parent, "depth", x.Depth, "runs", x.Runs, "session", x.SessionId, "lastResult", x.LastResult, "inbox", x.Inbox.Select(m => (object)m.Id).ToArray())).ToArray();
                        var ms = Messages.Select(x => (object)J.D("id", x.Id, "from", x.From, "to", x.To, "text", x.Text, "ask", x.ExpectsReply, "note", x.Note)).ToArray();
                        var ds = downstreams.Select(x => (object)J.D("name", x.Cfg.name, "status", x.Status)).ToArray();
                        var pj = Store.Projects.Select(p => (object)J.D("id", p.id, "name", p.name, "folder", p.folder, "paused", p.paused, "chats", p.chats.Select(c => (object)J.D("id", c.id, "name", c.name)).ToArray())).ToArray();
                        return HttpResp.Json(J.Str(J.D("projects", pj, "agents", ag, "messages", ms, "servers", ds, "control", ControlReport(), "logDir", LogDir)));
                    }
            }
            return HttpResp.Code(404, "unknown op");
        }
    }
}
