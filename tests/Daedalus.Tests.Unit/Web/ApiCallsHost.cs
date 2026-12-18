using Daedalus.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using ZeroAlloc.Resilience;

namespace Daedalus.Tests.Unit.Web;

/// <summary>
///     The production <see cref="IApiCalls"/> proxy, as <c>Program.cs</c> registers it, with the reads' backoff at zero
///     so a retry takes milliseconds. Attempt counts and the timeouts stay as declared unless a test passes its own.
/// </summary>
internal static class ApiCallsHost
{
    public static IApiCalls Resilient(int writeTimeoutMs = 10_000, int readAttemptMs = 10_000)
    {
        var services = new ServiceCollection();
        services.AddApiCallsResilience<ApiCalls>((_, policies) =>
        {
            policies.ReadAsyncRetry = new RetryPolicy(IApiCalls.ReadAttempts, 0, false, readAttemptMs);
            policies.WriteAsyncTimeout = new TimeoutPolicy(writeTimeoutMs);
        });

        return services.BuildServiceProvider().GetRequiredService<IApiCalls>();
    }
}
