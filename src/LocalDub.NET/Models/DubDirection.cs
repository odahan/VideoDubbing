namespace LocalDub.Models;

/// <summary>Describes one supported dubbing direction and its language identifiers.</summary>
public sealed record DubDirection
{
    public static DubDirection FrenchToEnglish { get; } = new("fr-en", "fr", "en", "en-US", "French", "US English");
    public static DubDirection EnglishToFrench { get; } = new("en-fr", "en", "fr", "fr", "English", "French");

    private DubDirection(string id, string sourceCode, string targetCode, string targetLocale, string sourceName, string targetName)
    {
        Id = id;
        SourceCode = sourceCode;
        TargetCode = targetCode;
        TargetLocale = targetLocale;
        SourceName = sourceName;
        TargetName = targetName;
    }

    public string Id { get; }
    public string SourceCode { get; }
    public string TargetCode { get; }
    public string TargetLocale { get; }
    public string SourceName { get; }
    public string TargetName { get; }
    public string OutputSuffix => TargetCode.ToUpperInvariant();

    /// <summary>Parses the CLI value, defaulting to French-to-English when omitted.</summary>
    public static DubDirection Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "fr-en" => FrenchToEnglish,
        "en-fr" => EnglishToFrench,
        _ => throw new ArgumentException("--direction must be fr-en or en-fr.")
    };
}
