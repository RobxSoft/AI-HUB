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
            }
            Util.FixUnixPath();
            try { return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
            catch (Exception ex) { Fatal(ex); return 1; }
        }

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
