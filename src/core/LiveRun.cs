// An agent's CLI run that can outlive AI Hub: the CLI reads its prompt from a file and writes its output to files, so
// closing AI Hub (an update restart) does not kill it; the next AI Hub finds it again by pid + start time and goes on
// reading its output where the last one stopped.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AIHub
{
    public class LiveRun
    {
        public int Pid;
        public long StartTicks;            // process start time: a reused pid is not taken for the run
        public string InPath, OutPath, ErrPath;
        public long OutPos, ErrPos;        // bytes of complete lines already read
        public Process Proc;               // null when the process was already gone at attach time
        volatile bool stop;
        Thread thread;

        // ------------------------------------------------------------------ start
        static readonly object StartLock = new object();

        public static LiveRun Start(ProcessStartInfo psi, string prompt, string basePath)
        {
            var run = new LiveRun { InPath = basePath + ".in", OutPath = basePath + ".out", ErrPath = basePath + ".err" };
            File.WriteAllBytes(run.InPath, new UTF8Encoding(false).GetBytes(prompt ?? ""));
            if (Util.IsWindows) run.Pid = StartWindows(psi, run);
            else run.Pid = StartUnix(psi, run);
            try { run.Proc = Process.GetProcessById(run.Pid); run.StartTicks = run.Proc.StartTime.ToUniversalTime().Ticks; } catch { }
            return run;
        }

        static int StartUnix(ProcessStartInfo psi, LiveRun run)
        {
            // sh opens the files and execs the CLI in its place: same pid, no pipe back to AI Hub
            var p = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, WorkingDirectory = psi.WorkingDirectory };
            p.ArgumentList.Add("-c");
            p.ArgumentList.Add("exec \"$0\" \"$@\" <\"$AIHUB_IN\" >\"$AIHUB_OUT\" 2>\"$AIHUB_ERR\"");
            p.ArgumentList.Add(psi.FileName);
            foreach (var a in psi.ArgumentList) p.ArgumentList.Add(a);
            p.Environment["AIHUB_IN"] = run.InPath; p.Environment["AIHUB_OUT"] = run.OutPath; p.Environment["AIHUB_ERR"] = run.ErrPath;
            File.WriteAllBytes(run.OutPath, new byte[0]); File.WriteAllBytes(run.ErrPath, new byte[0]);
            using (var proc = Process.Start(p)) return proc.Id;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb; public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetHandleInformation(SafeHandle h, int mask, int flags);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static int StartWindows(ProcessStartInfo psi, LiveRun run)
        {
            const int HANDLE_FLAG_INHERIT = 1;
            const uint CREATE_NO_WINDOW = 0x08000000, CREATE_BREAKAWAY_FROM_JOB = 0x01000000, CREATE_NEW_PROCESS_GROUP = 0x00000200;
            var share = FileShare.ReadWrite | FileShare.Delete;
            lock (StartLock)   // the files are inheritable only while this one run starts
            {
                using (var fin = new FileStream(run.InPath, FileMode.Open, FileAccess.Read, share))
                using (var fout = new FileStream(run.OutPath, FileMode.Create, FileAccess.Write, share))
                using (var ferr = new FileStream(run.ErrPath, FileMode.Create, FileAccess.Write, share))
                {
                    foreach (var f in new[] { fin, ferr, fout }) SetHandleInformation(f.SafeFileHandle, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT);
                    var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)), dwFlags = 0x100 /* STARTF_USESTDHANDLES */,
                        hStdInput = fin.SafeFileHandle.DangerousGetHandle(), hStdOutput = fout.SafeFileHandle.DangerousGetHandle(), hStdError = ferr.SafeFileHandle.DangerousGetHandle() };
                    var cmd = new StringBuilder("\"" + psi.FileName + "\" " + psi.Arguments);
                    PROCESS_INFORMATION pi;
                    // leave AI Hub's job (if any) so the run survives AI Hub closing; some jobs forbid it
                    bool ok = CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, true, CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP | CREATE_BREAKAWAY_FROM_JOB, IntPtr.Zero, psi.WorkingDirectory, ref si, out pi);
                    if (!ok) ok = CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, true, CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP, IntPtr.Zero, psi.WorkingDirectory, ref si, out pi);
                    if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
                    CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
                    return pi.dwProcessId;
                }
            }
        }

        // ------------------------------------------------------------------ attach after a restart
        /// <summary>The run as the last AI Hub left it; Proc is null when the process has ended meanwhile (the rest of
        /// its output is still read). Null when its output file is gone.</summary>
        public static LiveRun Attach(int pid, long startTicks, string inPath, string outPath, string errPath, long outPos, long errPos)
        {
            if (string.IsNullOrEmpty(outPath) || !File.Exists(outPath)) return null;
            var run = new LiveRun { Pid = pid, StartTicks = startTicks, InPath = inPath, OutPath = outPath, ErrPath = errPath, OutPos = outPos, ErrPos = errPos };
            try
            {
                var p = Process.GetProcessById(pid);
                if (!p.HasExited && Math.Abs(p.StartTime.ToUniversalTime().Ticks - startTicks) < TimeSpan.TicksPerSecond) run.Proc = p;
                else p.Dispose();
            }
            catch { }
            return run;
        }

        public bool Alive { get { try { return Proc != null && !Proc.HasExited; } catch { return false; } } }

        // ------------------------------------------------------------------ following the output
        /// <summary>Reads the output line by line on a background thread until the process ends (onExit) or Detach.</summary>
        public void Follow(Action<string> onOut, Action<string> onErr, Action<int> onExit)
        {
            stop = false;
            thread = new Thread(() =>
            {
                var share = FileShare.ReadWrite | FileShare.Delete;
                FileStream fo = null, fe = null;
                try
                {
                    fo = new FileStream(OutPath, FileMode.Open, FileAccess.Read, share);
                    if (ErrPath != null && File.Exists(ErrPath)) fe = new FileStream(ErrPath, FileMode.Open, FileAccess.Read, share);
                    var po = new List<byte>(); var pe = new List<byte>();
                    var buf = new byte[64 * 1024];
                    while (true)
                    {
                        bool got = Read(fo, ref OutPos, po, buf, onOut) | (fe != null && Read(fe, ref ErrPos, pe, buf, onErr));
                        if (stop) return;
                        if (got) continue;
                        if (!Alive)
                        {
                            Thread.Sleep(150);   // the last bytes the process wrote before exiting
                            while (Read(fo, ref OutPos, po, buf, onOut) | (fe != null && Read(fe, ref ErrPos, pe, buf, onErr))) { }
                            if (po.Count > 0) onOut(Encoding.UTF8.GetString(po.ToArray()));
                            if (pe.Count > 0) onErr(Encoding.UTF8.GetString(pe.ToArray()));
                            int code = 0;
                            try { if (Proc != null) code = Proc.ExitCode; } catch { }
                            if (stop) return;
                            onExit(code);
                            return;
                        }
                        Thread.Sleep(120);
                    }
                }
                catch (Exception ex) { if (!stop) { onErr("[AI Hub] could not read the run output: " + ex.Message); onExit(-1); } }
                finally { if (fo != null) fo.Dispose(); if (fe != null) fe.Dispose(); }
            }) { IsBackground = true, Name = "run-" + Pid };
            thread.Start();
        }

        // Reads what is new; hands over each complete line and advances pos past it. True when bytes were read.
        static bool Read(FileStream f, ref long pos, List<byte> pending, byte[] buf, Action<string> onLine)
        {
            f.Position = pos + pending.Count;
            int n = f.Read(buf, 0, buf.Length);
            if (n <= 0) return false;
            int start = 0;
            for (int i = 0; i < n; i++)
            {
                if (buf[i] != (byte)'\n') continue;
                for (int k = start; k < i; k++) pending.Add(buf[k]);
                int len = pending.Count; if (len > 0 && pending[len - 1] == (byte)'\r') len--;
                var line = Encoding.UTF8.GetString(pending.ToArray(), 0, len);
                pos += pending.Count + 1;
                pending.Clear();
                start = i + 1;
                onLine(line);
            }
            for (int k = start; k < n; k++) pending.Add(buf[k]);
            return true;
        }

        /// <summary>Stops reading but leaves the process running (AI Hub restarts and attaches again).</summary>
        public void Detach()
        {
            stop = true;
            if (thread != null && thread != Thread.CurrentThread) thread.Join(3000);
        }

        public void DeleteFiles()
        {
            foreach (var f in new[] { InPath, OutPath, ErrPath }) try { if (f != null && File.Exists(f)) File.Delete(f); } catch { }
        }
    }
}
