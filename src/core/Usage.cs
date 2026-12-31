// Plan usage of Claude and GPT (the 5-hour and weekly limits), read from what the CLIs already report:
// Claude agents print a rate_limit_event in their stream, Codex writes rate_limits into its session files.
// No extra requests are made. The last values are kept in the settings so the bar shows at launch.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIHub
{
    public class UsageWindow
    {
        public string provider { get; set; }   // "Claude" or "GPT"
        public string key { get; set; }        // five_hour, seven_day, seven_day_opus...
        public double used { get; set; }       // 0..1
        public long resetsAt { get; set; }     // unix seconds
        public string seen { get; set; }       // ISO time of the reading
        [JsonSkip] public string Label
        {
            get
            {
                switch (key)
                {
                    case "five_hour": return "5 h";
                    case "seven_day": return "week";
                    case "seven_day_opus": return "week (Opus)";
                    case "seven_day_sonnet": return "week (Sonnet)";
                    default: return key.Replace('_', ' ');
                }
            }
        }
        [JsonSkip] public bool Expired { get { return resetsAt > 0 && DateTimeOffset.FromUnixTimeSeconds(resetsAt) < DateTimeOffset.Now; } }
        [JsonSkip] public string ResetText
        {
            get
            {
                if (resetsAt <= 0) return "";
                var t = DateTimeOffset.FromUnixTimeSeconds(resetsAt).LocalDateTime; var left = t - DateTime.Now;
                if (left.TotalMinutes < 1) return "resets now";
                if (left.TotalHours < 24) return "resets in " + (left.TotalHours >= 1 ? (int)left.TotalHours + " h " : "") + left.Minutes + " min";
                return "resets " + t.ToString("ddd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            }
        }
    }

    public static class Usage
    {
        public static event Action Changed;   // any thread
        static readonly object L = new object();
        static readonly Dictionary<string, UsageWindow> windows = new Dictionary<string, UsageWindow>();
        static Settings cfg;
        static Timer codexTimer, saveTimer;

        public static void Init(Hub hub)
        {
            cfg = hub.Cfg;
            try
            {
                var saved = string.IsNullOrEmpty(cfg.usageCache) ? null : J.To<List<UsageWindow>>(cfg.usageCache);
                if (saved != null) lock (L) foreach (var w in saved) if (w != null && w.key != null && !w.Expired) windows[w.provider + "/" + w.key] = w;
            }
            catch { }
            // Codex: read after a GPT run ends (its session file then holds the new reading), and once now
            hub.AgentChanged += a => { if (a.Kind == "gpt" && !a.Active) ReadCodexSoon(); };
            ReadCodexSoon();
        }

        /// <summary>Current windows, Claude first, the 5-hour one before the weekly ones.</summary>
        public static List<UsageWindow> Snapshot()
        {
            lock (L) return windows.Values.Where(w => !w.Expired).OrderBy(w => w.provider == "Claude" ? 0 : 1).ThenBy(w => w.key == "five_hour" ? 0 : 1).ThenBy(w => w.key).ToList();
        }

        public static object Json()
        {
            return Snapshot().Select(w => (object)J.D("provider", w.provider, "label", w.Label, "used", Math.Round(w.used, 3), "resetsAt", w.resetsAt, "reset", w.ResetText)).ToArray();
        }

        static void Set(string provider, string key, double used, long resetsAt)
        {
            if (key == null || key.Contains("overage")) return;
            used = Math.Max(0, Math.Min(1, used));
            bool changed;
            lock (L)
            {
                UsageWindow w; windows.TryGetValue(provider + "/" + key, out w);
                changed = w == null || Math.Abs(w.used - used) >= 0.005 || w.resetsAt != resetsAt;
                if (w == null) { w = new UsageWindow { provider = provider, key = key }; windows[provider + "/" + key] = w; }
                w.used = used; w.resetsAt = resetsAt; w.seen = DateTime.Now.ToString("o");
            }
            if (!changed) return;
            SaveSoon();
            var h = Changed; if (h != null) try { h(); } catch { }
        }

        // ------------------------------------------------------------------ Claude: {"type":"rate_limit_event","rate_limit_info":{...}}
        public static void FromClaude(Dictionary<string, object> o)
        {
            var info = J.Obj(J.Get(o, "rate_limit_info")); if (info == null) return;
            var uw = J.Obj(J.Get(info, "unifiedWindows"));
            if (uw != null && uw.Count > 0)
            {
                foreach (var kv in uw)
                {
                    var w = J.Obj(kv.Value); if (w == null) continue;
                    var u = J.Get(w, "utilization"); if (u == null) continue;
                    Set("Claude", kv.Key, Convert.ToDouble(u, System.Globalization.CultureInfo.InvariantCulture), Long(J.Get(w, "resetsAt")));
                }
                return;
            }
            var util = J.Get(info, "utilization");
            if (util != null) Set("Claude", J.S_(info, "rateLimitType"), Convert.ToDouble(util, System.Globalization.CultureInfo.InvariantCulture), Long(J.Get(info, "resetsAt")));
        }

        static long Long(object v) { try { return v == null ? 0 : Convert.ToInt64(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)); } catch { return 0; } }

        // ------------------------------------------------------------------ Codex: last token_count event of the newest session file
        static void ReadCodexSoon()
        {
            lock (L)
            {
                if (codexTimer == null) codexTimer = new Timer(_ => { try { ReadCodex(); } catch { } }, null, Timeout.Infinite, Timeout.Infinite);
                codexTimer.Change(2500, Timeout.Infinite);
            }
        }

        static void ReadCodex()
        {
            var home = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrEmpty(home)) home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            var root = Path.Combine(home, "sessions");
            if (!Directory.Exists(root)) return;
            // sessions/YYYY/MM/DD: a long session started days ago is still written to, so look at the last 7 day folders
            var days = Directory.GetDirectories(root).SelectMany(Directory.GetDirectories).SelectMany(Directory.GetDirectories).OrderByDescending(x => x).Take(7);
            FileInfo newest = null;
            foreach (var d in days)
                foreach (var f in new DirectoryInfo(d).GetFiles("*.jsonl"))
                    if (newest == null || f.LastWriteTimeUtc > newest.LastWriteTimeUtc) newest = f;
            if (newest == null) return;
            string line = LastRateLine(newest.FullName);
            if (line == null) return;
            var o = J.Obj(J.Parse(line)); var p = J.Obj(J.Get(o, "payload")); var r = J.Obj(J.Get(p, "rate_limits"));
            if (r == null) return;
            foreach (var name in new[] { "primary", "secondary" })
            {
                var w = J.Obj(J.Get(r, name)); if (w == null) continue;
                var pct = J.Get(w, "used_percent"); if (pct == null) continue;
                var mins = Long(J.Get(w, "window_minutes"));
                var key = mins == 300 ? "five_hour" : mins == 10080 ? "seven_day" : mins + "_min";
                Set("GPT", key, Convert.ToDouble(pct, System.Globalization.CultureInfo.InvariantCulture) / 100.0, Long(J.Get(w, "resets_at")));
            }
        }

        // reads the end of the file backwards in 256 KB steps until a line with "rate_limits" is found
        static string LastRateLine(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long end = fs.Length; const int step = 256 * 1024;
                for (int pass = 0; pass < 8 && end > 0; pass++)
                {
                    long start = Math.Max(0, end - step);
                    var buf = new byte[end - start];
                    fs.Seek(start, SeekOrigin.Begin);
                    int read = 0; while (read < buf.Length) { int n = fs.Read(buf, read, buf.Length - read); if (n <= 0) break; read += n; }
                    var text = System.Text.Encoding.UTF8.GetString(buf, 0, read);
                    var lines = text.Split('\n');
                    for (int i = lines.Length - 1; i >= (start > 0 ? 1 : 0); i--)
                        if (lines[i].Contains("\"rate_limits\":{") && lines[i].Contains("\"token_count\"")) return lines[i];
                    end = start + (start > 0 ? lines[0].Length : 0);
                    if (start == 0) break;
                }
            }
            return null;
        }

        static void SaveSoon()
        {
            lock (L)
            {
                if (saveTimer == null) saveTimer = new Timer(_ =>
                {
                    try { var s = J.Str(Snapshot()); if (cfg != null && cfg.usageCache != s) { cfg.usageCache = s; cfg.Save(); } } catch { }
                }, null, Timeout.Infinite, Timeout.Infinite);
                saveTimer.Change(5000, Timeout.Infinite);
            }
        }
    }
}
