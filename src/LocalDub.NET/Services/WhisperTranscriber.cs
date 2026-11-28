using LocalDub.Configuration;
using LocalDub.Models;
using LocalDub.Utils;
using Microsoft.Extensions.Logging;

namespace LocalDub.Services;

/// <summary>
/// Transcribes source speech audio to timestamped segments using the local whisper.cpp binary.
/// </summary>
public sealed class WhisperTranscriber(
    ToolPaths tools,
    ProcessRunner processRunner,
    AppSettings settings,
    ILogger<WhisperTranscriber> logger)
{
    /// <summary>
    /// Runs whisper.cpp against <paramref name="audioPath"/> and parses the resulting SRT file into
    /// dub segments. Throws if the Whisper binary is missing or produces no usable segments.
    /// </summary>
    public async Task<TranscriptionResult> TranscribeAsync(string audioPath, string outputPrefix, DubDirection direction, CancellationToken cancellationToken)
    {
        if (!File.Exists(tools.Whisper))
        {
            throw new FileNotFoundException(
                "Whisper.cpp est introuvable (ni sur le PATH, ni dans les emplacements gérés). Exécutez 'localdub setup'.",
                tools.Whisper);
        }

        logger.LogInformation("Transcription {Language} avec Whisper {Model}", direction.SourceName, settings.Whisper.ModelName);
        await processRunner.RunAsync(tools.Whisper,
        [
            "-m", tools.WhisperModel,
            "-f", audioPath,
            "-l", direction.SourceCode,
            "-t", settings.Whisper.Threads.ToString(),
            "-ml", settings.Whisper.MaxSegmentCharacters.ToString(),
            "-sow",
            "-osrt",
            "-of", outputPrefix
        ], cancellationToken: cancellationToken);

        var srtPath = $"{outputPrefix}.srt";
        if (!File.Exists(srtPath))
        {
            throw new InvalidDataException("Whisper n'a pas produit le fichier SRT attendu.");
        }

        var content = await File.ReadAllTextAsync(srtPath, cancellationToken);
        var segments = SrtParser.Parse(content);
        if (segments.Count == 0)
        {
            throw new InvalidDataException("La transcription ne contient aucun segment exploitable.");
        }

        return new TranscriptionResult(string.Join(' ', segments.Select(x => x.SourceText)), segments, srtPath);
    }
}
