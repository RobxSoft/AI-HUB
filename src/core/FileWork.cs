// Parallel file work on single-writer servers (Blender): their background tools (`*_for_cli`, a `blend_file`
// argument) do not need the hand on the shared window, so they run in parallel on a small pool of extra server
// processes. Agents claim the files they build; others wait for a claimed file to be
// done (wait_file) or use it when its owner shares it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIHub
{
    public partial class Hub
    {
        const int MaxFileWorkers = 4;                 // extra server processes per single-writer server
        readonly object FL = new object();            // guards workers, busy files and claims; waiters wait on it
        readonly Dictionary<string, List<Downstream>> workers = new Dictionary<string, List<Downstream>>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<Downstream> busyWorkers = new HashSet<Downstream>();

        class FileClaim { public string Owner, Note, Path; public bool Shared; public DateTime Since; }
        readonly Dictionary<string, FileClaim> claims = new Dictionary<string, FileClaim>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A background tool: works on a file of its own instead of the shared window.</summary>
        static bool IsFileTool(Dictionary<string, object> t)
        {
            var name = J.S_(t, "name") ?? "";
            if (name.EndsWith("_for_cli", StringComparison.OrdinalIgnoreCase)) return true;
            var props = J.O(J.O(t, "inputSchema"), "properties");
            return props != null && props.ContainsKey("blend_file");
        }

        static string FileArgOf(Dictionary<string, object> args) { return J.S_(args, "blend_file") ?? J.S_(args, "filepath") ?? J.S_(args, "file"); }

        static string FileKey(Agent me, string path)
        {
            var full = ResolvePath(me, path);
            try { full = Path.GetFullPath(full); } catch { }
            return full;
        }

        string ClaimLine(FileClaim c)
        {
            return c.Path + ": " + (c.Shared ? "shared by " : "being built by ") + c.Owner + " since " + c.Since.ToString("HH:mm") + (string.IsNullOrEmpty(c.Note) ? "" : " (" + c.Note + ")");
        }

        // Point Blender's background tools at the installed Blender when the server config does not say where it is.
        static void FillBlenderPath(ServerConfig c)
        {
            if (c.name.IndexOf("blender", StringComparison.OrdinalIgnoreCase) < 0) return;
            if (c.env == null) c.env = new Dictionary<string, string>();
            if (c.env.ContainsKey("BLENDER_PATH") || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BLENDER_PATH"))) return;
            var found = Util.FindBlender();
            if (found != null) c.env["BLENDER_PATH"] = found;
        }

        /// <summary>Runs a background tool call: refuses a file another agent is building, waits while another call
        /// works on the same file, then borrows a free worker process.</summary>
        Dictionary<string, object> CallFileTool(Downstream d, string tool, Dictionary<string, object> args, Agent me)
        {
            var raw = FileArgOf(args);
            string key = raw != null ? FileKey(me, raw) : null;
            Downstream w = null;
            lock (FL)
            {
                if (key != null)
                {
                    FileClaim c;
                    if (claims.TryGetValue(key, out c) && c.Owner != me.Name && !c.Shared && Find(c.Owner) != null && !Find(c.Owner).StopRequested)
                        return Text("Busy file: " + ClaimLine(c) + ". Call wait_file(\"" + raw + "\") to wait until it is done, ask " + c.Owner + " to share it (release_file with give_to, or claim_file shared), or work on a file of your own.", true);
                }
                {
                    List<Downstream> pool;
                    if (!workers.TryGetValue(d.Cfg.name, out pool)) workers[d.Cfg.name] = pool = new List<Downstream>();
                    while (w == null)
                    {
                        w = pool.FirstOrDefault(x => !busyWorkers.Contains(x) && !x.Status.StartsWith("error"));
                        if (w == null && pool.Count < MaxFileWorkers)
                        {
                            var cfg = d.Cfg.Clone(); cfg.singleWriter = false; FillBlenderPath(cfg);
                            w = new Downstream(cfg, Log); pool.Add(w); w.StartAsync();
                            Log("Started background worker " + pool.Count + " for " + d.Cfg.name);
                        }
                        if (w == null && !Monitor.Wait(FL, TimeSpan.FromMinutes(30))) return Text("No free " + d.Cfg.name + " worker for 30 minutes", true);
                    }
                    busyWorkers.Add(w);
                }
            }
            // Windows: the background Blender inherits the server's stdin pipe, and while the server waits on a read of
            // it any use of that pipe blocks, so Blender hangs at startup. A harmless message every 150 ms ends each
            // read and lets it through.
            var poke = new Timer(_ => w.Poke(), null, 150, 150);
            try { return w.CallTool(tool, args, 1800 * 1000); }
            finally
            {
                poke.Dispose();
                lock (FL) { busyWorkers.Remove(w); Monitor.PulseAll(FL); }
            }
        }

        void StopFileWorkers()
        {
            List<Downstream> all;
            lock (FL) { all = workers.Values.SelectMany(x => x).ToList(); workers.Clear(); busyWorkers.Clear(); }
            foreach (var w in all) try { w.Stop(); } catch { }
        }

        void ReleaseClaimsOf(string owner)
        {
            List<FileClaim> freed;
            lock (FL)
            {
                freed = claims.Values.Where(c => c.Owner == owner).ToList();
                foreach (var c in freed) claims.Remove(c.Path);
                if (freed.Count > 0) Monitor.PulseAll(FL);
            }
            foreach (var c in freed) Log("File " + c.Path + " released (" + owner + " run ended)");
        }

        static readonly string[] FileToolNames = { "claim_file", "release_file", "wait_file", "file_status" };

        List<Dictionary<string, object>> FileTools()
        {
            return new List<Dictionary<string, object>>
            {
                Tool("claim_file", "Claim a file you are building (a .blend, a texture, an export...) so other agents do not write to it: their background Blender calls on it are refused and they can wait_file for it. shared=true lets others use it while you keep it. Released by release_file or when your run ends.",
                    Schema("path", "string", "File path (absolute or relative to the project folder)", true, "note", "string", "What you are doing with it, shown to others", false, "shared", "boolean", "Let other agents use it too", false)),
                Tool("release_file", "Say a file you claimed is done (or hand it to another agent with give_to). Agents waiting on it with wait_file are woken up.",
                    Schema("path", "string", "File path", true, "give_to", "string", "Optional agent that takes the claim over", false, "note", "string", "Optional note for the next one (what is in it, what is left)", false)),
                Tool("wait_file", "Wait until a file another agent claimed is released (it is done), then use it. Returns at once if nobody holds it.",
                    Schema("path", "string", "File path", true, "timeout_s", "integer", "Seconds to wait (default 600, max 1800)", false)),
                Tool("file_status", "List the files agents have claimed (who builds what), and how many background Blender calls run now.", Schema()),
            };
        }

        Dictionary<string, object> FileToolCall(string name, Agent me, Dictionary<string, object> a)
        {
            var raw = J.S_(a, "path");
            string key = raw != null ? FileKey(me, raw) : null;
            switch (name)
            {
                case "claim_file":
                    {
                        if (key == null) return Text("path is required", true);
                        lock (FL)
                        {
                            FileClaim c;
                            if (claims.TryGetValue(key, out c) && c.Owner != me.Name && Find(c.Owner) != null && !Find(c.Owner).StopRequested)
                                return Text("Already claimed: " + ClaimLine(c) + ". wait_file to wait for it, or ask " + c.Owner + ".", true);
                            claims[key] = new FileClaim { Owner = me.Name, Path = key, Note = J.S_(a, "note"), Shared = J.Get(a, "shared") is bool && (bool)J.Get(a, "shared"), Since = DateTime.Now };
                        }
                        Log(me.Name + " claimed " + key);
                        return Text("Claimed " + key + ". Others are refused (or wait) until you release_file it or your run ends.");
                    }
                case "release_file":
                    {
                        if (key == null) return Text("path is required", true);
                        var give = J.S_(a, "give_to"); var note = J.S_(a, "note");
                        Agent next = give != null ? Find(give) : null;
                        if (give != null && next == null) return Text("No agent named " + give, true);
                        lock (FL)
                        {
                            FileClaim c;
                            if (!claims.TryGetValue(key, out c) || c.Owner != me.Name) return Text("You do not hold " + key + ".", true);
                            if (next != null) { c.Owner = next.Name; c.Since = DateTime.Now; c.Note = note ?? c.Note; }
                            else claims.Remove(key);
                            Monitor.PulseAll(FL);
                        }
                        string err;
                        if (next != null) PostMessage(me.Name, next.Name, "[auto] " + me.Name + " handed you the file " + key + (string.IsNullOrEmpty(note) ? "" : ": " + note) + ". It is yours now (release_file when done).", 0, false, null, next.ChatId, out err);
                        Log(me.Name + (next != null ? " handed " + key + " to " + next.Name : " released " + key));
                        return Text(next != null ? "Handed " + key + " to " + next.Name + "." : "Released " + key + ".");
                    }
                case "wait_file":
                    {
                        if (key == null) return Text("path is required", true);
                        int secs = Math.Max(1, Math.Min(1800, J.I(a, "timeout_s", 600)));
                        var until = DateTime.Now.AddSeconds(secs);
                        lock (FL)
                        {
                            while (true)
                            {
                                FileClaim c;
                                bool held = claims.TryGetValue(key, out c) && c.Owner != me.Name && !c.Shared && Find(c.Owner) != null && !Find(c.Owner).StopRequested;
                                if (!held) { if (c != null && (Find(c.Owner) == null || Find(c.Owner).StopRequested)) claims.Remove(key); break; }
                                var left = until - DateTime.Now;
                                if (left <= TimeSpan.Zero) return Text("Still in use after " + secs + " s: " + ClaimLine(c) + ". Ask " + c.Owner + " or wait again.", true);
                                Monitor.Wait(FL, left);
                            }
                        }
                        return Text(key + " is free" + (File.Exists(key) ? " (" + new FileInfo(key).Length / 1024 + " KB, changed " + File.GetLastWriteTime(key).ToString("HH:mm:ss") + ")" : " (the file does not exist yet)") + ". Claim it if you are going to change it.");
                    }
                case "file_status":
                    {
                        lock (FL)
                        {
                            var lines = claims.Values.Select(ClaimLine).ToList();
                            var w = workers.Values.Sum(x => x.Count);
                            return Text((lines.Count == 0 ? "No file is claimed." : string.Join("\n", lines)) + "\nBackground calls running: " + busyWorkers.Count + " (workers started: " + w + ", max " + MaxFileWorkers + " per server).");
                        }
                    }
            }
            return null;
        }
    }
}
