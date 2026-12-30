// The whole update done by AI Hub itself, behind a progress window: pull, build the new program next to the running
// one, put it in place (the running file is renamed, never overwritten), then start the new AI Hub and close. No script
// has to outlive this process, so nothing can be cut off when it closes (macOS ends what an app leaves behind).
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AIHub
{
    public class SelfUpdate
    {
        public Action<double, string, string> Progress;   // fraction 0..1, step, detail line
        public string NewExe;                              // what to start once installed
        public string NewBundle;                           // macOS: the .app to open instead
        Process build;
        volatile bool cancelled;
        string logFile = Path.Combine(Util.AppDataDir, "update.log");

        void Log(string line) { try { File.AppendAllText(logFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + "\n"); } catch { } }
        void Report(double f, string step, string detail = "") { Progress?.Invoke(Math.Max(0, Math.Min(1, f)), step, detail ?? ""); }

        public void Cancel() { cancelled = true; try { build?.Kill(true); } catch { } }

        static string Root { get { return Updater.Root; } }
        static string Dist { get { return Path.Combine(Root, "dist"); } }

        // the program file this update replaces: the running one when it lives in dist, else dist/AIHub(.exe)
        static string Target
        {
            get
            {
                var main = Path.Combine(Dist, Util.IsWindows ? "AIHub.exe" : "AIHub");
                var run = Environment.ProcessPath ?? "";
                if (Util.IsWindows && run.StartsWith(Dist, StringComparison.OrdinalIgnoreCase) && run.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && !run.Contains(".next") && !run.Contains(".prev")) return run;
                return main;
            }
        }

        static string Bundle { get { return Path.Combine(Dist, "AI Hub.app"); } }
        static bool RunningFromBundle { get { return Util.IsMac && (Environment.ProcessPath ?? "").Contains(".app/Contents/MacOS/"); } }

        string Git(string args, int timeoutMs, out int code)
        {
            var psi = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(Root);
            foreach (var a in args.Split(' ', StringSplitOptions.RemoveEmptyEntries)) psi.ArgumentList.Add(a);
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } code = -1; return "timed out"; }
                code = p.ExitCode;
                return (o.Result + (code != 0 ? e.Result : "")).Trim();
            }
        }

        // seconds the last build took (the bar moves on that), remembered between updates
        static string TimeFile { get { return Path.Combine(Util.AppDataDir, "build-seconds.txt"); } }
        static double ExpectedBuild() { double s; try { if (double.TryParse(File.ReadAllText(TimeFile).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out s) && s > 5) return s; } catch { } return 90; }

        /// <summary>Pulls, builds and installs. Returns null when the new version is in place (then call Launch), else why
        /// not; the running version is left as it was.</summary>
        public Task<string> Run()
        {
            return Task.Run(() =>
            {
                try { return Steps(); }
                catch (Exception ex) { Log("FAILED: " + ex.Message); return ex.Message; }
            });
        }

        string Steps()
        {
            int code;
            Log("Update started from " + (Environment.ProcessPath ?? "?") + " (root " + Root + ")");
            // ---- 1. download
            Report(0.02, "Downloading the new version…");
            if (!Directory.Exists(Path.Combine(Root, ".git"))) return Fail(Root + " is not a git clone.");
            var f = Git("fetch --quiet", 120000, out code);
            if (code != 0) return Fail("git fetch failed: " + f);
            if (cancelled) return Fail("Cancelled.");
            Report(0.07, "Downloading the new version…");
            var before = Git("rev-parse --short HEAD", 10000, out code);
            int behind; int.TryParse(Git("rev-list --count HEAD..@{u}", 10000, out code), out behind);
            if (behind > 0)
            {
                var p = Git("pull --ff-only --quiet", 120000, out code);
                if (code != 0) return Fail("git pull failed (local changes in " + Root + "?): " + p);
            }
            var after = Git("rev-parse --short HEAD", 10000, out code);
            Log("Source " + before + " -> " + after);
            if (cancelled) return Fail("Cancelled.");

            // ---- 2. build next to the running program
            var next = Path.Combine(Dist, Util.IsWindows ? "AIHub.next.exe" : "AIHub.next");
            try { if (File.Exists(next)) File.Delete(next); } catch { }
            var psi = Util.IsWindows
                ? new ProcessStartInfo("powershell.exe") : new ProcessStartInfo("/bin/bash");
            if (Util.IsWindows) foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Root, "build.ps1"), "-Out", next }) psi.ArgumentList.Add(a);
            else foreach (var a in new[] { Path.Combine(Root, "build.sh"), "--out", next }) psi.ArgumentList.Add(a);
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.WorkingDirectory = Root;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            var expected = ExpectedBuild();
            var sw = Stopwatch.StartNew();
            string last = "";
            var tail = new System.Collections.Generic.List<string>();
            using (build = Process.Start(psi))
            {
                DataReceivedEventHandler h = (s, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    lock (tail) { tail.Add(e.Data.Trim()); if (tail.Count > 12) tail.RemoveAt(0); }
                    var l = e.Data.Trim();
                    if (!l.Contains("warning") && !l.Contains("Avertissement")) last = l.Length > 0 && (l.Contains(":\\") || l.StartsWith("/")) ? System.IO.Path.GetFileName(l.Split(' ')[0]) + "…" : l;
                };
                build.OutputDataReceived += h; build.ErrorDataReceived += h;
                build.BeginOutputReadLine(); build.BeginErrorReadLine();
                while (!build.WaitForExit(250))
                {
                    // eases toward 90 %: on time it reaches about 85 %, a slow build creeps on instead of stalling
                    var t = sw.Elapsed.TotalSeconds / expected;
                    Report(0.10 + 0.80 * (1 - Math.Exp(-1.9 * t)), "Building the new version…", last.Length > 0 ? last : Math.Round(sw.Elapsed.TotalSeconds) + " s");
                    if (sw.Elapsed.TotalMinutes > 15) { try { build.Kill(true); } catch { } return Fail("The build took more than 15 minutes."); }
                }
                build.WaitForExit();
                if (cancelled) return Fail("Cancelled.");
                if (build.ExitCode != 0 || !File.Exists(next))
                {
                    string why; lock (tail) why = string.Join("\n", tail.Where(l => !l.Contains("warning")).Skip(Math.Max(0, tail.Count - 6)));
                    return Fail("The build failed:\n" + (why.Length > 0 ? why : "exit code " + build.ExitCode));
                }
            }
            build = null;
            try { File.WriteAllText(TimeFile, sw.Elapsed.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            Log("Built " + next + " in " + Math.Round(sw.Elapsed.TotalSeconds) + " s");

            // ---- 3. install: rename, never overwrite, a running program
            Report(0.93, "Installing…");
            var target = Target;
            var prev = Util.IsWindows ? Path.ChangeExtension(target, null) + ".prev.exe" : target + ".prev";
            try
            {
                if (File.Exists(prev)) File.Delete(prev);
                if (File.Exists(target)) File.Move(target, prev);
                File.Move(next, target);
                if (!Util.IsWindows) try { File.SetUnixFileMode(target, (UnixFileMode)0x1ED); } catch { }   // 755
            }
            catch (Exception ex)
            {
                try { if (!File.Exists(target) && File.Exists(prev)) File.Move(prev, target); } catch { }
                return Fail("Could not put the new version in place: " + ex.Message);
            }
            NewExe = target;
            if (Util.IsMac)
            {
                var err = RefreshBundle(target);
                if (err != null) Log("App bundle not refreshed (" + err + "); the new program runs from " + target);
                else NewBundle = Bundle;
            }
            Log("Installed " + after + " at " + target);
            Report(1, "Restarting AI Hub…");
            return null;
        }

        // macOS: builds a fresh "AI Hub.app" beside the old one and swaps the folders, so the running app is never written
        string RefreshBundle(string exe)
        {
            try
            {
                var fresh = Bundle + ".new"; var old = Bundle + ".prev";
                if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
                if (Directory.Exists(Bundle)) CopyDir(Bundle, fresh, skipExe: true);
                else
                {
                    // no bundle yet: let build.sh make it the usual way (nothing of it is running)
                    var p = Process.Start(new ProcessStartInfo("/bin/bash") { ArgumentList = { Path.Combine(Root, "build.sh"), "--bundle-only" }, UseShellExecute = false, CreateNoWindow = true });
                    p.WaitForExit(60000);
                    return Directory.Exists(Bundle) ? null : "build.sh --bundle-only made no bundle";
                }
                var macos = Path.Combine(fresh, "Contents", "MacOS");
                Directory.CreateDirectory(macos);
                var inner = Path.Combine(macos, "AIHub");
                File.Copy(exe, inner, true);
                try { File.SetUnixFileMode(inner, (UnixFileMode)0x1ED); } catch { }
                try
                {
                    var cs = Process.Start(new ProcessStartInfo("codesign") { ArgumentList = { "--force", "--deep", "--sign", "-", fresh }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true });
                    cs.WaitForExit(60000);
                }
                catch { }
                if (Directory.Exists(old)) Directory.Delete(old, true);
                Directory.Move(Bundle, old);
                Directory.Move(fresh, Bundle);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        static void CopyDir(string from, string to, bool skipExe)
        {
            Directory.CreateDirectory(to);
            foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(d.Replace(from, to));
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                if (skipExe && file.EndsWith(Path.Combine("Contents", "MacOS", "AIHub"))) continue;
                if (file.Contains(Path.Combine("Contents", "_CodeSignature"))) continue;
                File.Copy(file, file.Replace(from, to), true);
            }
        }

        string Fail(string why) { Log("FAILED: " + why); return why; }

        /// <summary>Starts the installed version; it waits for this process to exit, then reattaches the agents.</summary>
        public void Launch()
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToList();
            for (int i = 0; i < args.Count; i++) if (args[i] == "--wait-pid") { args.RemoveRange(i, Math.Min(2, args.Count - i)); i--; }
            args.Add("--wait-pid"); args.Add(Environment.ProcessId.ToString());
            ProcessStartInfo psi;
            if (Util.IsMac && NewBundle != null && RunningFromBundle)
            {
                // through Launch Services: the new app is not a child of this one, so it lives on when this one quits
                psi = new ProcessStartInfo("open") { UseShellExecute = false };
                foreach (var a in new[] { "-n", NewBundle, "--args" }) psi.ArgumentList.Add(a);
            }
            else psi = new ProcessStartInfo(NewExe) { UseShellExecute = false, WorkingDirectory = Environment.CurrentDirectory };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Log("Starting " + (psi.FileName == "open" ? NewBundle : NewExe));
            Process.Start(psi);
        }
    }
}
