using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace STLauncher.App;

public partial class App : System.Windows.Application
{
    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show($"发生未处理异常：\n{e.Exception.Message}", "ST-Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
    }
}
