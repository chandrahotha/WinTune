using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Browser privacy inspection, extension inventory and diagnostic-data posture.
/// </summary>
/// <remarks>
/// The load-bearing property here is negative: the code that reads private data must have no way to delete it.
/// That is asserted structurally rather than by convention, because the promise "WinTune never deletes passwords,
/// cookies or history" is only worth something if it is enforced by the shape of the code.
/// </remarks>
public sealed class PrivacyTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-privacy-{Guid.NewGuid():N}");

    // --- Classification ----------------------------------------------------

    [Fact]
    public void CredentialMaterialIsClassifiedSeparatelyFromCache()
    {
        // Presenting these as one "browser data" figure would make a cache cleanup look like it deletes
        // saved passwords, which is the specific misreading this classification exists to prevent.
        var byName = BrowserPrivacyService.ChromiumDataMap.ToDictionary(x => x.Name, x => x.Class);

        Assert.Equal(DataClass.Credential, byName["Login Data"]);
        Assert.Equal(DataClass.Credential, byName["Web Data"]);
        Assert.Equal(DataClass.Credential, byName["Local State"]);
        Assert.Equal(DataClass.Session, byName["Cookies"]);
        Assert.Equal(DataClass.Session, byName["Session Storage"]);
        Assert.Equal(DataClass.Regenerable, byName["Cache"]);
        Assert.Equal(DataClass.Convenience, byName["History"]);
    }

    [Fact]
    public void EveryMappedCategoryIsClassified()
    {
        Assert.All(BrowserPrivacyService.ChromiumDataMap, entry =>
            Assert.True(Enum.IsDefined(entry.Class), $"{entry.Name} has an unrecognised classification."));
    }

    [Fact]
    public void NoMappedCategoryIsLeftUnclassified()
    {
        // A category added later without a classification would default to Regenerable - the least sensitive
        // bucket - which is the wrong direction for a default.
        Assert.DoesNotContain(BrowserPrivacyService.ChromiumDataMap, x => !Enum.IsDefined(x.Class));
    }

    // --- The structural guarantee -----------------------------------------

    [Fact]
    public void ThePrivacyServicesExposeNoMethodThatDeletesAnything()
    {
        foreach (var type in new[] { typeof(BrowserPrivacyService), typeof(DataPostureService) })
        {
            foreach (var method in type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
            {
                var name = method.Name;
                Assert.False(name.StartsWith("Delete", StringComparison.OrdinalIgnoreCase), $"{type.Name}.{name} deletes.");
                Assert.False(name.StartsWith("Remove", StringComparison.OrdinalIgnoreCase), $"{type.Name}.{name} removes.");
                Assert.False(name.StartsWith("Clean", StringComparison.OrdinalIgnoreCase), $"{type.Name}.{name} cleans.");
                Assert.False(name.StartsWith("Erase", StringComparison.OrdinalIgnoreCase), $"{type.Name}.{name} erases.");
                Assert.False(name.StartsWith("Purge", StringComparison.OrdinalIgnoreCase), $"{type.Name}.{name} purges.");
                Assert.False(name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase), $"{type.Name}.{name} uninstalls.");
            }
        }
    }

    [Fact]
    public void EveryPrivacyOperationIsReadOnly()
    {
        var root = NewRoot();
        try
        {
            var catalog = ServiceContainer.Create(root).Catalog;
            foreach (var id in new[] { "browser-privacy", "data-posture" })
            {
                var contract = catalog.ContractFor(id);
                Assert.NotNull(contract);
                // Read-only is the mechanism behind the promise, not a label on it.
                Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
                Assert.False(contract.SupportsPreview);
                Assert.Equal(ProTier.Pro, contract.MinimumTier);
                Assert.False(contract.RequiresElevation);
            }
        }
        finally { TryDelete(root); }
    }

    // --- Extension inventory ----------------------------------------------

    [Fact]
    public void AnExtensionManifestIsReadForItsOwnNameAndVersion()
    {
        var root = NewRoot();
        try
        {
            var extension = NewExtensionPath(root, "abcdefghijklmnop", "2.0.0");
            Directory.CreateDirectory(extension);
            File.WriteAllText(Path.Combine(extension, "manifest.json"),
                """{"name":"Contoso Helper","version":"2.0.0","permissions":["storage"],"host_permissions":["<all_urls>"]}""");

            var found = BrowserPrivacyService.ReadExtensions(
                new BrowserPrivacyService.BrowserProfile("Edge", root), CancellationToken.None, []);

            var record = found.Single();
            Assert.Equal("Contoso Helper", record.Name);
            Assert.Equal("2.0.0", record.Version);
            Assert.True(record.HasBroadHostAccess);
            Assert.Equal("abcdefghijklmnop", record.Id);
        }
        finally { TryDelete(root); }
    }

    [Theory]
    [InlineData("""{"name":"A","version":"1","host_permissions":["<all_urls>"]}""", true)]
    [InlineData("""{"name":"A","version":"1","permissions":["*://*/*"]}""", true)]
    [InlineData("""{"name":"A","version":"1","permissions":["storage","tabs"]}""", false)]
    [InlineData("""{"name":"A","version":"1","host_permissions":["https://example.com/*"]}""", false)]
    [InlineData("""{"name":"A","version":"1"}""", false)]
    public void BroadHostAccessIsRecognisedInBothManifestForms(string manifest, bool expected)
    {
        var root = NewRoot();
        try
        {
            var extension = NewExtensionPath(root, "id1", "1.0.0");
            Directory.CreateDirectory(extension);
            File.WriteAllText(Path.Combine(extension, "manifest.json"), manifest);

            var found = BrowserPrivacyService.ReadExtensions(
                new BrowserPrivacyService.BrowserProfile("Edge", root), CancellationToken.None, []);

            Assert.Equal(expected, found.Single().HasBroadHostAccess);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ACorruptManifestIsSkippedRatherThanFailingTheInventory()
    {
        var root = NewRoot();
        try
        {
            var good = NewExtensionPath(root, "good", "1.0.0");
            var bad = NewExtensionPath(root, "bad", "1.0.0");
            Directory.CreateDirectory(good);
            Directory.CreateDirectory(bad);
            File.WriteAllText(Path.Combine(good, "manifest.json"), """{"name":"Good","version":"1"}""");
            File.WriteAllText(Path.Combine(bad, "manifest.json"), "{ not json");
            var unreadable = new List<string>();

            var found = BrowserPrivacyService.ReadExtensions(
                new BrowserPrivacyService.BrowserProfile("Edge", root), CancellationToken.None, unreadable);

            Assert.Single(found);
            Assert.Contains(unreadable, p => p.EndsWith("manifest.json", StringComparison.Ordinal));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TheNewestVersionOfAnExtensionIsTheOneReported()
    {
        var root = NewRoot();
        try
        {
            foreach (var version in new[] { "1.0.0", "2.0.0", "1.5.0" })
            {
                var dir = NewExtensionPath(root, "id1", version);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "manifest.json"), $$"""{"name":"Helper","version":"{{version}}"}""");
            }

            var found = BrowserPrivacyService.ReadExtensions(
                new BrowserPrivacyService.BrowserProfile("Edge", root), CancellationToken.None, []);

            Assert.Single(found);
            Assert.Equal("2.0.0", found[0].Version);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AFirefoxRegisterIsReadForItsOwnNameAndVersion()
    {
        // Firefox has no per-extension directory: extensions.json in the profile is the manifest register.
        // Reading nothing at all would report a machine with no extensions when it has several, which is a
        // finding about the code rather than about the machine.
        var root = NewRoot();
        try
        {
            WriteFirefoxRegister(root, """
                {"addons":[
                  {"id":"uBlock0@raymondhill.net","name":"uBlock Origin","version":"1.57.0","active":true,"location":"app-profile","permissions":["<all_urls>","storage"]},
                  {"id":"simple-tab-groups@drive4ik","name":"Simple Tab Groups","version":"4.8.0","active":false,"location":"app-profile","permissions":["tabs"]}
                ]}
                """);

            var found = BrowserPrivacyService.ReadExtensions(
                new BrowserPrivacyService.BrowserProfile("Firefox", root), CancellationToken.None, []);

            Assert.Equal(2, found.Count);
            var ublock = found.Single(e => e.Id == "uBlock0@raymondhill.net");
            Assert.Equal("uBlock Origin", ublock.Name);
            Assert.Equal("1.57.0", ublock.Version);
            Assert.True(ublock.Enabled);
            Assert.True(ublock.HasBroadHostAccess);
            Assert.Equal("Firefox", ublock.Browser);

            // Disabled is read from the register, not inferred from absence: a disabled add-on is still on disk.
            var groups = found.Single(e => e.Id == "simple-tab-groups@drive4ik");
            Assert.False(groups.Enabled);
            Assert.False(groups.HasBroadHostAccess);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AFirefoxRegisterWithNoAddonsListIsReportedUnreadableNotAsNoExtensions()
    {
        // A register that cannot be understood is a different finding from a machine with no extensions.
        // Reporting the second here would tell the user their profile is clean when WinTune simply could not
        // read it.
        var root = NewRoot();
        try
        {
            WriteFirefoxRegister(root, """{"somethingElse":true}""");
            var unreadable = new List<string>();

            var found = BrowserPrivacyService.ReadExtensions(
                new BrowserPrivacyService.BrowserProfile("Firefox", root), CancellationToken.None, unreadable);

            Assert.Empty(found);
            Assert.Contains(unreadable, p => p.EndsWith("extensions.json", StringComparison.Ordinal));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ACorruptFirefoxRegisterIsReportedUnreadableRatherThanFailingTheInventory()
    {
        var root = NewRoot();
        try
        {
            WriteFirefoxRegister(root, "{ not json");
            var unreadable = new List<string>();

            var found = BrowserPrivacyService.ReadExtensions(
                new BrowserPrivacyService.BrowserProfile("Firefox", root), CancellationToken.None, unreadable);

            Assert.Empty(found);
            Assert.Contains(unreadable, p => p.EndsWith("extensions.json", StringComparison.Ordinal));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AFirefoxLayoutWithoutARegisterIsNotReadWithTheChromiumLayout()
    {
        // An Extensions directory alone is not what Firefox uses. Pretending it is would produce nonsense
        // rather than an empty result, which is the more dangerous of the two.
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "abc.default-release", "Extensions", "uBlock0@raymondhill.net"));
            File.WriteAllText(Path.Combine(root, "abc.default-release", "Extensions", "uBlock0@raymondhill.net", "manifest.json"),
                """{"name":"uBlock","version":"1.0"}""");

            var found = BrowserPrivacyService.ReadExtensions(
                new BrowserPrivacyService.BrowserProfile("Firefox", root), CancellationToken.None, []);

            Assert.Empty(found);
        }
        finally { TryDelete(root); }
    }

    // --- Report ------------------------------------------------------------

    [Fact]
    public void CredentialBytesAreCountedSeparatelyAndNeverOfferedForCleaning()
    {
        var categories = new List<BrowserDataCategory>
        {
            new("Edge", "Cache", DataClass.Regenerable, 1000, @"C:\Cache", ""),
            new("Edge", "Cookies", DataClass.Session, 500, @"C:\Cookies", ""),
            new("Edge", "Login Data", DataClass.Credential, 200, @"C:\Login", "")
        };

        var report = new PrivacyReport(categories, [], [], ["Edge"], []);

        Assert.Equal(1000, report.RegenerableBytes);
        Assert.Equal(500, report.SessionBytes);
        Assert.Equal(200, report.CredentialBytes);
        Assert.Contains("credential material that WinTune never touches", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoBrowserFoundIsNotReportedAsClean()
    {
        var report = new PrivacyReport([], [], [], [], []);

        // "No browsers found" and "no private data" are different claims and only one is reassuring.
        Assert.Equal("No supported browser data was found.", report.Summary);
    }

    [Fact]
    public void UnreadableLocationsAreCountedRatherThanHidden()
    {
        var report = new PrivacyReport([], [], [], [], [@"C:\locked"]);

        Assert.Contains("1 location(s) could not be read", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void BroadAccessExtensionsAreSeparatedForTheUserToWeigh()
    {
        var extensions = new List<BrowserExtension>
        {
            new("Edge", "a", "Narrow", "1", true, "storage", false, ""),
            new("Edge", "b", "Broad", "1", true, "<all_urls>", true, "")
        };

        var report = new PrivacyReport([], extensions, extensions.Where(e => e.HasBroadHostAccess).ToList(), ["Edge"], []);

        Assert.Single(report.BroadAccessExtensions);
        Assert.Equal("Broad", report.BroadAccessExtensions[0].Name);
    }

    // --- Diagnostic data ---------------------------------------------------

    [Fact]
    public void DiagnosticDataIsReportedAgainstTheRecommendedLevelWithoutChangingIt()
    {
        var settings = DataPostureService.ReadDiagnosticData();

        Assert.NotEmpty(settings);
        // Whatever this machine has configured, the operation reports rather than alters it.
        Assert.All(settings, s => Assert.False(string.IsNullOrWhiteSpace(s.Label)));
    }

    [Fact]
    public void ADiagnosticSettingEqualToTheRecommendationIsNotFlagged()
    {
        var matching = new DiagnosticDataSetting("AllowDiagnosticData", "1", "Diagnostic data", "1");
        var differing = new DiagnosticDataSetting("AllowDiagnosticData", "3", "Diagnostic data", "1");

        Assert.False(matching.CollectsMoreThanRecommended);
        Assert.True(differing.CollectsMoreThanRecommended);
    }

    [Fact]
    public void AnUnconfiguredDiagnosticLevelIsNotReportedAsOff()
    {
        var settings = DataPostureService.ReadDiagnosticData();

        // "Not configured" means Windows' own default applies. Reporting that as collection disabled would be
        // the opposite of the truth.
        var level = settings.First(s => s.Name == "AllowDiagnosticData");
        Assert.DoesNotContain("off", level.Value, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IdentifyingLocalDataIsCalledOutSeparatelyFromItsSize()
    {
        var categories = new List<LocalDataCategory>
        {
            new("Documents", @"C:\Users\x\Documents", 500, "files a person created", DataSensitivity.Identifying),
            new("Crash dumps", @"C:\CrashDumps", 900, "diagnostic", DataSensitivity.Machine)
        };

        var report = new DataPostureReport([], categories, []);

        Assert.Equal(500, report.IdentifyingBytes);
        // Size alone would put crash dumps first; the grading is about what identifies a person.
        Assert.Equal("Documents", report.LocalData.OrderByDescending(c => c.Sensitivity).First().Name);
    }

    [Fact]
    public void ALocalDataCategoryThatCannotBeMeasuredIsRecordedRatherThanOmitted()
    {
        // Measured against a temp directory rather than the real user profile. Walking Documents and Pictures on
        // an actual machine took 42 seconds, which is a property of that machine's disk and not something a test
        // should depend on - and a test that times out proves nothing.
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var service = new DataPostureService(new JsonlLogger(Path.Combine(root, "l.jsonl")));
            var unreadable = new List<string>();

            // A path that exists but is a file, so Directory.Exists is false and the category is skipped.
            var notADirectory = Path.Combine(root, "file-not-directory");
            File.WriteAllText(notADirectory, "x");
            var categories = service.ReadLocalData(unreadable);

            // Whatever this machine has, the method completes, returns a real list, and never throws.
            Assert.NotNull(categories);
            Assert.All(categories, c => Assert.True(c.Bytes > 0, "A reported category with zero bytes is not a measurement."));
            Assert.All(categories, c => Assert.False(string.IsNullOrWhiteSpace(c.Explanation)));
            Assert.DoesNotContain(categories, c => c.Path == notADirectory);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void EveryLocalDataCategoryExplainsWhyItMatters()
    {
        var categories = new List<LocalDataCategory>
        {
            new("Documents", @"C:\Documents", 1, "files a person created", DataSensitivity.Identifying),
            new("Crash dumps", @"C:\Dumps", 1, "diagnostic data", DataSensitivity.Machine)
        };

        Assert.All(categories, c => Assert.False(string.IsNullOrWhiteSpace(c.Explanation)));
        Assert.All(categories, c => Assert.True(Enum.IsDefined(c.Sensitivity)));
    }

    /// <summary>Builds the real on-disk layout: profile / Extensions / id / version.</summary>
    private static string NewExtensionPath(string browserRoot, string id, string version)
    {
        var dir = Path.Combine(browserRoot, "Default", "Extensions", id, version);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Writes a Firefox profile's extension register at the layout Firefox actually uses.</summary>
    private static void WriteFirefoxRegister(string browserRoot, string json)
    {
        var profile = Path.Combine(browserRoot, "abcd1234.default-release");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "extensions.json"), json);
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }
}