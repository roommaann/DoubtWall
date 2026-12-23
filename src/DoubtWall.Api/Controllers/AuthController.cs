using System.Security.Claims;
using DoubtWall.Api.Data;
using DoubtWall.Api.Models;
using DoubtWall.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DoubtWall.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(DoubtWallDbContext db, IAuthService authService) : ControllerBase
{
    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new { message = "Username and password are required." });
        }

        var normalized = request.Username.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username.ToLower() == normalized, ct);
        if (user is null || !authService.VerifyPassword(request.Password, user.PasswordHash))
        {
            return Unauthorized(new { message = "Invalid username or password." });
        }

        var token = authService.GenerateToken(user);
        return Ok(new AuthResponse(token, ToDto(user)));
    }

    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new { message = "Username and password are required." });
        }

        if (request.Password.Length < 4)
        {
            return BadRequest(new { message = "Password must be at least 4 characters." });
        }

        var username = request.Username.Trim();
        var exists = await db.Users.AnyAsync(u => u.Username.ToLower() == username.ToLower(), ct);
        if (exists)
        {
            return Conflict(new { message = "Username is already taken." });
        }

        var user = new User
        {
            Username = username,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? username : request.DisplayName.Trim(),
            PasswordHash = authService.HashPassword(request.Password),
            Role = UserRoles.Student,
            CreatedAt = DateTime.UtcNow
        };

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        var token = authService.GenerateToken(user);
        return Created($"/api/auth/me", new AuthResponse(token, ToDto(user)));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> Me(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        return user is null ? NotFound() : Ok(ToDto(user));
    }

    [Authorize(Roles = UserRoles.Admin)]
    [HttpGet("users")]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> ListUsers(CancellationToken ct)
    {
        var users = await db.Users
            .AsNoTracking()
            .OrderBy(u => u.Id)
            .Select(u => ToDto(u))
            .ToListAsync(ct);
        return Ok(users);
    }

    [Authorize(Roles = UserRoles.Admin)]
    [HttpPatch("users/{id:int}/role")]
    public async Task<ActionResult<UserDto>> UpdateRole(int id, UpdateUserRoleRequest request, CancellationToken ct)
    {
        if (!UserRoles.All.Contains(request.Role))
        {
            return BadRequest(new { message = $"Role must be one of: {string.Join(", ", UserRoles.All)}" });
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return NotFound();
        }

        user.Role = request.Role;
        await db.SaveChangesAsync(ct);
        return Ok(ToDto(user));
    }

    private int GetCurrentUserId()
        => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

    private static UserDto ToDto(User user)
        => new(user.Id, user.Username, user.DisplayName, user.Role, user.CreatedAt);
}
