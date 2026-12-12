using System;
using System.Reflection;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("Quick AI")]
[assembly: AssemblyDescription("Windows 桌面快捷问答")]
[assembly: AssemblyProduct("Quick AI")]
[assembly: AssemblyVersion("0.6.0.0")]
[assembly: AssemblyFileVersion("0.6.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace QuickAI
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool startup = Array.Exists(args, arg => String.Equals(arg, "--startup", StringComparison.OrdinalIgnoreCase));
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            MainWindow window = null;
            try
            {
                using (var gate = InstanceGate.TryOpen(delegate {
                    if (!app.Dispatcher.HasShutdownStarted)
                        app.Dispatcher.BeginInvoke(DispatcherPriority.Normal,
                            new Action(delegate { if (window != null) window.ShowPanel(); }));
                }, !startup))
                {
                    if (gate == null) return;
                    var preferences = Preferences.Load();
                    window = new MainWindow(preferences, ApiClient.StreamForEndpointAsync, QuestionArchive.ForCurrentUser());
                    app.MainWindow = window;
                    using (var shell = new DesktopShell(window, window.ShowPanel, window.TogglePanel,
                                                         window.NewChat, window.Settings, window.Quit))
                    {
                        window.SourceInitialized += delegate {
                            bool registered = shell.Attach(preferences.Shortcut);
                            window.SetDesktopStatus(registered, shell.ApplyShortcut);
                        };
                        app.SessionEnding += delegate { window.Quit(); };
                        if (startup)
                        {
                            window.StartInOrb();
                            app.Run();
                        }
                        else app.Run(window);
                    }
                }
            }
            catch (Exception error)
            {
                if (startup) { Environment.ExitCode = 1; return; }
                MessageBox.Show("Quick AI 无法继续运行。\n" + error.GetBaseException().Message,
                    "Quick AI", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
