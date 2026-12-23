using DoubtWall.Api.Data;
using DoubtWall.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DoubtWall.Api.Controllers;

[ApiController]
[Authorize(Roles = $"{UserRoles.Teacher},{UserRoles.Admin}")]
[Route("api/dashboard")]
public class DashboardController(DoubtWallDbContext db) : ControllerBase
{
    [HttpGet("stats")]
    public async Task<ActionResult<DashboardStatsDto>> GetStats(
        [FromQuery] int? sessionId,
        [FromQuery] string? status,
        [FromQuery] string? search,
        CancellationToken ct)
    {
        var sessions = await db.Sessions
            .AsNoTracking()
            .ToDictionaryAsync(s => s.Id, s => s.Title, ct);

        var allDoubts = await db.Doubts
            .AsNoTracking()
            .ToListAsync(ct);

        var todayUtc = DateTime.UtcNow.Date;
        var scopedDoubts = sessionId.HasValue
            ? allDoubts.Where(d => d.SessionId == sessionId.Value).ToList()
            : allDoubts;

        var doubtsToday = scopedDoubts.Count(d => d.CreatedAt.Date == todayUtc);
        var answeredCount = scopedDoubts.Count(d => d.IsAnswered);
        var unansweredCount = scopedDoubts.Count(d => !d.IsAnswered);
        var aiAnsweredCount = scopedDoubts.Count(d => !string.IsNullOrWhiteSpace(d.AiAnswer));

        var topDoubts = scopedDoubts
            .OrderBy(d => d.IsAnswered)
            .ThenByDescending(d => d.UpvoteCount)
            .ThenBy(d => d.CreatedAt)
            .Take(7)
            .Select(d => new TopDoubtChartItem(
                d.Id,
                d.SessionId,
                sessions.GetValueOrDefault(d.SessionId, "Unknown Session"),
                d.QuestionText,
                d.UpvoteCount,
                d.IsAnswered))
            .ToList();

        IEnumerable<Doubt> tableQuery = scopedDoubts;
        if (string.Equals(status, "answered", StringComparison.OrdinalIgnoreCase))
        {
            tableQuery = tableQuery.Where(d => d.IsAnswered);
        }
        else if (string.Equals(status, "unanswered", StringComparison.OrdinalIgnoreCase))
        {
            tableQuery = tableQuery.Where(d => !d.IsAnswered);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            tableQuery = tableQuery.Where(d =>
                d.QuestionText.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (d.AiAnswer?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (d.TeacherAnswer?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var rows = tableQuery
            .OrderBy(d => d.IsAnswered)
            .ThenByDescending(d => d.UpvoteCount)
            .ThenByDescending(d => d.CreatedAt)
            .Select(d => new DashboardDoubtRow(
                d.Id,
                d.SessionId,
                sessions.GetValueOrDefault(d.SessionId, "Unknown Session"),
                d.QuestionText,
                d.AiAnswer,
                d.TeacherAnswer,
                d.IsAnswered,
                d.UpvoteCount,
                d.CreatedAt,
                d.AnsweredAt))
            .ToList();

        return Ok(new DashboardStatsDto(
            doubtsToday,
            scopedDoubts.Count,
            answeredCount,
            unansweredCount,
            aiAnsweredCount,
            topDoubts,
            rows));
    }
}
