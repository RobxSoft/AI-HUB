// The task list of each chat: what the user asked for, broken into sub tasks (any depth) by the chat's agents, with
// live status and progress. Saved in the chat file; agents edit it with the todo_* hub tools, the user from the Tasks
// panel or the phone.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AIHub
{
    public class TodoItem
    {
        public int id { get; set; }
        public int parent { get; set; }        // 0 = top level
        public string title { get; set; }
        public string note { get; set; }
        public string status { get; set; }     // todo | doing | done | blocked | skipped
        public int progress { get; set; }      // 0..100, -1 = not given
        public string owner { get; set; }      // agent working on it ("" = nobody yet)
        public string by { get; set; }         // who added it ("user" or an agent)
        public string created { get; set; }
        public string updated { get; set; }
        public TodoItem() { status = "todo"; progress = -1; owner = ""; note = ""; created = updated = DateTime.Now.ToString("o"); }
        [JsonSkip] public bool Open { get { return status == "todo" || status == "doing" || status == "blocked"; } }
    }

    public static class Todos
    {
        public static event Action<string> Changed;   // chat id (any thread)
        public static readonly string[] Statuses = { "todo", "doing", "done", "blocked", "skipped" };
        static Store store;

        public static void Init(Store s) { store = s; }

        static List<TodoItem> ListOf(string chat)
        {
            List<TodoItem> l;
            if (!store.Todos.TryGetValue(chat, out l)) { l = new List<TodoItem>(); store.Todos[chat] = l; }
            return l;
        }

        public static List<TodoItem> Of(string chat)
        {
            if (chat == null) return new List<TodoItem>();
            lock (store.L) { List<TodoItem> l; return store.Todos.TryGetValue(chat, out l) ? l.Select(Copy).ToList() : new List<TodoItem>(); }
        }

        static TodoItem Copy(TodoItem t) { return new TodoItem { id = t.id, parent = t.parent, title = t.title, note = t.note, status = t.status, progress = t.progress, owner = t.owner, by = t.by, created = t.created, updated = t.updated }; }

        static void Raise(string chat)
        {
            store.MarkDirty(chat);
            var h = Changed; if (h != null) try { h(chat); } catch { }
        }

        public static string TitleOf(string text)
        {
            var line = (text ?? "").Trim().Split('\n')[0].Trim();
            return line.Length > 90 ? line.Substring(0, 88).TrimEnd() + "…" : line;
        }

        public static TodoItem Add(string chat, string title, int parent, string note, string owner, string by, out string err)
        {
            err = null;
            title = (title ?? "").Trim();
            if (store.Chat(chat) == null) { err = "No such chat."; return null; }
            if (title.Length == 0) { err = "The task needs a title."; return null; }
            TodoItem t;
            lock (store.L)
            {
                var l = ListOf(chat);
                if (parent != 0 && !l.Any(x => x.id == parent)) { err = "No task #" + parent + " in this chat (see todo_list)."; return null; }
                if (l.Count >= 2000) { err = "The task list is full (2000). Remove finished tasks first."; return null; }
                var full = title;
                if (title.Contains("\n") || title.Length > 90) { title = TitleOf(full); if (string.IsNullOrEmpty(note) && full != title) note = full; }
                t = new TodoItem { id = l.Count == 0 ? 1 : l.Max(x => x.id) + 1, parent = parent, title = title, note = (note ?? "").Trim(), owner = (owner ?? "").Trim(), by = by ?? "user" };
                l.Add(t);
            }
            Raise(chat);
            return Copy(t);
        }

        /// <summary>Changes the fields that are not null. A sub task that starts or ends also starts its parents.</summary>
        public static TodoItem Update(string chat, int id, string status, int? progress, string title, string note, string owner, out string err)
        {
            err = null;
            TodoItem t;
            lock (store.L)
            {
                var l = ListOf(chat);
                t = l.FirstOrDefault(x => x.id == id);
                if (t == null) { err = "No task #" + id + " in this chat (see todo_list)."; return null; }
                if (status != null)
                {
                    status = status.Trim().ToLowerInvariant();
                    if (status == "in_progress" || status == "started" || status == "working") status = "doing";
                    if (status == "completed" || status == "finished") status = "done";
                    if (status == "pending" || status == "open") status = "todo";
                    if (status == "cancelled" || status == "canceled") status = "skipped";
                    if (!Statuses.Contains(status)) { err = "status must be one of: " + string.Join(", ", Statuses); return null; }
                    t.status = status;
                    if (status == "done") t.progress = 100;
                    if (status == "doing" || status == "done")
                        for (var p = l.FirstOrDefault(x => x.id == t.parent); p != null; p = l.FirstOrDefault(x => x.id == p.parent))
                            if (p.status == "todo") { p.status = "doing"; p.updated = DateTime.Now.ToString("o"); }
                }
                if (progress.HasValue) t.progress = Math.Max(-1, Math.Min(100, progress.Value));
                if (!string.IsNullOrWhiteSpace(title)) t.title = TitleOf(title);
                if (note != null) t.note = note.Trim();
                if (owner != null) t.owner = owner.Trim();
                t.updated = DateTime.Now.ToString("o");
            }
            Raise(chat);
            return Copy(t);
        }

        /// <summary>Removes a task and all its sub tasks.</summary>
        public static int Remove(string chat, int id, out string err)
        {
            err = null; int n;
            lock (store.L)
            {
                var l = ListOf(chat);
                if (!l.Any(x => x.id == id)) { err = "No task #" + id + " in this chat."; return 0; }
                var gone = new HashSet<int> { id };
                bool grew = true;
                while (grew) { grew = false; foreach (var x in l) if (!gone.Contains(x.id) && gone.Contains(x.parent)) { gone.Add(x.id); grew = true; } }
                n = l.RemoveAll(x => gone.Contains(x.id));
            }
            Raise(chat);
            return n;
        }

        public static int ClearFinished(string chat)
        {
            int n;
            lock (store.L)
            {
                var l = ListOf(chat);
                // a finished top-level task goes with all its sub tasks
                var gone = new HashSet<int>(l.Where(x => x.parent == 0 && !x.Open).Select(x => x.id));
                bool grew = true;
                while (grew) { grew = false; foreach (var x in l) if (!gone.Contains(x.id) && gone.Contains(x.parent)) { gone.Add(x.id); grew = true; } }
                n = l.RemoveAll(x => gone.Contains(x.id));
            }
            if (n > 0) Raise(chat);
            return n;
        }

        // ------------------------------------------------------------------ reading
        /// <summary>Progress of a task: its own value, or for a task with sub tasks the average of theirs (skipped ones left out).</summary>
        public static int Progress(List<TodoItem> l, TodoItem t)
        {
            var kids = l.Where(x => x.parent == t.id && x.status != "skipped").ToList();
            if (kids.Count == 0) return t.status == "done" ? 100 : t.progress < 0 ? 0 : t.progress;
            if (t.status == "done") return 100;
            return (int)Math.Round(kids.Average(k => (double)Progress(l, k)));
        }

        /// <summary>Tasks in tree order with their depth.</summary>
        public static List<KeyValuePair<TodoItem, int>> Tree(List<TodoItem> l)
        {
            var res = new List<KeyValuePair<TodoItem, int>>();
            var ids = new HashSet<int>(l.Select(x => x.id));
            Action<int, int> walk = null;
            walk = (parent, depth) =>
            {
                foreach (var t in l.Where(x => x.parent == parent).OrderBy(x => x.id))
                {
                    res.Add(new KeyValuePair<TodoItem, int>(t, depth));
                    if (depth < 12) walk(t.id, depth + 1);
                }
            };
            walk(0, 0);
            foreach (var t in l.Where(x => x.parent != 0 && !ids.Contains(x.parent))) res.Add(new KeyValuePair<TodoItem, int>(t, 0));   // orphans
            return res;
        }

        public static string Text(string chat, bool openOnly = false)
        {
            var l = Of(chat);
            if (l.Count == 0) return "The task list of this chat is empty.";
            var sb = new StringBuilder();
            foreach (var kv in Tree(l))
            {
                var t = kv.Key;
                if (openOnly && !t.Open) continue;
                sb.Append(new string(' ', kv.Value * 2)).Append("#").Append(t.id).Append(" [").Append(t.status).Append("] ").Append(t.title);
                int p = Progress(l, t);
                if (t.status != "done" && p > 0) sb.Append(" (").Append(p).Append("%)");
                if (t.owner.Length > 0) sb.Append(" · ").Append(t.owner);
                sb.AppendLine();
                if (t.note.Length > 0 && t.note != t.title) sb.Append(new string(' ', kv.Value * 2 + 4)).AppendLine(Util.Trunc(t.note.Replace("\n", " "), 300));
            }
            return sb.ToString().TrimEnd();
        }

        public static int OpenCount(string chat) { return Of(chat).Count(x => x.parent == 0 && x.Open); }

        public static object Json(string chat)
        {
            var l = Of(chat);
            return Tree(l).Select(kv => (object)J.D("id", kv.Key.id, "parent", kv.Key.parent, "depth", kv.Value, "title", kv.Key.title, "note", kv.Key.note,
                "status", kv.Key.status, "progress", Progress(l, kv.Key), "owner", kv.Key.owner, "by", kv.Key.by, "updated", kv.Key.updated,
                "kids", l.Count(x => x.parent == kv.Key.id))).ToArray();
        }
    }
}
