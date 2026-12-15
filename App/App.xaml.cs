using System.IO;
using System.Windows;

namespace RimworldLauncher;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A programmatic host may supply its own isolated window and error handling.
        if (MainWindow is not null) return;
        DispatcherUnhandledException += (_, error) =>
        {
            try
            {
                var directory = Path.Combine(AppContext.BaseDirectory, "launcher-data"); Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "unhandled.log"), $"{DateTime.Now:O}\n{error.Exception}\n");
            }
            catch { }
            MessageBox.Show(string.IsNullOrWhiteSpace(error.Exception.Message) ? $"{error.Exception.GetType().Name} (0x{error.Exception.HResult:X8})" : error.Exception.Message, "RimLaunch · 操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            error.Handled = true;
        };
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
