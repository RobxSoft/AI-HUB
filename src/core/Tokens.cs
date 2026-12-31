// Tokens used by every agent (and so by every chat): counted from what the CLIs report at the end of each run
// (Claude's "result" usage, Codex's "turn.completed" usage), kept in the chat file. Runs from before this counter
// existed are counted once from the logs folder, in the background.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIHub
{
    public class TokenCount
    {
        public long input { get; set; }        // fresh input (not from the cache)
        public long cacheRead { get; set; }    // input read back from the prompt cache (much cheaper, the bulk of agent work)
        public long cacheWrite { get; set; }   // input written to the cache (Claude)
        public long output { get; set; }       // output, reasoning included
        public double costUsd { get; set; }    // Claude only: what the run would cost at API prices
        public int runs { get; set; }
        [JsonSkip] public long Total { get { return input + cacheRead + cacheWrite + output; } }
        public void Add(TokenCount o) { if (o == null) return; input += o.input; cacheRead += o.cacheRead; cacheWrite += o.cacheWrite; output += o.output; costUsd += o.costUsd; runs += o.runs; }
        public TokenCount Copy() { var c = new TokenCount(); c.Add(this); return c; }
    }

    public static class Tokens
    {
        public static event Action Changed;   // a count changed (any thread)
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static long L(object v) { try { return v == null ? 0 : Convert.ToInt64(Convert.ToDouble(v, Inv)); } catch { return 0; } }

        /// <summary>Claude: {"type":"result", "usage":{input_tokens, cache_creation_input_tokens, cache_read_input_tokens, output_tokens}, "total_cost_usd"}</summary>
        public static TokenCount FromClaude(Dictionary<string, object> o)
        {
            var u = J.Obj(J.Get(o, "usage")); if (u == null) return null;
            var c = new TokenCount { input = L(J.Get(u, "input_tokens")), cacheWrite = L(J.Get(u, "cache_creation_input_tokens")), cacheRead = L(J.Get(u, "cache_read_input_tokens")), output = L(J.Get(u, "output_tokens")), runs = 1 };
            var cost = J.Get(o, "total_cost_usd"); if (cost != null) try { c.costUsd = Convert.ToDouble(cost, Inv); } catch { }
            return c;
        }

        /// <summary>Codex: {"type":"turn.completed","usage":{input_tokens (cache included), cached_input_tokens, output_tokens}}.
        /// These are running totals of the whole thread (checked: they only grow across turns and resumes), so a turn
        /// costs the difference with the previous report of the same thread: see CodexTurn.</summary>
        public static TokenCount FromCodex(Dictionary<string, object> o)
        {
            var u = J.Obj(J.Get(o, "usage")); if (u == null) return null;
            long input = L(J.Get(u, "input_tokens")), cached = L(J.Get(u, "cached_input_tokens"));
            return new TokenCount { input = Math.Max(0, input - cached), cacheRead = cached, cacheWrite = L(J.Get(u, "cache_write_input_tokens")), output = L(J.Get(u, "output_tokens")), runs = 1 };
        }

        /// <summary>The tokens of one Codex turn: its thread total minus the previous total of the same thread.</summary>
        public static TokenCount CodexTurn(Agent a, TokenCount total, string thread)
        {
            lock (a)
            {
                var last = a.CodexLast;
                bool same = last != null && a.CodexThread == thread && total.input >= last.input;
                var d = same ? new TokenCount { input = Math.Max(0, total.input - last.input), cacheRead = Math.Max(0, total.cacheRead - last.cacheRead), cacheWrite = Math.Max(0, total.cacheWrite - last.cacheWrite), output = Math.Max(0, total.output - last.output), runs = 1 } : total.Copy();
                d.runs = 1;
                a.CodexLast = total.Copy(); a.CodexThread = thread;
                return d;
            }
        }

        public static void Add(Agent a, TokenCount c)
        {
            if (a == null || c == null) return;
            lock (a) { if (a.Tokens == null) a.Tokens = new TokenCount(); a.Tokens.Add(c); }
            var h = Changed; if (h != null) try { h(); } catch { }
        }

        public static TokenCount Of(Agent a) { lock (a) return a.Tokens != null ? a.Tokens.Copy() : new TokenCount(); }

        public static TokenCount OfChat(Hub hub, string chatId)
        {
            var t = new TokenCount();
            foreach (var a in hub.AgentsOf(chatId)) t.Add(Of(a));
            return t;
        }

        public static string Short(long n)
        {
            if (n >= 1000000000) return (n / 1e9).ToString(n >= 10000000000 ? "0" : "0.0", Inv) + "B";
            if (n >= 1000000) return (n / 1e6).ToString(n >= 10000000 ? "0" : "0.0", Inv) + "M";
            if (n >= 1000) return (n / 1e3).ToString(n >= 10000 ? "0" : "0.0", Inv) + "k";
            return n.ToString(Inv);
        }

        public static string Breakdown(TokenCount t)
        {
            var s = Short(t.Total) + " tokens over " + t.runs + " run" + (t.runs == 1 ? "" : "s") + "\n" +
                "fresh input " + Short(t.input) + " · read from cache " + Short(t.cacheRead) + (t.cacheWrite > 0 ? " · written to cache " + Short(t.cacheWrite) : "") + " · output " + Short(t.output);
            if (t.costUsd > 0) s += "\nClaude runs at API prices: about $" + t.costUsd.ToString("0.00", Inv);
            if (t.Total > 0 && t.cacheRead * 10 > t.Total * 7) s += "\nMost of it is cache reads: every tool call sends the whole conversation again, read back from the cache at a fraction of the cost.";
            return s;
        }

        public static object Json(TokenCount t)
        {
            return J.D("total", t.Total, "input", t.input, "cacheRead", t.cacheRead, "cacheWrite", t.cacheWrite, "output", t.output, "costUsd", Math.Round(t.costUsd, 2), "runs", t.runs);
        }

        // ------------------------------------------------------------------ history from the logs (once per agent)
        /// <summary>Counts the runs logged by earlier AI Hub sessions for agents that were never counted, then marks
        /// them counted. The current session's runs are counted live, so its log folder is left out.</summary>
        public static void BackfillLater(Hub hub)
        {
            new Thread(() =>
            {
                try
                {
                    Thread.Sleep(15000);   // let the window and the agents start first
                    var todo = hub.Agents.Where(a => !a.TokScanned).ToList();
                    if (todo.Count == 0) return;
                    var names = new Dictionary<string, Agent>(StringComparer.OrdinalIgnoreCase);
                    foreach (var a in todo) names[a.Name] = a;
                    var root = Path.GetDirectoryName(hub.LogDir.TrimEnd('\\', '/'));
                    var current = Path.GetFullPath(hub.LogDir).TrimEnd('\\', '/');
                    var sums = new Dictionary<string, TokenCount>(StringComparer.OrdinalIgnoreCase);
                    var threads = new Dictionary<string, Dictionary<string, TokenCount>>(StringComparer.OrdinalIgnoreCase);   // agent -> thread -> latest total
                    foreach (var dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
                    {
                        if (Path.GetFullPath(dir).TrimEnd('\\', '/').Equals(current, StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (var f in Directory.GetFiles(dir, "*.log"))
                        {
                            var name = Path.GetFileNameWithoutExtension(f);
                            Agent a; if (!names.TryGetValue(name, out a)) continue;
                            if (a.Kind == "gpt") { ScanCodexLog(f, name, a.SessionId ?? "?", threads); continue; }
                            var t = ScanLog(f, a.Kind);
                            if (t.runs == 0) continue;
                            TokenCount s; if (!sums.TryGetValue(name, out s)) sums[name] = s = new TokenCount();
                            s.Add(t);
                        }
                    }
                    foreach (var kv in threads)
                    {
                        TokenCount s; if (!sums.TryGetValue(kv.Key, out s)) sums[kv.Key] = s = new TokenCount();
                        foreach (var th in kv.Value.Values) s.Add(th);
                    }
                    foreach (var a in todo)
                    {
                        TokenCount s; sums.TryGetValue(a.Name, out s);
                        Dictionary<string, TokenCount> ths;
                        if (a.Kind == "gpt" && a.SessionId != null && threads.TryGetValue(a.Name, out ths) && ths.ContainsKey(a.SessionId))
                            lock (a) if (a.CodexLast == null) { a.CodexLast = ths[a.SessionId].Copy(); a.CodexLast.runs = 0; a.CodexThread = a.SessionId; }
                        lock (a) { if (a.Tokens == null) a.Tokens = new TokenCount(); if (s != null) a.Tokens.Add(s); a.TokScanned = true; }
                        hub.Store.MarkDirty(a.ChatId);
                    }
                    var h = Changed; if (h != null) try { h(); } catch { }
                }
                catch (Exception e) { hub.Log("Token history: " + e.Message); }
            }) { IsBackground = true, Name = "token-history", Priority = ThreadPriority.BelowNormal }.Start();
        }

        /// <summary>Codex logs: the last running total of each thread (thread.started gives the id), and the number of turns.</summary>
        static void ScanCodexLog(string path, string agent, string session, Dictionary<string, Dictionary<string, TokenCount>> threads)
        {
            try
            {
                string thread = session;   // a resumed run does not always print thread.started: it is the agent's session
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs))
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        int k = line.IndexOf("\"thread_id\":\"", StringComparison.Ordinal);
                        if (k >= 0 && line.IndexOf("\"thread.started\"", StringComparison.Ordinal) >= 0)
                        { int e = line.IndexOf('"', k + 13); if (e > k) thread = line.Substring(k + 13, e - k - 13); continue; }
                        if (line.IndexOf("\"turn.completed\"", StringComparison.Ordinal) < 0) continue;
                        int b = line.IndexOf('{'); if (b < 0) continue;
                        Dictionary<string, object> o;
                        try { o = J.Obj(J.Parse(line.Substring(b))); } catch { continue; }
                        if (o == null || J.S_(o, "type") != "turn.completed") continue;
                        var tot = FromCodex(o); if (tot == null) continue;
                        Dictionary<string, TokenCount> m; if (!threads.TryGetValue(agent, out m)) threads[agent] = m = new Dictionary<string, TokenCount>();
                        TokenCount prev; int runs = m.TryGetValue(thread, out prev) ? prev.runs + 1 : 1;
                        if (prev == null || tot.input >= prev.input) { tot.runs = runs; m[thread] = tot; } else prev.runs = runs;
                    }
                }
            }
            catch { }
        }

        static TokenCount ScanLog(string path, string kind)
        {
            var t = new TokenCount();
            var marker = kind == "gpt" ? "\"type\":\"turn.completed\"" : "\"type\":\"result\"";
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs))
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        if (line.IndexOf(marker, StringComparison.Ordinal) < 0 || line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0) continue;
                        int b = line.IndexOf('{'); if (b < 0) continue;
                        Dictionary<string, object> o;
                        try { o = J.Obj(J.Parse(line.Substring(b))); } catch { continue; }
                        if (o == null || J.S_(o, "type") != (kind == "gpt" ? "turn.completed" : "result")) continue;
                        t.Add(kind == "gpt" ? FromCodex(o) : FromClaude(o));
                    }
                }
            }
            catch { }
            return t;
        }
    }
}
