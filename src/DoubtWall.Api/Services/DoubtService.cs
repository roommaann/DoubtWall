using DoubtWall.Api.Data;
using DoubtWall.Api.Hubs;
using DoubtWall.Api.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace DoubtWall.Api.Services;

public interface IDoubtCacheInvalidator
{
    void InvalidateSession(int sessionId);
}

public interface IDoubtService : IDoubtCacheInvalidator
{
    Task<IReadOnlyList<DoubtDto>> GetRankedDoubtsAsync(int sessionId, int currentUserId, string? filter = null, string? search = null, CancellationToken ct = default);
    Task<CreateDoubtResult> CreateDoubtAsync(int sessionId, int userId, string questionText, bool forceCreate = false, CancellationToken ct = default);
    Task<UpvoteResult> UpvoteDoubtAsync(int doubtId, int userId, CancellationToken ct = default);
    Task<DoubtDto?> AnswerDoubtAsync(int doubtId, int currentUserId, string? teacherAnswer, bool markAnswered = true, CancellationToken ct = default);
}

public record CreateDoubtResult(bool Created, DoubtDto? Doubt, DoubtDto? DuplicateOf);

public enum UpvoteStatus
{
    Success,
    NotFound,
    AlreadyUpvoted
}

public record UpvoteResult(UpvoteStatus Status, DoubtDto? Doubt);

public class DoubtService(
    DoubtWallDbContext db,
    IMemoryCache cache,
    ISemanticRagService ragService,
    IDoubtBackgroundQueue queue,
    IHubContext<DoubtHub> hubContext) : IDoubtService
{
    private static string CacheKey(int sessionId) => $"session:{sessionId}:ranked_doubts";

    public void InvalidateSession(int sessionId)
    {
        cache.Remove(CacheKey(sessionId));
    }

    public async Task<IReadOnlyList<DoubtDto>> GetRankedDoubtsAsync(
        int sessionId,
        int currentUserId,
        string? filter = null,
        string? search = null,
        CancellationToken ct = default)
    {
        var cachedEntities = await cache.GetOrCreateAsync(CacheKey(sessionId), async entry =>
        {
            entry.SlidingExpiration = TimeSpan.FromMinutes(10);
            var doubts = await db.Doubts
                .AsNoTracking()
                .Where(d => d.SessionId == sessionId)
                .ToListAsync(ct);

            // Rank unanswered questions first, highest upvotes at top, then oldest first for fair tie-breaking.
            return doubts
                .OrderBy(d => d.IsAnswered)
                .ThenByDescending(d => d.UpvoteCount)
                .ThenBy(d => d.CreatedAt)
                .ToList();
        }) ?? [];

        IEnumerable<Doubt> query = cachedEntities;

        if (string.Equals(filter, "unanswered", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(d => !d.IsAnswered);
        }
        else if (string.Equals(filter, "answered", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(d => d.IsAnswered);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(d =>
                d.QuestionText.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (d.AiAnswer?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (d.TeacherAnswer?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return query.Select(d => ToDto(d, currentUserId)).ToList();
    }

    public async Task<CreateDoubtResult> CreateDoubtAsync(
        int sessionId,
        int userId,
        string questionText,
        bool forceCreate = false,
        CancellationToken ct = default)
    {
        var trimmed = questionText.Trim();
        if (!forceCreate)
        {
            var duplicate = await ragService.FindDuplicateDoubtAsync(sessionId, trimmed, ct);
            if (duplicate is not null)
            {
                return new CreateDoubtResult(false, null, ToDto(duplicate, userId));
            }
        }

        var doubt = new Doubt
        {
            SessionId = sessionId,
            AuthorUserId = userId,
            QuestionText = trimmed,
            UpvoteCount = 1,
            VotedByUserIds = [userId],
            CreatedAt = DateTime.UtcNow
        };

        db.Doubts.Add(doubt);
        await db.SaveChangesAsync(ct);

        InvalidateSession(sessionId);

        await queue.EnqueueAsync(new DoubtJob(DoubtJobKind.AnswerNewDoubt, doubt.Id, sessionId), ct);

        var dto = ToDto(doubt, userId);
        await BroadcastSessionUpdateAsync(sessionId, "DoubtCreated", dto, ct);

        return new CreateDoubtResult(true, dto, null);
    }

    public async Task<UpvoteResult> UpvoteDoubtAsync(int doubtId, int userId, CancellationToken ct = default)
    {
        var doubt = await db.Doubts.FirstOrDefaultAsync(d => d.Id == doubtId, ct);
        if (doubt is null)
        {
            return new UpvoteResult(UpvoteStatus.NotFound, null);
        }

        var votedBy = doubt.VotedByUserIds;
        if (votedBy.Contains(userId))
        {
            return new UpvoteResult(UpvoteStatus.AlreadyUpvoted, ToDto(doubt, userId));
        }

        votedBy.Add(userId);
        doubt.VotedByUserIds = votedBy;
        doubt.UpvoteCount += 1;

        await db.SaveChangesAsync(ct);
        InvalidateSession(doubt.SessionId);

        var dto = ToDto(doubt, userId);
        await BroadcastSessionUpdateAsync(doubt.SessionId, "DoubtUpvoted", dto, ct);

        return new UpvoteResult(UpvoteStatus.Success, dto);
    }

    public async Task<DoubtDto?> AnswerDoubtAsync(
        int doubtId,
        int currentUserId,
        string? teacherAnswer,
        bool markAnswered = true,
        CancellationToken ct = default)
    {
        var doubt = await db.Doubts.FirstOrDefaultAsync(d => d.Id == doubtId, ct);
        if (doubt is null)
        {
            return null;
        }

        if (teacherAnswer is not null)
        {
            doubt.TeacherAnswer = string.IsNullOrWhiteSpace(teacherAnswer) ? null : teacherAnswer.Trim();
        }

        doubt.IsAnswered = markAnswered;
        doubt.AnsweredAt = markAnswered ? DateTime.UtcNow : null;

        await db.SaveChangesAsync(ct);
        InvalidateSession(doubt.SessionId);

        if (markAnswered)
        {
            await queue.EnqueueAsync(new DoubtJob(DoubtJobKind.EmbedAnsweredDoubt, doubt.Id, doubt.SessionId), ct);
        }

        var dto = ToDto(doubt, currentUserId);
        await BroadcastSessionUpdateAsync(doubt.SessionId, "DoubtAnswered", dto, ct);

        return dto;
    }

    private async Task BroadcastSessionUpdateAsync(int sessionId, string eventName, DoubtDto payload, CancellationToken ct)
    {
        await hubContext.Clients.Group($"session-{sessionId}").SendAsync(eventName, payload, ct);
        await hubContext.Clients.Group($"session-{sessionId}").SendAsync("RankingUpdated", sessionId, ct);
        await hubContext.Clients.Group("dashboard").SendAsync("DashboardUpdated", sessionId, ct);
    }

    public static DoubtDto ToDto(Doubt doubt, int currentUserId)
    {
        var votedBy = doubt.VotedByUserIds;
        return new DoubtDto(
            doubt.Id,
            doubt.SessionId,
            doubt.QuestionText,
            doubt.AiAnswer,
            doubt.AiAnsweredAt,
            doubt.TeacherAnswer,
            doubt.IsAnswered,
            doubt.UpvoteCount,
            votedBy.Contains(currentUserId),
            doubt.AuthorUserId == currentUserId,
            doubt.CreatedAt,
            doubt.AnsweredAt);
    }
}
