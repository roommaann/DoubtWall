using DoubtWall.Api.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace DoubtWall.Api.Services;

public enum DoubtJobKind
{
    AnswerNewDoubt,
    EmbedAnsweredDoubt
}

public record DoubtJob(DoubtJobKind Kind, int DoubtId, int SessionId);

public interface IDoubtBackgroundQueue
{
    ValueTask EnqueueAsync(DoubtJob job, CancellationToken ct = default);
}

public class DoubtBackgroundQueue : IDoubtBackgroundQueue
{
    private readonly System.Threading.Channels.Channel<DoubtJob> _channel =
        System.Threading.Channels.Channel.CreateUnbounded<DoubtJob>();

    public ValueTask EnqueueAsync(DoubtJob job, CancellationToken ct = default)
        => _channel.Writer.WriteAsync(job, ct);

    public IAsyncEnumerable<DoubtJob> ReadAllAsync(CancellationToken ct)
        => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Background worker that processes queued doubts:
/// 1) Runs Semantic Kernel + RAG on new doubts to populate easy AI answers from the course outline.
/// 2) Generates and persists vector embeddings on answered doubts for future RAG lookups.
/// </summary>
public class DoubtAiWorker(
    DoubtBackgroundQueue queue,
    IServiceScopeFactory scopeFactory,
    ISemanticRagService ragService,
    IDoubtCacheInvalidator cacheInvalidator,
    IHubContext<Hubs.DoubtHub> hubContext,
    ILogger<DoubtAiWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DoubtWallDbContext>();
                var doubt = await db.Doubts.FirstOrDefaultAsync(d => d.Id == job.DoubtId, stoppingToken);
                if (doubt is null)
                {
                    continue;
                }

                if (job.Kind == DoubtJobKind.AnswerNewDoubt)
                {
                    var ragResponse = await ragService.AskAsync(doubt.SessionId, doubt.QuestionText, 0, stoppingToken);
                    if (ragResponse.FoundInKnowledge && string.IsNullOrWhiteSpace(doubt.AiAnswer))
                    {
                        doubt.AiAnswer = ragResponse.Answer;
                        doubt.AiAnsweredAt = DateTime.UtcNow;
                    }

                    // Embed the doubt text (and AI answer if any) so future questions can match it
                    doubt.Embedding = ragService.GenerateEmbedding(
                        $"{doubt.QuestionText} {doubt.AiAnswer} {doubt.TeacherAnswer}");
                    await db.SaveChangesAsync(stoppingToken);

                    cacheInvalidator.InvalidateSession(doubt.SessionId);
                    await hubContext.Clients.Group($"session-{doubt.SessionId}")
                        .SendAsync("RankingUpdated", doubt.SessionId, stoppingToken);
                    await hubContext.Clients.Group("dashboard")
                        .SendAsync("DashboardUpdated", doubt.SessionId, stoppingToken);
                }
                else if (job.Kind == DoubtJobKind.EmbedAnsweredDoubt)
                {
                    doubt.Embedding = ragService.GenerateEmbedding(
                        $"{doubt.QuestionText} {doubt.TeacherAnswer} {doubt.AiAnswer}");
                    await db.SaveChangesAsync(stoppingToken);
                    cacheInvalidator.InvalidateSession(doubt.SessionId);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed processing queued doubt job {Kind} for doubt {DoubtId}", job.Kind, job.DoubtId);
            }
        }
    }
}
