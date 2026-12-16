using Microsoft.UI.Xaml;

namespace LanternNetwork.WinUI;

public partial class App : Application
{
    private MainWindow? _window;
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) =>
        {
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LanternNetwork-error.log"), args.Exception.ToString()); }
            catch (System.IO.IOException) { }
        };
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
