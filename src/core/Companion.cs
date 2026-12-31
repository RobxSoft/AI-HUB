// Phone companion: links this AI Hub to a relay server (relay/ in this repo) so linked phones can follow the chats
// live and send messages from anywhere. AI Hub only connects out: it keeps one event stream open to the relay,
// answers the phones' calls coming down that stream, and pushes chat and agent changes up.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AIHub
{
    public class CompanionDevice { public string Id, Name, Created, LastSeen; }

    public class Companion
    {
        readonly Hub hub;
        static readonly HttpClient http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = Timeout.InfiniteTimeSpan };

        public string Status { get; private set; } = "off";     // off | connecting | online | error
        public string Detail { get; private set; } = "";
        public string Relay { get; private set; } = "";
        public List<CompanionDevice> Devices { get; private set; } = new List<CompanionDevice>();
        public event Action Changed;                       // status or devices changed (any thread)
        public event Action<CompanionDevice> DeviceLinked;  // a phone entered the code (any thread)

        CancellationTokenSource loop;
        int phonesLive;                                     // phone streams open right now (from the relay)
        readonly Dictionary<string, DateTime> watched = new Dictionary<string, DateTime>();   // chats a phone opened lately
        readonly object Q = new object();
        readonly List<object> outbox = new List<object>();
        readonly Dictionary<string, object> agentEvents = new Dictionary<string, object>();
        readonly HashSet<string> knownAgents = new HashSet<string>();
        bool overviewDirty, notesDirty;
        Timer flushTimer;

        public Companion(Hub hub)
        {
            this.hub = hub;
            hub.ChatItemAdded += (c, it) => OnItem("item", c, it);
            hub.ChatItemChanged += (c, it) => OnItem("itemChanged", c, it);
            hub.AgentChanged += OnAgent;
            flushTimer = new Timer(_ => Flush(), null, 400, 400);
            Notes.Changed += () => { lock (Q) notesDirty = true; };
            Todos.Changed += chat => { lock (Q) todosDirty.Add(chat); };
            Usage.Changed += () => { lock (Q) usageDirty = true; };
            foreach (var a in hub.Agents) knownAgents.Add(a.Name);
        }

        Settings Cfg { get { return hub.Cfg; } }

        void Raise() { var h = Changed; if (h != null) try { h(); } catch { } }
        void Set(string status, string detail) { Status = status; Detail = detail ?? ""; Raise(); }
        void Log(string s) { hub.Log("Phone: " + s); }

        public static string NormalizeUrl(string url)
        {
            url = (url ?? "").Trim().TrimEnd('/');
            if (url.Length == 0) return "";
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
            return url;
        }

        string Link { get { string v; return Cfg.companionLinks != null && Cfg.companionLinks.TryGetValue(Relay, out v) ? v : null; } }

        HttpRequestMessage Req(HttpMethod m, string path, object body = null)
        {
            var r = new HttpRequestMessage(m, Relay + "/api/" + path);
            if (Link != null) r.Headers.TryAddWithoutValidation("Authorization", "Hub " + Link);
            if (body != null) r.Content = new StringContent(J.Str(body), Encoding.UTF8, "application/json");
            return r;
        }

        async Task<Dictionary<string, object>> Call(HttpMethod m, string path, object body = null, int timeoutMs = 15000)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
            using (var res = await http.SendAsync(Req(m, path, body), cts.Token))
            {
                var text = await res.Content.ReadAsStringAsync();
                Dictionary<string, object> d = null;
                try { d = J.Obj(J.Parse(text)); } catch { }
                if (res.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException(d != null ? J.S_(d, "error") : "Not known to the relay");
                if (!res.IsSuccessStatusCode) throw new Exception(d != null && J.S_(d, "error") != null ? J.S_(d, "error") : "The relay answered " + (int)res.StatusCode);
                return d ?? J.D();
            }
        }

        // ------------------------------------------------------------------------------------------ connect / disconnect
        /// <summary>Checks the address is an AI Hub relay, links this AI Hub to it (first time) and starts the live
        /// connection. Returns null when connected, else why not.</summary>
        public async Task<string> Connect(string url)
        {
            url = NormalizeUrl(url);
            if (url.Length == 0) return "Enter the address of the relay.";
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return "That is not a web address.";
            Stop();
            Relay = url;
            Set("connecting", "Checking " + u.Host + "…");
            try
            {
                Dictionary<string, object> ping;
                try { ping = await Call(HttpMethod.Get, "ping", null, 10000); }
                catch (Exception e) { return Fail("Could not reach " + u.Host + ": " + Reason(e)); }
                if (J.S_(ping, "app") != "aihub-relay") return Fail(u.Host + " answered, but it is not an AI Hub relay.");
                if (Link != null)
                {
                    try { await Call(HttpMethod.Get, "hub/devices"); }
                    catch (UnauthorizedAccessException) { Cfg.companionLinks.Remove(Relay); }   // the relay was reset: link again
                }
                if (Link == null)
                {
                    var r = await Call(HttpMethod.Post, "hub/register", J.D("name", HubName));
                    Cfg.companionLinks[Relay] = J.S_(r, "hubId") + "." + J.S_(r, "secret");
                }
                Cfg.companionRelay = Relay; Cfg.companionOn = true;
                SaveCfg();
                await RefreshDevices();
                Start();
                Log("linked to " + Relay);
                return null;
            }
            catch (Exception e) { return Fail(Reason(e)); }
        }

        string Fail(string why) { Set("error", why); return why; }

        static string Reason(Exception e)
        {
            while (e.InnerException != null && (e is HttpRequestException || e is AggregateException)) e = e.InnerException;
            if (e is TaskCanceledException || e is OperationCanceledException) return "no answer in time";
            return e.Message;
        }

        static string HubName { get { return "AI Hub on " + Environment.MachineName; } }

        void SaveCfg() { try { Cfg.Save(); } catch (Exception e) { Log("could not save settings: " + e.Message); } }

        /// <summary>Reconnects on launch when it was connected before.</summary>
        public void Resume()
        {
            if (!Cfg.companionOn || string.IsNullOrEmpty(Cfg.companionRelay)) return;
            Relay = NormalizeUrl(Cfg.companionRelay);
            if (Link == null) return;
            Start();
            Task.Run(RefreshDevices);
        }

        public void Disconnect()
        {
            Stop();
            Cfg.companionOn = false; SaveCfg();
            Set("off", "");
        }

        void Stop()
        {
            var l = loop; loop = null;
            if (l != null) try { l.Cancel(); } catch { }
            phonesLive = 0;
        }

        void Start()
        {
            Stop();
            var cts = loop = new CancellationTokenSource();
            new Thread(() => StreamLoop(cts.Token)) { IsBackground = true, Name = "companion" }.Start();
        }

        // ------------------------------------------------------------------------------------------ pairing and devices
        public async Task<string[]> NewCode()   // {code, seconds} or {null, error}
        {
            try { var r = await Call(HttpMethod.Post, "hub/code"); return new[] { J.S_(r, "code"), J.I(r, "expiresIn", 300).ToString() }; }
            catch (Exception e) { return new[] { null, Reason(e) }; }
        }

        public async Task RefreshDevices()
        {
            try { SetDevices(J.Arr(J.Get(await Call(HttpMethod.Get, "hub/devices"), "devices"))); }
            catch (UnauthorizedAccessException) { Set("error", "The relay no longer knows this AI Hub. Connect again."); }
            catch { }
        }

        public async Task<string> Unlink(string deviceId)
        {
            try { SetDevices(J.Arr(J.Get(await Call(HttpMethod.Post, "hub/unlink", J.D("device", deviceId)), "devices"))); return null; }
            catch (Exception e) { return Reason(e); }
        }

        void SetDevices(object[] list)
        {
            Devices = (list ?? new object[0]).Select(J.Obj).Where(d => d != null).Select(d => new CompanionDevice
            { Id = J.S_(d, "id"), Name = J.S_(d, "name"), Created = J.S_(d, "created"), LastSeen = J.S_(d, "lastSeen") }).ToList();
            Raise();
        }

        // ------------------------------------------------------------------------------------------ the live stream
        void StreamLoop(CancellationToken ct)
        {
            int backoff = 1000;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (Status != "online") Set("connecting", "Connecting to " + new Uri(Relay).Host + "…");
                    using (var req = Req(HttpMethod.Get, "hub/stream"))
                    using (var res = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult())
                    {
                        if (res.StatusCode == HttpStatusCode.Unauthorized) { Set("error", "The relay no longer knows this AI Hub. Connect again."); return; }
                        if (!res.IsSuccessStatusCode) throw new Exception("The relay answered " + (int)res.StatusCode);
                        using (var s = res.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        using (var rd = new StreamReader(s, new UTF8Encoding(false)))
                        {
                            backoff = 1000;
                            Set("online", "Connected to " + new Uri(Relay).Host);
                            var lastData = DateTime.UtcNow;
                            using (ct.Register(() => { try { s.Dispose(); } catch { } }))
                            using (var watchdog = new Timer(_ => { if ((DateTime.UtcNow - lastData).TotalSeconds > 70) try { s.Dispose(); } catch { } }, null, 10000, 10000))
                            {
                                string line;
                                while ((line = rd.ReadLine()) != null)
                                {
                                    lastData = DateTime.UtcNow;
                                    if (line.Length == 0) continue;
                                    Dictionary<string, object> e = null;
                                    try { e = J.Obj(J.Parse(line)); } catch { }
                                    if (e != null) OnRelayEvent(e);
                                }
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    if (ct.IsCancellationRequested) return;
                    Set("connecting", "Connection lost (" + Reason(e) + "). Retrying…");
                }
                if (ct.IsCancellationRequested) return;
                phonesLive = 0;
                if (Status == "online") Set("connecting", "Reconnecting…");
                try { Task.Delay(backoff, ct).Wait(); } catch { return; }
                backoff = Math.Min(backoff * 2, 30000);
            }
        }

        void OnRelayEvent(Dictionary<string, object> e)
        {
            switch (J.S_(e, "t"))
            {
                case "hello":
                    SetDevices(J.Arr(J.Get(e, "devices")));
                    break;
                case "linked":
                    {
                        SetDevices(J.Arr(J.Get(e, "devices")));
                        var d = J.O(e, "device");
                        Log("phone linked: " + (d != null ? J.S_(d, "name") : "?"));
                        var h = DeviceLinked; if (h != null && d != null) h(new CompanionDevice { Id = J.S_(d, "id"), Name = J.S_(d, "name") });
                        break;
                    }
                case "unlinked":
                    SetDevices(J.Arr(J.Get(e, "devices")));
                    break;
                case "watch":
                    if (J.B(e, "on", false)) Interlocked.Increment(ref phonesLive);
                    else if (phonesLive > 0) Interlocked.Decrement(ref phonesLive);
                    break;
                case "replaced":
                    Set("error", "Another AI Hub took over this link (the same settings opened twice?).");
                    Stop();
                    break;
                case "rpc":
                    {
                        var id = J.S_(e, "id"); var op = J.S_(e, "op"); var args = J.O(e, "args") ?? J.D();
                        Interlocked.Exchange(ref phonesLive, Math.Max(phonesLive, 1));
                        Task.Run(async () =>
                        {
                            object reply;
                            try { reply = J.D("id", id, "ok", true, "result", Rpc(op, args)); }
                            catch (Exception ex) { reply = J.D("id", id, "ok", false, "error", ex.Message); }
                            try { await Call(HttpMethod.Post, "hub/reply", reply, 60000); } catch (Exception ex) { Log("reply failed: " + Reason(ex)); }
                        });
                        break;
                    }
            }
        }

        // ------------------------------------------------------------------------------------------ live changes -> phones
        void OnItem(string kind, string chat, ChatItem it)
        {
            if (Status != "online" || phonesLive <= 0 || it == null) return;
            lock (Q)
            {
                if (kind == "item" && Notes.ForUser(hub, it)) outbox.Add(J.D("k", "note", "chat", chat, "chatName", ChatName(chat), "item", ItemJson(chat, it)));
                DateTime t;
                if (!watched.TryGetValue(chat, out t) || (DateTime.UtcNow - t).TotalMinutes > 30) return;
                outbox.Add(J.D("k", kind, "chat", chat, "item", ItemJson(chat, it)));
            }
        }

        void OnAgent(Agent a)
        {
            if (a == null) return;
            lock (Q)
            {
                if (knownAgents.Add(a.Name)) overviewDirty = true;
                if (Status != "online" || phonesLive <= 0) return;
                agentEvents[a.Name] = J.D("k", "agent", "agent", AgentJson(a));
                if (a.Status == "paused") overviewDirty = true;
            }
        }

        void Flush()
        {
            List<object> batch;
            lock (Q)
            {
                if (Status != "online" || phonesLive <= 0) { outbox.Clear(); agentEvents.Clear(); notesDirty = false; todosDirty.Clear(); usageDirty = false; return; }
                if (outbox.Count == 0 && agentEvents.Count == 0 && !overviewDirty && !notesDirty && todosDirty.Count == 0 && !usageDirty) return;
                foreach (var chat in todosDirty)
                {
                    DateTime t;
                    if (watched.TryGetValue(chat, out t) && (DateTime.UtcNow - t).TotalMinutes <= 30) outbox.Add(TodosEvent(chat));
                }
                todosDirty.Clear();
                if (usageDirty) { outbox.Add(J.D("k", "usage", "usage", Usage.Json())); usageDirty = false; }
                batch = agentEvents.Values.Concat(outbox).ToList();
                if (overviewDirty) batch.Add(J.D("k", "overview"));
                if (notesDirty) batch.Add(J.D("k", "notesChanged"));
                outbox.Clear(); agentEvents.Clear(); overviewDirty = false; notesDirty = false;
            }
            Task.Run(async () =>
            {
                try
                {
                    // keep each push small enough for a phone on mobile data
                    for (int i = 0; i < batch.Count; i += 60)
                    {
                        var r = await Call(HttpMethod.Post, "hub/push", J.D("events", batch.Skip(i).Take(60).ToArray()), 20000);
                        Interlocked.Exchange(ref phonesLive, J.I(r, "devices", phonesLive));
                    }
                }
                catch { }
            });
        }

        // ------------------------------------------------------------------------------------------ phone calls
        object Rpc(string op, Dictionary<string, object> a)
        {
            switch (op)
            {
                case "overview": return Overview();
                case "chat": return ChatPage(J.S_(a, "chat"), J.I(a, "before", 0), Math.Max(10, Math.Min(200, J.I(a, "limit", 80))), J.I(a, "around", 0));
                case "notes":
                    {
                        var list = Notes.List(hub, Math.Max(10, Math.Min(200, J.I(a, "limit", 100))));
                        return J.D("unread", list.Count(x => Notes.IsUnread(hub.Cfg, x.Key, x.Value)),
                            "notes", list.Select(x => (object)J.D("chat", x.Key, "chatName", ChatName(x.Key), "unread", Notes.IsUnread(hub.Cfg, x.Key, x.Value), "item", ItemJson(x.Key, x.Value))).ToArray());
                    }
                case "noteRead":
                    {
                        var it = Store.ItemsOf(J.S_(a, "chat") ?? "").FirstOrDefault(x => x.id == J.I(a, "item", -1));
                        if (it != null) Notes.MarkRead(hub, J.S_(a, "chat"), it);
                        return J.D("ok", true, "unread", Notes.UnreadCount(hub));
                    }
                case "notesAllRead":
                    Notes.MarkAllRead(hub);
                    return J.D("ok", true, "unread", 0);
                case "todos": { var ch = J.S_(a, "chat"); if (Store.Chat(ch) == null) throw new Exception("No such chat."); lock (Q) watched[ch] = DateTime.UtcNow; return TodosEvent(ch); }
                case "todoAdd":
                    {
                        var ch = J.S_(a, "chat"); string err; int parent = J.I(a, "parent", 0);
                        if (Store.Chat(ch) == null) throw new Exception("No such chat.");
                        if (parent != 0) Todos.Add(ch, J.S_(a, "text"), parent, null, "", "user", out err);
                        else hub.GiveTask(ch, J.S_(a, "text"), out err);
                        if (err != null) throw new Exception(err);
                        return TodosEvent(ch);
                    }
                case "todoSet":
                    {
                        var ch = J.S_(a, "chat"); string err;
                        Todos.Update(ch, J.I(a, "id", 0), J.S_(a, "status"), null, null, null, null, out err);
                        if (err != null) throw new Exception(err);
                        return TodosEvent(ch);
                    }
                case "todoRemove":
                    {
                        var ch = J.S_(a, "chat"); string err;
                        Todos.Remove(ch, J.I(a, "id", 0), out err);
                        if (err != null) throw new Exception(err);
                        return TodosEvent(ch);
                    }
                case "todosClear": { var ch = J.S_(a, "chat"); Todos.ClearFinished(ch); return TodosEvent(ch); }
                case "file": return FileData(J.S_(a, "chat"), J.I(a, "item", 0), J.I(a, "i", 0), J.B(a, "full", false));
                case "send":
                    {
                        var chat = J.S_(a, "chat"); var text = (J.S_(a, "text") ?? "").Trim();
                        if (Store.Chat(chat) == null) throw new Exception("No such chat.");
                        if (text.Length == 0) throw new Exception("Empty message.");
                        List<Agent> recipients, refs;
                        if (!hub.ParseMentions(text, chat, out recipients, out refs)) throw new Exception("No agent is working in this chat. @all only goes to the active agents.");
                        if (recipients.Count == 0)
                        {
                            var t = hub.Find(J.S_(a, "to") ?? "");
                            if (t == null) throw new Exception("Pick an agent to send to.");
                            recipients.Add(t);
                        }
                        string err;
                        hub.SendFromUserTo(recipients, text, new List<string>(), chat, refs, out err);
                        if (err != null) throw new Exception(err);
                        return J.D("ok", true, "to", recipients.Select(x => (object)x.Name).ToArray());
                    }
                case "pause":
                case "resume":
                    {
                        var pid = J.S_(a, "project");
                        Project pr; lock (Store.L) pr = Store.Projects.FirstOrDefault(p => p.id == pid);
                        if (pr == null) throw new Exception("No such project.");
                        int n = op == "pause" ? hub.PauseProject(pr.id) : hub.ResumeProject(pr.id);
                        hub.RaiseUi("refresh", pr.id);
                        lock (Q) overviewDirty = true;
                        return J.D("ok", true, "agents", n);
                    }
                case "sendNow":
                case "cancel":
                    {
                        var it = Store.ItemsOf(J.S_(a, "chat") ?? "").FirstOrDefault(x => x.id == J.I(a, "item", -1));
                        if (it == null) throw new Exception("No such message.");
                        string err;
                        var who = op == "sendNow" ? hub.SendNow(it, out err) : hub.CancelItem(it, out err);
                        if (err != null && who.Count == 0) throw new Exception(err);
                        return J.D("ok", true, "agents", who.Select(x => (object)x).ToArray());
                    }
            }
            throw new Exception("Unknown call " + op);
        }

        Store Store { get { return hub.Store; } }

        readonly HashSet<string> todosDirty = new HashSet<string>();
        bool usageDirty;

        object TodosEvent(string chat)
        {
            var main = hub.MainAgentOf(chat);
            return J.D("k", "todos", "chat", chat, "items", Todos.Json(chat), "main", main != null ? main.Name : null);
        }

        object Overview()
        {
            var agents = hub.Agents;
            List<Project> projects; lock (Store.L) projects = Store.Projects.ToList();
            return J.D(
                "hubName", HubName,
                "projects", projects.Select(p => (object)J.D("id", p.id, "name", p.name, "paused", p.paused,
                    "chats", p.chats.Select(c => (object)J.D("id", c.id, "name", c.name, "last", LastTime(c.id), "tasks", Todos.OpenCount(c.id))).ToArray())).ToArray(),
                "usage", Usage.Json(),
                "agents", agents.Select(x => AgentJson(x)).ToArray(),
                "unreadNotes", Notes.UnreadCount(hub));
        }

        string LastTime(string chatId)
        {
            var items = Store.ItemsOf(chatId);
            return items.Count > 0 ? items[items.Count - 1].time : null;
        }

        static object AgentJson(Agent x)
        {
            return J.D("name", x.Name, "chat", x.ChatId, "kind", x.Kind, "model", x.ModelLabel, "status", x.Status, "parent", x.Parent, "depth", x.Depth, "tokens", Tokens.Of(x).Total);
        }

        string ChatName(string chatId) { var c = Store.Chat(chatId); return c != null ? c.name : ""; }

        object ChatPage(string chatId, int before, int limit, int around = 0)
        {
            var info = Store.Chat(chatId);
            if (info == null) throw new Exception("No such chat.");
            lock (Q) watched[chatId] = DateTime.UtcNow;
            var all = Store.ItemsOf(chatId);
            var list = before > 0 ? all.Where(x => x.id < before).ToList() : all;
            if (around > 0)
            {
                // a page that holds this item (opened from a notification), with some of what came after it
                int at = all.FindIndex(x => x.id == around);
                if (at >= 0) list = all.Take(Math.Min(all.Count, at + 31)).ToList();
            }
            // tool steps are many and small: they do not count against the page size
            int start = list.Count, shown = 0;
            while (start > 0 && shown < limit) { start--; if (list[start].type != "tool") shown++; }
            var page = list.Skip(start).ToList();
            var proj = Store.ProjectOfChat(chatId);
            return J.D("name", info.name, "project", proj != null ? proj.id : null, "more", start > 0,
                "items", page.Select(x => ItemJson(chatId, x)).ToArray(),
                "agents", hub.AgentsOf(chatId).Select(x => AgentJson(x)).ToArray());
        }

        object ItemJson(string chatId, ChatItem x)
        {
            var text = x.text ?? "";
            int max = x.type == "tool" ? 400 : 12000;
            if (text.Length > max) text = text.Substring(0, max) + "…";
            var files = (x.files ?? new List<string>()).Select((f, i) => (object)J.D("i", i, "name", Path.GetFileName(f), "image", Hub.IsImage(f))).ToArray();
            var unread = x.type == "user" ? hub.UnreadBy(x) : new List<string>();
            return J.D("id", x.id, "type", x.type, "agent", x.agent, "to", x.to, "text", text, "time", x.time, "files", files,
                "unread", unread.Select(n => (object)n).ToArray(),
                "cancelled", (x.cancelledFor ?? new List<string>()).Select(n => (object)n).ToArray());
        }

        object FileData(string chatId, int itemId, int index, bool full)
        {
            // only files a chat item points at can be read, never any other path
            var it = Store.ItemsOf(chatId ?? "").FirstOrDefault(x => x.id == itemId);
            if (it == null || it.files == null || index < 0 || index >= it.files.Count) throw new Exception("No such file.");
            var path = it.files[index];
            if (!File.Exists(path)) throw new Exception("The file is no longer on the PC.");
            if (!Hub.IsImage(path)) throw new Exception("Only pictures can be opened on the phone.");
            var len = new FileInfo(path).Length;
            byte[] data; string mime;
            if (!full || len > 20 * 1024 * 1024)
            {
                data = Thumb(path, full ? 2400 : 900);
                mime = "image/png";
                if (data == null) throw new Exception("Could not read the picture.");
            }
            else
            {
                data = File.ReadAllBytes(path);
                var ext = Path.GetExtension(path).ToLowerInvariant();
                mime = ext == ".jpg" || ext == ".jpeg" ? "image/jpeg" : ext == ".gif" ? "image/gif" : ext == ".webp" ? "image/webp" : ext == ".bmp" ? "image/bmp" : "image/png";
            }
            return J.D("name", Path.GetFileName(path), "mime", mime, "data", Convert.ToBase64String(data));
        }

        static byte[] Thumb(string path, int width)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    var probe = new Avalonia.Media.Imaging.Bitmap(fs);
                    Avalonia.Media.Imaging.Bitmap bmp = probe;
                    if (probe.PixelSize.Width > width)
                    {
                        probe.Dispose();
                        fs.Position = 0;
                        bmp = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(fs, width, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
                    }
                    using (bmp)
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms);
                        return ms.ToArray();
                    }
                }
            }
            catch { return null; }
        }
    }
}
