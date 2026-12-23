using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DoubtWall.Api.Data;
using DoubtWall.Api.Models;
using DoubtWall.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DoubtWall.Tests;

public class DoubtWallWebFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"doubwall_test_{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("AI:Provider", "Local");
        builder.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={_dbPath}");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        if (File.Exists(_dbPath))
        {
            try { File.Delete(_dbPath); } catch { /* ignore file lock on Windows */ }
        }
    }
}

public class DoubtWallTests(DoubtWallWebFactory factory) : IClassFixture<DoubtWallWebFactory>
{
    private async Task<HttpClient> CreateAuthenticatedClientAsync(string username, string password)
    {
        var client = factory.CreateClient();
        var loginResp = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(username, password));
        loginResp.EnsureSuccessStatusCode();
        var auth = await loginResp.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        return client;
    }

    private async Task<SessionDto> CreateTestSessionAsync(HttpClient teacherClient, string title, string outline)
    {
        var resp = await teacherClient.PostAsJsonAsync("/api/sessions",
            new CreateSessionRequest(title, $"TST-{Guid.NewGuid().ToString("N")[..5].ToUpper()}", outline));
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<SessionDto>())!;
    }

    [Fact]
    public async Task UpvoteOnceRule_RejectsDuplicateVoteFromSameUser_AndAllowsDifferentUser()
    {
        var teacherClient = await CreateAuthenticatedClientAsync("teacher", "teacher123");
        var student1Client = await CreateAuthenticatedClientAsync("student", "student123");
        var student2Client = await CreateAuthenticatedClientAsync("student2", "student123");

        var session = await CreateTestSessionAsync(teacherClient, "Upvote Rule Lab", "TCP sockets and ports.");

        // Student 1 creates a doubt (starts with 1 initial upvote from author)
        var createResp = await student1Client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/doubts",
            new CreateDoubtRequest("How does socket listen backlog work?"));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<DoubtDto>())!;
        Assert.Equal(1, created.UpvoteCount);

        // Student 1 tries to upvote their own / already-voted doubt -> 409 Conflict
        var dupVoteResp = await student1Client.PostAsync($"/api/doubts/{created.Id}/upvote", null);
        Assert.Equal(HttpStatusCode.Conflict, dupVoteResp.StatusCode);

        // Student 2 upvotes once -> succeeds (count becomes 2)
        var s2Vote1 = await student2Client.PostAsync($"/api/doubts/{created.Id}/upvote", null);
        Assert.Equal(HttpStatusCode.OK, s2Vote1.StatusCode);
        var afterVote = (await s2Vote1.Content.ReadFromJsonAsync<DoubtDto>())!;
        Assert.Equal(2, afterVote.UpvoteCount);

        // Student 2 tries to upvote a second time -> 409 Conflict, count remains 2
        var s2Vote2 = await student2Client.PostAsync($"/api/doubts/{created.Id}/upvote", null);
        Assert.Equal(HttpStatusCode.Conflict, s2Vote2.StatusCode);

        var list = await student2Client.GetFromJsonAsync<List<DoubtDto>>($"/api/sessions/{session.Id}/doubts");
        Assert.NotNull(list);
        var item = Assert.Single(list);
        Assert.Equal(2, item.UpvoteCount);
    }

    [Fact]
    public async Task RankingOrder_OrdersUnansweredByUpvotesDescending_AndInvalidatesCache()
    {
        var teacherClient = await CreateAuthenticatedClientAsync("teacher", "teacher123");
        var student1Client = await CreateAuthenticatedClientAsync("student", "student123");
        var student2Client = await CreateAuthenticatedClientAsync("student2", "student123");
        var adminClient = await CreateAuthenticatedClientAsync("admin", "admin123");

        var session = await CreateTestSessionAsync(teacherClient, "Ranking Order Lab", "OSI model layers.");

        var d1 = await (await student1Client.PostAsJsonAsync($"/api/sessions/{session.Id}/doubts",
            new CreateDoubtRequest("Why is the transport layer needed?"))).Content.ReadFromJsonAsync<DoubtDto>();
        var d2 = await (await student1Client.PostAsJsonAsync($"/api/sessions/{session.Id}/doubts",
            new CreateDoubtRequest("How do routers read IP headers?"))).Content.ReadFromJsonAsync<DoubtDto>();
        var d3 = await (await student1Client.PostAsJsonAsync($"/api/sessions/{session.Id}/doubts",
            new CreateDoubtRequest("What happens during ARP broadcast?"))).Content.ReadFromJsonAsync<DoubtDto>();

        Assert.NotNull(d1);
        Assert.NotNull(d2);
        Assert.NotNull(d3);

        // Prime cache before upvotes
        var initialRanked = await student1Client.GetFromJsonAsync<List<DoubtDto>>($"/api/sessions/{session.Id}/doubts");
        Assert.Equal(3, initialRanked!.Count);
        Assert.Equal(d1.Id, initialRanked[0].Id); // all have 1 vote, oldest first

        // Give d3 two more upvotes (total 3) and d2 one more upvote (total 2)
        await student2Client.PostAsync($"/api/doubts/{d3.Id}/upvote", null);
        await adminClient.PostAsync($"/api/doubts/{d3.Id}/upvote", null);
        await student2Client.PostAsync($"/api/doubts/{d2.Id}/upvote", null);

        // Cache must have been invalidated on upvotes: order should be d3 (3), d2 (2), d1 (1)
        var reranked = await student1Client.GetFromJsonAsync<List<DoubtDto>>($"/api/sessions/{session.Id}/doubts");
        Assert.NotNull(reranked);
        Assert.Equal([d3.Id, d2.Id, d1.Id], reranked.Select(x => x.Id).ToArray());

        // Mark top doubt d3 answered -> unanswered doubts d2 (2), d1 (1) move above answered d3 (3)
        var answerResp = await teacherClient.PostAsJsonAsync($"/api/doubts/{d3.Id}/answer",
            new AnswerDoubtRequest("ARP maps IPv4 to MAC addresses on the local LAN.", true));
        Assert.Equal(HttpStatusCode.OK, answerResp.StatusCode);

        var afterAnswer = await student1Client.GetFromJsonAsync<List<DoubtDto>>($"/api/sessions/{session.Id}/doubts");
        Assert.Equal([d2.Id, d1.Id, d3.Id], afterAnswer!.Select(x => x.Id).ToArray());
    }

    [Fact]
    public async Task DuplicateDoubtLogic_DetectsSimilarQuestions_AllowsDistinctOrForced()
    {
        var teacherClient = await CreateAuthenticatedClientAsync("teacher", "teacher123");
        var student1Client = await CreateAuthenticatedClientAsync("student", "student123");
        var student2Client = await CreateAuthenticatedClientAsync("student2", "student123");

        var session = await CreateTestSessionAsync(teacherClient, "Duplicate Detection Lab", "TCP vs UDP.");

        var firstResp = await student1Client.PostAsJsonAsync($"/api/sessions/{session.Id}/doubts",
            new CreateDoubtRequest("What is the difference between TCP and UDP?"));
        Assert.Equal(HttpStatusCode.Created, firstResp.StatusCode);
        var first = (await firstResp.Content.ReadFromJsonAsync<DoubtDto>())!;

        // Paraphrased duplicate from another student -> 409 Conflict with duplicateOf
        var dupResp = await student2Client.PostAsJsonAsync($"/api/sessions/{session.Id}/doubts",
            new CreateDoubtRequest("Explain TCP vs UDP difference"));
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);
        var dupPayload = await dupResp.Content.ReadFromJsonAsync<DuplicateDoubtResponse>();
        Assert.NotNull(dupPayload);
        Assert.Equal(first.Id, dupPayload.DuplicateOf.Id);

        // Distinct question -> 201 Created
        var distinctResp = await student2Client.PostAsJsonAsync($"/api/sessions/{session.Id}/doubts",
            new CreateDoubtRequest("How does DNS recursive resolution cache TTL values?"));
        Assert.Equal(HttpStatusCode.Created, distinctResp.StatusCode);

        // ForceCreate bypasses duplicate check when user insists -> 201 Created
        var forcedResp = await student2Client.PostAsJsonAsync($"/api/sessions/{session.Id}/doubts",
            new CreateDoubtRequest("Explain TCP vs UDP difference", ForceCreate: true));
        Assert.Equal(HttpStatusCode.Created, forcedResp.StatusCode);
    }

    [Fact]
    public async Task RoleAuthorization_AndSemanticKernelRag_WorkEndToEnd()
    {
        var studentClient = await CreateAuthenticatedClientAsync("student", "student123");
        var teacherClient = await CreateAuthenticatedClientAsync("teacher", "teacher123");

        // Student cannot access Teacher/Admin dashboard
        var dashForbidden = await studentClient.GetAsync("/api/dashboard/stats");
        Assert.Equal(HttpStatusCode.Forbidden, dashForbidden.StatusCode);

        // Teacher creates session with course outline and student asks AI via Semantic Kernel RAG
        var session = await CreateTestSessionAsync(
            teacherClient,
            "RAG Verification Lab",
            "B-Tree indexes keep balanced search height O(log n) for SQLite range queries.\nWAL mode allows concurrent SQLite readers and one writer.");

        var aiResp = await studentClient.PostAsJsonAsync($"/api/sessions/{session.Id}/ask-ai",
            new AskAiRequest("How does WAL mode work in SQLite?"));
        Assert.Equal(HttpStatusCode.OK, aiResp.StatusCode);
        var aiData = await aiResp.Content.ReadFromJsonAsync<AskAiResponse>();
        Assert.NotNull(aiData);
        Assert.True(aiData.FoundInKnowledge);
        Assert.Contains("WAL mode", aiData.Answer, StringComparison.OrdinalIgnoreCase);

        // Teacher can access dashboard stats
        var dashOk = await teacherClient.GetAsync($"/api/dashboard/stats?sessionId={session.Id}");
        Assert.Equal(HttpStatusCode.OK, dashOk.StatusCode);
    }

    [Fact]
    public async Task SupabaseConnectionHelper_ParsesSupabaseUri_AndHealthReportsProvider()
    {
        var normalized = SupabaseConnectionHelper.NormalizePostgresConnectionString(
            "postgresql://postgres.abcxyz:My%23Secret@aws-0-us-east-1.pooler.supabase.com:6543/postgres");

        Assert.Contains("Host=aws-0-us-east-1.pooler.supabase.com", normalized);
        Assert.Contains("Port=6543", normalized);
        Assert.Contains("Username=postgres.abcxyz", normalized);
        Assert.Contains("Password=My#Secret", normalized);
        Assert.Contains("SSL Mode=Require", normalized);

        var client = factory.CreateClient();
        var health = await client.GetFromJsonAsync<Dictionary<string, object>>("/health");
        Assert.NotNull(health);
        Assert.Equal("Local SQLite", health["databaseProvider"]?.ToString());
        Assert.False(string.IsNullOrWhiteSpace(health["aiProvider"]?.ToString()));
    }

    [Fact]
    public void ResolveAiSettings_SelectsGroqOpenAiOrLocalFallback()
    {
        var groqConfig = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:GroqApiKey"] = "gsk_test_key_123",
                ["AI:GroqModelId"] = "openai/gpt-oss-20b"
            })
            .Build();

        var groq = SemanticRagService.ResolveAiSettings(groqConfig);
        Assert.Equal(SemanticRagService.GroqOpenAiEndpoint, groq.Endpoint);
        Assert.Equal("openai/gpt-oss-20b", groq.ModelId);
        Assert.Equal("gsk_test_key_123", groq.ApiKey);
        Assert.Contains("Groq", groq.ProviderName);

        var localConfig = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AI:Provider"] = "Local" })
            .Build();
        var local = SemanticRagService.ResolveAiSettings(localConfig);
        Assert.Null(local.ApiKey);
        Assert.Equal("Local Semantic Kernel RAG", local.ProviderName);
    }
}
