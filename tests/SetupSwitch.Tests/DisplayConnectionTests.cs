using System.Collections.Immutable;
using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class DisplayConnectionTests
{
    [Theory]
    [InlineData("null-array")]
    [InlineData("null-rule")]
    [InlineData("duplicate-display")]
    [InlineData("overflow")]
    [InlineData("unknown-field")]
    [InlineData("missing-target")]
    [InlineData("control-path")]
    public void MalformedMultiDisplayConfigurationIsRejectedBeforeUse(string scenario)
    {
        var profile = Profile.Create("Fixture");
        var rule = new DisplayActivationRule(@"\\?\DISPLAY#fixture", profile.Id);
        var config = Configuration.Empty with { Profiles = [profile], Settings = new(DisplayRule: rule) };
        var document = System.Text.Json.Nodes.JsonNode.Parse(ConfigurationJson.Serialize(config))!;
        var settings = document["settings"]!;
        var entry = settings["displayRule"]!;
        switch (scenario)
        {
            case "null-array": settings["additionalDisplayRules"] = null; break;
            case "null-rule": settings["additionalDisplayRules"] = new System.Text.Json.Nodes.JsonArray((System.Text.Json.Nodes.JsonNode?)null); break;
            case "duplicate-display": settings["additionalDisplayRules"] = new System.Text.Json.Nodes.JsonArray(entry.DeepClone()); break;
            case "overflow":
                var extra = new System.Text.Json.Nodes.JsonArray();
                for (var i = 0; i < 32; i++) { var copy = entry.DeepClone(); copy["devicePath"] = @"\\?\DISPLAY#" + i; extra.Add(copy); }
                settings["additionalDisplayRules"] = extra;
                break;
            case "unknown-field": entry["executeCommand"] = "ignored is not acceptable"; break;
            case "missing-target": entry.AsObject().Remove("profileId"); break;
            case "control-path": entry["devicePath"] = "\\\\?\\DISPLAY#bad\npath"; break;
        }
        Assert.Throws<System.Text.Json.JsonException>(() => ConfigurationJson.Deserialize(System.Text.Encoding.UTF8.GetBytes(document.ToJsonString())));
    }

    [Fact]
    public void MultipleDisplaysRouteBothSwitchDirectionsAndRejectConflictingSimultaneousArrivals()
    {
        var tv = new DisplayActivationRule("TV", Guid.NewGuid());
        var monitor = new DisplayActivationRule("Monitor", Guid.NewGuid());
        var rules = ImmutableArray.Create(tv, monitor);
        var gates = new DisplayRuleSet();
        gates.Observe(rules, Snapshot("Monitor"), TimeSpan.Zero, null, false);
        gates.Observe(rules, Snapshot("Monitor"), TimeSpan.FromSeconds(2), null, false);
        gates.Observe(rules, Snapshot("TV"), TimeSpan.FromSeconds(3), null, false);
        Assert.Equal(tv.ProfileId, gates.Observe(rules, Snapshot("TV"), TimeSpan.FromSeconds(5), null, false).ProfileId);
        gates.Observe(rules, Snapshot("Monitor"), TimeSpan.FromSeconds(6), tv.ProfileId, false);
        Assert.Equal(monitor.ProfileId, gates.Observe(rules, Snapshot("Monitor"), TimeSpan.FromSeconds(8), tv.ProfileId, false).ProfileId);
        gates.Reset();
        gates.Observe(rules, Snapshot(), TimeSpan.Zero, null, false);
        gates.Observe(rules, Snapshot(), TimeSpan.FromSeconds(2), null, false);
        gates.Observe(rules, Snapshot("TV", "Monitor"), TimeSpan.FromSeconds(3), null, false);
        var conflict = gates.Observe(rules, Snapshot("TV", "Monitor"), TimeSpan.FromSeconds(5), null, false);
        Assert.True(conflict.Conflict); Assert.Null(conflict.ProfileId);
        Assert.Null(gates.Observe(rules, Snapshot("TV", "Monitor"), TimeSpan.FromSeconds(8), null, false).ProfileId);
    }

    [Theory]
    [InlineData("idle", true)]
    [InlineData("gaming", true)]
    [InlineData("other", true)]
    [InlineData("none", true)]
    [InlineData("other", false)]
    public void SpecificMappingWinsAndFallbackOnlyHandlesUnmatchedProfiles(string current, bool fallback)
    {
        var idle = Guid.NewGuid(); var gaming = Guid.NewGuid();
        var entertainment = Guid.NewGuid(); var tvGaming = Guid.NewGuid(); var other = Guid.NewGuid();
        var rule = Rule with { UseFallback = fallback, ProfileId = fallback ? Rule.ProfileId : Guid.Empty,
            Mappings = [new(idle, entertainment), new(gaming, tvGaming)] };
        Guid? active = current switch { "idle" => idle, "gaming" => gaming, "other" => other, _ => null };
        var gate = new DisplayConnectionTrigger();
        gate.Observe(rule, Snapshot(), TimeSpan.Zero, active, false);
        gate.Observe(rule, Snapshot(), TimeSpan.FromSeconds(2), active, false);
        gate.Observe(rule, Snapshot("TV-device"), TimeSpan.FromSeconds(3), active, false);
        var target = gate.Observe(rule, Snapshot("TV-device"), TimeSpan.FromSeconds(5), active, false);
        Assert.Equal(current switch { "idle" => entertainment, "gaming" => tvGaming, _ => fallback ? Rule.ProfileId : (Guid?)null }, target);
        Assert.Null(gate.Observe(rule, Snapshot("TV-device"), TimeSpan.FromSeconds(8), other, false));
    }

    [Fact]
    public void MappingPersistenceRejectsDuplicatesAndDeletionKeepsUnrelatedMappings()
    {
        var a = Profile.Create("A"); var b = Profile.Create("B"); var c = Profile.Create("C");
        var rule = new DisplayActivationRule(@"\\?\DISPLAY#TV", c.Id) { Mappings = [new(a.Id, b.Id), new(b.Id, c.Id)] };
        var config = Configuration.Empty with { Profiles = [a, b, c], Settings = new(DisplayRule: rule) };
        Assert.True(DisplayActivationRule.Equivalent(rule, ConfigurationJson.Deserialize(ConfigurationJson.Serialize(config)).Settings.DisplayRule));
        Assert.False(ConfigurationValidator.Validate(config with { Settings = new(DisplayRule: rule with { Mappings = [new(a.Id, b.Id), new(a.Id, c.Id)] }) }).IsValid);
        var deleted = ProfileLibrary.Delete(config, a.Id).Configuration;
        Assert.Equal(new DisplayProfileMapping(b.Id, c.Id), Assert.Single(deleted.Settings.DisplayRule!.Mappings));
        Assert.Equal(c.Id, deleted.Settings.DisplayRule.ProfileId);
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(ConfigurationJson.Serialize(config))!;
        legacy["settings"]!["displayRule"]!.AsObject().Remove("mappings");
        legacy["settings"]!["displayRule"]!.AsObject().Remove("useFallback");
        var restored = ConfigurationJson.Deserialize(System.Text.Encoding.UTF8.GetBytes(legacy.ToJsonString())).Settings.DisplayRule!;
        Assert.True(restored.UseFallback);
        Assert.Empty(restored.Mappings);
        Assert.Equal(c.Id, restored.Resolve(a.Id));
    }

    [Fact]
    public void LocalRuleRoundTripsButIsNotExportedAndLegacyConfigurationRemainsReadable()
    {
        var profile = Profile.Create("TV");
        var configuration = Configuration.Empty with { Profiles = [profile], Settings = new(DisplayRule: new(@"\\?\DISPLAY#TCL#fixture", profile.Id)) };
        var bytes = ConfigurationJson.Serialize(configuration);
        Assert.Equal(configuration.Settings, ConfigurationJson.Deserialize(bytes).Settings);
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
        legacy["settings"]!.AsObject().Remove("displayRule");
        Assert.Null(ConfigurationJson.Deserialize(System.Text.Encoding.UTF8.GetBytes(legacy.ToJsonString())).Settings.DisplayRule);
        var export = ProfileTransfer.Export(configuration.Profiles);
        Assert.DoesNotContain("displayRule", System.Text.Encoding.UTF8.GetString(export));
        Assert.Equal(configuration.Settings, ProfileTransfer.PrepareImport(configuration, ProfileTransfer.Parse(export)).ProposedConfiguration.Settings);
        Assert.False(ConfigurationValidator.Validate(configuration with { Settings = new(DisplayRule: new("Display 2", profile.Id)) }).IsValid);
        Assert.False(ConfigurationValidator.Validate(configuration with { Settings = new(DisplayRule: new(@"\\?\DISPLAY#TV", Guid.NewGuid())) }).IsValid);
    }

    private static readonly DisplayActivationRule Rule = new("TV-device", Guid.NewGuid());
    private static DisplaySnapshot Snapshot(params string[] paths) => new(
        paths.Select(p => new ConnectedDisplay(p, "Same friendly name")).ToImmutableArray(),
        new(OperationOutcome.Succeeded, "Display discovery", "Fixture", "Read"));

    [Fact]
    public void StableArrivalActivatesOnceAndDisconnectDoesNothing()
    {
        var gate = new DisplayConnectionTrigger();
        Assert.Null(Read(0)); Assert.Null(Read(2));
        Assert.Null(Read(3, "TV-device"));
        Assert.Equal(Rule.ProfileId, Read(5, "TV-device"));
        Assert.Null(Read(9, "TV-device"));
        Assert.Null(Read(10)); Assert.Null(Read(12));
        Assert.Null(Read(13, "tv-DEVICE"));
        Assert.Equal(Rule.ProfileId, Read(15, "tv-DEVICE"));
        Guid? Read(int seconds, params string[] paths) => gate.Observe(Rule, Snapshot(paths), TimeSpan.FromSeconds(seconds), null, false);
    }

    [Fact]
    public void InitialPresenceAndBriefDisconnectNeverActivate()
    {
        var gate = new DisplayConnectionTrigger();
        foreach (var time in new[] { 0, 2, 5 }) Assert.Null(Read(time, "TV-device"));
        Assert.Null(Read(6)); Assert.Null(Read(7, "TV-device")); Assert.Null(Read(10, "TV-device"));
        Guid? Read(int seconds, params string[] paths) => gate.Observe(Rule, Snapshot(paths), TimeSpan.FromSeconds(seconds), null, false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BusyOrAlreadyActiveConsumesArrivalWithoutDeferredReplay(bool busy)
    {
        var gate = new DisplayConnectionTrigger();
        gate.Observe(Rule, Snapshot(), TimeSpan.Zero, null, false);
        gate.Observe(Rule, Snapshot(), TimeSpan.FromSeconds(2), null, false);
        gate.Observe(Rule, Snapshot("TV-device"), TimeSpan.FromSeconds(3), null, false);
        Assert.Null(gate.Observe(Rule, Snapshot("TV-device"), TimeSpan.FromSeconds(5), busy ? null : Rule.ProfileId, busy));
        Assert.Null(gate.Observe(Rule, Snapshot("TV-device"), TimeSpan.FromSeconds(10), null, false));
    }

    [Theory]
    [InlineData("failure")]
    [InlineData("ambiguous")]
    [InlineData("disabled")]
    [InlineData("edited")]
    public void UncertainReadOrRuleChangeRequiresANewBaseline(string change)
    {
        var gate = new DisplayConnectionTrigger();
        gate.Observe(Rule, Snapshot(), TimeSpan.Zero, null, false);
        gate.Observe(Rule, Snapshot(), TimeSpan.FromSeconds(2), null, false);
        var configured = change == "edited" ? Rule with { ProfileId = Guid.NewGuid() } : Rule;
        var snapshot = change == "failure" ? new DisplaySnapshot([], new(OperationOutcome.Warning, "Read", "Fixture", "Unavailable")) :
            change == "ambiguous" ? Snapshot("TV-device", "TV-device") : Snapshot("TV-device");
        Assert.Null(gate.Observe(change == "disabled" ? null : configured, snapshot, TimeSpan.FromSeconds(3), null, false));
        Assert.Null(gate.Observe(configured, Snapshot("TV-device"), TimeSpan.FromSeconds(4), null, false));
        Assert.Null(gate.Observe(configured, Snapshot("TV-device"), TimeSpan.FromSeconds(6), null, false));
    }
}

[Trait("Category", "WindowsIntegration")]
public sealed class DisplayDiscoveryIntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [WindowsIntegrationFact]
    public async Task ReadOnlyNativeDiscoveryReturnsIdentifiableActiveDisplays()
    {
        var snapshot = await new WindowsDisplayDiscovery().ReadAsync(CancellationToken.None);
        Assert.True(snapshot.Result.Outcome == OperationOutcome.Succeeded, snapshot.Result.Reason);
        Assert.NotEmpty(snapshot.Displays);
        Assert.Equal(snapshot.Displays.Length, snapshot.Displays.Select(d => d.DevicePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var display in snapshot.Displays)
        {
            Assert.False(string.IsNullOrWhiteSpace(display.DevicePath));
            output.WriteLine($"{display.Name}: {display.DevicePath}");
        }
    }
}
