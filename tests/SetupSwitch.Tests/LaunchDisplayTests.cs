using SetupSwitch.App.ViewModels;
using SetupSwitch.Core;
using SetupSwitch.Windows;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class LaunchDisplayTests
{
    private const string Screen = @"\\?\DISPLAY#TV#fixture";

    [Theory]
    [InlineData("selected")]
    [InlineData("unchanged")]
    [InlineData("already-running")]
    [InlineData("invalid")]
    [InlineData("none")]
    public async Task ScreenPlacementOnlyRunsForValidNewLaunch(string scenario)
    {
        var processes = new FakeProcessAccess();
        if (scenario == "already-running") processes.Add();
        var access = new ScreenLaunchAccess();
        var rule = new ApplicationRule(@"C:\Apps\sample.exe", scenario == "none" ? ActivationAction.None : ActivationAction.Launch,
            "literal & %PATH%", @"C:\Apps")
        { TargetDisplayPath = scenario == "unchanged" ? null : scenario == "invalid" ? "Display 2" : Screen };
        var result = await new WindowsApplicationLauncher(new WindowsProcesses(processes), access).LaunchAsync(rule, default);
        Assert.Equal(scenario == "selected" ? 1 : 0, access.Placements);
        Assert.Equal(scenario == "unchanged" ? 1 : 0, access.Starts);
        if (scenario == "selected")
        {
            Assert.Equal(Screen, access.Display);
            Assert.Equal("literal & %PATH%", access.Arguments);
            Assert.Equal(OperationOutcome.Warning, result.Outcome); // Placement failures remain visible after launch.
        }
    }

    [Fact]
    public void ScreenSelectionSurvivesEditorAndTransferAndOldFilesDefaultToUnchanged()
    {
        var rule = new ApplicationRule(@"C:\Apps\sample.exe", ActivationAction.Launch) { TargetDisplayPath = Screen };
        var draft = new RuleDraft(rule);
        Assert.Equal(rule, draft.ToRule());
        var profile = Profile.Create("TV") with { Rules = [draft.ToRule()] };
        var config = Configuration.Empty with { Profiles = [profile] };
        Assert.Equal(Screen, ConfigurationJson.Deserialize(ConfigurationJson.Serialize(config)).Profiles[0].Rules[0].TargetDisplayPath);
        var preview = ProfileTransfer.PrepareImport(Configuration.Empty, ProfileTransfer.Parse(ProfileTransfer.Export([profile])));
        Assert.Equal(Screen, preview.ProposedConfiguration.Profiles[0].Rules[0].TargetDisplayPath);
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(ConfigurationJson.Serialize(config))!;
        legacy["profiles"]![0]!["rules"]![0]!.AsObject().Remove("targetDisplayPath");
        Assert.Null(ConfigurationJson.Deserialize(System.Text.Encoding.UTF8.GetBytes(legacy.ToJsonString())).Profiles[0].Rules[0].TargetDisplayPath);
        draft.TargetDisplayPath = null;
        Assert.Null(draft.ToRule().TargetDisplayPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Display 2")]
    [InlineData("\\\\?\\DISPLAY#bad\npath")]
    public void InvalidScreenIdentitiesCannotReachPersistence(string identity)
    {
        var profile = Profile.Create("Invalid") with
        { Rules = [new ApplicationRule(@"C:\Apps\sample.exe", ActivationAction.Launch) { TargetDisplayPath = identity }] };
        Assert.False(ConfigurationValidator.Validate(Configuration.Empty with { Profiles = [profile] }).IsValid);
    }

    private sealed class ScreenLaunchAccess : IExecutableLaunchAccess
    {
        public int Starts, Placements;
        public string? Display, Arguments;
        public bool FileExists(string path) => true;
        public bool DirectoryExists(string path) => true;
        public void Start(string path, string arguments, string directory) => Starts++;
        public Task<OperationResult> StartOnDisplayAsync(string path, string arguments, string directory, string display, CancellationToken token)
        {
            Placements++; Display = display; Arguments = arguments;
            return Task.FromResult(new OperationResult(OperationOutcome.Warning, "Launch", path, "Started; placement unavailable in fixture."));
        }
    }
}
