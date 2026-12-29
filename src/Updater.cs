// Checks the git remote of the AI Hub source folder for new commits and hands the update to update.ps1.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AIHub
{
    public class UpdateInfo
    {
        public int Behind;          // commits waiting on the upstream branch
        public string Upstream = "";
        public List<string> Changes = new List<string>();   // one line per commit, newest first
        public string Error;        // why the check could not run (null when it did)
    }

    public static class Updater
    {
        // The source folder: the exe lives in <root>\dist\AIHub.exe.
        public static string Root
        {
            get
            {
                var exeDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);
                var up = Path.GetDirectoryName(exeDir);
                return up != null && File.Exists(Path.Combine(up, "update.ps1")) ? up : exeDir;
            }
        }

        public static bool IsClone { get { return Directory.Exists(Path.Combine(Root, ".git")) && File.Exists(Path.Combine(Root, "update.ps1")); } }

        static string Git(string args, int timeoutMs, out int code)
        {
            var psi = new ProcessStartInfo("git", "-C \"" + Root + "\" " + args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";   // never hang on a credential prompt
            using (var p = Process.Start(psi))
            {
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } code = -1; return "timed out"; }
                code = p.ExitCode;
                return (outTask.Result + (code != 0 ? errTask.Result : "")).Trim();
            }
        }

        public static Task<UpdateInfo> CheckAsync()
        {
            return Task.Run(() =>
            {
                var info = new UpdateInfo();
                try
                {
                    if (!IsClone) { info.Error = "not a git clone"; return info; }
                    int code;
                    info.Upstream = Git("rev-parse --abbrev-ref --symbolic-full-name @{u}", 10000, out code);
                    if (code != 0) { info.Error = "no upstream branch"; info.Upstream = ""; return info; }
                    var f = Git("fetch --quiet", 60000, out code);
                    if (code != 0) { info.Error = "fetch failed: " + f; return info; }
                    int n; int.TryParse(Git("rev-list --count HEAD..@{u}", 10000, out code), out n);
                    info.Behind = n;
                    if (n > 0)
                        info.Changes = Git("log --format=%s HEAD..@{u}", 10000, out code)
                            .Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).Take(8).ToList();
                }
                catch (Exception ex) { info.Error = ex.Message; }
                return info;
            });
        }

        // Starts update.ps1, which waits for this process to exit, pulls, rebuilds and starts AI Hub again.
        public static void StartUpdate()
        {
            var args = Environment.GetCommandLineArgs().Skip(1).Select(a => a.Contains(' ') ? "\"" + a + "\"" : a);
            var restartArgs = string.Join(" ", args);
            var script = Path.Combine(Root, "update.ps1");
            var cmd = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -WaitPid " + Process.GetCurrentProcess().Id + " -Restart";
            var psi = new ProcessStartInfo("powershell.exe", cmd) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root };
            psi.EnvironmentVariables["AIHUB_RESTART_ARGS"] = restartArgs;   // an env var keeps quoted paths intact
            Process.Start(psi);
        }
    }
}
