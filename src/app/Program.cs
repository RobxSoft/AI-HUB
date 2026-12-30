// Entry point: reads --settings / --data, fixes PATH on macOS and Linux, then runs the Avalonia app.
using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;

namespace AIHub
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "--settings") Settings.OverridePath = Path.GetFullPath(args[i + 1]);
                if (args[i] == "--data") Util.DataOverride = Path.GetFullPath(args[i + 1]);
                if (args[i] == "--wait-pid")
                {
                    Restarted = true;
                    // a restart: the previous AI Hub is still closing (it frees the port its agents talk to)
                    int pid; if (int.TryParse(args[i + 1], out pid)) try { using (var old = System.Diagnostics.Process.GetProcessById(pid)) old.WaitForExit(30000); } catch { }
                }
            }
            args = StripWait(args);
            Util.FixUnixPath();
            try { return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
            catch (Exception ex) { Fatal(ex); return 1; }
        }

        /// <summary>This AI Hub was started by the previous one (update or restart): it brings its window forward.</summary>
        public static bool Restarted;

        static string[] StripWait(string[] args)
        {
            var l = new System.Collections.Generic.List<string>();
            for (int i = 0; i < args.Length; i++) { if (args[i] == "--wait-pid") { i++; continue; } l.Add(args[i]); }
            return l.ToArray();
        }

        /// <summary>Starts AI Hub again with the same arguments once this one has closed.</summary>
        public static void Relaunch()
        {
            var exe = Environment.ProcessPath;
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Environment.CurrentDirectory };
            foreach (var a in StripWait(Environment.GetCommandLineArgs().Skip1())) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--wait-pid"); psi.ArgumentList.Add(Environment.ProcessId.ToString());
            System.Diagnostics.Process.Start(psi);
        }

        static string[] Skip1(this string[] a) { var r = new string[Math.Max(0, a.Length - 1)]; Array.Copy(a, 1, r, 0, r.Length); return r; }

        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);

        // Startup failed before a window could show it: tell the user however the platform allows, and keep a copy.
        public static void Fatal(Exception ex)
        {
            var text = "AI Hub could not start:\n\n" + ex;
            try { File.WriteAllText(Path.Combine(Util.AppDataDir, "crash.log"), DateTime.Now.ToString("o") + "\n" + text); } catch { }
            Console.Error.WriteLine(text);
            if (OperatingSystem.IsWindows()) { try { MessageBoxW(IntPtr.Zero, text, "AI Hub", 0x10); } catch { } }
        }
    }
}
