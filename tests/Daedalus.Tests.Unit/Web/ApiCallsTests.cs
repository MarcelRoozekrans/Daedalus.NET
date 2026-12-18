using System.Net;
using System.Reflection;
using System.Text;
using Daedalus.Application.DTOs;
using Daedalus.Application.DTOs.Agents;
using Daedalus.Web.Services;
using NSubstitute;
using ZeroAlloc.Resilience;

namespace Daedalus.Tests.Unit.Web;

/// <summary>
///     Phase 3.8, ADR-274: the console's API calls go through <see cref="IApiCalls"/>. In production a read retries a
///     transient failure up to four times; a write goes out once, since a POST, PUT or DELETE sent twice can apply twice.
/// </summary>
public sealed class ApiCallsTests
{
    private static readonly Uri Local = new("http://localhost");

    /// <summary>Red: drop <c>[Retry]</c> from <c>IApiCalls.ReadAsync</c>; the read is sent once and fails.</summary>
    [Fact]
    public async Task A_read_is_retried_on_503_and_succeeds()
    {
        var handler = new Counting(n => n < 3 ? Status(HttpStatusCode.ServiceUnavailable) : Json("[]"));

        var listing = await Repositories(handler, ApiCallsHost.Resilient()).GetAllAsync(CancellationToken.None);

        listing.IsSuccess.Should().BeTrue();
        handler.Count.Should().Be(3);
    }

    /// <summary>
    ///     When the reads run out on a transient status, the caller gets the last answer, so the user sees the server's own
    ///     reason as before, not "all retries failed".
    ///     Red: throw on the last attempt too in <c>ApiCalls.ReadAsync</c>; the error is the retry exhaustion's text.
    /// </summary>
    [Fact]
    public async Task A_read_that_stays_503_shows_the_servers_reason()
    {
        var once = await Repositories(new Counting(_ => Problem()), new ApiCalls()).GetAllAsync(CancellationToken.None);
        var handler = new Counting(_ => Problem());

        var listing = await Repositories(handler, ApiCallsHost.Resilient()).GetAllAsync(CancellationToken.None);

        handler.Count.Should().Be(IApiCalls.ReadAttempts);
        listing.Error.Should().Be(once.Error);
    }

    /// <summary>
    ///     A request that never reached the server is retried, and when it keeps failing the text is the one a single
    ///     failure gives.
    ///     Red: drop the unwrapping from <c>ApiCallsExtensions.ReadAsync</c>; the error names the retry policy.
    /// </summary>
    [Fact]
    public async Task A_read_that_cannot_connect_is_retried_and_keeps_its_text()
    {
        var once = await Repositories(new Counting(_ => throw new HttpRequestException("zqx-unreachable")), new ApiCalls())
            .GetAllAsync(CancellationToken.None);
        var handler = new Counting(_ => throw new HttpRequestException("zqx-unreachable"));

        var listing = await Repositories(handler, ApiCallsHost.Resilient()).GetAllAsync(CancellationToken.None);

        handler.Count.Should().Be(IApiCalls.ReadAttempts);
        listing.Error.Should().Be(once.Error);
    }

    /// <summary>Red: add 404 to the transient statuses in <c>ApiCalls</c>; the read is sent four times.</summary>
    [Fact]
    public async Task A_read_is_not_retried_on_404()
    {
        var handler = new Counting(_ => Status(HttpStatusCode.NotFound));

        await Repositories(handler, ApiCallsHost.Resilient()).GetAllAsync(CancellationToken.None);

        handler.Count.Should().Be(1);
    }

    /// <summary>Red: route <c>RepositoriesApiClient.CreateAsync</c> through <c>ReadAsync</c>; the create is sent four times.</summary>
    [Fact]
    public async Task A_write_is_sent_once_on_503()
    {
        var handler = new Counting(_ => Status(HttpStatusCode.ServiceUnavailable));

        var created = await Repositories(handler, ApiCallsHost.Resilient()).CreateAsync(new());

        created.IsFailure.Should().BeTrue();
        handler.Count.Should().Be(1);
    }

    /// <summary>
    ///     A write that outlives its timeout is a failure, not an exception that reaches Blazor's error UI.
    ///     Red: drop <c>[Timeout]</c> from <c>IApiCalls.WriteAsync</c>; the call waits for the test's own deadline.
    /// </summary>
    [Fact]
    public async Task A_write_that_times_out_is_a_failure_not_an_exception()
    {
        var handler = new Counting(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Status(HttpStatusCode.OK);
        });

        var created = await Repositories(handler, ApiCallsHost.Resilient(writeTimeoutMs: 100))
            .CreateAsync(new()).WaitAsync(TimeSpan.FromSeconds(30));

        created.IsFailure.Should().BeTrue();
        handler.Count.Should().Be(1);
    }

    /// <summary>
    ///     A streamed turn can run for minutes after its headers arrive, so no proxy timeout may govern it; it is a write,
    ///     so it was never retried either.
    ///     Red: send the turn through <c>calls.WriteAsync</c>; the substitute receives a call.
    /// </summary>
    [Fact]
    public async Task Streaming_a_turn_does_not_go_through_api_calls()
    {
        var calls = Substitute.For<IApiCalls>();
        var http = new HttpClient(new Counting(_ => Status(HttpStatusCode.InternalServerError))) { BaseAddress = Local };

        var events = new List<AgentEventDto>();
        await foreach (var streamed in new AgentApiClient(http, calls).StreamTurnAsync("s-1", "hello"))
        {
            events.Add(streamed);
        }

        events.Should().ContainSingle("the 500 becomes one error event");

        calls.ReceivedCalls().Should().BeEmpty();
    }

    /// <summary>Red: change any value of the attributes.</summary>
    [Fact]
    public void The_schedule_is_the_one_production_had()
    {
        var read = typeof(IApiCalls).GetMethod(nameof(IApiCalls.ReadAsync))!.GetCustomAttribute<RetryAttribute>()!;
        var write = typeof(IApiCalls).GetMethod(nameof(IApiCalls.WriteAsync))!;

        read.MaxAttempts.Should().Be(4);
        read.BackoffMs.Should().Be(2_000);
        read.Jitter.Should().BeTrue();
        read.PerAttemptTimeoutMs.Should().Be(10_000);
        typeof(IApiCalls).GetCustomAttribute<TimeoutAttribute>()!.Ms.Should().Be(60_000);
        write.GetCustomAttribute<TimeoutAttribute>()!.Ms.Should().Be(10_000);
        Attribute.IsDefined(write, typeof(RetryAttribute)).Should().BeFalse();
    }

    /// <summary>
    ///     A write that waits for a model's answer gets 100 s, HttpClient's own limit, instead of the 10 s of an ordinary
    ///     write (#340), and is still sent once.
    ///     Red: drop <c>[Timeout(Ms = 100_000)]</c> from <c>AskModelAsync</c>; it inherits the 60 s total.
    /// </summary>
    [Fact]
    public void A_write_that_waits_for_a_model_gets_100_seconds_and_one_attempt()
    {
        var ask = typeof(IApiCalls).GetMethod(nameof(IApiCalls.AskModelAsync))!;

        ask.GetCustomAttribute<TimeoutAttribute>()!.Ms.Should().Be(100_000);
        Attribute.IsDefined(ask, typeof(RetryAttribute)).Should().BeFalse();
    }

    /// <summary>
    ///     The calls whose endpoint invokes the model go through <c>AskModelAsync</c>; a write that does not, such as
    ///     the PRD conversion, keeps the ordinary 10 s.
    ///     Red: send <c>SendBrainstormMessageAsync</c> through <c>WriteAsync</c>; AskModelAsync is not received.
    /// </summary>
    [Theory]
    [InlineData("create-brainstorm", true)]
    [InlineData("brainstorm-message", true)]
    [InlineData("advance-phase", true)]
    [InlineData("generate-tasks", true)]
    [InlineData("generate-prd", true)]
    [InlineData("convert-prd", false)]
    public async Task Calls_that_wait_for_a_model_ask_it(string call, bool asksModel)
    {
        var calls = Substitute.For<IApiCalls>();
        calls.AskModelAsync(Arg.Any<Func<CancellationToken, Task<HttpResponseMessage>>>(), Arg.Any<CancellationToken>())
            .Returns(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        calls.WriteAsync(Arg.Any<Func<CancellationToken, Task<HttpResponseMessage>>>(), Arg.Any<CancellationToken>())
            .Returns(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var api = new ApiClient(new HttpClient(new Counting(_ => Status(HttpStatusCode.OK))) { BaseAddress = Local }, calls);
        var id = Guid.NewGuid();

        _ = call switch
        {
            "create-brainstorm" => (await api.CreateBrainstormSessionAsync(new(id))).Error,
            "brainstorm-message" => (await api.SendBrainstormMessageAsync(id, new("hello"))).Error,
            "advance-phase" => (await api.AdvanceBrainstormPhaseAsync(id)).Error,
            "generate-tasks" => (await api.GenerateBrainstormTasksAsync(id)).Error,
            "generate-prd" => (await api.GeneratePrdAsync(new(id, "requirements"))).Error,
            _ => (await api.ConvertPrdToTasksAsync(new(id, []))).Error,
        };

        await calls.Received(asksModel ? 1 : 0).AskModelAsync(Arg.Any<Func<CancellationToken, Task<HttpResponseMessage>>>(), Arg.Any<CancellationToken>());
        await calls.Received(asksModel ? 0 : 1).WriteAsync(Arg.Any<Func<CancellationToken, Task<HttpResponseMessage>>>(), Arg.Any<CancellationToken>());
    }

    private static RepositoriesApiClient Repositories(HttpMessageHandler handler, IApiCalls calls) =>
        new(new HttpClient(handler) { BaseAddress = Local }, calls);

    private static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem() =>
        new(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("""{"title":"zqx-maintenance","status":503}""", Encoding.UTF8, "application/problem+json"),
        };

    /// <summary>Answers each request with <c>respond</c>, given the 1-based number of the request.</summary>
    private sealed class Counting : HttpMessageHandler
    {
        private readonly Func<int, CancellationToken, Task<HttpResponseMessage>> _respond;
        private int _count;

        public Counting(Func<int, HttpResponseMessage> respond) => _respond = (n, _) => Task.FromResult(respond(n));

        public Counting(Func<int, CancellationToken, Task<HttpResponseMessage>> respond) => _respond = respond;

        public int Count => Volatile.Read(ref _count);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _respond(Interlocked.Increment(ref _count), cancellationToken);
    }
}
