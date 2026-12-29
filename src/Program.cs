using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;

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

            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AIHub.Styles.xaml"))
                app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));

            Hub hub = null;
            try
            {
                var st = Settings.Load();
                if (!File.Exists(Settings.FilePath)) { try { st.Save(); } catch { } }
                hub = new Hub(st);
                hub.Start();
                app.DispatcherUnhandledException += (o, e) => { hub.Log("UI error: " + e.Exception); e.Handled = true; };
                var w = new MainWindow(hub);
                return app.Run(w);
            }
            catch (Exception ex)
            {
                MessageBox.Show("AI Hub could not start:\n\n" + ex, "AI Hub", MessageBoxButton.OK, MessageBoxImage.Error);
                if (hub != null) hub.Shutdown();
                return 1;
            }
        }
    }
}
