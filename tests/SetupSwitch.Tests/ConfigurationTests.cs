using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using SetupSwitch.Core;

namespace SetupSwitch.Tests;

[Trait("Category", "Unit")]
public sealed class ConfigurationTests
{
    private static Configuration Sample() => Configuration.Empty with
    {
        Profiles = [Profile.Create("Work") with
        {
            Hotkey = "Ctrl+Alt+W",
            Rules = [new(@"C:\Tools\editor.exe", ActivationAction.Launch, "--literal & value", @"C:\Tools", ProcessPriority.AboveNormal)]
        }]
    };

    [Fact]
    public void RoundTripPreservesAllPersistentSemantics()
    {
        var source = Sample();
        var bytes = ConfigurationJson.Serialize(source);
        Assert.Equal(bytes, ConfigurationJson.Serialize(ConfigurationJson.Deserialize(bytes)));
        Assert.False(source.Profiles[0].AllowsClosing);
        Assert.True(source.Settings.DisableAutomaticClosing);
        Assert.False(source.Settings.StartupEnabled);
    }

    [Fact]
    public void EditsKeepSnapshotAndDuplicationClearsHotkey()
    {
        var library = Sample();
        var snapshot = library.Profiles[0];
        var edit = ProfileLibrary.Save(library, snapshot with { Name = "Updated" }, snapshot.Id);
        Assert.Equal("Work", snapshot.Name);
        Assert.Equal("Changes apply on next activation.", edit.Notice);
        var copy = ProfileLibrary.Duplicate(edit.Configuration, snapshot.Id, "Copy").Configuration.Profiles[1];
        Assert.NotEqual(snapshot.Id, copy.Id);
        Assert.Null(copy.Hotkey);
        Assert.Equal(snapshot.Rules, copy.Rules);
    }

    [Fact]
    public void ActiveDeleteIsBlockedAndDefaultDeleteWarns()
    {
        var library = Sample();
        var id = library.Profiles[0].Id;
        library = library with { Settings = library.Settings with { DefaultProfileId = id } };
        Assert.Throws<InvalidOperationException>(() => ProfileLibrary.Delete(library, id, id));
        var deleted = ProfileLibrary.Delete(library, id);
        Assert.Empty(deleted.Configuration.Profiles);
        Assert.Null(deleted.Configuration.Settings.DefaultProfileId);
        Assert.NotNull(deleted.Notice);
    }

    [Theory]
    [InlineData("editor.exe")]
    [InlineData(@"\\server\app.exe")]
    [InlineData("https://example.com/app.exe")]
    [InlineData(@"C:\app.exe:stream")]
    [InlineData(@"C:\NUL.exe")]
    [InlineData(@"C:\folder.\app.exe")]
    [InlineData(@"C:\..\app.exe")]
    [InlineData(@"C:\app.cmd")]
    public void RejectsUnsafePaths(string path) => Assert.Null(ConfigurationValidator.NormalizeLocalPath(path, true));

    [Fact]
    public void RejectsEquivalentPathsAndAcceptsMissingMachineTargets()
    {
        var library = Sample();
        var profile = library.Profiles[0];
        Assert.True(ConfigurationValidator.Validate(library).IsValid);
        library = library with { Profiles = [profile with { Rules = profile.Rules.Add(new(@"c:/tools/./EDITOR.exe", ActivationAction.Close)) }] };
        Assert.False(ConfigurationValidator.Validate(library).IsValid);
    }

    [Theory]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1")]
    [InlineData("\"startupEnabled\": false", "\"startupEnabled\": false, \"extra\": 1")]
    [InlineData("\"action\": \"Launch\"", "\"action\": \"Restart\"")]
    [InlineData("\"priority\": \"AboveNormal\"", "\"priority\": \"Realtime\"")]
    [InlineData("\"priority\": \"AboveNormal\"", "\"priority\": \"High\"")]
    [InlineData("\"priority\": \"AboveNormal\"", "\"priority\": 4")]
    [InlineData("\"action\": \"Launch\"", "\"action\": 1")]
    [InlineData("\"allowsClosing\": false,", "")]
    [InlineData("\"name\": \"Work\"", "\"name\": null")]
    [InlineData("\"name\": \"Work\"", "\"name\": \"bad\\u0000name\"")]
    [InlineData("\"action\": \"Launch\"", "\"action\": \"1\"")]
    [InlineData("\"accentColor\": \"#6366F1\"", "\"accentColor\": \"#6366F1\\n\"")]
    public void JsonRejectsAmbiguousOrUnsupportedData(string before, string after)
    {
        var json = Encoding.UTF8.GetString(ConfigurationJson.Serialize(Sample()));
        Assert.Contains(before, json);
        Assert.Throws<JsonException>(() => ConfigurationJson.Deserialize(Encoding.UTF8.GetBytes(json.Replace(before, after))));
    }

    [Fact]
    public void EnforcesBoundsAndDuplicateIds()
    {
        var library = Sample();
        var profile = library.Profiles[0];
        Configuration[] invalid =
        [
            library with { Profiles = [profile, profile] },
            library with { Profiles = [profile with { Name = new string('x', 81) }] },
            library with { Profiles = [profile with { Rules = [profile.Rules[0] with { Arguments = new string('x', 4097) }] }] },
            library with { Profiles = Enumerable.Range(0, 101).Select(i => Profile.Create(i.ToString())).ToImmutableArray() },
            library with { Profiles = [profile with { Rules = Enumerable.Range(0, 101).Select(i => new ApplicationRule($@"C:\{i}.exe", ActivationAction.None)).ToImmutableArray() }] },
            library with { Settings = new(DefaultProfileId: Guid.NewGuid()) }
        ];
        foreach (var value in invalid) Assert.False(ConfigurationValidator.Validate(value).IsValid);
        Assert.Throws<JsonException>(() => ConfigurationJson.Deserialize(new byte[ConfigurationValidator.MaxBytes + 1]));
        Assert.ThrowsAny<JsonException>(() => ConfigurationJson.Deserialize(Encoding.UTF8.GetBytes(new string('[', 17) + new string(']', 17))));
    }

    [Theory]
    [InlineData("W")]
    [InlineData("Win+W")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+Ctrl+W")]
    [InlineData("Ctrl+Unknown")]
    public void RejectsInvalidHotkeys(string hotkey) => Assert.Null(ConfigurationValidator.NormalizeHotkey(hotkey));

    [Fact]
    public void HotkeyOrderCannotHideConflictsAndUnknownIconsWarn()
    {
        var library = Sample();
        var profile = library.Profiles[0];
        Assert.False(ConfigurationValidator.Validate(library with
        {
            Profiles = [profile, Profile.Create("Other") with { Hotkey = "Alt+Ctrl+W" }]
        }).IsValid);
        var result = ConfigurationValidator.Validate(library with { Profiles = [profile with { IconId = "unknown" }] });
        Assert.True(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.IsWarning);
    }
}
