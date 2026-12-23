using System.Text;
using DoubtWall.Api.Data;
using DoubtWall.Api.Hubs;
using DoubtWall.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

var (dbProvider, dbConnectionString) = SupabaseConnectionHelper.ResolveDatabase(builder.Configuration);
builder.Services.AddDbContext<DoubtWallDbContext>(options =>
{
    if (dbProvider == SupabaseConnectionHelper.ProviderSupabase)
    {
        options.UseNpgsql(dbConnectionString);
    }
    else
    {
        options.UseSqlite(dbConnectionString);
    }
});

builder.Services.AddMemoryCache();
builder.Services.AddSignalR();
builder.Services.AddControllers();

builder.Services.AddSingleton<IAuthService, AuthService>();
builder.Services.AddSingleton<ISemanticRagService, SemanticRagService>();
builder.Services.AddSingleton<DoubtBackgroundQueue>();
builder.Services.AddSingleton<IDoubtBackgroundQueue>(sp => sp.GetRequiredService<DoubtBackgroundQueue>());
builder.Services.AddHostedService<DoubtAiWorker>();

builder.Services.AddScoped<IDoubtService, DoubtService>();
builder.Services.AddSingleton<IDoubtCacheInvalidator, CacheInvalidatorAdapter>();

var jwtSecret = builder.Configuration["Jwt:Secret"] ?? "DoubtWall-Dev-Super-Secret-Key-Change-In-Prod-2026!";
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "DoubtWall";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "DoubtWallUsers";

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret))
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DoubtWallDbContext>();
    var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();
    var rag = scope.ServiceProvider.GetRequiredService<ISemanticRagService>();
    await DbSeeder.SeedAsync(db, auth, rag);
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<DoubtHub>("/hubs/doubts");
app.MapGet("/health", (IConfiguration config) => Results.Ok(new
{
    status = "healthy",
    databaseProvider = dbProvider,
    aiProvider = SemanticRagService.ResolveAiSettings(config).ProviderName,
    timeUtc = DateTime.UtcNow
}));
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program { }

file sealed class CacheInvalidatorAdapter(Microsoft.Extensions.Caching.Memory.IMemoryCache cache) : IDoubtCacheInvalidator
{
    public void InvalidateSession(int sessionId) => cache.Remove($"session:{sessionId}:ranked_doubts");
}
