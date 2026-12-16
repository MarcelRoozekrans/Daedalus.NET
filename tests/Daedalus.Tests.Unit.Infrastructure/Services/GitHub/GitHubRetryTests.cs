using System.Net;
using Daedalus.Infrastructure.Services.GitHub;
using Microsoft.Extensions.DependencyInjection;

namespace Daedalus.Tests.Unit.Infrastructure.Services.GitHub;

/// <summary>
///     Phase 2.11, decision D3 and defect 1: a write goes out exactly once through the real pipeline, on a 5xx and on a
///     timeout alike, while a read still retries, except a 429 (amendment A1). GitHub has no idempotency keys, so a
///     retried write can land twice. <c>AddGitHubApi</c> registers <c>TimeProvider.System</c>, so RetryAt is checked
///     against the real clock with a tolerance.
/// </summary>
public sealed class GitHubRetryTests
{
    private static readonly RepoRef Repo = RepoRef.Parse("owner/repo").Value;

    public static TheoryData<string> Writes => new() { "comment", "label", "close", "create-issue", "create-pull-request" };

    /// <summary>
    ///     Red: drop the method-level <c>[Retry(MaxAttempts = 1)]</c> from a write in <c>IGitHubRestApi</c>; its generated policy slot goes, so <c>GitHubHost</c> no longer compiles, and with that line removed the write is sent 4 times.
    ///     Red: map 503 to Validation in <c>GitHubErrorMapper</c>; the kind assertion fails.
    /// </summary>
    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_write_is_sent_once_when_GitHub_answers_503(string write)
    {
        var primary = RecordingHandler.Answering(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await using var host = GitHubHost.Build(primary);

        var error = await WriteAsync(host.GetRequiredService<GitHubApi>(), write);

        error.Kind.Should().Be(GitHubErrorKind.Server);
        primary.Count.Should().Be(1);
    }

    /// <summary>
    ///     Red: drop the method-level <c>[Retry(MaxAttempts = 1)]</c> from a write in <c>IGitHubRestApi</c>; its generated policy slot goes, so <c>GitHubHost</c> no longer compiles, and with that line removed the write is sent 4 times.
    ///     Red: map <c>HttpErrorKind.Timeout</c> to <c>NotSent</c> in <c>GitHubErrorMapper</c>; the kind is Transport.
    /// </summary>
    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_write_is_sent_once_when_the_attempt_times_out(string write)
    {
        var primary = new RecordingHandler((_, ct) => NeverAnswerAsync(ct));
        await using var host = GitHubHost.Build(primary, TimeSpan.FromMilliseconds(200));

        var error = await WriteAsync(host.GetRequiredService<GitHubApi>(), write);

        error.Kind.Should().Be(GitHubErrorKind.Timeout);
        primary.Count.Should().Be(1);
    }

    /// <summary>
    ///     Red: drop <c>RetryWhen</c> from <c>IGitHubRestApi</c>'s <c>[Retry]</c>; a failed Result is not retried and the read is sent once.
    ///     Red: map 503 to Validation in the mapper; the kind assertion fails.
    /// </summary>
    [Fact]
    public async Task A_read_is_still_retried_when_GitHub_answers_503()
    {
        var primary = RecordingHandler.Answering(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await using var host = GitHubHost.Build(primary);

        var read = await host.GetRequiredService<GitHubApi>().GetIssueAsync(Repo, 7);

        read.Error.Kind.Should().Be(GitHubErrorKind.Server);
        primary.Count.Should().Be(4);
    }

    /// <summary>
    ///     Red: drop <c>RetryWhen</c> from <c>IGitHubRestApi</c>'s <c>[Retry]</c>; a failed Result is not retried and the read is sent once.
    ///     Red: drop <c>Timeout</c> from <c>IGitHubRestApi.IsTransient</c>; the read is sent once.
    /// </summary>
    [Fact]
    public async Task A_read_is_still_retried_after_a_timeout()
    {
        var primary = new RecordingHandler((_, ct) => NeverAnswerAsync(ct));
        await using var host = GitHubHost.Build(primary, TimeSpan.FromMilliseconds(200));

        var read = await host.GetRequiredService<GitHubApi>().GetIssueAsync(Repo, 7);

        read.Error.Kind.Should().Be(GitHubErrorKind.Timeout);
        primary.Count.Should().Be(4);
    }

    /// <summary>
    ///     Spec amendment A1, ruling P28: a read refused with 429 is sent once and says when to retry, rather than waiting
    ///     out Retry-After until the total timeout turns it into a Timeout.
    ///     Red: add <c>RateLimited</c> to <c>IGitHubRestApi.IsTransient</c>; the read is sent 4 times.
    ///     Red: map 429 to Validation in the mapper; the kind assertion fails.
    ///     Red: drop <c>Retry-After</c> from the mapper's RetryAt; RetryAt falls back to now plus 60 seconds.
    /// </summary>
    [Fact]
    public async Task A_rate_limited_read_is_not_retried_and_says_when()
    {
        var primary = RecordingHandler.Answering(_ =>
        {
            var refused = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            refused.Headers.TryAddWithoutValidation("Retry-After", "1");
            return refused;
        });
        await using var host = GitHubHost.Build(primary);

        var read = await host.GetRequiredService<GitHubApi>().GetIssueAsync(Repo, 7);

        primary.Count.Should().Be(1);
        read.Error.Kind.Should().Be(GitHubErrorKind.RateLimited);
        read.Error.RetryAt.Should().BeCloseTo(DateTimeOffset.UtcNow.AddSeconds(1), TimeSpan.FromSeconds(5));
    }

    /// <summary>
    ///     Phase 3.8: the retry now wraps the whole handler chain, conditional cache included, once per attempt. A retried
    ///     read must still be conditional, and its 304 must still be answered from the cache.
    ///     Red: let the cache handler drop a stored entry when an attempt answers 5xx; the third request carries no
    ///     <c>If-None-Match</c>.
    /// </summary>
    [Fact]
    public async Task A_retried_read_keeps_its_etag()
    {
        const string issueJson = """{"number":7,"title":"A bug","state":"open","body":"text","html_url":"https://github.com/owner/repo/issues/7","labels":[]}""";
        var calls = 0;
        var primary = RecordingHandler.Answering(_ => ++calls switch
        {
            1 => Ok(issueJson, "W/\"v1\""),
            2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => new HttpResponseMessage(HttpStatusCode.NotModified),
        });
        await using var host = GitHubHost.Build(primary);

        var first = await host.GetRequiredService<GitHubApi>().GetIssueAsync(Repo, 7);
        var retried = await host.GetRequiredService<GitHubApi>().GetIssueAsync(Repo, 7);

        primary.Count.Should().Be(3);
        primary.Sent[1].Headers["If-None-Match"].Should().Be("W/\"v1\"");
        primary.Sent[2].Headers["If-None-Match"].Should().Be("W/\"v1\"");
        retried.IsSuccess.Should().BeTrue();
        retried.Value.Should().BeEquivalentTo(first.Value);
    }

    private static HttpResponseMessage Ok(string json, string etag)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        response.Headers.TryAddWithoutValidation("ETag", etag);
        return response;
    }

    private static async Task<GitHubError> WriteAsync(GitHubApi api, string write) => write switch
    {
        "comment" => (await api.CommentAsync(Repo, 7, "a note")).Error,
        "label" => (await api.AddLabelAsync(Repo, 7, "stale")).Error,
        "close" => (await api.CloseIssueAsync(Repo, 7)).Error,
        "create-issue" => (await api.CreateIssueAsync(Repo, "A title", "A body")).Error,
        "create-pull-request" => (await api.CreatePullRequestAsync(Repo, "feature", "main", "a title", "a description")).Error,
        _ => throw new ArgumentOutOfRangeException(nameof(write), write, "not a write of this test"),
    };

    /// <summary>A GitHub that never answers: the attempt timeout cancels <paramref name="ct"/>.</summary>
    private static async Task<HttpResponseMessage> NeverAnswerAsync(CancellationToken ct)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        return new HttpResponseMessage(HttpStatusCode.OK);
    }
}
