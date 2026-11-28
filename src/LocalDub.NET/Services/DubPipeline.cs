using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalDub.Configuration;
using LocalDub.Models;
using LocalDub.Utils;
using Microsoft.Extensions.Logging;

namespace LocalDub.Services;

/// <summary>
/// Orchestrates the dubbing pipeline: audio extraction, optional vocal
/// separation, transcription, translation, speech synthesis, timeline assembly, subtitle
/// generation and final video/audio mixing. Intermediate artifacts are cached in a per-input
/// work directory so that interrupted runs can resume without repeating expensive steps.
/// </summary>
public sealed class DubPipeline(
    AppSettings settings,
    PathResolver paths,
    MediaProbe mediaProbe,
    AudioExtractor audioExtractor,
    SourceSeparator separator,
    WhisperTranscriber transcriber,
    GlossaryService glossaries,
    OllamaTranslator translator,
    VoiceProfileService voices,
    AudioTimelineBuilder timelineBuilder,
    SubtitleGenerator subtitleGenerator,
    VideoMixer videoMixer,
    OllamaModelService ollamaModels,
    ILogger<DubPipeline> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Runs the dubbing pipeline end to end for the given options and returns the paths of the
    /// produced artifacts (video, WAV, SRT, manifest, work directory).
    /// </summary>
    public async Task<DubArtifacts> RunAsync(DubOptions options, CancellationToken cancellationToken)
    {
        var input = Path.GetFullPath(options.InputPath);
        if (!File.Exists(input))
        {
            throw new FileNotFoundException("Vidéo source introuvable.", input);
        }

        var outputVideo = OutputPathPolicy.GetDubbedVideoPath(input, options.Direction);
        var outputBase = Path.Combine(Path.GetDirectoryName(outputVideo)!, Path.GetFileNameWithoutExtension(outputVideo));
        var outputWav = $"{outputBase}.wav";
        var outputSrt = $"{outputBase}.srt";
        var outputManifest = $"{outputBase}.json";
        var finalOutputs = options.ProductionMode == ProductionMode.CompleteVideo
            ? new[] { outputVideo, outputWav, outputSrt, outputManifest }
            : new[] { outputWav, outputSrt, outputManifest };
        foreach (var output in finalOutputs)
        {
            OutputPathPolicy.EnsureWritableOutput(input, output, options.Overwrite);
        }

        var voice = await voices.ResolveDubVoiceAsync(
            options.Direction, options.VoiceProfileId, options.VoiceReferencePath, options.VoiceVariant, cancellationToken);
        var workDirectory = GetWorkDirectory(input, options, voice);
        Directory.CreateDirectory(workDirectory);
        var media = await mediaProbe.ProbeAsync(input, cancellationToken);
        logger.LogInformation("Vidéo source : {Duration:mm\\:ss}, audio {Rate} Hz", TimeSpan.FromSeconds(media.DurationSeconds), media.AudioSampleRate);

        var originalMix = Path.Combine(workDirectory, "original-48k.wav");
        if (!File.Exists(originalMix))
        {
            await audioExtractor.ExtractForMixingAsync(input, originalMix, cancellationToken);
        }

        string transcriptionSource = originalMix;
        string? accompaniment = null;
        if (options.AudioMode == AudioMode.Separate)
        {
            var separated = await separator.SeparateAsync(originalMix, Path.Combine(workDirectory, "separated"), cancellationToken);
            transcriptionSource = separated.VocalsPath;
            accompaniment = separated.AccompanimentPath;
        }

        var asrWav = Path.Combine(workDirectory, "speech-16k.wav");
        if (!File.Exists(asrWav))
        {
            await audioExtractor.ExtractForTranscriptionAsync(transcriptionSource, asrWav, cancellationToken);
        }

        var segmentsPath = Path.Combine(workDirectory, "segments.json");
        var hasCachedSegments = File.Exists(segmentsPath);
        IReadOnlyList<DubSegment> segments;
        if (hasCachedSegments)
        {
            segments = await LoadSegmentsAsync(segmentsPath, cancellationToken);
            logger.LogInformation("Reprise de {Count} segments existants", segments.Count);
        }
        else
        {
            var transcription = await transcriber.TranscribeAsync(asrWav, Path.Combine(workDirectory, $"transcription-{options.Direction.SourceCode}"), options.Direction, cancellationToken);
            segments = transcription.Segments;
        }

        var normalizedSegments = SegmentTiming.RemoveRedundantZeroDurationSegments(segments);
        var removedCount = segments.Count - normalizedSegments.Count;
        segments = normalizedSegments;
        if (removedCount > 0)
        {
            logger.LogWarning("Sous-titres en double sans durée ignorés : {Count}", removedCount);
        }
        if (!hasCachedSegments || removedCount > 0)
        {
            await SaveSegmentsAsync(segmentsPath, segments, cancellationToken);
        }
        SegmentTiming.Validate(segments, media.DurationSeconds);

        var glossary = await glossaries.LoadAsync(
            options.GlossaryName, options.PreservedTerms, cancellationToken, options.Direction);
        if (segments.Any(segment => string.IsNullOrWhiteSpace(segment.Translation)))
        {
            await translator.TranslateAsync(segments, glossary, options.OllamaModel, cancellationToken, options.Direction);
            await SaveSegmentsAsync(segmentsPath, segments, cancellationToken);
        }

        if (settings.Ollama.UnloadBeforeTts)
        {
            await StopOllamaModelAsync(options.OllamaModel ?? settings.Ollama.Model, cancellationToken);
        }
        await timelineBuilder.BuildAsync(
            segments, voice, options.OllamaModel, media.DurationSeconds, workDirectory, outputWav, options.Direction, cancellationToken, glossary);
        await SaveSegmentsAsync(segmentsPath, segments, cancellationToken);
        await subtitleGenerator.GenerateAsync(segments, outputSrt, cancellationToken);

        if (options.ProductionMode == ProductionMode.CompleteVideo)
        {
            var temporaryVideo = Path.Combine(
                Path.GetDirectoryName(outputVideo)!,
                $".{Path.GetFileNameWithoutExtension(outputVideo)}.processing{Path.GetExtension(outputVideo)}");
            try
            {
                await videoMixer.MixAsync(input, outputWav, originalMix, accompaniment, options.AudioMode, temporaryVideo, cancellationToken);
                File.Move(temporaryVideo, outputVideo, overwrite: options.Overwrite);
            }
            finally
            {
                if (File.Exists(temporaryVideo))
                {
                    File.Delete(temporaryVideo);
                }
            }
        }

        var manifest = new
        {
            source = input,
            outputVideo = options.ProductionMode == ProductionMode.CompleteVideo ? outputVideo : null,
            outputWav,
            outputSrt,
            language = new { source = options.Direction.SourceCode, target = options.Direction.TargetLocale },
            audioMode = options.AudioMode.ToString(),
            productionMode = options.ProductionMode.ToString(),
            voice = new { profile = voice.Id, reference = voice.ReferenceAudio, variant = options.VoiceVariant },
            ollamaModel = options.OllamaModel ?? settings.Ollama.Model,
            timingModel = settings.Ollama.TimingModel,
            preservedTerms = options.PreservedTerms,
            durationSeconds = media.DurationSeconds,
            segments
        };
        await File.WriteAllTextAsync(outputManifest, JsonSerializer.Serialize(manifest, JsonOptions), cancellationToken);
        var primaryOutput = options.ProductionMode == ProductionMode.CompleteVideo ? outputVideo : outputWav;
        logger.LogInformation("Doublage terminé : {Output}", primaryOutput);
        return new DubArtifacts(options.ProductionMode == ProductionMode.CompleteVideo ? outputVideo : null, outputWav, outputSrt, outputManifest, workDirectory);
    }

    private string GetWorkDirectory(string input, DubOptions options, VoiceProfile voice)
    {
        var file = new FileInfo(input);
        var preservedTerms = string.Join(
            '|',
            options.PreservedTerms.OrderBy(term => term, StringComparer.OrdinalIgnoreCase));
        var pipelineSettings = JsonSerializer.Serialize(new
        {
            version = 2,
            direction = options.Direction.Id,
            settings.Whisper,
            settings.Separation,
            settings.Ollama,
            settings.Tts,
            settings.Audio,
            voice,
            referenceSignature = GetFileContentSignature(voices.ResolveReference(voice)),
            voiceProfileId = voice.Id,
            options.VoiceReferencePath,
            options.VoiceVariant
        }, JsonOptions);
        var signature = $"{pipelineSettings}|{input}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{options.AudioMode}|{options.OllamaModel ?? settings.Ollama.Model}|{options.GlossaryName}|glossary:{GetGlossaryContentSignature(options.GlossaryName)}";
        if (!string.IsNullOrEmpty(preservedTerms))
        {
            signature += $"|preserve:{preservedTerms}";
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature))).ToLowerInvariant()[..10];
        var name = string.Concat(Path.GetFileNameWithoutExtension(input).Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        return Path.Combine(paths.Resolve(settings.Paths.OutputRoot), "work", $"{name}-{hash}");
    }

    private static string GetFileContentSignature(string? path)
    {
        if (path is null) return "none";
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// Computes a short hash of the glossary file content so that editing an existing glossary
    /// (without renaming it) invalidates the cached transcription/translation work directory,
    /// instead of silently reusing stale translations from a previous run.
    /// </summary>
    private string GetGlossaryContentSignature(string? glossaryName)
    {
        if (string.IsNullOrWhiteSpace(glossaryName))
        {
            return "none";
        }

        var file = glossaryName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? glossaryName : $"{glossaryName}.json";
        var path = Path.IsPathRooted(file) ? file : Path.Combine(paths.Resolve(settings.Paths.GlossariesRoot), file);
        if (!File.Exists(path))
        {
            return "missing";
        }

        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()[..10];
    }

    private async Task StopOllamaModelAsync(string model, CancellationToken cancellationToken)
    {
        try
        {
            await ollamaModels.UnloadAsync(model, cancellationToken);
            logger.LogDebug("Modèle Ollama déchargé avant les étapes CUDA audio");
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning("Impossible de décharger automatiquement le modèle Ollama : {Message}", exception.Message);
        }
    }

    private static async Task<IReadOnlyList<DubSegment>> LoadSegmentsAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<List<DubSegment>>(stream, JsonOptions, cancellationToken)
               ?? throw new InvalidDataException($"Fichier de segments invalide : {path}");
    }

    private static async Task SaveSegmentsAsync(string path, IReadOnlyList<DubSegment> segments, CancellationToken cancellationToken)
    {
        var temporary = $"{path}.tmp";
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, segments, JsonOptions, cancellationToken);
        }
        File.Move(temporary, path, overwrite: true);
    }
}
