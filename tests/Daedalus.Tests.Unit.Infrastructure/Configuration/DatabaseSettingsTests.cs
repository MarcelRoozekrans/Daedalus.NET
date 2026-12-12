using Daedalus.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;

namespace Daedalus.Tests.Unit.Infrastructure.Configuration;

/// <summary>
///     The repository ships no database password: it comes from the connection string or the
///     <see cref="DatabaseSettings.PasswordSettingKey"/> setting, and a host without either fails at start.
/// </summary>
public sealed class DatabaseSettingsTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    /// <summary>Red: fall back to a built-in password; no exception is thrown.</summary>
    [Fact]
    public void Nothing_configured_throws_and_names_both_settings()
    {
        var act = () => DatabaseSettings.ResolveConnectionString(Config(), "daedalus");

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*ConnectionStrings:daedalus*Database:Password*");
    }

    /// <summary>Red: ignore the configured connection string.</summary>
    [Fact]
    public void A_configured_connection_string_wins()
    {
        var configured = $"Host=db;Database=x;Username=u;{nameof(Guid)}={Guid.NewGuid():N}";

        var result = DatabaseSettings.ResolveConnectionString(
            Config(("ConnectionStrings:daedalus", configured), (DatabaseSettings.PasswordSettingKey, "other")), "daedalus");

        result.Should().Be(configured);
    }

    /// <summary>Red: ignore the password setting.</summary>
    [Fact]
    public void The_password_setting_builds_a_local_connection_string()
    {
        var secret = Guid.NewGuid().ToString("N");

        var result = DatabaseSettings.ResolveConnectionString(
            Config((DatabaseSettings.PasswordSettingKey, secret)), "daedalus");

        result.Should().Contain("Host=localhost").And.Contain($"={secret}");
    }
}
