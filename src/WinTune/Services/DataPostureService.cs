using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One diagnostic-data setting as Windows reports it.</summary>
public sealed record DiagnosticDataSetting(string Name, string Value, string Label, string Recommended)
{
    /// <summary>
    /// True when the current setting collects more than the recommended minimum.
    /// </summary>
    /// <remarks>
    /// Reported, never changed. Diagnostic-data level is a policy choice an organisation makes deliberately,
    /// often for support reasons, and a maintenance tool lowering it would be making that decision for the
    /// owner while claiming to help.
    /// </remarks>
    public bool CollectsMoreThanRecommended => !string.IsNullOrEmpty(Recommended) && Recommended != Value;
}

/// <summary>Data held on this machine that identifies its owner or usage.</summary>
public sealed record LocalDataCategory(string Name, string Path, long Bytes, string Explanation, DataSensitivity Sensitivity);

/// <summary>How identifying a category of local data is.</summary>
public enum DataSensitivity
{
    /// <summary>Machine data; says nothing about the person using it.</summary>
    Machine = 0,

    /// <summary>Touches the user account without identifying a person.</summary>
    Account = 1,

    /// <summary>Could identify the user to someone with other information.</summary>
    Identifying = 2
}

/// <summary>The diagnostic-data and local-data posture.</summary>
public sealed record DataPostureReport(
    IReadOnlyList<DiagnosticDataSetting> DiagnosticData,
    IReadOnlyList<LocalDataCategory> LocalData,
    IReadOnlyList<string> NotReadable)
{
    public long IdentifyingBytes => LocalData.Where(c => c.Sensitivity == DataSensitivity.Identifying).Sum(c => c.Bytes);

    public string Summary => DiagnosticData.Count == 0 && LocalData.Count == 0
        ? "No diagnostic-data settings or local data categories could be read."
        : $"{DiagnosticData.Count} diagnostic-data setting(s), {LocalData.Count} local data categor(ies) totalling " +
          $"{CleanupService.FormatBytes(LocalData.Sum(c => c.Bytes))}.";
}

/// <summary>
/// Windows diagnostic-data posture and a local data inventory.
/// </summary>
/// <remarks>
/// Read-only, and it changes nothing.
/// <para>
/// The diagnostic-data level is a deliberate policy decision, often made for support or compliance reasons. A
/// maintenance tool that quietly lowered it would be making that decision for the owner. WinTune reports the
/// current level, the recommended level, and where they differ — and leaves the decision alone.
/// </para>
/// <para>
/// The local inventory exists so the user can see what a maintenance tool is standing next to. Categories are
/// graded by how identifying they are, which is a judgement about content rather than about location: a
/// document folder holds things that can name a person, and its size says nothing about that.
/// </para>
/// </remarks>
public sealed class DataPostureService
{
    private readonly JsonlLogger _logger;

    public DataPostureService(JsonlLogger logger) => _logger = logger;

    /// <summary>Reports diagnostic-data posture and the local data inventory.</summary>
    public Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default) =>
        Task.Run(() => Diagnose(ctx, ct), ct);

    private OperationResult Diagnose(OperationContext ctx, CancellationToken ct)
    {
        var report = Read(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        foreach (var setting in report.DiagnosticData)
        {
            ctx.Log(DiagnosticSeverity.Info,
                $"{setting.Label}: {setting.Value}{(setting.Recommended.Length > 0 ? $" (Windows recommends {setting.Recommended})" : "")}");
        }

        foreach (var setting in report.DiagnosticData.Where(s => s.CollectsMoreThanRecommended))
        {
            ctx.Find(DiagnosticSeverity.Info, $"{setting.Label} collects more than Windows recommends",
                $"Current level is {setting.Value}; the recommended level is {setting.Recommended}. More data improves Microsoft's ability to diagnose problems, and means more is collected.",
                "This is a policy choice, often made for support or compliance reasons. WinTune reports it and does not change it.");
        }

        foreach (var category in report.LocalData.OrderByDescending(c => c.Bytes))
        {
            ctx.Log(DiagnosticSeverity.Info,
                $"{category.Name}: {CleanupService.FormatBytes(category.Bytes)} ({category.Sensitivity}) - {category.Explanation}");
        }

        foreach (var category in report.LocalData.Where(c => c.Sensitivity == DataSensitivity.Identifying))
        {
            ctx.Find(DiagnosticSeverity.Info, $"Identifying data present: {category.Name}",
                $"{CleanupService.FormatBytes(category.Bytes)} at {category.Path}. {category.Explanation}",
                "Listed so you can see it exists. WinTune reports only aggregate sizes here; it does not read file contents, and no cleanup operation targets these locations.");
        }

        foreach (var path in report.NotReadable.Take(10))
            ctx.Log(DiagnosticSeverity.Info, $"Could not read: {path}");

        return ctx.Complete(OperationResultKind.Information, report.Summary);
    }

    /// <summary>Reads the posture.</summary>
    public DataPostureReport Read(CancellationToken ct = default)
    {
        var unreadable = new List<string>();
        var diagnostic = ReadDiagnosticData();
        var local = ReadLocalData(unreadable);
        return new DataPostureReport(diagnostic, local, unreadable);
    }

    /// <summary>
    /// Reads the diagnostic-data level from the registry.
    /// </summary>
    /// <remarks>
    /// Read from the policy keys rather than the Settings app, because the policy keys are what actually govern
    /// collection and they are readable without elevation. A value of 0 means the diagnostic-data level was never
    /// configured, which is different from a configured level and is reported as such rather than as "off".
    /// </remarks>
    internal static IReadOnlyList<DiagnosticDataSetting> ReadDiagnosticData()
    {
        const string root = @"SOFTWARE\Policies\Microsoft\SxS\WindowsTelemetry";
        var settings = new List<DiagnosticDataSetting>();

        void Add(string name, string value, string recommended, string label)
        {
            settings.Add(new DiagnosticDataSetting(name, value, label, recommended));
        }

        var allow = ReadString(root, "AllowDiagnosticData");
        if (allow is null)
        {
            // Never configured. Windows' own default is 1 (basic) for most editions; saying "default" is the
            // honest description and avoids implying the machine collects nothing.
            Add("AllowDiagnosticData", "not configured (Windows default applies)", "1", "Diagnostic data collection");
        }
        else
        {
            Add("AllowDiagnosticData", allow, "1", "Diagnostic data collection");
        }

        var tail = ReadString(root, "AllowDeviceNameInDiagnosticData");
        Add("AllowDeviceNameInDiagnosticData", tail ?? "not configured", "0", "Device name in diagnostics");

        var sid = ReadString(root, "AllowDeviceIdInDiagnosticData");
        Add("AllowDeviceIdInDiagnosticData", sid ?? "not configured", "0", "Device identifier in diagnostics");

        var stack = ReadString(root, "DisableDiagnosticDataStackerUpload");
        Add("DisableDiagnosticDataStackerUpload", stack ?? "not configured", "", "Diagnostic data stacker upload");

        return settings;
    }

    private static string? ReadString(string keyPath, string valueName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue(valueName)?.ToString();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Enumerates the well-known locations that hold data about the user.
    /// </summary>
    /// <remarks>
    /// Sizes are aggregated per category and no file content is opened. The point is to show scale, not to read
    /// anything — which is also why the categories are described by what they are rather than by their size alone.
    /// </remarks>
    internal IReadOnlyList<LocalDataCategory> ReadLocalData(List<string> unreadable)
    {
        var categories = new List<LocalDataCategory>();
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        void Measure(string name, string path, string explanation, DataSensitivity sensitivity)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
            try
            {
                var size = FileSafety.CalculateSize(path, CancellationToken.None, fileLimit: 50_000);
                if (size <= 0) return;
                categories.Add(new LocalDataCategory(name, path, size, explanation, sensitivity));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(path);
                _logger.Warn("Local data category could not be measured", new { path, error = ex.Message });
            }
        }

        Measure("Documents", Path.Combine(user, "Documents"),
            "Files a person created or saved. Their size says nothing about what they are.", DataSensitivity.Identifying);
        Measure("Desktop", Path.Combine(user, "Desktop"),
            "Often the most personal folder on a machine, and the least protected.", DataSensitivity.Identifying);
        Measure("Downloads", Path.Combine(user, "Downloads"),
            "Files retrieved from elsewhere. Commonly unexamined.", DataSensitivity.Identifying);
        Measure("Pictures", Path.Combine(user, "Pictures"),
            "Photographs. Identifying content by nature.", DataSensitivity.Identifying);
        Measure("Browser profiles", Path.Combine(local, "Microsoft"),
            "Per-site caches, cookies and history across Chromium browsers.", DataSensitivity.Account);
        Measure("Application settings", roaming,
            "Per-user configuration written by installed programs.", DataSensitivity.Machine);
        Measure("Crash dumps", Path.Combine(local, "CrashDumps"),
            "Diagnostic crash data written when a program fails.",
            DataSensitivity.Machine);

        return categories.OrderByDescending(c => c.Bytes).ToList();
    }
}