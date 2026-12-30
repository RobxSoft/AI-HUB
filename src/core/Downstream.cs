using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace AIHub
{
    /// <summary>
    /// One connection from the hub to a user-configured MCP server. All agents share it:
    /// the hub forwards their tool calls here. With singleWriter on, calls run one at a time.
    /// </summary>
    public class Downstream
    {
        public readonly ServerConfig Cfg;
        public string Status = "starting";
        public List<Dictionary<string, object>> Tools = new List<Dictionary<string, object>>();
        public readonly ManualResetEvent Ready = new ManualResetEvent(false);
        public int Pid;

        readonly Action<string> log;
        readonly object callLock = new object();      // single-writer lock
        readonly object writeLock = new object();
        readonly Dictionary<long, PendingCall> pending = new Dictionary<long, PendingCall>();
        long nextId = 1;
        Process proc;
        string httpSession;
        volatile bool stopped;

        class PendingCall { public ManualResetEvent Done = new ManualResetEvent(false); public Dictionary<string, object> Msg; }

        public Downstream(ServerConfig c, Action<string> log) { Cfg = c; this.log = log; }

        public void StartAsync()
        {
            new Thread(() =>
            {
                try
                {
                    if (Cfg.type == "http") { } else StartStdio();
                    var init = Request("initialize", J.D("protocolVersion", "2025-06-18", "capabilities", J.D(),
                        "clientInfo", J.D("name", "ai-hub", "version", "1.0")), 30000);
                    if (J.Get(init, "error") != null) throw new Exception("initialize failed: " + J.Str(J.Get(init, "error")));
                    Notify("notifications/initialized", J.D());
                    var tl = Request("tools/list", J.D(), 30000);
                    var arr = J.Arr(J.Get(J.O(tl, "result"), "tools")) ?? new object[0];
                    var list = new List<Dictionary<string, object>>();
                    foreach (var t in arr) if (J.Obj(t) != null) list.Add(J.Obj(t));
                    Tools = list;
                    Status = "connected (" + list.Count + " tools)";
                    log("[" + Cfg.name + "] " + Status);
                }
                catch (Exception ex)
                {
                    Status = "error: " + ex.Message;
                    log("[" + Cfg.name + "] " + Status);
                }
                finally { Ready.Set(); }
            }) { IsBackground = true, Name = "mcp-" + Cfg.name }.Start();
        }

        void StartStdio()
        {
            var psi = Util.MakeStart(Cfg.command, Cfg.args ?? new List<string>());
            foreach (var kv in Cfg.env ?? new Dictionary<string, string>()) psi.EnvironmentVariables[kv.Key] = kv.Value;
            proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.Start();
            Pid = proc.Id;
            log("[" + Cfg.name + "] started pid " + Pid + ": " + psi.FileName + " " + psi.Arguments);
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) log("[" + Cfg.name + " stderr] " + Util.Trunc(e.Data, 400)); };
            proc.BeginErrorReadLine();
            proc.Exited += (s, e) => { if (!stopped) { Status = "exited"; log("[" + Cfg.name + "] process exited"); } FailAll("server process exited"); };
            new Thread(ReadLoop) { IsBackground = true }.Start();
        }

        void ReadLoop()
        {
            try
            {
                var r = proc.StandardOutput;
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    if (line.Trim().Length == 0) continue;
                    Dictionary<string, object> m;
                    try { m = J.Obj(J.Parse(line)); } catch { log("[" + Cfg.name + " stdout] " + Util.Trunc(line, 300)); continue; }
                    if (m != null) Dispatch(m);
                }
            }
            catch { }
        }

        void Dispatch(Dictionary<string, object> m)
        {
            var id = J.Get(m, "id");
            var method = J.S_(m, "method");
            if (method != null)
            {
                // Server-to-client request or notification.
                if (id != null)
                {
                    object result = method == "roots/list" ? (object)J.D("roots", new object[0]) : J.D();
                    if (method == "ping" || method == "roots/list") SendRaw(J.D("jsonrpc", "2.0", "id", id, "result", result));
                    else SendRaw(J.D("jsonrpc", "2.0", "id", id, "error", J.D("code", -32601, "message", "not supported by ai-hub")));
                }
                return;
            }
            if (id == null) return;
            long lid; try { lid = Convert.ToInt64(id); } catch { return; }
            PendingCall pc;
            lock (pending) { if (pending.TryGetValue(lid, out pc)) pending.Remove(lid); }
            if (pc != null) { pc.Msg = m; pc.Done.Set(); }
        }

        void FailAll(string why)
        {
            lock (pending)
            {
                foreach (var pc in pending.Values) { pc.Msg = J.D("error", J.D("code", -32000, "message", why)); pc.Done.Set(); }
                pending.Clear();
            }
        }

        void SendRaw(Dictionary<string, object> m)
        {
            var s = J.Str(m) + "\n";
            lock (writeLock)
            {
                var b = Encoding.UTF8.GetBytes(s);
                proc.StandardInput.BaseStream.Write(b, 0, b.Length);
                proc.StandardInput.BaseStream.Flush();
            }
        }

        void Notify(string method, object prms)
        {
            var m = J.D("jsonrpc", "2.0", "method", method, "params", prms);
            if (Cfg.type == "http") HttpPost(m, -1, 15000); else SendRaw(m);
        }

        Dictionary<string, object> Request(string method, object prms, int timeoutMs)
        {
            long id = Interlocked.Increment(ref nextId);
            var m = J.D("jsonrpc", "2.0", "id", id, "method", method, "params", prms);
            if (Cfg.type == "http") return HttpPost(m, id, timeoutMs) ?? J.D("error", J.D("code", -32000, "message", "no response"));
            var pc = new PendingCall();
            lock (pending) pending[id] = pc;
            SendRaw(m);
            if (!pc.Done.WaitOne(timeoutMs))
            {
                lock (pending) pending.Remove(id);
                return J.D("error", J.D("code", -32001, "message", "timed out after " + timeoutMs / 1000 + " s"));
            }
            return pc.Msg;
        }

        Dictionary<string, object> HttpPost(Dictionary<string, object> m, long id, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(Cfg.url);
            req.Method = "POST";
            req.ContentType = "application/json";
            req.Accept = "application/json, text/event-stream";
            req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs;
            req.Headers["MCP-Protocol-Version"] = "2025-06-18";
            if (httpSession != null) req.Headers["Mcp-Session-Id"] = httpSession;
            foreach (var kv in Cfg.env ?? new Dictionary<string, string>())
                if (kv.Key.StartsWith("header:", StringComparison.OrdinalIgnoreCase)) req.Headers[kv.Key.Substring(7)] = kv.Value;
            var body = Encoding.UTF8.GetBytes(J.Str(m));
            using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                var sid = resp.Headers["Mcp-Session-Id"]; if (!string.IsNullOrEmpty(sid)) httpSession = sid;
                if (id < 0) return null;
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    if ((resp.ContentType ?? "").Contains("text/event-stream"))
                    {
                        string line; var data = new StringBuilder();
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (line.StartsWith("data:")) data.Append(line.Substring(5).TrimStart());
                            else if (line.Length == 0 && data.Length > 0)
                            {
                                var mm = J.Obj(J.Parse(data.ToString())); data.Clear();
                                if (mm != null && J.Get(mm, "id") != null && Convert.ToInt64(J.Get(mm, "id")) == id) return mm;
                            }
                        }
                        return null;
                    }
                    var txt = sr.ReadToEnd();
                    return txt.Length == 0 ? null : J.Obj(J.Parse(txt));
                }
            }
        }

        /// <summary>Forward a tools/call. Returns the MCP result object (content/isError).</summary>
        public Dictionary<string, object> CallTool(string tool, object args, int timeoutMs)
        {
            Ready.WaitOne(30000);
            Func<Dictionary<string, object>> go = () =>
            {
                Dictionary<string, object> r;
                try { r = Request("tools/call", J.D("name", tool, "arguments", args ?? J.D()), timeoutMs); }
                catch (Exception ex) { r = J.D("error", J.D("code", -32000, "message", ex.Message)); }
                var err = J.O(r, "error");
                if (err != null) return J.D("content", new object[] { J.D("type", "text", "text", "[" + Cfg.name + "] error: " + J.S_(err, "message")) }, "isError", true);
                return J.O(r, "result") ?? J.D("content", new object[0]);
            };
            if (Cfg.singleWriter) { lock (callLock) return go(); }
            return go();
        }

        /// <summary>A message the server ignores (it ends a pending read of its stdin, see Hub.CallFileTool).</summary>
        public void Poke()
        {
            if (proc == null || stopped) return;
            try { Notify("notifications/initialized", J.D()); } catch { }
        }

        public void Stop()
        {
            stopped = true;
            if (proc != null) { try { if (!proc.HasExited) Util.KillTree(proc.Id); } catch { } }
            FailAll("server stopped");
        }
    }
}
