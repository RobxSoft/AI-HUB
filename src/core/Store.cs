using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AIHub
{
    public class ChatInfo { public string id { get; set; } public string name { get; set; } public string created { get; set; } }

    public class Project
    {
        public string id { get; set; }
        public string name { get; set; }
        public string folder { get; set; }
        public List<ChatInfo> chats { get; set; }
        public bool paused { get; set; }   // the user paused every agent of the project (kept across restarts)
        public Project() { chats = new List<ChatInfo>(); }
    }

    /// <summary>One entry in a chat timeline.</summary>
    public class ChatItem
    {
        public int id { get; set; }
        public string type { get; set; }    // user | agent | tool | msg | spawn | file | status | error
        public string agent { get; set; }   // who produced it (or target for "user")
        public string to { get; set; }
        public string text { get; set; }
        public List<string> files { get; set; }
        public string time { get; set; }
        // a message the user sent: the hub message ids it carries, the hub session they belong to (ids restart with
        // every launch) and the recipients it was cancelled for before they read it
        public List<int> msgs { get; set; }
        public string session { get; set; }
        public List<string> cancelledFor { get; set; }
        public ChatItem() { files = new List<string>(); time = DateTime.Now.ToString("o"); }
        [JsonSkip] public DateTime When { get { DateTime t; return DateTime.TryParse(time, null, System.Globalization.DateTimeStyles.RoundtripKind, out t) ? t : DateTime.Now; } }
    }

    public class AgentRecord
    {
        public string name { get; set; }
        public string kind { get; set; }
        public string parent { get; set; }
        public int depth { get; set; }
        public string task { get; set; }
        public string sessionId { get; set; }
        public string status { get; set; }
        public int runs { get; set; }
        public string lastResult { get; set; }
        public string model { get; set; }
        public string effort { get; set; }
        public TokenCount tokens { get; set; }
        public bool tokScanned { get; set; }
        public int brief { get; set; }
        public int compactExtra { get; set; }
        public TokenCount codexLast { get; set; }
        public string codexThread { get; set; }
        // kept only while the agent is paused, so a pause survives a restart of AI Hub (computer turned off)
        public bool resumePending { get; set; }   // its work was cut or waiting when it was paused: Resume restarts it
        public string pendingPrompt { get; set; } // first-run prompt of an agent paused before it ever ran
        public string carry { get; set; }         // messages it had not read yet when it was paused
        public bool interrupted { get; set; }     // its run was cut by the pause
        public bool forParent { get; set; }       // that run was for its parent agent
        // a run left going by an update restart: the next AI Hub finds the process and reads its output on
        public int livePid { get; set; }
        public long liveStart { get; set; }
        public string liveIn { get; set; }
        public string liveOut { get; set; }
        public string liveErr { get; set; }
        public long liveOutPos { get; set; }
        public long liveErrPos { get; set; }
        public bool liveForParent { get; set; }
        public bool queuedAtRestart { get; set; }
    }

    public class ChatFile
    {
        public List<ChatItem> items { get; set; }
        public List<AgentRecord> agents { get; set; }
        public List<TodoItem> todos { get; set; }
        public ChatFile() { items = new List<ChatItem>(); agents = new List<AgentRecord>(); todos = new List<TodoItem>(); }
    }

    /// <summary>Projects, chats and chat timelines, saved under %APPDATA%\AI-Hub.</summary>
    public class Store
    {
        public readonly object L = new object();
        public List<Project> Projects = new List<Project>();
        public readonly Dictionary<string, List<ChatItem>> Items = new Dictionary<string, List<ChatItem>>();
        public readonly Dictionary<string, List<AgentRecord>> LoadedAgents = new Dictionary<string, List<AgentRecord>>();
        public readonly Dictionary<string, List<TodoItem>> Todos = new Dictionary<string, List<TodoItem>>();   // see Todos.cs
        readonly HashSet<string> dirty = new HashSet<string>();
        bool projectsDirty;
        int nextItemId = 1;
        readonly string dir;
        public Func<string, List<AgentRecord>> AgentSnapshot;   // provided by Hub

        public Store(string dataDir)
        {
            dir = dataDir;
            Directory.CreateDirectory(Path.Combine(dir, "chats"));
        }

        string ProjectsFile { get { return Path.Combine(dir, "projects.json"); } }
        string ChatFilePath(string id) { return Path.Combine(dir, "chats", id + ".json"); }

        public void Load(string defaultRoot)
        {
            try { if (File.Exists(ProjectsFile)) Projects = J.To<List<Project>>(File.ReadAllText(ProjectsFile)) ?? new List<Project>(); } catch { Projects = new List<Project>(); }
            foreach (var p in Projects)
            {
                if (p.chats == null) p.chats = new List<ChatInfo>();
                foreach (var c in p.chats)
                {
                    ChatFile cf = null;
                    try { if (File.Exists(ChatFilePath(c.id))) cf = J.To<ChatFile>(File.ReadAllText(ChatFilePath(c.id))); } catch { }
                    if (cf == null) cf = new ChatFile();
                    Items[c.id] = cf.items ?? new List<ChatItem>();
                    LoadedAgents[c.id] = cf.agents ?? new List<AgentRecord>();
                    Todos[c.id] = (cf.todos ?? new List<TodoItem>()).Where(t => t != null).ToList();
                    foreach (var it in Items[c.id]) { if (it.files == null) it.files = new List<string>(); nextItemId = Math.Max(nextItemId, it.id + 1); }
                }
            }
            if (Projects.Count == 0)
            {
                var p = CreateProject("My first project", Path.Combine(defaultRoot, "my-first-project"));
                CreateChat(p.id, "Chat 1");
            }
            new Thread(SaveLoop) { IsBackground = true, Name = "store-save" }.Start();
        }

        public Project ProjectOfChat(string chatId)
        {
            lock (L) return Projects.FirstOrDefault(p => p.chats.Any(c => c.id == chatId));
        }

        public ChatInfo Chat(string chatId)
        {
            lock (L) return Projects.SelectMany(p => p.chats).FirstOrDefault(c => c.id == chatId);
        }

        public Project CreateProject(string name, string folder)
        {
            var p = new Project { id = NewId(), name = name, folder = folder };
            try { Directory.CreateDirectory(folder); } catch { }
            lock (L) { Projects.Add(p); projectsDirty = true; }
            return p;
        }

        public ChatInfo CreateChat(string projectId, string name)
        {
            lock (L)
            {
                var p = Projects.FirstOrDefault(x => x.id == projectId); if (p == null) return null;
                var c = new ChatInfo { id = NewId(), name = name, created = DateTime.Now.ToString("o") };
                p.chats.Add(c);
                Items[c.id] = new List<ChatItem>(); Todos[c.id] = new List<TodoItem>();
                LoadedAgents[c.id] = new List<AgentRecord>();
                projectsDirty = true; dirty.Add(c.id);
                return c;
            }
        }

        public void Rename(string id, string name)
        {
            lock (L)
            {
                foreach (var p in Projects)
                {
                    if (p.id == id) p.name = name;
                    foreach (var c in p.chats) if (c.id == id) c.name = name;
                }
                projectsDirty = true;
            }
        }

        public void DeleteChat(string chatId)
        {
            lock (L)
            {
                foreach (var p in Projects) p.chats.RemoveAll(c => c.id == chatId);
                Items.Remove(chatId); LoadedAgents.Remove(chatId); Todos.Remove(chatId); dirty.Remove(chatId);
                projectsDirty = true;
            }
            try { File.Delete(ChatFilePath(chatId)); } catch { }
        }

        public void DeleteProject(string projectId)
        {
            List<string> chats;
            lock (L)
            {
                var p = Projects.FirstOrDefault(x => x.id == projectId); if (p == null) return;
                chats = p.chats.Select(c => c.id).ToList();
                Projects.Remove(p); projectsDirty = true;
            }
            foreach (var c in chats) DeleteChat(c);
        }

        public ChatItem Add(string chatId, ChatItem it)
        {
            lock (L)
            {
                List<ChatItem> list;
                if (!Items.TryGetValue(chatId, out list)) return it;
                it.id = nextItemId++;
                list.Add(it);
                if (list.Count > 3000) list.RemoveRange(0, 500);
                dirty.Add(chatId);
            }
            return it;
        }

        public List<ChatItem> ItemsOf(string chatId)
        {
            lock (L) { List<ChatItem> l; return Items.TryGetValue(chatId, out l) ? l.ToList() : new List<ChatItem>(); }
        }

        public void SetPaused(string projectId, bool paused)
        {
            lock (L) { var p = Projects.FirstOrDefault(x => x.id == projectId); if (p == null) return; p.paused = paused; projectsDirty = true; }
        }

        public void MarkDirty(string chatId) { lock (L) if (chatId != null) dirty.Add(chatId); }

        static string NewId() { return DateTime.Now.ToString("yyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6); }

        void SaveLoop()
        {
            while (true)
            {
                Thread.Sleep(1500);
                try { Flush(); } catch { }
            }
        }

        public void Flush()
        {
            List<string> toSave; bool proj; string projJson = null;
            lock (L)
            {
                toSave = dirty.ToList(); dirty.Clear(); proj = projectsDirty; projectsDirty = false;
                if (proj) projJson = Settings.Pretty(J.Str(Projects));
            }
            if (proj) File.WriteAllText(ProjectsFile, projJson, new UTF8Encoding(false));
            foreach (var id in toSave)
            {
                ChatFile cf;
                lock (L)
                {
                    List<ChatItem> items; if (!Items.TryGetValue(id, out items)) continue;
                    List<TodoItem> td; Todos.TryGetValue(id, out td);
                    cf = new ChatFile { items = items.ToList(), todos = td != null ? td.ToList() : new List<TodoItem>() };
                }
                cf.agents = AgentSnapshot != null ? AgentSnapshot(id) : new List<AgentRecord>();
                File.WriteAllText(ChatFilePath(id), J.Str(cf), new UTF8Encoding(false));
            }
        }
    }
}
