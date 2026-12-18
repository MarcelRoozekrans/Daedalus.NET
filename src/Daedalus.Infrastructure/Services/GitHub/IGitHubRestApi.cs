using ZeroAlloc.Resilience;
using ZeroAlloc.Rest.Attributes;
using ZeroAlloc.Results;

namespace Daedalus.Infrastructure.Services.GitHub;

/// <summary>The headers every GitHub request carries whatever the caller; the token and User-Agent come per call.</summary>
internal static class GitHubRestHeaders
{
    public const string Accept = "application/vnd.github+json";

    public const string ApiVersion = "2022-11-28";
}

/// <summary>
///     GitHub's REST surface as Daedalus uses it, one method per endpoint. ZeroAlloc.Rest generates
///     <c>GitHubRestApiClient</c>; only <see cref="GitHubApi"/> uses it. Routes are relative and have no leading slash, so
///     the <see cref="System.Net.Http.HttpClient.BaseAddress"/> path of a GitHub Enterprise server is kept. An error body
///     is read up to 2 KiB, for <see cref="GitHubError.GitHubSaid"/> and to recognise a secondary rate limit only; it never
///     reaches <see cref="GitHubError.Message"/>.
///     <para>
///         ZeroAlloc.Resilience wraps the client in a proxy, so each attempt is one HTTP request through the named
///         client's handlers. A read gets four attempts, transient failures only (<see cref="IsTransient"/>); a write gets
///         one, since GitHub has no idempotency keys and a write sent again after a timeout or a 5xx can land twice.
///     </para>
/// </summary>
[ZeroAllocRestClient(MaxErrorBodyBytes = 2048)]
[ErrorMapper(typeof(GitHubErrorMapper))]
[Retry(MaxAttempts = 4, BackoffMs = 2_000, Jitter = true, PerAttemptTimeoutMs = 15_000, RetryWhen = nameof(IsTransient),
    RetryOnException = nameof(IsTransientException))]
[Timeout(Ms = 60_000)]
internal interface IGitHubRestApi
{
    /// <summary>
    ///     What a read retries: a 5xx, a request that never got an answer, and a timeout, which includes a 408. Never a
    ///     429 (spec amendment A1): waiting out Retry-After would hold the call for up to the total timeout, so the caller
    ///     gets <see cref="GitHubError.RetryAt"/> instead.
    /// </summary>
    static bool IsTransient(GitHubError error) =>
        error.Kind is GitHubErrorKind.Server or GitHubErrorKind.Transport or GitHubErrorKind.Timeout;

    /// <summary>
    ///     What a read retries of what the generated client throws: an attempt its per-attempt timeout cancelled, which
    ///     the client rethrows as it would the caller's own cancellation, and a failed request. Anything else is a bug and
    ///     reaches the caller unchanged; on a write it is also why the single attempt names this method, since an attempt
    ///     that throws without it is wrapped in a <see cref="ResilienceException"/>.
    /// </summary>
    static bool IsTransientException(Exception exception) =>
        exception is OperationCanceledException or HttpRequestException;

    [Get("repos/{owner}/{repo}")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<GitHubRepositoryDto, GitHubError>> GetRepositoryAsync(
        string owner, string repo,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Get("repos/{owner}/{repo}/commits")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<IReadOnlyList<GitHubCommitDto>, GitHubError>> ListCommitsAsync(
        string owner, string repo, [Query] string sha, [Query] string since, [Query(Name = "per_page")] int perPage,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    /// <summary>One listing for three queries: the digest's merged and open reads and the open-by-head lookup. A null value is left out.</summary>
    [Get("repos/{owner}/{repo}/pulls")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<IReadOnlyList<GitHubPullRequestDto>, GitHubError>> ListPullRequestsAsync(
        string owner, string repo, [Query] string state, [Query] string? head, [Query] string? sort, [Query] string? direction,
        [Query(Name = "per_page")] int? perPage,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Get("repos/{owner}/{repo}/pulls/{number}")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<GitHubPullRequestDto, GitHubError>> GetPullRequestAsync(
        string owner, string repo, int number,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Retry(MaxAttempts = 1, PerAttemptTimeoutMs = 15_000, RetryOnException = nameof(IsTransientException))]
    [Post("repos/{owner}/{repo}/pulls")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<GitHubPullRequestDto, GitHubError>> CreatePullRequestAsync(
        string owner, string repo, [Body] GitHubCreatePullRequestBody body,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Get("repos/{owner}/{repo}/issues/{number}")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<GitHubIssueDto, GitHubError>> GetIssueAsync(
        string owner, string repo, int number,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    /// <summary>The digest's issue read leaves <paramref name="page"/> null; the marker scan pages through.</summary>
    [Get("repos/{owner}/{repo}/issues")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<IReadOnlyList<GitHubIssueDto>, GitHubError>> ListIssuesAsync(
        string owner, string repo, [Query] string since, [Query] string state, [Query(Name = "per_page")] int perPage, [Query] int? page,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Retry(MaxAttempts = 1, PerAttemptTimeoutMs = 15_000, RetryOnException = nameof(IsTransientException))]
    [Post("repos/{owner}/{repo}/issues")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<GitHubIssueDto, GitHubError>> CreateIssueAsync(
        string owner, string repo, [Body] GitHubCreateIssueBody body,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Retry(MaxAttempts = 1, PerAttemptTimeoutMs = 15_000, RetryOnException = nameof(IsTransientException))]
    [Post("repos/{owner}/{repo}/issues/{number}/comments")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<UnitResult<GitHubError>> CreateCommentAsync(
        string owner, string repo, int number, [Body] GitHubCommentBody body,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Get("repos/{owner}/{repo}/issues/{number}/comments")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<IReadOnlyList<GitHubCommentDto>, GitHubError>> ListCommentsAsync(
        string owner, string repo, int number, [Query] string since, [Query(Name = "per_page")] int perPage, [Query] int page,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Retry(MaxAttempts = 1, PerAttemptTimeoutMs = 15_000, RetryOnException = nameof(IsTransientException))]
    [Post("repos/{owner}/{repo}/issues/{number}/labels")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<UnitResult<GitHubError>> AddLabelsAsync(
        string owner, string repo, int number, [Body] GitHubLabelsBody body,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Retry(MaxAttempts = 1, PerAttemptTimeoutMs = 15_000, RetryOnException = nameof(IsTransientException))]
    [Patch("repos/{owner}/{repo}/issues/{number}")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<UnitResult<GitHubError>> UpdateIssueStateAsync(
        string owner, string repo, int number, [Body] GitHubIssueStateBody body,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Get("search/issues")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<GitHubSearchResultDto, GitHubError>> SearchIssuesAsync(
        [Query] string q, [Query(Name = "per_page")] int perPage,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Get("repos/{owner}/{repo}/actions/runs")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<GitHubWorkflowRunsDto, GitHubError>> ListWorkflowRunsAsync(
        string owner, string repo, [Query] string status, [Query(Name = "per_page")] int perPage,
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);

    [Get("user")]
    [Header("Accept", Value = GitHubRestHeaders.Accept)]
    [Header("X-GitHub-Api-Version", Value = GitHubRestHeaders.ApiVersion)]
    Task<Result<GitHubUserDto, GitHubError>> GetAuthenticatedUserAsync(
        [Header("Authorization")] string authorization, [Header("User-Agent")] string userAgent, CancellationToken ct);
}
