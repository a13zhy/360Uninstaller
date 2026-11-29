using System.IO;
using ResidualCleaner.Maui.Services;

namespace ResidualCleaner.Maui;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        MainPage = new MainPage();
    }

    private static void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            if (e.ExceptionObject is Exception ex)
                File.AppendAllText(AppPaths.LogFile,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] 未处理异常：{ex}{Environment.NewLine}");
        }
        catch { }
    }
}
