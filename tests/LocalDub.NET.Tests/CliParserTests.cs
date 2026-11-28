using LocalDub.Cli;
using LocalDub.Models;

namespace LocalDub.NET.Tests;

public sealed class CliParserTests
{
    [Fact]
    public void NoArgumentsStartsInteractiveDub()
    {
        var result = CliParser.Parse([]);

        Assert.Equal("dub", result.Command);
        Assert.False(result.Has("yes"));
    }

    [Fact]
    public void ParsesAutomatedDubCommand()
    {
        var result = CliParser.Parse(["dub", "--input", "demo.mp4", "--audio-mode", "external-mix", "--yes"]);

        Assert.Equal("dub", result.Command);
        Assert.Equal("demo.mp4", result.Get("input"));
        Assert.Equal(AudioMode.ExternalMix, result.GetAudioMode());
        Assert.True(result.Has("yes"));
    }

    [Theory]
    [InlineData(null, "fr", "en-US")]
    [InlineData("fr-en", "fr", "en-US")]
    [InlineData("EN-FR", "en", "fr")]
    public void ResolvesDubbingDirection(string? value, string source, string target)
    {
        var arguments = CliParser.Parse(value is null ? ["dub"] : ["dub", "--direction", value]);
        var direction = DubDirection.Parse(arguments.Get("direction"));

        Assert.Equal(source, direction.SourceCode);
        Assert.Equal(target, direction.TargetLocale);
    }

    [Fact]
    public void RejectsAnUnsupportedDubbingDirection()
    {
        Assert.Throws<ArgumentException>(() => DubDirection.Parse("en-en"));
    }

    [Fact]
    public void ParsesPreservedTermsOption()
    {
        var result = CliParser.Parse(["dub", "--input", "demo.mp4", "--preserve", "SRP,SOLID,Semantic Kernel"]);

        Assert.Equal("SRP,SOLID,Semantic Kernel", result.Get("preserve"));
    }

    [Theory]
    [InlineData("video", ProductionMode.CompleteVideo)]
    [InlineData("wav", ProductionMode.TranslatedWavOnly)]
    public void ParsesProductionOption(string value, ProductionMode expected)
    {
        var result = CliParser.Parse(["dub", "--input", "demo.mp4", "--production", value]);

        Assert.Equal(expected, result.GetProductionMode());
    }

    [Fact]
    public void HelpFlagIsRecognizedAsSwitchRegardlessOfPosition()
    {
        // "--help" (with dashes) is not a distinct command: it is parsed as the "dub" command with
        // a "help" switch set. Program.ExecuteAsync relies on this to still display the help text
        // instead of silently starting a dubbing run. See regression covered here.
        var result = CliParser.Parse(["--help"]);

        Assert.Equal("dub", result.Command);
        Assert.True(result.Has("help"));
    }

    [Fact]
    public void HelpCommandWithoutDashesIsAlsoRecognized()
    {
        var result = CliParser.Parse(["help"]);

        Assert.Equal("help", result.Command);
    }
}
