using System.Windows;
using System.Windows.Threading;
using WinTune.Infrastructure;
using WinTune.Services;

namespace WinTune;

public partial class App : Application
{
    public static ServiceContainer Services { get; } = ServiceContainer.Create();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Headless mode: a command line was supplied, so no window is created. Startup returns the process
        // exit code and the run finishes with the process, which is what scheduled tasks and CI need.
        if (e.Args.Length > 0)
        {
            var exitCode = RunHeadless(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("WINTUNE_SOFTWARE_RENDER"), "1", StringComparison.OrdinalIgnoreCase))
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Services.Logger.Error("Unhandled AppDomain exception", args.ExceptionObject as Exception);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    /// <summary>
    /// Executes a command line with no window and returns the documented exit code.
    /// </summary>
    /// <remarks>
    /// Runs on a background thread so a long repair cannot be mistaken for a hung process, and the outcome is
    /// written to stdout/stderr exactly as a console application would write it. Cancellation is wired to
    /// Ctrl+C so a scheduled run can be stopped the same way an interactive one can.
    /// </remarks>
    private static int RunHeadless(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        try
        {
            var cli = Services.Cli;
            var options = ProCliService.Parse(args);
            var outcome = cli.ExecuteAsync(options, cancellation.Token).GetAwaiter().GetResult();
            if (!string.IsNullOrEmpty(outcome.StandardOutput)) Console.Out.Write(outcome.StandardOutput);
            if (!string.IsNullOrEmpty(outcome.StandardError)) Console.Error.Write(outcome.StandardError);
            Console.Out.Flush();
            Console.Error.Flush();
            return outcome.ExitCode;
        }
        catch (Exception ex)
        {
            Services.Logger.Error("Headless execution failed", ex);
            Console.Error.WriteLine($"WinTune failed: {ex.Message}");
            return ExitCodes.InternalError;
        }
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