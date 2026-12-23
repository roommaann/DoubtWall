using System.Security.Claims;
using DoubtWall.Api.Data;
using DoubtWall.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DoubtWall.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/sessions")]
public class SessionsController(DoubtWallDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<SessionDto>>> List(CancellationToken ct)
    {
        var sessions = await db.Sessions
            .AsNoTracking()
            .OrderByDescending(s => s.IsActive)
            .ThenByDescending(s => s.CreatedAt)
            .ToListAsync(ct);

        var counts = await db.Doubts
            .AsNoTracking()
            .GroupBy(d => d.SessionId)
            .Select(g => new
            {
                SessionId = g.Key,
                Total = g.Count(),
                Unanswered = g.Count(d => !d.IsAnswered)
            })
            .ToDictionaryAsync(x => x.SessionId, ct);

        var result = sessions.Select(s =>
        {
            counts.TryGetValue(s.Id, out var c);
            return new SessionDto(
                s.Id,
                s.Title,
                s.JoinCode,
                s.CourseOutlineText,
                s.IsActive,
                s.CreatedByUserId,
                s.CreatedAt,
                c?.Total ?? 0,
                c?.Unanswered ?? 0);
        }).ToList();

        return Ok(result);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<SessionDto>> GetById(int id, CancellationToken ct)
    {
        var session = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (session is null)
        {
            return NotFound(new { message = "Session not found." });
        }

        return Ok(await BuildDtoAsync(session, ct));
    }

    [HttpGet("join/{code}")]
    public async Task<ActionResult<SessionDto>> JoinByCode(string code, CancellationToken ct)
    {
        var normalized = code.Trim().ToUpperInvariant();
        var session = await db.Sessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.JoinCode.ToUpper() == normalized, ct);

        if (session is null)
        {
            return NotFound(new { message = $"No session found for code '{code}'." });
        }

        return Ok(await BuildDtoAsync(session, ct));
    }

    [Authorize(Roles = $"{UserRoles.Teacher},{UserRoles.Admin}")]
    [HttpPost]
    public async Task<ActionResult<SessionDto>> Create(CreateSessionRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return BadRequest(new { message = "Session title is required." });
        }

        var code = string.IsNullOrWhiteSpace(request.JoinCode)
            ? $"LAB-{Random.Shared.Next(1000, 9999)}"
            : request.JoinCode.Trim().ToUpperInvariant();

        if (await db.Sessions.AnyAsync(s => s.JoinCode.ToUpper() == code, ct))
        {
            return Conflict(new { message = $"Join code '{code}' is already in use." });
        }

        var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

        var session = new Session
        {
            Title = request.Title.Trim(),
            JoinCode = code,
            CourseOutlineText = request.CourseOutlineText?.Trim() ?? string.Empty,
            IsActive = true,
            CreatedByUserId = userId,
            CreatedAt = DateTime.UtcNow
        };

        db.Sessions.Add(session);
        await db.SaveChangesAsync(ct);

        var dto = await BuildDtoAsync(session, ct);
        return CreatedAtAction(nameof(GetById), new { id = session.Id }, dto);
    }

    [Authorize(Roles = $"{UserRoles.Teacher},{UserRoles.Admin}")]
    [HttpPut("{id:int}/outline")]
    public async Task<ActionResult<SessionDto>> UpdateOutline(int id, UpdateCourseOutlineRequest request, CancellationToken ct)
    {
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (session is null)
        {
            return NotFound(new { message = "Session not found." });
        }

        session.CourseOutlineText = request.CourseOutlineText?.Trim() ?? string.Empty;
        await db.SaveChangesAsync(ct);

        return Ok(await BuildDtoAsync(session, ct));
    }

    [Authorize(Roles = $"{UserRoles.Teacher},{UserRoles.Admin}")]
    [HttpPatch("{id:int}/status")]
    public async Task<ActionResult<SessionDto>> UpdateStatus(int id, UpdateSessionStatusRequest request, CancellationToken ct)
    {
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (session is null)
        {
            return NotFound(new { message = "Session not found." });
        }

        session.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);

        return Ok(await BuildDtoAsync(session, ct));
    }

    private async Task<SessionDto> BuildDtoAsync(Session session, CancellationToken ct)
    {
        var total = await db.Doubts.CountAsync(d => d.SessionId == session.Id, ct);
        var unanswered = await db.Doubts.CountAsync(d => d.SessionId == session.Id && !d.IsAnswered, ct);
        return new SessionDto(
            session.Id,
            session.Title,
            session.JoinCode,
            session.CourseOutlineText,
            session.IsActive,
            session.CreatedByUserId,
            session.CreatedAt,
            total,
            unanswered);
    }
}
