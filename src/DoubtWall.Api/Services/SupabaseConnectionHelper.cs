using Npgsql;

namespace DoubtWall.Api.Services;

public static class SupabaseConnectionHelper
{
    public const string ProviderSqlite = "Local SQLite";
    public const string ProviderSupabase = "Supabase PostgreSQL";

    public static (string Provider, string ConnectionString) ResolveDatabase(IConfiguration configuration)
    {
        var explicitProvider = configuration["Database:Provider"];
        var sqliteConn = configuration.GetConnectionString("DefaultConnection") ?? "Data Source=doubwall.db";
        var supabaseRaw = configuration.GetConnectionString("Supabase")
                          ?? Environment.GetEnvironmentVariable("SUPABASE_DB_URL");

        var useSupabase = !string.IsNullOrWhiteSpace(supabaseRaw)
                          && !string.Equals(explicitProvider, "Sqlite", StringComparison.OrdinalIgnoreCase);

        if (useSupabase)
        {
            return (ProviderSupabase, NormalizePostgresConnectionString(supabaseRaw!));
        }

        return (ProviderSqlite, sqliteConn);
    }

    /// <summary>
    /// Accepts either a Supabase URI (postgresql://user:pass@host:port/db)
    /// or a standard Npgsql key=value connection string and normalizes SSL/pooling settings.
    /// </summary>
    public static string NormalizePostgresConnectionString(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(trimmed);
            var userInfo = uri.UserInfo.Split(':', 2);
            var username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : "postgres";
            var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty;
            var database = uri.AbsolutePath.TrimStart('/');
            if (string.IsNullOrWhiteSpace(database))
            {
                database = "postgres";
            }

            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5432,
                Database = database,
                Username = username,
                Password = password,
                SslMode = SslMode.Require,
                Pooling = true
            };

            return builder.ConnectionString;
        }

        var npgsqlBuilder = new NpgsqlConnectionStringBuilder(trimmed);
        if (npgsqlBuilder.SslMode == SslMode.Disable &&
            npgsqlBuilder.Host is not null &&
            npgsqlBuilder.Host.Contains("supabase", StringComparison.OrdinalIgnoreCase))
        {
            npgsqlBuilder.SslMode = SslMode.Require;
        }

        return npgsqlBuilder.ConnectionString;
    }
}
