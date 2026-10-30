using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using WinTune.Infrastructure;
using WinTune.Services;
using WinTune.UI;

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

        // Apply the saved palette before StartupUri creates the window, so there is no dark flash on a light
        // desktop or vice versa.
        WinTune.Theming.ThemeManager.Initialize(Services.Paths.Root);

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
        // A WinExe has no console of its own. Without attaching to the parent console, `--dry-run` and the
        // JSON status lines written directly to Console.Out are discarded, which makes a scheduled run look
        // silent even though it produced an answer.
        TryAttachParentConsole();

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        try
        {
            var options = ProCliService.Parse(args);
            var outcome = ExecuteHeadlessAsync(options, cancellation.Token).GetAwaiter().GetResult();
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

    /// <summary>
    /// Runs the command on a thread with no synchronization context.
    /// </summary>
    /// <remarks>
    /// This is not an optimization, it is a deadlock fix. A WPF application installs a
    /// <see cref="System.Threading.DispatcherSynchronizationContext"/> on the startup thread, and every
    /// <c>await</c> in an operation posts its continuation back to that dispatcher. Calling
    /// <c>ExecuteAsync(...).GetAwaiter().GetResult()</c> directly from <c>OnStartup</c> therefore blocks the
    /// dispatcher that the continuations need, and the process hangs on the first process wait — which is why
    /// the purely synchronous paths (<c>--help</c>, <c>--list-ops</c>, <c>--license-status</c>) worked while any
    /// real operation hung. Running the work through the thread pool removes the context, so continuations
    /// never need the dispatcher.
    /// </remarks>
    private static Task<CliExecutionOutcome> ExecuteHeadlessAsync(CliOptions options, CancellationToken ct) =>
        Task.Run(() => Services.Cli.ExecuteAsync(options, ct), ct);

    private const uint AttachParentProcess = 0xFFFFFFFF;

    /// <summary>Attaches a WinExe to the console that launched it, when there is one.</summary>
    /// <remarks>
    /// Failures are ignored on purpose: a scheduled task or a double-click has no parent console, and the
    /// process must still return its exit code in that case.
    /// </remarks>
    private static void TryAttachParentConsole()
    {
        if (!OperatingSystem.IsWindows()) return;

        try
        {
            if (!AttachConsole(AttachParentProcess)) return;
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
        }
        catch (IOException)
        {
            // No console to attach to.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint dwProcessId);

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Services.Logger.Error("Unhandled UI exception", e.Exception);
        try
        {
            new WpfDialogService().Error(
                "WinTune encountered an unexpected error. The event was recorded in the local log.",
                "WinTune");
        }
        catch
        {
            // The last-resort native dialog is used only if the themed window itself cannot be created.
            MessageBox.Show(
                "WinTune encountered an unexpected error. The event was recorded in the local log.",
                "WinTune",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        e.Handled = true;
    }
}