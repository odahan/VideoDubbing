using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LocalDub.Configuration;
using LocalDub.Models;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OllamaSharp;
using OllamaSharp.Models;

namespace LocalDub.Services;

/// <summary>
/// Translates dub segments into natural narration using a local Ollama model,
/// and can rewrite an over-long translation to fit within a target speaking duration.
/// </summary>
public sealed class OllamaTranslator(
    AppSettings settings,
    IHttpClientFactory httpClientFactory,
    OllamaModelService ollamaModels,
    ILogger<OllamaTranslator> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Translates every segment in <paramref name="segments"/> in place (batches of
    /// <c>Ollama.BatchSize</c>), honoring the optional glossary's mandatory terms and preserved terms.
    /// </summary>
    public async Task TranslateAsync(
        IReadOnlyList<DubSegment> segments,
        Glossary? glossary,
        string? modelOverride,
        CancellationToken cancellationToken,
        DubDirection? direction = null)
    {
        direction ??= DubDirection.FrenchToEnglish;
        var model = modelOverride ?? settings.Ollama.Model;
        using var httpClient = CreateHttpClient();
        using var ollama = new OllamaApiClient(httpClient, model);
        IChatClient chatClient = ollama;
        AIAgent agent = chatClient.AsAIAgent(
            name: "LocalDubTranslator",
            instructions: $"You are a professional audiovisual translator specializing in localization from {direction.SourceName} to {direction.TargetName}.\n{TranslationInstructions}");
        var runOptions = CreateRunOptions(
            settings.Ollama.ContextSize,
            maxOutputTokens: Math.Max(512, settings.Ollama.BatchSize * 80));

        logger.LogInformation("Traduction de {Count} segments avec Ollama/{Model}", segments.Count, model);
        foreach (var batch in segments.Chunk(settings.Ollama.BatchSize))
        {
            var prompt = BuildPrompt(batch, glossary, direction);
            try
            {
                var response = await agent.RunAsync<TranslationEnvelope>(
                    prompt,
                    options: runOptions,
                    cancellationToken: cancellationToken);
                ApplyTranslations(batch, response.Result);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Ollama/{model} n'a pas répondu dans le délai de {settings.Ollama.RequestTimeoutMinutes} minutes.",
                    exception);
            }
        }
    }

    /// <summary>
    /// Asks the timing model to rewrite <paramref name="text"/> so that its spoken duration shrinks
    /// from <paramref name="currentDuration"/> towards <paramref name="targetDuration"/>.
    /// Returns null when the model does not supply a rewrite within the word budget.
    /// </summary>
    public async Task<string?> ShortenAsync(
        string text,
        double currentDuration,
        double targetDuration,
        string? modelOverride,
        CancellationToken cancellationToken,
        Glossary? glossary = null,
        DubDirection? direction = null)
    {
        direction ??= DubDirection.FrenchToEnglish;
        var currentWordCount = CountWords(text);
        if (currentWordCount < 2)
        {
            return null;
        }

        var model = string.IsNullOrWhiteSpace(settings.Ollama.TimingModel)
            ? modelOverride ?? settings.Ollama.Model
            : settings.Ollama.TimingModel;
        using var httpClient = CreateHttpClient();
        using var ollama = new OllamaApiClient(httpClient, model);
        IChatClient chatClient = ollama;
        AIAgent agent = chatClient.AsAIAgent(
            name: "LocalDubTimingEditor",
            instructions: $"You shorten {direction.TargetName} narration for dubbing. Keep the original meaning, names, and numbers. " +
                "Preserve sentence fragments that connect to the next segment. Do not add examples, details, or explanations. " +
                "Return only the rewritten text within the word limit.");
        var runOptions = CreateRunOptions(settings.Ollama.TimingContextSize, maxOutputTokens: 512);
        var ratio = Math.Clamp(targetDuration / currentDuration, 0.35, 0.98);
        var maximumWords = Math.Max(1, (int)Math.Floor(currentWordCount * ratio * 0.9));
        var prompt = $"Rewrite this narration using no more than {maximumWords} words. Preserve the essential meaning and natural spoken {direction.TargetName}. Remove secondary wording if necessary. Do not return the original sentence unchanged:\n{text}";
        if (glossary is not null)
        {
            var terms = glossary.Preserve.Concat(glossary.Terms.Values)
                .Where(term => text.Contains(term, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (terms.Length > 0)
            {
                prompt += "\nPreserve the spelling of these terms: " + string.Join(", ", terms);
            }
        }
        try
        {
            var response = await agent.RunAsync(
                prompt,
                options: runOptions,
                cancellationToken: cancellationToken);
            var shortened = response.Text.Trim().Trim('"');
            var wordCount = CountWords(shortened);
            if (wordCount == 0 || wordCount > maximumWords)
            {
                logger.LogWarning("Reformulation Ollama ignorée : {WordCount} mots pour un maximum de {MaximumWords}",
                    wordCount, maximumWords);
                return null;
            }
            return shortened;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Ollama/{model} n'a pas répondu dans le délai de {settings.Ollama.RequestTimeoutMinutes} minutes pendant la reformulation.",
                exception);
        }
        finally
        {
            if (settings.Ollama.UnloadBeforeTts && !cancellationToken.IsCancellationRequested)
            {
                await ollamaModels.UnloadAsync(model, cancellationToken);
            }
        }
    }

    private static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private HttpClient CreateHttpClient()
    {
        var client = httpClientFactory.CreateClient();
        client.BaseAddress = new Uri(settings.Ollama.Endpoint);
        client.Timeout = TimeSpan.FromMinutes(settings.Ollama.RequestTimeoutMinutes);
        return client;
    }

    private ChatClientAgentRunOptions CreateRunOptions(int contextSize, int maxOutputTokens)
    {
        var chatOptions = new ChatOptions
        {
            Temperature = settings.Ollama.Temperature,
            MaxOutputTokens = maxOutputTokens,
            Reasoning = new ReasoningOptions
            {
                Effort = settings.Ollama.EnableThinking ? ReasoningEffort.Medium : ReasoningEffort.None
            }
        };
        chatOptions.AddOllamaOption(OllamaOption.NumCtx, contextSize);
        return new ChatClientAgentRunOptions(chatOptions);
    }

    private string BuildPrompt(IReadOnlyList<DubSegment> segments, Glossary? glossary, DubDirection direction)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Translate every {direction.SourceName} segment below into natural {direction.TargetName} narration.");
        builder.AppendLine("Preserve IDs and meaning. Adapt idioms naturally. Do not add explanations.");
        builder.AppendLine("Never exceed maxWords for a segment. Prefer concise spoken phrasing over literal wording.");
        builder.AppendLine("Keep product names, model names, acronyms and technical terminology accurate.");

        if (glossary is not null && glossary.Terms.Count > 0)
        {
            builder.AppendLine("Mandatory terminology:");
            foreach (var term in glossary.Terms)
            {
                builder.AppendLine($"- {term.Key} => {term.Value}");
            }
        }

        if (glossary is not null && glossary.Preserve.Count > 0)
        {
            builder.AppendLine("Preserve these terms exactly, including spelling and capitalization:");
            foreach (var term in glossary.Preserve)
            {
                builder.AppendLine($"- {term}");
            }
        }

        builder.AppendLine("Segments:");
        builder.AppendLine(JsonSerializer.Serialize(segments.Select(segment => new
        {
            id = segment.Id,
            durationMs = segment.EndMilliseconds - segment.StartMilliseconds,
            maxWords = Math.Max(
                2,
                (int)Math.Floor(
                    (segment.EndMilliseconds - segment.StartMilliseconds) / 1000d
                    * settings.Tts.TargetWordsPerSecond)),
            source = segment.SourceText
        }), JsonOptions));
        return builder.ToString();
    }

    private static void ApplyTranslations(IReadOnlyList<DubSegment> source, TranslationEnvelope envelope)
    {
        if (envelope.Segments is null || envelope.Segments.Count != source.Count
            || envelope.Segments.Any(item => item is null)
            || envelope.Segments.Select(item => item.Id).Distinct().Count() != source.Count)
        {
            throw new InvalidDataException("Ollama returned missing, unexpected or duplicate segment IDs.");
        }
        var byId = envelope.Segments.ToDictionary(item => item.Id);
        foreach (var segment in source)
        {
            if (!byId.TryGetValue(segment.Id, out var translated) || string.IsNullOrWhiteSpace(translated.Translation))
            {
                throw new InvalidDataException($"La traduction du segment {segment.Id} est absente.");
            }
        }
        foreach (var segment in source)
        {
            segment.Translation = byId[segment.Id].Translation.Trim();
        }
    }

    private const string TranslationInstructions = """
        Produce concise, conversational narration suitable for dubbing technology and synthesizer-review videos.
        Your response must strictly match the requested JSON schema.
        """;

    public sealed class TranslationEnvelope
    {
        [JsonPropertyName("segments")]
        public List<TranslatedSegment> Segments { get; init; } = [];
    }

    public sealed class TranslatedSegment
    {
        [JsonPropertyName("id")]
        public int Id { get; init; }

        [JsonPropertyName("translation")]
        public string Translation { get; init; } = string.Empty;
    }
}
