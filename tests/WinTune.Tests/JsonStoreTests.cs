using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Versioned, atomic JSON persistence.
/// </summary>
/// <remarks>
/// Roughly thirty places in this product write JSON with a bare File.WriteAllText. These tests pin the three
/// properties that matters for the files which are safety controls rather than caches.
/// </remarks>
public sealed class JsonStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-store-{Guid.NewGuid():N}");

    public JsonStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private string DocPath(string name = "doc.json") => System.IO.Path.Combine(_root, name);

    private sealed record Doc(string Name, int Count);

    // --- Round trip ---------------------------------------------------------

    [Fact]
    public void AValueSurvivesAWriteAndARead()
    {
        var path = DocPath();
        JsonStore.Write(path, new Doc("a", 3), "test");

        var read = JsonStore.Read<Doc>(path, "test");

        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Equal("a", read.Value!.Name);
        Assert.Equal(3, read.Value.Count);
    }

    [Fact]
    public void TheFileRecordsWhichSchemaWroteIt()
    {
        var path = DocPath();
        JsonStore.Write(path, new Doc("a", 1), "test");

        using var document = JsonDocument.Parse(File.ReadAllText(path));

        Assert.Equal(JsonStore.CurrentSchemaVersion, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("test", document.RootElement.GetProperty("kind").GetString());
    }

    // --- Missing versus unreadable ------------------------------------------

    [Fact]
    public void AnAbsentFileIsMissingAndNotAFailure()
    {
        // For a policy, missing means defaults are a defensible answer. Unreadable must not lead there.
        var read = JsonStore.Read<Doc>(DocPath(), "test");

        Assert.Equal(StoreStatus.Missing, read.Status);
        Assert.True(read.IsMissing);
        Assert.False(read.ReadFailed);
    }

    [Fact]
    public void AnEmptyFileIsCorruptRatherThanMissing()
    {
        File.WriteAllText(DocPath(), string.Empty);

        var read = JsonStore.Read<Doc>(DocPath(), "test");

        Assert.Equal(StoreStatus.Corrupt, read.Status);
        Assert.True(read.ReadFailed);
    }

    [Fact]
    public void ATruncatedFileIsCorruptAndNotSilentlyEmpty()
    {
        var path = DocPath();
        JsonStore.Write(path, new Doc("a", 1), "test");

        // Truncate to half, the way an interrupted non-atomic write would.
        var text = File.ReadAllText(path);
        File.WriteAllText(path, text[..(text.Length / 2)]);

        var read = JsonStore.Read<Doc>(path, "test");

        Assert.Equal(StoreStatus.Corrupt, read.Status);
        Assert.True(read.ReadFailed);
    }

    [Fact]
    public void AFileFromANewerBuildIsRefusedRatherThanMisread()
    {
        // Silently discarding a file a newer version wrote would let a downgrade erase a trust store or an
        // approval policy - a security regression rather than an inconvenience.
        var path = DocPath();
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            schemaVersion = JsonStore.CurrentSchemaVersion + 5,
            kind = "test",
            writtenUtc = DateTimeOffset.UtcNow,
            payload = new Doc("from the future", 99)
        }));

        var read = JsonStore.Read<Doc>(path, "test");

        Assert.Equal(StoreStatus.UnsupportedSchema, read.Status);
        Assert.True(read.ReadFailed);
        Assert.Contains("newer version", read.Describe(path));
    }

    // --- Backward compatibility --------------------------------------------

    [Fact]
    public void AFileWrittenBeforeTheEnvelopeExistedIsStillRead()
    {
        // An upgrade must not strand a trust store or policy purely because the wrapper is new.
        var path = DocPath();
        File.WriteAllText(path, JsonSerializer.Serialize(new Doc("legacy", 7)));

        var read = JsonStore.Read<Doc>(path, "test");

        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Equal("legacy", read.Value!.Name);
        Assert.Equal(7, read.Value.Count);
    }

    // --- Atomicity ----------------------------------------------------------

    [Fact]
    public void OverwritingLeavesNoTemporaryFileBehind()
    {
        var path = DocPath();
        JsonStore.Write(path, new Doc("a", 1), "test");
        JsonStore.Write(path, new Doc("b", 2), "test");

        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal("b", JsonStore.Read<Doc>(path, "test").Value!.Name);
    }

    [Fact]
    public void OverwritingATruncatedFileRecoversRatherThanStayingBroken()
    {
        var path = DocPath();
        JsonStore.Write(path, new Doc("a", 1), "test");
        File.WriteAllText(path, "{ truncated");

        JsonStore.Write(path, new Doc("c", 3), "test");

        Assert.Equal("c", JsonStore.Read<Doc>(path, "test").Value!.Name);
    }

    [Fact]
    public void ABackupIsTakenOnReplaceAndCanBeCleared()
    {
        var path = DocPath();
        JsonStore.Write(path, new Doc("a", 1), "test");
        JsonStore.Write(path, new Doc("b", 2), "test");

        JsonStore.ClearBackup(path);
        Assert.False(File.Exists(path + ".bak"));
        Assert.Equal("b", JsonStore.Read<Doc>(path, "test").Value!.Name);
    }

    [Fact]
    public void WritingCreatesTheDirectoryRatherThanFailing()
    {
        var path = System.IO.Path.Combine(_root, "nested", "deeper", "doc.json");
        JsonStore.Write(path, new Doc("a", 1), "test");

        Assert.True(File.Exists(path));
    }

    // --- Lists --------------------------------------------------------------

    [Fact]
    public void AListRoundTrips()
    {
        var path = DocPath();
        JsonStore.WriteList(path, new[] { new Doc("a", 1), new Doc("b", 2) }, "test");

        var read = JsonStore.ReadList<Doc>(path, "test");

        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Equal(2, read.Value!.Count);
    }

    [Fact]
    public void AListOfOneIsReadRatherThanTreatedAsUnreadable()
    {
        // A single element serialised directly is a shape a hand-edited or early-version file can have, and
        // refusing it would make a user's one saved template disappear.
        var path = DocPath();
        JsonStore.Write(path, new Doc("only", 1), "test");

        var read = JsonStore.ReadList<Doc>(path, "test");

        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Single(read.Value!);
    }

    [Fact]
    public void AnAbsentListReadsAsAnEmptyListRatherThanAsAFailure()
    {
        var read = JsonStore.ReadList<Doc>(DocPath(), "test");

        Assert.Equal(StoreStatus.Missing, read.Status);
        Assert.Empty(read.Value!);
        Assert.False(read.ReadFailed);
    }

    [Fact]
    public void ACorruptListIsStillReportedAsAFailureAfterTheSingleObjectAttempt()
    {
        // The single-object path is tried first and must not swallow a genuinely broken file by returning empty.
        File.WriteAllText(DocPath(), "{ not json at all");

        var read = JsonStore.ReadList<Doc>(DocPath(), "test");

        Assert.True(read.ReadFailed);
        Assert.NotEqual(StoreStatus.Ok, read.Status);
    }

    // --- Migration of the safety controls -----------------------------------

    [Fact]
    public void AnExistingUnversionedApprovalPolicyStillAppliesAfterMigration()
    {
        // The real scenario: v0.1.0 wrote this file with no envelope, and the gate must keep working.
        var root = System.IO.Path.Combine(_root, "approval");
        Directory.CreateDirectory(root);
        var logger = new JsonlLogger(Path.Combine(root, "l.jsonl"));
        var service = new ExecutionApprovalService(root, logger);

        var legacy = new
        {
            requirements = new Dictionary<string, string> { ["cleanup-deep"] = "SecondApproval" },
            grantLifetimeMinutes = 20,
            identity = new { displayName = "tech", publicKeyFingerprint = "DEADBEEFDEADBEEF", declaredUtc = DateTimeOffset.UtcNow }
        };
        File.WriteAllText(service.PolicyFile, JsonSerializer.Serialize(legacy));

        var (policy, failed) = service.ReadPolicy();

        Assert.False(failed);
        Assert.NotNull(policy);
        Assert.True(policy!.For("cleanup-deep") == ApprovalRequirement.SecondApproval);
        Assert.Equal("tech", policy.Identity!.DisplayName);
    }

    [Fact]
    public void AnExistingUnversionedTrustStoreStillTrustsItsPublishers()
    {
        var root = System.IO.Path.Combine(_root, "trust");
        Directory.CreateDirectory(root);
        var service = new PackageTrustService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

        var legacy = new[]
        {
            new { publisherId = "acme", publicKeyPem = "AAAA", trustedSince = DateTimeOffset.UtcNow, revoked = false }
        };
        File.WriteAllText(service.TrustStoreFile, JsonSerializer.Serialize(legacy));

        var (publishers, failed) = service.ReadStore();

        Assert.False(failed);
        Assert.Contains(publishers, p => p.PublisherId == "acme");
    }

    [Fact]
    public void APolicySavedByThisBuildIsReadBackIdentically()
    {
        var root = System.IO.Path.Combine(_root, "roundtrip");
        Directory.CreateDirectory(root);
        var service = new ExecutionApprovalService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

        var policy = ExecutionApprovalService.Default with
        {
            Requirements = new Dictionary<string, ApprovalRequirement>(StringComparer.OrdinalIgnoreCase)
            {
                ["docker-prune"] = ApprovalRequirement.Prohibited
            },
            Identity = new TechnicianIdentity("sam", "ABCDEF0123456789", DateTimeOffset.UtcNow)
        };

        service.SetPolicy(policy, new OperationContext("t", new JsonlLogger(Path.Combine(root, "l.jsonl"))));
        var (read, failed) = service.ReadPolicy();

        Assert.False(failed);
        Assert.Equal(ApprovalRequirement.Prohibited, read!.For("docker-prune"));
        Assert.Equal("sam", read.Identity!.DisplayName);
    }
}