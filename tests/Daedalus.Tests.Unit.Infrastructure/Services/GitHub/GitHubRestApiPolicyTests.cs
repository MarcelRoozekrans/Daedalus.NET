using System.Reflection;
using Daedalus.Infrastructure.Services.GitHub;
using ZeroAlloc.Resilience;
using ZeroAlloc.Rest.Attributes;

namespace Daedalus.Tests.Unit.Infrastructure.Services.GitHub;

/// <summary>
///     Phase 3.8, ADR-274: the GitHub pipeline is declared on <see cref="IGitHubRestApi"/>. The behaviour tests in
///     <see cref="GitHubRetryTests"/> run with zero backoff, so the production schedule is pinned here.
/// </summary>
public sealed class GitHubRestApiPolicyTests
{
    /// <summary>
    ///     A write sent twice can land twice: GitHub has no idempotency keys. Any method that is not a GET counts as a
    ///     write, so a new POST, PATCH, PUT or DELETE that forgets its override fails here instead of inheriting the reads'
    ///     four attempts.
    ///     Red: drop the method-level <c>[Retry]</c> from <c>CreateCommentAsync</c>; it has no attribute.
    /// </summary>
    [Fact]
    public void Every_write_method_has_a_single_attempt()
    {
        var writes = typeof(IGitHubRestApi).GetMethods()
            .Where(m => !m.IsStatic && !Attribute.IsDefined(m, typeof(GetAttribute)))
            .ToList();

        writes.Should().NotBeEmpty();
        foreach (var write in writes)
        {
            var retry = write.GetCustomAttribute<RetryAttribute>();
            retry.Should().NotBeNull(because: $"{write.Name} is a write");
            retry!.MaxAttempts.Should().Be(1, because: $"{write.Name} is a write");
            retry.PerAttemptTimeoutMs.Should().Be(15_000);
            retry.RetryOnException.Should().Be("IsTransientException", because: "an unexpected exception must reach the caller unwrapped");
        }
    }

    /// <summary>Red: change any value of the interface-level attributes.</summary>
    [Fact]
    public void Reads_use_the_standard_schedule()
    {
        var retry = typeof(IGitHubRestApi).GetCustomAttribute<RetryAttribute>();
        var timeout = typeof(IGitHubRestApi).GetCustomAttribute<TimeoutAttribute>();

        retry.Should().NotBeNull();
        retry!.MaxAttempts.Should().Be(4);
        retry.BackoffMs.Should().Be(2_000);
        retry.Jitter.Should().BeTrue();
        retry.PerAttemptTimeoutMs.Should().Be(15_000);
        retry.RetryWhen.Should().Be("IsTransient");
        retry.RetryOnException.Should().Be("IsTransientException");
        timeout.Should().NotBeNull();
        timeout!.Ms.Should().Be(60_000);
    }

    /// <summary>
    ///     Spec amendment A1: a 429 is never retried. Everything GitHub refused on its merits fails at once.
    ///     Red: add <c>RateLimited</c> to <c>IsTransient</c>.
    /// </summary>
    [Theory]
    [InlineData(GitHubErrorKind.Server, true)]
    [InlineData(GitHubErrorKind.Transport, true)]
    [InlineData(GitHubErrorKind.Timeout, true)]
    [InlineData(GitHubErrorKind.RateLimited, false)]
    [InlineData(GitHubErrorKind.NotFound, false)]
    [InlineData(GitHubErrorKind.Unauthorized, false)]
    [InlineData(GitHubErrorKind.Forbidden, false)]
    [InlineData(GitHubErrorKind.Validation, false)]
    [InlineData(GitHubErrorKind.Conflict, false)]
    [InlineData(GitHubErrorKind.Unreadable, false)]
    public void Only_server_transport_and_timeout_are_transient(GitHubErrorKind kind, bool expected) =>
        IGitHubRestApi.IsTransient(new GitHubError(kind, null, null, "message")).Should().Be(expected);

    /// <summary>
    ///     ZeroAlloc.Rest returns an HTTP failure as a Result; what it throws is an attempt cancelled by its timeout, or a
    ///     bug. Only the first is retried, as the standard pipeline retried only timeouts and request failures.
    ///     Red: return true for every exception; the InvalidOperationException row fails.
    /// </summary>
    [Fact]
    public void Only_a_timed_out_or_failed_request_is_a_transient_exception()
    {
        IGitHubRestApi.IsTransientException(new TaskCanceledException()).Should().BeTrue();
        IGitHubRestApi.IsTransientException(new HttpRequestException()).Should().BeTrue();
        IGitHubRestApi.IsTransientException(new InvalidOperationException()).Should().BeFalse();
    }
}
