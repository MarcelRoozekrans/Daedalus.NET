using System.Net;
using Daedalus.Application.DTOs;
using Daedalus.Web.Services;

namespace Daedalus.Tests.Unit.Web;

/// <summary>
///     Phase 3.8: the <see cref="IApiCalls"/> proxy's timeouts surface as a <see cref="TaskCanceledException"/> the
///     caller did not ask for. Every client turns that into a timeout failure, a write with the hint that it may still
///     have been applied, and keeps the caller's own cancellation apart. Polly's TimeoutRejectedException used to be
///     caught as a rejection; without these branches a timeout read as "Request was cancelled" or escaped.
/// </summary>
public sealed class ApiTimeoutTests
{
    private static readonly Uri Local = new("http://localhost");

    /// <summary>Red: drop the timeout catch from <c>AgentApiClient.CreateSessionAsync</c>; the call throws.</summary>
    [Fact]
    public async Task An_agent_write_that_times_out_says_so_and_that_it_may_have_landed()
    {
        var result = await new AgentApiClient(Silent(), ApiCallsHost.Resilient(writeTimeoutMs: 100))
            .CreateSessionAsync("agent").WaitAsync(TimeSpan.FromSeconds(30));

        result.Error.Should().Be(ApiTimeout.Write);
    }

    /// <summary>Red: drop the timeout catch from <c>AgentApiClient.GetAsync</c>; the call throws.</summary>
    [Fact]
    public async Task An_agent_read_that_times_out_on_every_attempt_says_so()
    {
        var result = await new AgentApiClient(Silent(), ApiCallsHost.Resilient(readAttemptMs: 50))
            .ListSessionsAsync().WaitAsync(TimeSpan.FromSeconds(30));

        result.Error.Should().Be(ApiTimeout.Read);
    }

    /// <summary>Red: map every OperationCanceledException in <c>ApiClient.SendAsync&lt;T&gt;</c> to Cancelled; the text is Cancelled.</summary>
    [Fact]
    public async Task A_manufacture_that_times_out_is_not_called_cancelled()
    {
        var result = await new ApiClient(Silent(), ApiCallsHost.Resilient(writeTimeoutMs: 100))
            .ManufactureTaskAsync(Guid.NewGuid()).WaitAsync(TimeSpan.FromSeconds(30));

        result.Error.Should().Be(ApiTimeout.Write);
    }

    /// <summary>Red: map every OperationCanceledException in <c>ApiClient.GetAsync</c> to Cancelled; the text is Cancelled.</summary>
    [Fact]
    public async Task A_read_that_times_out_is_not_called_cancelled()
    {
        var result = await new ApiClient(Silent(), ApiCallsHost.Resilient(readAttemptMs: 50))
            .GetTasksAsync().WaitAsync(TimeSpan.FromSeconds(30));

        result.Error.Should().Be(ApiTimeout.Read);
    }

    /// <summary>Red: drop the caller-token filter from the Cancelled branch; a cancelled read reads as a timeout.</summary>
    [Fact]
    public async Task A_read_the_caller_cancelled_is_still_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var result = await new ApiClient(Silent(), ApiCallsHost.Resilient()).GetTasksAsync(ct: cancelled.Token);

        result.Error.Should().Be(ApiClient.Cancelled);
    }

    /// <summary>Red: drop the timeout branch from <c>ProjectApiClient.CreateProjectAsync</c>; the text is "A task was canceled.".</summary>
    [Fact]
    public async Task A_project_create_that_times_out_says_so_and_that_it_may_have_landed()
    {
        var result = await new ProjectApiClient(Silent(), ApiCallsHost.Resilient(writeTimeoutMs: 100))
            .CreateProjectAsync(new CreateProjectDto("p", "d", "1.0")).WaitAsync(TimeSpan.FromSeconds(30));

        result.Error.Should().Be($"Error creating project: {ApiTimeout.WriteSentence}");
    }

    /// <summary>An API that never answers until the token is cancelled.</summary>
    private static HttpClient Silent() => new(new NeverAnswers()) { BaseAddress = Local };

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
