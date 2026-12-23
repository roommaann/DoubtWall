using System.ComponentModel;
using System.Text.RegularExpressions;
using DoubtWall.Api.Data;
using DoubtWall.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace DoubtWall.Api.Services;

public interface ISemanticRagService
{
    float[] GenerateEmbedding(string text);
    double ComputeSimilarity(string textA, string textB);
    double ComputeCosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b);
    Task<Doubt?> FindDuplicateDoubtAsync(int sessionId, string questionText, CancellationToken ct = default);
    Task<AskAiResponse> AskAsync(int sessionId, string questionText, int currentUserId = 0, CancellationToken ct = default);
}

/// <summary>
/// Semantic Kernel + RAG engine over the session's uploaded course outline text
/// and previously answered doubts stored in SQLite.
/// Uses OpenAI via Semantic Kernel when AI:ApiKey is configured, and falls back
/// to a deterministic local Semantic Kernel RAG plugin for offline/zero-key labs and tests.
/// </summary>
public partial class SemanticRagService : ISemanticRagService
{
    public const string GroqOpenAiEndpoint = "https://api.groq.com/openai/v1";
    public const string DefaultGroqModel = "openai/gpt-oss-20b";

    public record AiProviderSettings(string ProviderName, string? ApiKey, string ModelId, string? Endpoint);

    public static AiProviderSettings ResolveAiSettings(IConfiguration configuration)
    {
        var preferred = configuration["AI:Provider"]?.Trim();
        var groqKey = NonEmpty(configuration["AI:GroqApiKey"]) ?? NonEmpty(Environment.GetEnvironmentVariable("GROQ_API_KEY"));
        var openAiKey = NonEmpty(configuration["AI:ApiKey"]) ?? NonEmpty(Environment.GetEnvironmentVariable("OPENAI_API_KEY"));

        if (string.Equals(preferred, "Local", StringComparison.OrdinalIgnoreCase))
        {
            return new AiProviderSettings("Local Semantic Kernel RAG", null, "local-rag", null);
        }

        var useGroq = string.Equals(preferred, "Groq", StringComparison.OrdinalIgnoreCase)
                      || (!string.Equals(preferred, "OpenAI", StringComparison.OrdinalIgnoreCase) && groqKey is not null);

        if (useGroq && groqKey is not null)
        {
            var groqModel = NonEmpty(configuration["AI:GroqModelId"]) ?? DefaultGroqModel;
            return new AiProviderSettings($"Groq ({groqModel})", groqKey, groqModel, GroqOpenAiEndpoint);
        }

        if (openAiKey is not null)
        {
            var modelId = NonEmpty(configuration["AI:ModelId"]) ?? "gpt-4o-mini";
            var endpoint = NonEmpty(configuration["AI:Endpoint"]);
            return new AiProviderSettings($"OpenAI ({modelId})", openAiKey, modelId, endpoint);
        }

        return new AiProviderSettings("Local Semantic Kernel RAG", null, "local-rag", null);
    }

    private static string? NonEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private const int EmbeddingDimensions = 128;
    private const double DuplicateThreshold = 0.65;
    private const double RagMatchThreshold = 0.22;

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "between", "by", "can", "could",
        "did", "do", "does", "explain", "for", "from", "how", "i", "in", "into",
        "is", "it", "its", "me", "of", "on", "or", "please", "tell", "that", "the",
        "their", "this", "to", "us", "vs", "was", "we", "what", "whats", "when",
        "where", "which", "who", "why", "will", "with", "would", "you", "your"
    };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<SemanticRagService> _logger;

    public SemanticRagService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<SemanticRagService> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public float[] GenerateEmbedding(string text)
    {
        var vector = new float[EmbeddingDimensions];
        var tokens = Tokenize(text);
        if (tokens.Count == 0)
        {
            return vector;
        }

        foreach (var token in tokens)
        {
            AddHashedFeature(vector, $"tok:{token}", 1.5f);

            if (token.Length >= 3)
            {
                for (var i = 0; i <= token.Length - 3; i++)
                {
                    AddHashedFeature(vector, $"tri:{token.Substring(i, 3)}", 0.6f);
                }
            }
        }

        for (var i = 0; i < tokens.Count - 1; i++)
        {
            AddHashedFeature(vector, $"bi:{tokens[i]}_{tokens[i + 1]}", 1.2f);
        }

        Normalize(vector);
        return vector;
    }

    public double ComputeSimilarity(string textA, string textB)
    {
        var tokensA = Tokenize(textA);
        var tokensB = Tokenize(textB);

        if (tokensA.Count == 0 || tokensB.Count == 0)
        {
            return 0;
        }

        if (string.Join(' ', tokensA) == string.Join(' ', tokensB))
        {
            return 1.0;
        }

        var setA = tokensA.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var setB = tokensB.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var intersection = setA.Intersect(setB).Count();
        var union = setA.Union(setB).Count();
        var jaccard = union == 0 ? 0.0 : (double)intersection / union;

        var embA = GenerateEmbedding(textA);
        var embB = GenerateEmbedding(textB);
        var cosine = ComputeCosineSimilarity(embA, embB);

        return 0.5 * jaccard + 0.5 * cosine;
    }

    public double ComputeCosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length == 0 || b.Length == 0 || a.Length != b.Length)
        {
            return 0;
        }

        double dot = 0;
        double normA = 0;
        double normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        var denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom <= 1e-9 ? 0 : Math.Clamp(dot / denom, 0, 1);
    }

    public async Task<Doubt?> FindDuplicateDoubtAsync(int sessionId, string questionText, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DoubtWallDbContext>();

        var existingDoubts = await db.Doubts
            .AsNoTracking()
            .Where(d => d.SessionId == sessionId)
            .ToListAsync(ct);

        Doubt? bestMatch = null;
        double bestScore = 0;

        foreach (var doubt in existingDoubts)
        {
            var score = ComputeSimilarity(questionText, doubt.QuestionText);
            if (score >= DuplicateThreshold && score > bestScore)
            {
                bestScore = score;
                bestMatch = doubt;
            }
        }

        return bestMatch;
    }

    public async Task<AskAiResponse> AskAsync(int sessionId, string questionText, int currentUserId = 0, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DoubtWallDbContext>();

        var session = await db.Sessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId, ct);

        if (session is null)
        {
            return new AskAiResponse(questionText, "Session not found.", false, [], []);
        }

        var answeredDoubts = await db.Doubts
            .AsNoTracking()
            .Where(d => (d.IsAnswered || !string.IsNullOrWhiteSpace(d.AiAnswer)) &&
                        (d.SessionId == sessionId || !string.IsNullOrWhiteSpace(d.TeacherAnswer)))
            .ToListAsync(ct);

        var queryEmbedding = GenerateEmbedding(questionText);

        var outlineMatches = RankOutlineChunks(session.CourseOutlineText, questionText, queryEmbedding);
        var doubtMatches = RankPastDoubts(answeredDoubts, questionText, queryEmbedding);

        var sources = new List<string>();
        foreach (var chunk in outlineMatches)
        {
            sources.Add($"Course Outline: {chunk.Text}");
        }

        var relatedDtos = doubtMatches
            .Select(m => new DoubtDto(
                m.Doubt.Id,
                m.Doubt.SessionId,
                m.Doubt.QuestionText,
                m.Doubt.AiAnswer,
                m.Doubt.AiAnsweredAt,
                m.Doubt.TeacherAnswer,
                m.Doubt.IsAnswered,
                m.Doubt.UpvoteCount,
                m.Doubt.VotedByUserIds.Contains(currentUserId),
                m.Doubt.AuthorUserId == currentUserId,
                m.Doubt.CreatedAt,
                m.Doubt.AnsweredAt))
            .ToList();

        // Build a Semantic Kernel instance with our RAG knowledge plugin
        var plugin = new CourseKnowledgePlugin(outlineMatches, doubtMatches);
        var aiSettings = ResolveAiSettings(_configuration);

        var kernelBuilder = Kernel.CreateBuilder();
        kernelBuilder.Plugins.AddFromObject(plugin, "CourseKnowledge");

        if (!string.IsNullOrWhiteSpace(aiSettings.ApiKey))
        {
#pragma warning disable SKEXP0010
            if (!string.IsNullOrWhiteSpace(aiSettings.Endpoint))
            {
                kernelBuilder.AddOpenAIChatCompletion(aiSettings.ModelId, new Uri(aiSettings.Endpoint), aiSettings.ApiKey);
            }
            else
            {
                kernelBuilder.AddOpenAIChatCompletion(aiSettings.ModelId, aiSettings.ApiKey);
            }
#pragma warning restore SKEXP0010
        }

        var kernel = kernelBuilder.Build();
        var foundKnowledge = outlineMatches.Count > 0 || doubtMatches.Count > 0;

        if (!string.IsNullOrWhiteSpace(aiSettings.ApiKey) && foundKnowledge)
        {
            try
            {
                var chat = kernel.GetRequiredService<IChatCompletionService>();
                var contextResult = await kernel.InvokeAsync(
                    "CourseKnowledge",
                    nameof(CourseKnowledgePlugin.GetRetrievedContext),
                    cancellationToken: ct);

                var history = new ChatHistory();
                history.AddSystemMessage(
                    "You are a concise, helpful teaching assistant for Doubt Wall. " +
                    "Answer the student's question using ONLY the provided course outline snippets and previously answered doubts. " +
                    "If the context does not cover it, say so clearly and suggest waiting for the teacher.");
                history.AddUserMessage($"Context:\n{contextResult}\n\nStudent Question: {questionText}");

                var reply = await chat.GetChatMessageContentAsync(history, cancellationToken: ct);
                if (!string.IsNullOrWhiteSpace(reply.Content))
                {
                    return new AskAiResponse(questionText, reply.Content.Trim(), true, sources, relatedDtos);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "External Semantic Kernel LLM call failed; falling back to local RAG synthesizer.");
            }
        }

        // Local Semantic Kernel plugin execution (zero external key required)
        var synthResult = await kernel.InvokeAsync<string>(
            "CourseKnowledge",
            nameof(CourseKnowledgePlugin.SynthesizeLocalAnswer),
            new KernelArguments { ["question"] = questionText },
            ct);

        return new AskAiResponse(
            questionText,
            synthResult ?? "No matching topic found in the course outline yet. Your teacher can answer this live.",
            foundKnowledge,
            sources,
            relatedDtos);
    }

    private List<(string Text, double Score)> RankOutlineChunks(
        string? outlineText,
        string questionText,
        float[] queryEmbedding)
    {
        if (string.IsNullOrWhiteSpace(outlineText))
        {
            return [];
        }

        var rawLines = outlineText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 8)
            .ToList();

        // Also combine consecutive short lines/headers into contextual chunks if useful
        var chunks = new List<string>();
        foreach (var line in rawLines)
        {
            chunks.Add(line.TrimStart('-', '*', '•', ' '));
        }

        var scored = new List<(string Text, double Score)>();
        foreach (var chunk in chunks)
        {
            var chunkEmb = GenerateEmbedding(chunk);
            var cosine = ComputeCosineSimilarity(queryEmbedding, chunkEmb);
            var overlap = ComputeTokenOverlap(questionText, chunk);
            var score = Math.Max(overlap * 0.75, 0.5 * cosine + 0.5 * overlap);
            if (score >= 0.18)
            {
                scored.Add((chunk, score));
            }
        }

        return scored
            .OrderByDescending(s => s.Score)
            .Take(5)
            .ToList();
    }

    private List<(Doubt Doubt, double Score)> RankPastDoubts(
        List<Doubt> answeredDoubts,
        string questionText,
        float[] queryEmbedding)
    {
        var scored = new List<(Doubt Doubt, double Score)>();
        foreach (var doubt in answeredDoubts)
        {
            if (string.Equals(doubt.QuestionText.Trim(), questionText.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(doubt.TeacherAnswer)
                && string.IsNullOrWhiteSpace(doubt.AiAnswer))
            {
                continue;
            }

            var doubtEmb = doubt.Embedding ?? GenerateEmbedding($"{doubt.QuestionText} {doubt.TeacherAnswer} {doubt.AiAnswer}");
            var cosine = ComputeCosineSimilarity(queryEmbedding, doubtEmb);
            var overlap = ComputeTokenOverlap(questionText, $"{doubt.QuestionText} {doubt.TeacherAnswer}");
            var score = Math.Max(cosine, 0.6 * cosine + 0.4 * overlap);

            if (score >= RagMatchThreshold + 0.08)
            {
                scored.Add((doubt, score));
            }
        }

        return scored
            .OrderByDescending(s => s.Score)
            .Take(2)
            .ToList();
    }

    private static double ComputeTokenOverlap(string query, string candidate)
    {
        var qTokens = Tokenize(query).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cTokens = Tokenize(candidate).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (qTokens.Count == 0 || cTokens.Count == 0)
        {
            return 0;
        }

        var matches = qTokens.Count(t => cTokens.Contains(t));
        return (double)matches / qTokens.Count;
    }

    private static List<string> Tokenize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var matches = WordRegex().Matches(text.ToLowerInvariant());
        var tokens = new List<string>(matches.Count);
        foreach (Match match in matches)
        {
            var token = match.Value;
            if (StopWords.Contains(token))
            {
                continue;
            }

            if (token.Length > 3 && token.EndsWith('s') && !token.EndsWith("ss"))
            {
                token = token[..^1];
            }

            tokens.Add(token);
        }

        return tokens;
    }

    private static void AddHashedFeature(float[] vector, string feature, float weight)
    {
        var hash = Fnv1aHash(feature);
        var index = (int)(hash % (uint)vector.Length);
        var sign = ((hash >> 31) & 1) == 0 ? 1f : -1f;
        vector[index] += sign * weight;
    }

    private static uint Fnv1aHash(string text)
    {
        uint hash = 2166136261;
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= 16777619;
        }

        return hash;
    }

    private static void Normalize(float[] vector)
    {
        double sumSq = 0;
        for (var i = 0; i < vector.Length; i++)
        {
            sumSq += vector[i] * vector[i];
        }

        var norm = (float)Math.Sqrt(sumSq);
        if (norm > 1e-6f)
        {
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] /= norm;
            }
        }
    }

    [GeneratedRegex(@"[a-z0-9]+", RegexOptions.Compiled)]
    private static partial Regex WordRegex();

    private sealed class CourseKnowledgePlugin(
        List<(string Text, double Score)> outlineMatches,
        List<(Doubt Doubt, double Score)> doubtMatches)
    {
        [KernelFunction, Description("Returns retrieved course outline snippets and past answered doubts.")]
        public string GetRetrievedContext()
        {
            var lines = new List<string>();
            if (outlineMatches.Count > 0)
            {
                lines.Add("Course Outline Snippets:");
                foreach (var (text, score) in outlineMatches)
                {
                    lines.Add($"- ({score:P0} match) {text}");
                }
            }

            if (doubtMatches.Count > 0)
            {
                lines.Add("Previously Answered Doubts:");
                foreach (var (doubt, score) in doubtMatches)
                {
                    var ans = doubt.TeacherAnswer ?? doubt.AiAnswer ?? string.Empty;
                    lines.Add($"- Q: {doubt.QuestionText} | A: {ans} ({score:P0} match)");
                }
            }

            return string.Join('\n', lines);
        }

        [KernelFunction, Description("Synthesizes a concise answer from course outline text and past answered doubts.")]
        public string SynthesizeLocalAnswer(string question)
        {
            if (outlineMatches.Count == 0 && doubtMatches.Count == 0)
            {
                return "I couldn't find a direct match in the uploaded course outline or past answered doubts yet. Post it to the Doubt Wall so your teacher can address it!";
            }

            var parts = new List<string>();

            if (outlineMatches.Count > 0)
            {
                parts.Add($"From the course outline: {string.Join(" | ", outlineMatches.Select(m => m.Text))}");
            }

            if (doubtMatches.Count > 0)
            {
                var topPast = doubtMatches[0].Doubt;
                var pastAnswer = !string.IsNullOrWhiteSpace(topPast.TeacherAnswer)
                    ? topPast.TeacherAnswer
                    : topPast.AiAnswer;
                if (!string.IsNullOrWhiteSpace(pastAnswer))
                {
                    parts.Add($"From a similar answered doubt (\"{topPast.QuestionText}\"): {pastAnswer}");
                }
            }

            return string.Join("\n\n", parts);
        }
    }
}
