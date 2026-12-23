using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace DoubtWall.Api.Models;

public static class UserRoles
{
    public const string Student = "Student";
    public const string Teacher = "Teacher";
    public const string Admin = "Admin";

    public static readonly string[] All = [Student, Teacher, Admin];
}

public class User
{
    public int Id { get; set; }

    [Required, MaxLength(64)]
    public string Username { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string DisplayName { get; set; } = string.Empty;

    [Required]
    public string PasswordHash { get; set; } = string.Empty;

    [Required, MaxLength(20)]
    public string Role { get; set; } = UserRoles.Student;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Session
{
    public int Id { get; set; }

    [Required, MaxLength(150)]
    public string Title { get; set; } = string.Empty;

    [Required, MaxLength(24)]
    public string JoinCode { get; set; } = string.Empty;

    public string CourseOutlineText { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public int CreatedByUserId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class ClassEnrollment
{
    public int Id { get; set; }
    public int SessionId { get; set; }
    public int UserId { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
}

public class Doubt
{
    public int Id { get; set; }

    public int SessionId { get; set; }

    public int AuthorUserId { get; set; }

    [Required, MaxLength(1000)]
    public string QuestionText { get; set; } = string.Empty;

    public string? AiAnswer { get; set; }

    public DateTime? AiAnsweredAt { get; set; }

    public string? TeacherAnswer { get; set; }

    public bool IsAnswered { get; set; }

    public int UpvoteCount { get; set; }

    /// <summary>
    /// JSON-serialized list of user IDs who have already upvoted this doubt.
    /// Enforces the upvote-once rule alongside the UpvoteCount counter column.
    /// </summary>
    public string VotedByUserIdsJson { get; set; } = "[]";

    /// <summary>
    /// JSON-serialized embedding vector generated for RAG retrieval and duplicate matching.
    /// </summary>
    public string? EmbeddingJson { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? AnsweredAt { get; set; }

    [NotMapped]
    public List<int> VotedByUserIds
    {
        get => string.IsNullOrWhiteSpace(VotedByUserIdsJson)
            ? []
            : JsonSerializer.Deserialize<List<int>>(VotedByUserIdsJson) ?? [];
        set => VotedByUserIdsJson = JsonSerializer.Serialize(value);
    }

    [NotMapped]
    public float[]? Embedding
    {
        get => string.IsNullOrWhiteSpace(EmbeddingJson)
            ? null
            : JsonSerializer.Deserialize<float[]>(EmbeddingJson);
        set => EmbeddingJson = value is null ? null : JsonSerializer.Serialize(value);
    }
}
