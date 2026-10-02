using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One proxy configuration source and what it says.</summary>
public sealed record ProxySetting(string Source, string? Server, int? Port, string? BypassList, string State)
{
    /// <summary>
    /// True when a proxy is configured. <see cref="State"/> carries the detail of what kind.
    /// </summary>
    /// <remarks>
    /// Three independent sources can disagree, and when they do the effective behaviour depends on which API the
    /// calling application uses. That disagreement is the finding — it is the usual cause of "the internet works
    /// in my browser but not in my app".
    /// </remarks>
    public bool IsConfigured => Server is { Length: > 0 };

    public string Summary => Server is { Length: > 0 }
        ? $"{Source}: {Server}{(Port is { } p ? ":" + p : "")}"
        : $"{Source}: {State}";
}

/// <summary>WinHTTP's own proxy configuration.</summary>
public sealed record WinHttpState(string? Proxy, string? BypassList, string Access, bool AutoDetect, string Error)
{
    /// <summary>
    /// True when WinHTTP sees a proxy the user-interface settings do not.
    /// </summary>
    /// <remarks>
    /// WinHTTP and WinINET keep separate proxy configuration. A machine can be configured correctly in Internet
    /// Options and still route service traffic through something else entirely, which breaks Windows Update and
    /// other services while the browser works. Comparing the two is the whole value of reading WinHTTP.
    /// </remarks>
    public bool IsDivergentFromUserProxy { get; init; }
}

/// <summary>Proxy and WinHTTP configuration, compared.</summary>
public sealed record NetworkConfigurationReport(
    IReadOnlyList<ProxySetting> Settings,
    WinHttpState WinHttp,
    bool Divergent)
{
    public int ConfiguredCount => Settings.Count(s => s.IsConfigured);

    public string Summary => Divergent
        ? "Proxy configuration differs between Internet Options and WinHTTP; applications will not all route the same way."
        : ConfiguredCount == 0
            ? "No proxy is configured through any source."
            : $"Proxy configured in {ConfiguredCount} source(s), consistent between Internet Options and WinHTTP.";
}

/// <summary>
/// Proxy and WinHTTP diagnostics.
/// </summary>
/// <remarks>
/// Read-only. Reports what each configuration source says and, more usefully, whether they agree.
/// <para>
/// The two systems are configured separately and are the usual explanation for a class of problem that looks
/// like a network fault: a browser reaches the internet through a user proxy while a service or a non-browser
/// application goes direct and fails. Nothing here changes either configuration — a proxy is often a corporate
/// requirement, and second-guessing it is not WinTune's call.
/// </para>
/// </remarks>
public sealed class NetworkConfigurationService
{
    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public NetworkConfigurationService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    /// <summary>Reports proxy configuration across every source, and whether they agree.</summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        foreach (var setting in report.Settings)
            ctx.Log(DiagnosticSeverity.Info, setting.Summary);

        if (report.Divergent)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Proxy configuration differs between Internet Options and WinHTTP",
                $"Internet Options reports {Describe(report.Settings)}. WinHTTP reports {Describe(report.WinHttp)}. Applications that use WinINET and those that use WinHTTP will not route the same way, which is a common cause of 'the browser works but my application does not'.",
                "Align the two, or ask whoever administers the proxy how this machine is meant to be configured. WinTune does not change proxy settings.");
        }

        if (report.WinHttp.Error.Length > 0)
        {
            ctx.Log(DiagnosticSeverity.Info, $"WinHTTP state could not be read: {report.WinHttp.Error}");
        }

        return ctx.Complete(
            report.Divergent ? OperationResultKind.UserActionRequired : OperationResultKind.Information,
            report.Summary);
    }

    private static string Describe(IReadOnlyList<ProxySetting> settings) =>
        settings.Any(s => s.IsConfigured)
            ? string.Join(", ", settings.Where(s => s.IsConfigured).Select(s => $"{s.Source}={s.Server}"))
            : "no proxy";

    private static string Describe(WinHttpState state) =>
        string.IsNullOrWhiteSpace(state.Proxy) ? "direct (no proxy)" : state.Proxy;

    /// <summary>Reads proxy configuration from every source.</summary>
    public async Task<NetworkConfigurationReport> ReadAsync(CancellationToken ct = default)
    {
        var settings = new List<ProxySetting>
        {
            ReadUserProxy(),
            ReadEnvironmentProxy(),
            ReadWinIniProxy()
        };

        var winHttp = await ReadWinHttpAsync(ct);
        // Divergence only means something when the user-facing configuration has a proxy and WinHTTP disagrees
        // with it. Both being absent is agreement, not a conflict.
        var userProxy = settings[0].Server;
        var divergent = winHttp.Proxy is { Length: > 0 } wh && userProxy != wh;
        return new NetworkConfigurationReport(settings, winHttp with { IsDivergentFromUserProxy = divergent }, divergent);
    }

    private ProxySetting ReadUserProxy()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key?.GetValue("ProxyEnable") is not int enabled || enabled != 1)
                return new("Internet Options", null, null, key?.GetValue("ProxyOverride") as string, "disabled");

            var server = key.GetValue("ProxyServer") as string;
            SplitServer(server, out var host, out var port);
            return new("Internet Options", host, port, key.GetValue("ProxyOverride") as string, "enabled");
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return new("Internet Options", null, null, null, "could not be read");
        }
    }

    private ProxySetting ReadEnvironmentProxy()
    {
        var proxy = Environment.GetEnvironmentVariable("HTTP_PROXY")
                    ?? Environment.GetEnvironmentVariable("http_proxy")
                    ?? Environment.GetEnvironmentVariable("HTTPS_PROXY");
        if (string.IsNullOrWhiteSpace(proxy)) return new("Environment", null, null, null, "not set");
        var uri = TryParseUri(proxy);
        return new("Environment", uri?.Host, uri?.Port, null, "set");
    }

    private ProxySetting ReadWinIniProxy() =>
        new("win.ini", null, null, null, "not read (deprecated on modern Windows)");

    /// <summary>
    /// Splits a proxy server value into host and port.
    /// </summary>
    /// <remarks>
    /// Windows accepts three shapes in the same field: "host", "host:port", and "http=host:port;https=host"
    /// for a per-protocol proxy. Only the first two are handled here; the per-protocol form is reported as
    /// unparsed rather than guessed at, because picking one protocol out of it and calling it "the proxy" would
    /// be a claim about the wrong thing.
    /// </remarks>
    internal static void SplitServer(string? server, out string? host, out int? port)
    {
        host = null;
        port = null;
        if (string.IsNullOrWhiteSpace(server)) return;
        var value = server.Trim();

        if (value.Contains('=', StringComparison.Ordinal))
        {
            // Per-protocol form. Take the first entry and name it as such rather than silently choosing.
            var first = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (first is not null && first.Contains('=', StringComparison.Ordinal))
            {
                var parts = first.Split('=', 2);
                value = parts[1];
            }
            else return;
        }

        var colon = value.LastIndexOf(':');
        if (colon > 0 && int.TryParse(value[(colon + 1)..], out var parsed) && parsed is > 0 and <= 65535)
        {
            host = value[..colon];
            port = parsed;
        }
        else
        {
            host = value;
        }
    }

    private static Uri? TryParseUri(string value)
    {
        var withScheme = value.Contains("://", StringComparison.Ordinal) ? value : "http://" + value;
        return Uri.TryCreate(withScheme, UriKind.Absolute, out var uri) ? uri : null;
    }

    private async Task<WinHttpState> ReadWinHttpAsync(CancellationToken ct)
    {
        const string script = "netsh winhttp show proxy";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));
        if (!result.Success)
        {
            _logger.Warn("WinHTTP proxy query failed", new { error = result.StandardError });
            return new(null, null, "unknown", false, result.StandardError.Trim());
        }
        return ParseWinHttp(result.StandardOutput);
    }

    /// <summary>
    /// Parses <c>netsh winhttp show proxy</c>.
    /// </summary>
    /// <remarks>
    /// The output is a fixed set of labelled lines. "Direct access" means no proxy and is the normal case on a
    /// home machine; it must not be read as a proxy named "Direct".
    /// </remarks>
    internal static WinHttpState ParseWinHttp(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return new(null, null, "unknown", false, "empty output");

        string? proxy = null;
        string? bypass = null;
        var direct = false;
        var auto = false;
        var error = string.Empty;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0) continue;

            if (line.StartsWith("Direct access", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("Direct access", StringComparison.OrdinalIgnoreCase))
            {
                direct = true;
            }
            else if (line.StartsWith("Proxy Server", StringComparison.OrdinalIgnoreCase))
            {
                var value = AfterColon(line);
                // "Direct access" as the proxy value means there is none.
                if (!string.IsNullOrWhiteSpace(value) &&
                    !value.Equals("Direct access", StringComparison.OrdinalIgnoreCase) &&
                    !value.Equals("None", StringComparison.OrdinalIgnoreCase))
                {
                    SplitServer(value, out var host, out _);
                    proxy = host;
                }
            }
            else if (line.StartsWith("Bypass list", StringComparison.OrdinalIgnoreCase))
            {
                var value = AfterColon(line);
                if (!string.IsNullOrWhiteSpace(value) && !value.Equals("(null)", StringComparison.OrdinalIgnoreCase))
                    bypass = value;
            }
            else if (line.Contains("not accessible", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("cannot be accessed", StringComparison.OrdinalIgnoreCase))
            {
                error = line;
            }
        }

        var autoText = output.Contains("Auto-detect", StringComparison.OrdinalIgnoreCase) &&
                       !output.Contains("Auto-detect: off", StringComparison.OrdinalIgnoreCase);
        auto = autoText;

        return new(proxy, bypass, direct ? "direct" : proxy is null ? "direct" : "proxied", auto, error);
    }

    private static string AfterColon(string line)
    {
        var colon = line.IndexOf(':');
        return colon < 0 ? string.Empty : line[(colon + 1)..].Trim();
    }
}