using System.Windows;
using System.Windows.Threading;
using WinTune.Infrastructure;

namespace WinTune;

public partial class App : Application
{
    public static ServiceContainer Services { get; } = ServiceContainer.Create();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (string.Equals(Environment.GetEnvironmentVariable("WINTUNE_SOFTWARE_RENDER"), "1", StringComparison.OrdinalIgnoreCase))
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Services.Logger.Error("Unhandled AppDomain exception", args.ExceptionObject as Exception);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Services.Logger.Error("Unhandled UI exception", e.Exception);
        MessageBox.Show(
            "WinTune encountered an unexpected error. The event was recorded in the local log.",
            "WinTune",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
