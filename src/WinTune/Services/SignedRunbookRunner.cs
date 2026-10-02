using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Whether a runbook may run, and why.</summary>
public sealed record SignedRunbookAdmission(
    bool Admitted,
    PackageVerdict Verdict,
    string PackageId,
    string StateLabel,
    string Explanation,
    IReadOnlyList<string> StepOperationIds)
{
    public string Summary => Admitted
        ? $"Signature accepted for '{PackageId}'. {StepOperationIds.Count} step(s) in the payload."
        : $"Runbook refused: {StateLabel}. Nothing was run.";
}

/// <summary>
/// Runs a runbook only when the package carrying it verifies against the local trust store.
/// </summary>
/// <remarks>
/// <para>
/// The order matters and is the entire point: verification happens before the runbook is parsed into steps and
/// before any step is dispatched, so a package that fails cannot contribute even one operation. Verifying after
/// parsing, or per step, would leave a window in which part of an unverified package had already run.
/// </para>
/// <para>
/// Admission is also not a safety verdict. A verified package can name destructive operations, so each one still
/// goes through the operation engine with its own preview, precondition and approval. What the signature
/// establishes is authorship - "this runbook is the one its publisher signed" - which is the part a shared secret
/// cannot establish and the reason this uses ECDSA rather than the edition key.
/// </para>
/// </remarks>
public sealed class SignedRunbookRunner
{
    private const int MaxSteps = 200;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly PackageTrustService _packages;
    private readonly RunbookService _runbooks;
    private readonly OperationCatalog _catalog;
    private readonly JsonlLogger _logger;

    public SignedRunbookRunner(PackageTrustService packages, RunbookService runbooks, OperationCatalog catalog, JsonlLogger logger)
    {
        _packages = packages;
        _runbooks = runbooks;
        _catalog = catalog;
        _logger = logger;
    }

    /// <summary>
    /// Decides whether a package may be used as a runbook, without running anything.
    /// </summary>
    /// <remarks>
    /// Kept separate from execution so the answer can be inspected, tested and shown before anyone commits to
    /// a change. The step ids are also validated here against the catalog: a package naming an operation this
    /// build does not have is not going to work, and discovering that mid-run is worse than refusing it.
    /// </remarks>
    public SignedRunbookAdmission Admit(SignedPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);

        var check = _packages.Verify(package);
        if (!check.Accepted)
        {
            _logger.Warn("Signed runbook refused", new { package.PackageId, verdict = check.Verdict.ToString() });
            return new SignedRunbookAdmission(false, check.Verdict, package.PackageId, check.StateLabel,
                check.Detail ?? check.NextAction, []);
        }

        List<RunbookStep>? steps;
        try
        {
            var definition = JsonSerializer.Deserialize<RunbookDefinition>(package.Payload, Json);
            steps = definition?.Steps.ToList();
        }
        catch (JsonException ex)
        {
            return new SignedRunbookAdmission(false, PackageVerdict.SignatureMalformed, package.PackageId,
                "Signed payload is not a runbook",
                $"The signature is valid but the payload is not a readable runbook: {ex.Message}", []);
        }

        if (steps is null || steps.Count == 0)
        {
            return new SignedRunbookAdmission(false, PackageVerdict.SignatureMalformed, package.PackageId,
                "Signed payload contains no steps",
                "The signature is valid but there is nothing in the package to run.", []);
        }

        if (steps.Count > MaxSteps)
        {
            return new SignedRunbookAdmission(false, PackageVerdict.SignatureMalformed, package.PackageId,
                "Signed payload declares too many steps",
                $"{steps.Count} steps exceeds the limit of {MaxSteps}.", []);
        }

        var unknown = steps.Select(s => s.OperationId)
            .Where(id => !_catalog.TryGet(id, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (unknown.Count > 0)
        {
            return new SignedRunbookAdmission(false, PackageVerdict.SignatureMalformed, package.PackageId,
                "Signed payload names operations this build does not have",
                "Not present in the catalog: " + string.Join(", ", unknown)
                + ". The publisher's package and this build are out of step.", []);
        }

        var ids = steps.Select(s => s.OperationId).ToList();

        // Ordering is part of admission, not something discovered while running. Checking it here is what keeps
        // Admit an honest pre-flight answer: a runbook it admits is one that will not be refused at the moment of
        // execution for a reason the caller could have been told about in advance.
        var violations = RecoveryService.FindViolations(ids);
        if (violations.Count > 0)
        {
            return new SignedRunbookAdmission(false, PackageVerdict.SignatureInvalid, package.PackageId,
                "Signed runbook declares a conflicting operation order",
                string.Join("; ", violations.Select(v => v.Statement)), []);
        }

        return new SignedRunbookAdmission(true, check.Verdict, package.PackageId, check.StateLabel,
            "The package matches a publisher this machine trusts. The steps still require their own preview and approval.", ids);
    }

    /// <summary>
    /// Admits and then runs. Nothing is dispatched unless admission succeeded.
    /// </summary>
    public async Task<(SignedRunbookAdmission Admission, RunbookRunResult? Result)> RunAsync(
        SignedPackage package,
        string profileName,
        CancellationToken ct = default,
        IProgress<RunbookStepOutcome>? progress = null)
    {
        var admission = Admit(package);
        if (!admission.Admitted) return (admission, null);

        List<RunbookStep> steps;
        try
        {
            steps = JsonSerializer.Deserialize<RunbookDefinition>(package.Payload, Json)!.Steps.ToList();
        }
        catch (JsonException ex)
        {
            // Admit already parsed this successfully, so reaching here means the payload changed between the two
            // reads. Refuse rather than run something that was not the thing that was verified.
            _logger.Error("Signed payload changed between verification and parse", ex, new { package.PackageId });
            return (new SignedRunbookAdmission(false, PackageVerdict.PayloadAltered, package.PackageId,
                "Payload changed after verification",
                "The payload was re-read and no longer matches what was verified, so nothing was run.", []), null);
        }

        var runbook = new RunbookDefinition(package.PackageId, $"Signed runbook from {package.PublisherId}", steps);

        var result = await _runbooks.RunAsync(runbook, profileName, _logger, ct, progress);
        return (admission, result);
    }

    /// <summary>Every package in the fixed directory that is admitted as a runbook, listed without running any.</summary>
    public async Task<OperationResult> ListAdmissibleAsync(OperationContext ctx, CancellationToken ct = default)
    {
        if (!Directory.Exists(_packages.PackagesDirectory))
        {
            ctx.Log(DiagnosticSeverity.Info, "No package directory yet.");
            return ctx.Complete(OperationResultKind.Information, "There are no signed runbooks to list.");
        }

        var files = Directory.GetFiles(_packages.PackagesDirectory, "*.wtpkg", SearchOption.TopDirectoryOnly);
        if (files.Length == 0)
        {
            return ctx.Complete(OperationResultKind.Information, "There are no signed runbooks to list.");
        }

        var admitted = 0;
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var package = JsonSerializer.Deserialize<SignedPackage>(File.ReadAllText(file), Json);
            if (package is null)
            {
                ctx.Log(DiagnosticSeverity.Warning, $"{Path.GetFileName(file)}: not a readable package.");
                continue;
            }

            var admission = Admit(package);
            ctx.Log(admission.Admitted ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning,
                $"{admission.PackageId}: {admission.StateLabel}"
                + (admission.Admitted ? $" - {admission.StepOperationIds.Count} step(s)" : $" - {admission.Explanation}"));
            if (admission.Admitted) admitted++;
        }

        ctx.Log(DiagnosticSeverity.Info,
            "Being admitted means the package is the one its publisher signed. It does not mean the steps are approved to run.");

        return ctx.Complete(OperationResultKind.Information, $"{admitted} of {files.Length} package(s) admitted as signed runbooks.");
    }
}