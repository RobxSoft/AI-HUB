// The update log: CHANGELOG.md (built into the app) read as a list of updates, each with its new things and fixes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AIHub
{
    public class LogEntry
    {
        public int Version;
        public string Date = "", Title = "";
        public List<KeyValuePair<string, List<string>>> Sections = new List<KeyValuePair<string, List<string>>>();   // "New" -> lines
    }

    public static class UpdateLog
    {
        static List<LogEntry> local;

        /// <summary>The log of this build (embedded at build time).</summary>
        public static List<LogEntry> Local
        {
            get
            {
                if (local != null) return local;
                try
                {
                    using (var s = typeof(UpdateLog).Assembly.GetManifestResourceStream("AIHub.CHANGELOG.md"))
                    using (var r = new StreamReader(s)) local = Parse(r.ReadToEnd());
                }
                catch { local = new List<LogEntry>(); }
                return local;
            }
        }

        public static int LocalVersion { get { return Local.Count > 0 ? Local.Max(e => e.Version) : 0; } }

        /// <summary>"## 7 · 2026-12-31 · Title", then "### New" and "- line" (a line indented under a "- " continues it).</summary>
        public static List<LogEntry> Parse(string text)
        {
            var res = new List<LogEntry>();
            LogEntry cur = null; List<string> sec = null;
            foreach (var raw in (text ?? "").Replace("\r", "").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.StartsWith("## "))
                {
                    var p = line.Substring(3).Split('·').Select(x => x.Trim()).ToArray();
                    int v; if (p.Length < 3 || !int.TryParse(p[0], out v)) { cur = null; continue; }
                    cur = new LogEntry { Version = v, Date = p[1], Title = string.Join(" · ", p.Skip(2)) };
                    res.Add(cur); sec = null;
                }
                else if (cur == null) continue;
                else if (line.StartsWith("### ")) { sec = new List<string>(); cur.Sections.Add(new KeyValuePair<string, List<string>>(line.Substring(4).Trim(), sec)); }
                else if (sec != null && line.StartsWith("- ")) sec.Add(line.Substring(2).Trim());
                else if (sec != null && sec.Count > 0 && line.StartsWith("  ") && line.Trim().Length > 0) sec[sec.Count - 1] += " " + line.Trim();
            }
            return res.OrderByDescending(e => e.Version).ToList();
        }
    }
}
