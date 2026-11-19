using Microsoft.UI.Xaml;

namespace HistScope;

public partial class App : Application
{
    private Window? _window;
    public static readonly string CrashLog = Path.Combine(Path.GetTempPath(), "HistScope_crash.log");

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => LogCrash(e.Exception);
    }

    public static void LogCrash(Exception ex)
    {
        try { File.AppendAllText(CrashLog, $"{DateTime.Now:O}\n{ex}\n\n"); } catch { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            throw;
        }
    }
}
