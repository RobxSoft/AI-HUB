// The Avalonia application: loads the theme, starts the hub and opens the main window.
using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace AIHub
{
    public partial class App : Application
    {
        public static Hub HubInstance;

        public override void Initialize() { AvaloniaXamlLoader.Load(this); }

        public override void OnFrameworkInitializationCompleted()
        {
            var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            if (desktop != null)
            {
                desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
                try
                {
                    var st = Settings.Load();
                    if (!File.Exists(Settings.FilePath)) { try { st.Save(); } catch { } }
                    var hub = HubInstance = new Hub(st);
                    hub.Start();
                    Usage.Init(hub);
                    hub.Companion = new Companion(hub);
                    hub.Companion.Resume();
                    Dispatcher.UIThread.UnhandledException += (o, e) => { hub.Log("UI error: " + e.Exception); e.Handled = true; };
                    desktop.MainWindow = new MainWindow(hub);
                    desktop.Exit += (o, e) => hub.Shutdown();
                }
                catch (Exception ex)
                {
                    Program.Fatal(ex);
                    if (HubInstance != null) HubInstance.Shutdown();
                    desktop.Shutdown(1);
                }
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
