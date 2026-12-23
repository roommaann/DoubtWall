using System.Security.Claims;
using DoubtWall.Api.Data;
using DoubtWall.Api.Hubs;
using DoubtWall.Api.Models;
using DoubtWall.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace DoubtWall.Api.Controllers;

[ApiController]
[Authorize]
public class DoubtsController(
    DoubtWallDbContext db,
    IDoubtService doubtService,
    ISemanticRagService ragService,
    IHubContext<DoubtHub> hubContext) : ControllerBase
{
    [HttpGet("api/sessions/{sessionId:int}/doubts")]
    public async Task<ActionResult<IReadOnlyList<DoubtDto>>> List(
        int sessionId,
        [FromQuery] string? filter,
        [FromQuery] string? search,
        CancellationToken ct)
    {
        var exists = await db.Sessions.AsNoTracking().AnyAsync(s => s.Id == sessionId, ct);
        if (!exists)
        {
            return NotFound(new { message = "Session not found." });
        }

        var doubts = await doubtService.GetRankedDoubtsAsync(sessionId, GetCurrentUserId(), filter, search, ct);
        return Ok(doubts);
    }

    [HttpPost("api/sessions/{sessionId:int}/doubts")]
    public async Task<ActionResult<DoubtDto>> Create(
        int sessionId,
        CreateDoubtRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.QuestionText) || request.QuestionText.Trim().Length < 4)
        {
            return BadRequest(new { message = "Please enter a question of at least 4 characters." });
        }

        var session = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return NotFound(new { message = "Session not found." });
        }

        var result = await doubtService.CreateDoubtAsync(
            sessionId,
            GetCurrentUserId(),
            request.QuestionText,
            request.ForceCreate,
            ct);

        if (!result.Created && result.DuplicateOf is not null)
        {
            return Conflict(new DuplicateDoubtResponse(
                "A very similar doubt already exists in this session. Upvote it instead or post anyway.",
                result.DuplicateOf));
        }

        return Created($"/api/sessions/{sessionId}/doubts", result.Doubt);
    }

    [HttpPost("api/doubts/{id:int}/upvote")]
    public async Task<ActionResult<DoubtDto>> Upvote(int id, CancellationToken ct)
    {
        var result = await doubtService.UpvoteDoubtAsync(id, GetCurrentUserId(), ct);
        return result.Status switch
        {
            UpvoteStatus.NotFound => NotFound(new { message = "Doubt not found." }),
            UpvoteStatus.AlreadyUpvoted => Conflict(new { message = "You have already upvoted this doubt.", doubt = result.Doubt }),
            UpvoteStatus.Success => Ok(result.Doubt),
            _ => BadRequest()
        };
    }

    [Authorize(Roles = $"{UserRoles.Teacher},{UserRoles.Admin}")]
    [HttpPost("api/doubts/{id:int}/answer")]
    public async Task<ActionResult<DoubtDto>> Answer(int id, AnswerDoubtRequest request, CancellationToken ct)
    {
        var dto = await doubtService.AnswerDoubtAsync(id, GetCurrentUserId(), request.TeacherAnswer, request.MarkAnswered, ct);
        return dto is null ? NotFound(new { message = "Doubt not found." }) : Ok(dto);
    }

    [HttpPost("api/sessions/{sessionId:int}/ask-ai")]
    public async Task<ActionResult<AskAiResponse>> AskAi(int sessionId, AskAiRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.QuestionText))
        {
            return BadRequest(new { message = "Question text is required." });
        }

        var exists = await db.Sessions.AsNoTracking().AnyAsync(s => s.Id == sessionId, ct);
        if (!exists)
        {
            return NotFound(new { message = "Session not found." });
        }

        var response = await ragService.AskAsync(sessionId, request.QuestionText.Trim(), GetCurrentUserId(), ct);
        return Ok(response);
    }

    [HttpPost("api/doubts/{id:int}/ask-ai")]
    public async Task<ActionResult<DoubtDto>> AskAiForDoubt(int id, CancellationToken ct)
    {
        var doubt = await db.Doubts.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doubt is null)
        {
            return NotFound(new { message = "Doubt not found." });
        }

        var rag = await ragService.AskAsync(doubt.SessionId, doubt.QuestionText, GetCurrentUserId(), ct);
        doubt.AiAnswer = rag.Answer;
        doubt.AiAnsweredAt = DateTime.UtcNow;
        doubt.Embedding = ragService.GenerateEmbedding($"{doubt.QuestionText} {doubt.AiAnswer} {doubt.TeacherAnswer}");
        await db.SaveChangesAsync(ct);

        doubtService.InvalidateSession(doubt.SessionId);
        var dto = DoubtService.ToDto(doubt, GetCurrentUserId());
        await hubContext.Clients.Group($"session-{doubt.SessionId}").SendAsync("DoubtAiUpdated", dto, ct);
        await hubContext.Clients.Group($"session-{doubt.SessionId}").SendAsync("RankingUpdated", doubt.SessionId, ct);
        await hubContext.Clients.Group("dashboard").SendAsync("DashboardUpdated", doubt.SessionId, ct);

        return Ok(dto);
    }

    private int GetCurrentUserId()
        => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;
}
