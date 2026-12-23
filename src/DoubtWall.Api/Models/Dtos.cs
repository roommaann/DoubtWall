namespace DoubtWall.Api.Models;

public record LoginRequest(string Username, string Password);

public record RegisterRequest(string Username, string DisplayName, string Password);

public record AuthResponse(string Token, UserDto User);

public record UserDto(int Id, string Username, string DisplayName, string Role, DateTime CreatedAt);

public record UpdateUserRoleRequest(string Role);

public record CreateSessionRequest(string Title, string? JoinCode, string? CourseOutlineText);

public record UpdateCourseOutlineRequest(string CourseOutlineText);

public record UpdateSessionStatusRequest(bool IsActive);

public record SessionDto(
    int Id,
    string Title,
    string JoinCode,
    string CourseOutlineText,
    bool IsActive,
    int CreatedByUserId,
    DateTime CreatedAt,
    int DoubtCount,
    int UnansweredCount);

public record CreateDoubtRequest(string QuestionText, bool ForceCreate = false);

public record AnswerDoubtRequest(string? TeacherAnswer, bool MarkAnswered = true);

public record AskAiRequest(string QuestionText);

public record DoubtDto(
    int Id,
    int SessionId,
    string QuestionText,
    string? AiAnswer,
    DateTime? AiAnsweredAt,
    string? TeacherAnswer,
    bool IsAnswered,
    int UpvoteCount,
    bool HasUpvoted,
    bool IsMine,
    DateTime CreatedAt,
    DateTime? AnsweredAt);

public record DuplicateDoubtResponse(string Message, DoubtDto DuplicateOf);

public record AskAiResponse(
    string QuestionText,
    string Answer,
    bool FoundInKnowledge,
    IReadOnlyList<string> Sources,
    IReadOnlyList<DoubtDto> RelatedAnsweredDoubts);

public record DashboardStatsDto(
    int DoubtsToday,
    int TotalDoubts,
    int AnsweredCount,
    int UnansweredCount,
    int AiAnsweredCount,
    IReadOnlyList<TopDoubtChartItem> TopDoubts,
    IReadOnlyList<DashboardDoubtRow> Doubts);

public record TopDoubtChartItem(
    int Id,
    int SessionId,
    string SessionTitle,
    string QuestionText,
    int UpvoteCount,
    bool IsAnswered);

public record DashboardDoubtRow(
    int Id,
    int SessionId,
    string SessionTitle,
    string QuestionText,
    string? AiAnswer,
    string? TeacherAnswer,
    bool IsAnswered,
    int UpvoteCount,
    DateTime CreatedAt,
    DateTime? AnsweredAt);
