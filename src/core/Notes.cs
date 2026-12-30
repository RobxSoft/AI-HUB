// Notifications: the messages agents address to the user, in every chat, and which of them are read. Shared by the
// window's bell and the phone, so reading one on either side reads it on both.
using System;
using System.Collections.Generic;
using System.Linq;

namespace AIHub
{
    public static class Notes
    {
        public static event Action Changed;   // read state changed (any thread)

        /// <summary>A message for the user: sent to them, or the answer of an agent they started.</summary>
        public static bool ForUser(Hub hub, ChatItem it)
        {
            if (it == null) return false;
            if (it.type == "user" || it.type == "tool" || it.type == "status" || it.type == "spawn") return false;
            if (it.to == "user") return true;
            if (it.type == "agent") { var a = hub.Find(it.agent); return a != null && a.Parent == "user"; }
            return false;
        }

        public static bool HiddenInMessagesOnly(ChatItem it) { return it.type == "tool" || it.type == "status" || it.type == "spawn"; }

        static string Key(string chat, ChatItem it) { return chat + ":" + it.id; }
        static readonly object L = new object();

        public static bool IsUnread(Settings cfg, string chat, ChatItem it)
        {
            DateTime seen;
            if (!DateTime.TryParse(cfg.notifSeen, null, System.Globalization.DateTimeStyles.RoundtripKind, out seen)) seen = DateTime.MinValue;
            lock (L) return it.When > seen && !cfg.notifRead.Contains(Key(chat, it));
        }

        public static List<KeyValuePair<string, ChatItem>> List(Hub hub, int max = 150)
        {
            var all = new List<KeyValuePair<string, ChatItem>>();
            List<string> chats; lock (hub.Store.L) chats = hub.Store.Projects.SelectMany(p => p.chats).Select(c => c.id).ToList();
            foreach (var c in chats)
                foreach (var it in hub.Store.ItemsOf(c)) if (ForUser(hub, it)) all.Add(new KeyValuePair<string, ChatItem>(c, it));
            return all.OrderByDescending(x => x.Value.When).Take(max).ToList();
        }

        public static int UnreadCount(Hub hub) { return List(hub).Count(x => IsUnread(hub.Cfg, x.Key, x.Value)); }

        public static void MarkRead(Hub hub, string chat, ChatItem it)
        {
            var cfg = hub.Cfg; var k = Key(chat, it);
            lock (L)
            {
                if (cfg.notifRead.Contains(k)) return;
                cfg.notifRead.Add(k);
                if (cfg.notifRead.Count > 400) cfg.notifRead.RemoveRange(0, 100);
            }
            Save(cfg);
        }

        public static void MarkAllRead(Hub hub)
        {
            var cfg = hub.Cfg;
            lock (L) { cfg.notifSeen = DateTime.Now.ToString("o"); cfg.notifRead.Clear(); }
            Save(cfg);
        }

        static void Save(Settings cfg)
        {
            lock (L) try { cfg.Save(); } catch { }
            var h = Changed; if (h != null) try { h(); } catch { }
        }
    }
}
