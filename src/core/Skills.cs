// Skills agents write down when they learn something reusable: one folder per skill in the project,
// <project>/.claude/skills/<name>/SKILL.md (the format Claude Code loads by itself; GPT agents reach them through the
// hub tools skill_list / skill_read / skill_save). Only a one-line description sits in an agent's context until it
// opens a skill, so knowledge costs almost nothing until it is needed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AIHub
{
    public static class Skills
    {
        public class Info { public string Name, Description, Path; public DateTime Changed; }
        static readonly object L = new object();
        static readonly Dictionary<string, KeyValuePair<DateTime, List<Info>>> cache = new Dictionary<string, KeyValuePair<DateTime, List<Info>>>(StringComparer.OrdinalIgnoreCase);

        public static string Dir(string folder) { return Path.Combine(folder, ".claude", "skills"); }

        public static string Slug(string name)
        {
            var s = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
            return s.Length > 60 ? s.Substring(0, 60).TrimEnd('-') : s;
        }

        /// <summary>Skills of a project folder (cached; re-read when the skills folder changes).</summary>
        public static List<Info> List(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return new List<Info>();
            var dir = Dir(folder);
            if (!Directory.Exists(dir)) return new List<Info>();
            DateTime stamp;
            try { stamp = Directory.GetLastWriteTimeUtc(dir); foreach (var d in Directory.GetDirectories(dir)) { var t = Directory.GetLastWriteTimeUtc(d); if (t > stamp) stamp = t; } }
            catch { return new List<Info>(); }
            lock (L)
            {
                KeyValuePair<DateTime, List<Info>> c;
                if (cache.TryGetValue(dir, out c) && c.Key == stamp) return c.Value;
            }
            var list = new List<Info>();
            foreach (var d in Directory.GetDirectories(dir))
            {
                var f = Path.Combine(d, "SKILL.md");
                if (!File.Exists(f)) continue;
                try
                {
                    string desc = "", name = Path.GetFileName(d);
                    using (var r = new StreamReader(f))
                    {
                        var first = r.ReadLine();
                        if (first != null && first.Trim() == "---")
                            for (string line; (line = r.ReadLine()) != null && line.Trim() != "---";)
                            {
                                if (line.StartsWith("description:")) desc = line.Substring(12).Trim().Trim('"');
                                else if (line.StartsWith("name:")) name = line.Substring(5).Trim().Trim('"');
                            }
                    }
                    list.Add(new Info { Name = name, Description = desc, Path = f, Changed = File.GetLastWriteTime(f) });
                }
                catch { }
            }
            list = list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            lock (L) cache[dir] = new KeyValuePair<DateTime, List<Info>>(stamp, list);
            return list;
        }

        public static string Index(string folder, int max = 60)
        {
            var l = List(folder);
            if (l.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var s in l.Take(max)) sb.Append("\n- ").Append(s.Name).Append(": ").Append(Util.Trunc(s.Description, 160));
            if (l.Count > max) sb.Append("\n- and ").Append(l.Count - max).Append(" more (skill_list)");
            return sb.ToString();
        }

        public static string Read(string folder, string name, out string err)
        {
            err = null;
            var s = Find(folder, name);
            if (s == null) { err = "No skill named \"" + name + "\". skill_list shows them."; return null; }
            try { return File.ReadAllText(s.Path); } catch (Exception e) { err = e.Message; return null; }
        }

        static Info Find(string folder, string name)
        {
            var slug = Slug(name);
            return List(folder).FirstOrDefault(x => x.Name.Equals(name ?? "", StringComparison.OrdinalIgnoreCase) || Slug(x.Name) == slug);
        }

        /// <summary>Creates or replaces a skill. Returns its file path.</summary>
        public static string Save(string folder, string name, string description, string body, string by, out string err)
        {
            err = null;
            var slug = Slug(name);
            if (slug.Length < 2) { err = "Give the skill a short name (letters, digits and dashes), e.g. blender-bake-normals."; return null; }
            description = (description ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (description.Length < 10) { err = "Give a one-line description that says when to use the skill (it is what agents see before opening it)."; return null; }
            if (description.Length > 400) description = description.Substring(0, 400);
            body = (body ?? "").Trim();
            if (body.Length < 20) { err = "The skill body is empty: write the steps, commands and gotchas."; return null; }
            if (body.Length > 20000) { err = "Keep a skill under 20000 characters: split it into several skills."; return null; }
            try
            {
                var d = Path.Combine(Dir(folder), slug);
                Directory.CreateDirectory(d);
                var f = Path.Combine(d, "SKILL.md");
                var text = "---\nname: " + slug + "\ndescription: " + description + "\n---\n\n" + body + "\n\n<!-- saved by " + by + " in AI Hub, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " -->\n";
                var tmp = f + ".tmp";
                File.WriteAllText(tmp, text);
                if (File.Exists(f)) File.Replace(tmp, f, null); else File.Move(tmp, f);
                lock (L) cache.Remove(Dir(folder));
                return f;
            }
            catch (Exception e) { err = e.Message; return null; }
        }
    }
}
