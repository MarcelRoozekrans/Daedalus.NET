using Microsoft.Extensions.Configuration;

namespace Daedalus.Infrastructure.Persistence;

/// <summary>
///     Centralized database configuration settings.
/// </summary>
public static class DatabaseSettings
{
    /// <summary>
    ///     Default database host.
    /// </summary>
    public const string DefaultHost = "localhost";

    /// <summary>
    ///     Default database port.
    /// </summary>
    public const int DefaultPort = 5432;

    /// <summary>
    ///     Default database name.
    /// </summary>
    public const string DefaultDatabase = "daedalus";

    /// <summary>
    ///     Default database username.
    /// </summary>
    public const string DefaultUsername = "postgres";

    /// <summary>
    ///     Configuration key of the database password, read when no connection string is configured. There is no
    ///     built-in default: set it in user-secrets or an environment variable (<c>Database__Password</c>).
    /// </summary>
    public const string PasswordSettingKey = "Database:Password";

    /// <summary>
    ///     Build a connection string from individual components.
    /// </summary>
    public static string BuildConnectionString(
        string password,
        string host = DefaultHost,
        int port = DefaultPort,
        string database = DefaultDatabase,
        string username = DefaultUsername,
        bool includeErrorDetail = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        return $"Host={host};Port={port};Database={database};Username={username};Password={password}" +
               (includeErrorDetail ? ";Include Error Detail=true" : "");
    }

    /// <summary>
    ///     Resolve the connection string named <paramref name="connectionStringKey"/>; when none is configured, build
    ///     one with the local defaults from the <see cref="PasswordSettingKey"/> setting. Throws when neither exists:
    ///     the repository ships no database password.
    /// </summary>
    public static string ResolveConnectionString(IConfiguration configuration, string connectionStringKey)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var configured = configuration.GetConnectionString(connectionStringKey);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var password = configuration[PasswordSettingKey];
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException(
                $"No database connection string: set ConnectionStrings:{connectionStringKey} or {PasswordSettingKey} " +
                "(environment variable Database__Password, or dotnet user-secrets). There is no built-in password.");
        }

        return BuildConnectionString(password);
    }
}
