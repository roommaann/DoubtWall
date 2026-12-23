using DoubtWall.Api.Models;
using DoubtWall.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace DoubtWall.Api.Data;

public static class DbSeeder
{
    public static async Task SeedAsync(DoubtWallDbContext db, IAuthService authService, ISemanticRagService ragService)
    {
        if (db.Database.IsNpgsql())
        {
            await EnsurePostgresTablesAsync(db);
        }
        else
        {
            await db.Database.EnsureCreatedAsync();
        }

        if (await db.Users.AnyAsync())
        {
            return;
        }

        var admin = new User
        {
            Username = "admin",
            DisplayName = "Lab Admin",
            PasswordHash = authService.HashPassword("admin123"),
            Role = UserRoles.Admin
        };
        var teacher = new User
        {
            Username = "teacher",
            DisplayName = "Prof. Ada Lovelace",
            PasswordHash = authService.HashPassword("teacher123"),
            Role = UserRoles.Teacher
        };
        var student1 = new User
        {
            Username = "student",
            DisplayName = "Student Alex",
            PasswordHash = authService.HashPassword("student123"),
            Role = UserRoles.Student
        };
        var student2 = new User
        {
            Username = "student2",
            DisplayName = "Student Maya",
            PasswordHash = authService.HashPassword("student123"),
            Role = UserRoles.Student
        };

        db.Users.AddRange(admin, teacher, student1, student2);
        await db.SaveChangesAsync();

        var liveSession = new Session
        {
            Title = "CS204 - Computer Networks Lab 4",
            JoinCode = "NET-204",
            IsActive = true,
            CreatedByUserId = teacher.Id,
            CourseOutlineText = """
                Week 4 Lab Outline: Transport Layer, TCP vs UDP, and Sockets
                - TCP (Transmission Control Protocol) is connection-oriented, reliable, uses a 3-way handshake (SYN, SYN-ACK, ACK), and guarantees ordered delivery with flow and congestion control.
                - UDP (User Datagram Protocol) is connectionless, lightweight, has no handshake or retransmission guarantees, and is ideal for real-time streaming, DNS queries, and gaming.
                - Port numbers identify application endpoints: HTTP uses port 80, HTTPS uses port 443, SSH uses port 22, and DNS uses port 53.
                - Socket programming workflow in Python/C#: bind() attaches a socket to an IP and port, listen() waits for incoming TCP connections, accept() returns a client socket, and send()/recv() exchange bytes.
                - Wireshark capture filter 'tcp.port == 8080' isolates lab traffic; look for SYN/ACK flags to inspect handshake latency.
                """,
            CreatedAt = DateTime.UtcNow.AddMinutes(-35)
        };

        var pastSession = new Session
        {
            Title = "CS204 - DNS & HTTP Fundamentals (Past)",
            JoinCode = "NET-201",
            IsActive = false,
            CreatedByUserId = teacher.Id,
            CourseOutlineText = """
                Week 2 Outline: Application Layer Protocols (DNS & HTTP)
                - DNS resolves domain names like example.com to IP addresses using A (IPv4) and AAAA (IPv6) records via recursive resolvers and authoritative name servers.
                - HTTP is stateless; cookies and JWT tokens maintain session state across requests.
                - HTTP 200 OK means success, 401 Unauthorized means missing/invalid authentication, 403 Forbidden means insufficient role permissions, 409 Conflict indicates duplicate or conflicting state.
                """,
            CreatedAt = DateTime.UtcNow.AddDays(-3)
        };

        db.Sessions.AddRange(liveSession, pastSession);
        await db.SaveChangesAsync();

        var d1 = new Doubt
        {
            SessionId = liveSession.Id,
            AuthorUserId = student1.Id,
            QuestionText = "Why does TCP use a 3-way handshake instead of 2-way?",
            AiAnswer = "From the course outline: TCP (Transmission Control Protocol) is connection-oriented, reliable, uses a 3-way handshake (SYN, SYN-ACK, ACK), and guarantees ordered delivery with flow and congestion control.",
            AiAnsweredAt = DateTime.UtcNow.AddMinutes(-20),
            UpvoteCount = 4,
            VotedByUserIds = [student1.Id, student2.Id, teacher.Id, admin.Id],
            IsAnswered = false,
            CreatedAt = DateTime.UtcNow.AddMinutes(-21)
        };
        d1.Embedding = ragService.GenerateEmbedding($"{d1.QuestionText} {d1.AiAnswer}");

        var d2 = new Doubt
        {
            SessionId = liveSession.Id,
            AuthorUserId = student2.Id,
            QuestionText = "Which port does Wireshark need to filter our lab server?",
            AiAnswer = "From the course outline: Wireshark capture filter 'tcp.port == 8080' isolates lab traffic; look for SYN/ACK flags to inspect handshake latency.",
            AiAnsweredAt = DateTime.UtcNow.AddMinutes(-14),
            TeacherAnswer = "Use tcp.port == 8080 on the loopback interface in Wireshark.",
            IsAnswered = true,
            AnsweredAt = DateTime.UtcNow.AddMinutes(-10),
            UpvoteCount = 2,
            VotedByUserIds = [student2.Id, student1.Id],
            CreatedAt = DateTime.UtcNow.AddMinutes(-15)
        };
        d2.Embedding = ragService.GenerateEmbedding($"{d2.QuestionText} {d2.TeacherAnswer}");

        var d3 = new Doubt
        {
            SessionId = pastSession.Id,
            AuthorUserId = student1.Id,
            QuestionText = "What is the difference between HTTP 401 and 403?",
            TeacherAnswer = "401 means you are not logged in (invalid/missing JWT), whereas 403 means you are logged in as a Student but tried to access a Teacher/Admin endpoint.",
            IsAnswered = true,
            AnsweredAt = DateTime.UtcNow.AddDays(-3).AddHours(1),
            UpvoteCount = 6,
            VotedByUserIds = [student1.Id, student2.Id],
            CreatedAt = DateTime.UtcNow.AddDays(-3)
        };
        d3.Embedding = ragService.GenerateEmbedding($"{d3.QuestionText} {d3.TeacherAnswer}");

        db.Doubts.AddRange(d1, d2, d3);
        await db.SaveChangesAsync();
    }

    private static async Task EnsurePostgresTablesAsync(DoubtWallDbContext db)
    {
        // Supabase already has tables in auth/storage/realtime schemas, which causes
        // EF Core's EnsureCreatedAsync to skip creating public tables. Create them idempotently.
        const string ddl = """
            CREATE TABLE IF NOT EXISTS "Users" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Username" character varying(64) NOT NULL,
                "DisplayName" character varying(100) NOT NULL,
                "PasswordHash" text NOT NULL,
                "Role" character varying(20) NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_Username" ON "Users" ("Username");

            CREATE TABLE IF NOT EXISTS "Sessions" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Title" character varying(150) NOT NULL,
                "JoinCode" character varying(24) NOT NULL,
                "CourseOutlineText" text NOT NULL DEFAULT '',
                "IsActive" boolean NOT NULL DEFAULT true,
                "CreatedByUserId" integer NOT NULL REFERENCES "Users" ("Id") ON DELETE RESTRICT,
                "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Sessions_JoinCode" ON "Sessions" ("JoinCode");

            CREATE TABLE IF NOT EXISTS "Doubts" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "SessionId" integer NOT NULL REFERENCES "Sessions" ("Id") ON DELETE CASCADE,
                "AuthorUserId" integer NOT NULL REFERENCES "Users" ("Id") ON DELETE RESTRICT,
                "QuestionText" character varying(1000) NOT NULL,
                "AiAnswer" text NULL,
                "AiAnsweredAt" timestamp with time zone NULL,
                "TeacherAnswer" text NULL,
                "IsAnswered" boolean NOT NULL DEFAULT false,
                "UpvoteCount" integer NOT NULL DEFAULT 0,
                "VotedByUserIdsJson" text NOT NULL DEFAULT '[]',
                "EmbeddingJson" text NULL,
                "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                "AnsweredAt" timestamp with time zone NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_Doubts_SessionId_IsAnswered_UpvoteCount"
                ON "Doubts" ("SessionId", "IsAnswered", "UpvoteCount");
            """;

        await db.Database.ExecuteSqlRawAsync(ddl);
    }
}
