using System.Text;
using System.Text.Json;
using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class ProfileTransferTests
{
    private static Profile Sample() => Profile.Create("Work") with
    {
        AllowsClosing = true,
        Hotkey = "Ctrl+Alt+W",
        PowerPlanId = Guid.NewGuid(),
        Rules = [new(@"C:\Tools\editor.exe", ActivationAction.Close, "--literal & %PATH%",
            @"C:\Tools", ProcessPriority.AboveNormal)]
    };

    [Fact]
    public void ExportRoundTripContainsProfilesOnlyAndRetainsSemantics()
    {
        var source = Sample();
        var bytes = ProfileTransfer.Export([source]);
        using var document = JsonDocument.Parse(bytes);
        Assert.Equal(new[] { "schemaVersion", "profiles" }, document.RootElement.EnumerateObject().Select(p => p.Name));
        var parsed = ProfileTransfer.Parse(bytes);
        Assert.Equal(bytes, ProfileTransfer.Export(parsed.Profiles));
        Assert.Equal(source.Rules[0], parsed.Profiles[0].Rules[0]);
        Assert.Equal(source.Hotkey, parsed.Profiles[0].Hotkey);
    }

    [Fact]
    public void PreviewRemapsCopiesAndPreservesOriginalLibraryAndLocalSettings()
    {
        var source = Sample();
        var library = Configuration.Empty with
        {
            Profiles = [source, Profile.Create("Work (imported)")],
            Settings = new(1, true, source.Id, false)
        };
        var preview = ProfileTransfer.PrepareImport(library, new(1, [source]));
        var copy = preview.ProposedConfiguration.Profiles[^1];
        Assert.Equal("Work (imported 2)", copy.Name);
        Assert.NotEqual(source.Id, copy.Id);
        Assert.Null(copy.Hotkey);
        Assert.Equal(source with { Id = copy.Id, Name = copy.Name, Hotkey = null }, copy);
        Assert.Same(library.Settings, preview.ProposedConfiguration.Settings);
        Assert.Equal(source, preview.ProposedConfiguration.Profiles[0]);
        Assert.Equal(source.Hotkey, preview.RequestedProfiles[0].Hotkey);
        Assert.Equal(2, library.Profiles.Length); // Dropping the preview changes nothing.
    }

    [Fact]
    public void RepeatedNamesAreResolvedWithinImportAndStayWithinNameBound()
    {
        var name = new string('a', 80);
        var first = Profile.Create(name);
        var second = Profile.Create(name.ToUpperInvariant());
        var preview = ProfileTransfer.PrepareImport(Configuration.Empty, new(1, [first, second]));
        Assert.Equal(name, preview.ProposedConfiguration.Profiles[0].Name);
        Assert.EndsWith(" (imported)", preview.ProposedConfiguration.Profiles[1].Name);
        Assert.Equal(80, preview.ProposedConfiguration.Profiles[1].Name.Length);
    }

    [Theory]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"settings\": {}")]
    [InlineData("\"allowsClosing\": true,", "")]
    [InlineData("\"allowsClosing\": true", "\"allowsClosing\": true, \"allowsClosing\": false")]
    [InlineData("\"priority\": \"AboveNormal\"", "\"priority\": \"High\"")]
    [InlineData("\"action\": \"Close\"", "\"action\": 2")]
    [InlineData("\"name\": \"Work\"", "\"name\": null")]
    [InlineData("\"name\": \"Work\"", "\"name\": \"bad\\u0000name\"")]
    public void RejectsMalformedOrAmbiguousImports(string before, string after)
    {
        var json = Encoding.UTF8.GetString(ProfileTransfer.Export([Sample()]));
        Assert.Contains(before, json);
        Assert.Throws<JsonException>(() => ProfileTransfer.Parse(Encoding.UTF8.GetBytes(json.Replace(before, after))));
    }

    [Fact]
    public async Task CappedStreamReadRejectsOversizeAndHonorsCancellation()
    {
        using var oversized = new MemoryStream(new byte[ConfigurationValidator.MaxBytes + 100]);
        await Assert.ThrowsAsync<JsonException>(() => ProfileTransfer.ReadAsync(oversized));
        Assert.Equal(ConfigurationValidator.MaxBytes + 1, oversized.Position);
        using var valid = new MemoryStream(ProfileTransfer.Export([Sample()]));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProfileTransfer.ReadAsync(valid, cancellation.Token));
        var read = await ProfileTransfer.ReadAsync(valid);
        Assert.Single(read.Profiles);
        Assert.True(valid.CanRead);
    }

    [Fact]
    public void RejectsDuplicateIdentitiesRulesAndCombinedLibraryOverflow()
    {
        var profile = Sample();
        Assert.Throws<ArgumentException>(() => ProfileTransfer.PrepareImport(Configuration.Empty, new(1, [profile, profile])));
        Assert.Throws<ArgumentException>(() => ProfileTransfer.Export([profile with { Rules = [profile.Rules[0], profile.Rules[0]] }]));
        var full = Configuration.Empty with { Profiles = [.. Enumerable.Range(0, 100).Select(i => Profile.Create($"P{i}"))] };
        Assert.Throws<ArgumentException>(() => ProfileTransfer.PrepareImport(full, new(1, [profile])));
        Assert.Equal(100, full.Profiles.Length);
    }

    [Fact]
    public void UnknownIconRemainsVisibleAsWarningAndMissingPathsRemainRepairable()
    {
        var profile = Sample() with { IconId = "future-icon" };
        var parsed = ProfileTransfer.Parse(ProfileTransfer.Export([profile]));
        var preview = ProfileTransfer.PrepareImport(Configuration.Empty, parsed);
        Assert.Contains(preview.Warnings, warning => warning.IsWarning && warning.Message.Contains("Unknown icon"));
        Assert.Equal(profile.Rules.ToArray(), preview.RequestedProfiles[0].Rules.ToArray());
    }

    [Fact]
    public void ImportByteLimitIncludesWhitespaceAndCombinedLibraryMustFit()
    {
        var empty = ProfileTransfer.Export([]);
        var atLimit = Enumerable.Repeat((byte)' ', ConfigurationValidator.MaxBytes).ToArray();
        empty.CopyTo(atLimit, 0);
        Assert.Empty(ProfileTransfer.Parse(atLimit).Profiles);
        Assert.Throws<JsonException>(() => ProfileTransfer.Parse(atLimit.Append((byte)' ').ToArray()));

        Profile Large(string name) => Profile.Create(name) with
        {
            Rules = [.. Enumerable.Range(0, 100).Select(i => new ApplicationRule($@"C:\Tools\app{i}.exe",
                ActivationAction.Launch, new string('x', 4096)))]
        };
        var library = Configuration.Empty with { Profiles = [Large("A"), Large("B")] };
        ConfigurationJson.Serialize(library); // Each input fits independently.
        var incoming = ProfileTransfer.Parse(ProfileTransfer.Export([Large("C")]));
        Assert.Throws<JsonException>(() => ProfileTransfer.PrepareImport(library, incoming));
        Assert.Equal(2, library.Profiles.Length);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"schemaVersion\":1,\"profiles\":[null]}")]
    [InlineData("{\"schemaVersion\":1,\"profiles\":[],\"runtimePids\":[123]}")]
    [InlineData("{\"schemaVersion\":1,\"profiles\":[],\"$type\":\"Unsafe.Type\"}")]
    public void RejectsNullGraphsAndNonSchemaRuntimeInstructions(string json) =>
        Assert.Throws<JsonException>(() => ProfileTransfer.Parse(Encoding.UTF8.GetBytes(json)));
}
