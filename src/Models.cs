// The models an agent can run on: Claude models (Claude Code ids) and GPT models (read from Codex CLI's own model list)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AIHub
{
    public static class Models
    {
        public class Choice
        {
            public string Id;      // passed to the CLI (--model / -m); "" = the CLI's default
            public string Label;   // short name shown in the app
            public string Note;    // one line under it in the picker
            public override string ToString() { return Label; }
        }

        static readonly List<Choice> ClaudeChoices = new List<Choice>
        {
            new Choice { Id = "", Label = "Default", Note = "Claude Code's default model" },
            new Choice { Id = "claude-opus-5-6", Label = "Opus 5.6", Note = "Most capable for code and long tasks" },
            new Choice { Id = "claude-fable-5-2", Label = "Fable 5.2", Note = "Creative work: modelling, animation, writing" },
            new Choice { Id = "claude-opus-5-5", Label = "Opus 5.5", Note = "Previous Opus" },
            new Choice { Id = "claude-sonnet-5-6", Label = "Sonnet 5.6", Note = "Fast and strong, lower cost" },
            new Choice { Id = "claude-haiku-5-5", Label = "Haiku 5.5", Note = "Fastest, for small jobs" },
        };

        static List<Choice> gptCache;
        static DateTime gptRead = DateTime.MinValue;

        // Codex keeps the models of the user's ChatGPT plan in ~/.codex/models_cache.json; the visible ones are listed.
        static List<Choice> GptChoices()
        {
            if (gptCache != null && (DateTime.Now - gptRead).TotalMinutes < 5) return gptCache;
            var list = new List<Choice> { new Choice { Id = "", Label = "Default", Note = "Codex CLI's default model" } };
            try
            {
                var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "models_cache.json");
                if (File.Exists(file))
                {
                    var root = J.Obj(J.Parse(File.ReadAllText(file)));
                    foreach (var o in J.Arr(J.Get(root, "models")) ?? new object[0])
                    {
                        var m = J.Obj(o);
                        if (m == null) continue;
                        var slug = J.S_(m, "slug");
                        if (string.IsNullOrEmpty(slug) || (J.S_(m, "visibility") ?? "list") != "list") continue;
                        list.Add(new Choice { Id = slug, Label = J.S_(m, "display_name") ?? slug, Note = Util.Trunc(J.S_(m, "description") ?? slug, 70) });
                    }
                }
            }
            catch { }
            if (list.Count == 1)
                list.Add(new Choice { Id = "gpt-6.3-astra", Label = "GPT-6.3-Astra", Note = "Codex model list not found; typed in" });
            gptCache = list;
            gptRead = DateTime.Now;
            return list;
        }

        public static List<Choice> For(string kind) { return kind == "claude" ? ClaudeChoices : GptChoices(); }

        // Short label of a model id ("" = Default)
        public static string Label(string kind, string id)
        {
            if (string.IsNullOrEmpty(id)) return "Default";
            var c = For(kind).FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            return c != null ? c.Label : id;
        }

        // Normalizes what an agent or the API asked for: an id, a label, or a short name ("opus", "sonnet"...)
        public static string Resolve(string kind, string asked)
        {
            if (string.IsNullOrWhiteSpace(asked)) return "";
            asked = asked.Trim();
            var list = For(kind);
            var hit = list.FirstOrDefault(x => string.Equals(x.Id, asked, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(x => string.Equals(x.Label, asked, StringComparison.OrdinalIgnoreCase))
                ?? list.Where(x => x.Id != "").FirstOrDefault(x => x.Label.ToLowerInvariant().Contains(asked.ToLowerInvariant()));
            return hit != null ? hit.Id : asked;
        }

        public static readonly string[] Efforts = { "low", "medium", "high", "xhigh", "max" };

        // Reasoning levels a GPT model supports, from Codex's model list
        public static List<string> EffortsOf(string id)
        {
            var res = new List<string>();
            try
            {
                var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "models_cache.json");
                var root = J.Obj(J.Parse(File.ReadAllText(file)));
                foreach (var o in J.Arr(J.Get(root, "models")) ?? new object[0])
                {
                    var m = J.Obj(o);
                    if (m == null || (J.S_(m, "slug") ?? "") != (string.IsNullOrEmpty(id) ? "gpt-6.3-astra" : id)) continue;
                    foreach (var l in J.Arr(J.Get(m, "supported_reasoning_levels")) ?? new object[0])
                    {
                        var lv = l as string ?? J.S_(J.Obj(l), "effort");
                        if (lv != null && Efforts.Contains(lv)) res.Add(lv);
                    }
                }
            }
            catch { }
            return res.Count > 0 ? res : Efforts.ToList();
        }

        public static string NormEffort(string e)
        {
            e = (e ?? "").Trim().ToLowerInvariant();
            if (e == "extra high" || e == "extra-high" || e == "x-high") e = "xhigh";
            return Efforts.Contains(e) ? e : "";
        }

        public static string Catalog()
        {
            Func<string, string> one = k => string.Join(", ", For(k).Where(x => x.Id != "").Select(x => x.Id + " (" + x.Label + ")"));
            return "claude: " + one("claude") + ". gpt: " + one("gpt") + ".";
        }
    }
}
