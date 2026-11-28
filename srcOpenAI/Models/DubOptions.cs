namespace LocalDub.Models;

/// <summary>Fully-resolved options for a single "dub" pipeline run.</summary>
public sealed class DubOptions
{
    public required string InputPath { get; init; }
    public AudioMode AudioMode { get; init; } = AudioMode.Separate;
    public ProductionMode ProductionMode { get; init; } = ProductionMode.CompleteVideo;
    public DubDirection Direction { get; init; } = DubDirection.FrenchToEnglish;
    public string? VoiceProfileId { get; init; }
    public string? VoiceReferencePath { get; init; }
    public string VoiceVariant { get; init; } = "neutral";
    public required string Model { get; init; }
    public string? TimingModel { get; init; }
    public double BaseSpeedRatio { get; init; } = 1;
    public string? TranscriptPath { get; init; }
    public string? GlossaryName { get; init; }
    public IReadOnlyList<string> PreservedTerms { get; init; } = [];
    public bool Overwrite { get; init; }
}
