using Daedalus.Infrastructure.Extensions;
using Daedalus.Infrastructure.Services.GitHub;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ZeroAlloc.Resilience;

namespace Daedalus.Tests.Unit.Infrastructure.Services.GitHub;

/// <summary>
///     The real <c>AddGitHubApi</c> registration with <c>primary</c> in place of the network. The policies keep their
///     attempt counts, but the backoff is zero and the attempt timeout is <c>attemptTimeout</c>, so a retry or a timeout
///     takes milliseconds. Registered before <c>AddGitHubApi</c>, this policies instance wins its <c>TryAdd</c>.
/// </summary>
internal static class GitHubHost
{
    public static ServiceProvider Build(HttpMessageHandler primary, TimeSpan? attemptTimeout = null)
    {
        var perAttemptMs = (int)(attemptTimeout ?? TimeSpan.FromSeconds(15)).TotalMilliseconds;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IGitHubTokenSource>(new GitHubTokenSource(_ => "ghp_example"));
        services.AddGitHubRestApiResiliencePolicies((_, policies) =>
        {
            policies.Retry = new RetryPolicy(4, 0, false, perAttemptMs);
            var once = new RetryPolicy(1, 0, false, perAttemptMs);
            policies.CreatePullRequestAsyncRetry = once;
            policies.CreateIssueAsyncRetry = once;
            policies.CreateCommentAsyncRetry = once;
            policies.AddLabelsAsyncRetry = once;
            policies.UpdateIssueStateAsyncRetry = once;
        });
        services.AddGitHubApi(new ConfigurationBuilder().Build());
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() => primary));

        return services.BuildServiceProvider();
    }
}
