using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace AIHub
{
    /// <summary>Small JSON helpers (Json.cs): objects parse to Dictionary&lt;string, object&gt;, arrays to object[].</summary>
    public static class J
    {
        public static object Parse(string s) { return Json.Parse(s); }
        public static string Str(object o) { return Json.Write(o); }
        public static T To<T>(string s) { return (T)Json.Map(Json.Parse(s), typeof(T)); }

        public static Dictionary<string, object> D(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }
        public static object[] Arr(object o)
        {
            if (o is object[]) return (object[])o;
            var l = o as System.Collections.ArrayList;
            return l != null ? l.ToArray() : null;
        }
        public static object Get(Dictionary<string, object> d, string k)
        {
            object v; return d != null && d.TryGetValue(k, out v) ? v : null;
        }
        public static string S_(Dictionary<string, object> d, string k)
        {
            var v = Get(d, k); return v == null ? null : (v is string ? (string)v : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture));
        }
        public static Dictionary<string, object> O(Dictionary<string, object> d, string k) { return Obj(Get(d, k)); }
        public static int I(Dictionary<string, object> d, string k, int def)
        {
            var v = Get(d, k); if (v == null) return def;
            try { return Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return def; }
        }
        public static bool B(Dictionary<string, object> d, string k, bool def)
        {
            var v = Get(d, k); if (v is bool) return (bool)v; return def;
        }
    }

    public static class Util
    {
        public static readonly bool IsWindows = OperatingSystem.IsWindows();
        public static readonly bool IsMac = OperatingSystem.IsMacOS();
        public static string Home { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }
        public static string DocumentsDir { get { return IsWindows ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : Path.Combine(Home, "Documents"); } }

        /// <summary>
        /// macOS starts apps from Finder with a bare PATH (/usr/bin:/bin...), so claude, codex, node and git are not
        /// found. Take the PATH of the user's login shell once at startup, plus the usual install folders.
        /// </summary>
        public static void FixUnixPath()
        {
            if (IsWindows) return;
            var parts = new List<string>((Environment.GetEnvironmentVariable("PATH") ?? "").Split(':'));
            try
            {
                var shell = Environment.GetEnvironmentVariable("SHELL");
                if (string.IsNullOrEmpty(shell) || !File.Exists(shell)) shell = IsMac ? "/bin/zsh" : "/bin/bash";
                var psi = new ProcessStartInfo(shell) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                psi.ArgumentList.Add("-lic"); psi.ArgumentList.Add("printf '__PATH__%s__END__' \"$PATH\"");
                using (var p = Process.Start(psi))
                {
                    var outText = p.StandardOutput.ReadToEndAsync();
                    if (p.WaitForExit(5000))
                    {
                        var s = outText.Result; int a = s.IndexOf("__PATH__"), b = s.IndexOf("__END__");
                        if (a >= 0 && b > a) parts.InsertRange(0, s.Substring(a + 8, b - a - 8).Split(':'));
                    }
                    else { try { p.Kill(true); } catch { } }
                }
            }
            catch { }
            foreach (var d in new[] { "/opt/homebrew/bin", "/usr/local/bin", Path.Combine(Home, ".local", "bin"), Path.Combine(Home, ".npm-global", "bin"), Path.Combine(Home, ".dotnet"), "/usr/local/share/dotnet" })
                parts.Add(d);
            var seen = new HashSet<string>();
            Environment.SetEnvironmentVariable("PATH", string.Join(":", parts.Where(x => x.Trim().Length > 0 && seen.Add(x))));
        }
        /// <summary>Quote one argument following the CommandLineToArgvW rules.</summary>
        public static string Q(string a)
        {
            if (a == null) a = "";
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            for (int i = 0; i < a.Length; i++)
            {
                int bs = 0;
                while (i < a.Length && a[i] == '\\') { bs++; i++; }
                if (i == a.Length) { sb.Append('\\', bs * 2); break; }
                if (a[i] == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', bs); sb.Append(a[i]); }
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string Join(IEnumerable<string> args)
        {
            var sb = new StringBuilder();
            foreach (var a in args) { if (sb.Length > 0) sb.Append(' '); sb.Append(Q(a)); }
            return sb.ToString();
        }

        /// <summary>The newest installed Blender (PATH first), or null.</summary>
        public static string FindBlender()
        {
            var w = Which("blender"); if (w != null) return w;
            var roots = new List<string>();
            if (IsWindows) { roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation")); }
            if (IsMac && File.Exists("/Applications/Blender.app/Contents/MacOS/Blender")) return "/Applications/Blender.app/Contents/MacOS/Blender";
            foreach (var r in roots)
            {
                if (!Directory.Exists(r)) continue;
                var best = Directory.GetDirectories(r).Select(d => Path.Combine(d, "blender.exe")).Where(File.Exists)
                    .OrderByDescending(p => { Version v; return Version.TryParse(Path.GetFileName(Path.GetDirectoryName(p)).Replace("Blender", "").Trim(), out v) ? v : new Version(0, 0); }).FirstOrDefault();
                if (best != null) return best;
            }
            return null;
        }

        /// <summary>Find an executable on PATH (honours PATHEXT on Windows). Returns null if not found.</summary>
        public static string Which(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (Path.IsPathRooted(name)) return File.Exists(name) ? name : null;
            if (!IsWindows)
            {
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':'))
                {
                    if (d.Trim().Length == 0) continue;
                    try { var p = Path.Combine(d.Trim(), name); if (File.Exists(p)) return p; } catch { }
                }
                return null;
            }
            var exts = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';');
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';');
            foreach (var d in dirs)
            {
                if (d.Trim().Length == 0) continue;
                try
                {
                    if (Path.HasExtension(name) && File.Exists(Path.Combine(d, name))) return Path.Combine(d, name);
                    foreach (var e in exts)
                    {
                        var p = Path.Combine(d.Trim(), name + e.Trim().ToLowerInvariant());
                        if (File.Exists(p)) return p;
                    }
                }
                catch { }
            }
            return null;
        }

        /// <summary>Build a ProcessStartInfo for "command args", using node for .js and cmd.exe for .cmd/.bat.</summary>
        public static ProcessStartInfo MakeStart(string command, IList<string> args)
        {
            var resolved = Which(command) ?? command;
            var psi = new ProcessStartInfo();
            string ext = (Path.GetExtension(resolved) ?? "").ToLowerInvariant();
            if (!IsWindows)
            {
                // Unix: no cmd.exe; .js tools go through node, the rest run directly (shebang scripts included)
                if (ext == ".js" || ext == ".mjs") { psi.FileName = Which("node") ?? "node"; psi.ArgumentList.Add(resolved); }
                else psi.FileName = resolved;
                foreach (var a in args) psi.ArgumentList.Add(a ?? "");
            }
            else if (ext == ".js" || ext == ".mjs")
            {
                psi.FileName = Which("node.exe") ?? @"C:\Program Files\nodejs\node.exe";
                var all = new List<string> { resolved }; all.AddRange(args);
                psi.Arguments = Join(all);
            }
            else if (ext == ".cmd" || ext == ".bat")
            {
                psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                var all = new List<string> { resolved }; all.AddRange(args);
                psi.Arguments = "/d /s /c \"" + Join(all) + "\"";
            }
            else
            {
                psi.FileName = resolved;
                psi.Arguments = Join(args);
            }
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = new UTF8Encoding(false);
            psi.StandardErrorEncoding = new UTF8Encoding(false);
            // Do not leak a parent Claude Code session's markers into child CLIs.
            foreach (var k in new[] { "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SSE_PORT", "CLAUDE_CODE_SESSION_ID", "CLAUDE_AGENT_SDK_VERSION" })
                if (psi.EnvironmentVariables.ContainsKey(k)) psi.EnvironmentVariables.Remove(k);
            return psi;
        }

        /// <summary>Kill a process we started, and its children, by PID.</summary>
        public static void KillTree(int pid)
        {
            if (pid <= 0) return;
            if (!IsWindows)
            {
                try { using (var p = Process.GetProcessById(pid)) { p.Kill(true); p.WaitForExit(5000); } } catch { }
                return;
            }
            try
            {
                var p = Process.Start(new ProcessStartInfo("taskkill.exe", "/T /F /PID " + pid) { CreateNoWindow = true, UseShellExecute = false });
                if (p != null) p.WaitForExit(5000);
            }
            catch { }
        }

        public static string Trunc(string s, int n)
        {
            if (s == null) return "";
            return s.Length <= n ? s : s.Substring(0, n) + " ...[" + (s.Length - n) + " more chars]";
        }

        public static string DataOverride;   // set by --data <dir> (used for tests)

        public static string AppDataDir
        {
            get
            {
                var d = DataOverride ?? (IsMac ? Path.Combine(Home, "Library", "Application Support", "AI-Hub")
                                                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AI-Hub"));
                Directory.CreateDirectory(d);
                return d;
            }
        }
    }

    /// <summary>Thread-safe append-only log file.</summary>
    public class LogFile
    {
        readonly string path; readonly object l = new object();
        public string PathName { get { return path; } }
        public LogFile(string p) { path = p; Directory.CreateDirectory(Path.GetDirectoryName(p)); }
        public void Write(string line)
        {
            lock (l)
            {
                try { File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + Environment.NewLine, new UTF8Encoding(false)); } catch { }
            }
        }
    }
}
