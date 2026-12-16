using System.Net;
using ZeroAlloc.Resilience;

namespace Daedalus.Web.Services;

/// <summary>
///     Every call the console's API clients send to the Daedalus API, except a streamed agent turn. Production registers
///     the ZeroAlloc.Resilience proxy these attributes declare (phase 3.8, ADR-274); dev and test mode register
///     <see cref="ApiCalls"/> alone, without resilience. <c>send</c> builds a new request each time it runs, so an attempt
///     can be sent again.
/// </summary>
/// <remarks>
///     A read gets up to <see cref="ReadAttempts"/> attempts of 10 seconds for a transient failure, and stops after 60
///     seconds. A write goes out once with 10 seconds: a POST, PUT or DELETE sent again after a 5xx can apply twice. A
///     write that waits for a model goes out once with 100 seconds. Clients
///     call <see cref="ApiCallsExtensions.ReadAsync"/>, not <see cref="ReadAsync"/>.
/// </remarks>
[Timeout(Ms = 60_000)]
public interface IApiCalls
{
    /// <summary>How many times a read is sent at most: the first attempt and three retries.</summary>
    const int ReadAttempts = 4;

    /// <summary>
    ///     Sends a GET. <paramref name="attempt"/> is the proxy's attempt number, 0 for the first, which replaces whatever
    ///     the caller passed; <see cref="ApiCallsExtensions.ReadAsync"/> passes the last one, for a call without the proxy.
    ///     On the last attempt a transient status is returned rather than thrown, so the caller reads the server's reason.
    /// </summary>
    [Retry(MaxAttempts = ReadAttempts, BackoffMs = 2_000, Jitter = true, PerAttemptTimeoutMs = 10_000, RetryOnException = nameof(IsTransient))]
    Task<HttpResponseMessage> ReadAsync(Func<CancellationToken, Task<HttpResponseMessage>> send, [RetryAttempt] int attempt, CancellationToken ct);

    /// <summary>
    ///     Sends a POST, PUT or DELETE once. No <c>[Retry]</c>: a single attempt under one would wrap every exception,
    ///     the session expiry's included; a <c>[Timeout]</c> alone lets them through unchanged.
    /// </summary>
    [Timeout(Ms = 10_000)]
    Task<HttpResponseMessage> WriteAsync(Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct);

    /// <summary>
    ///     Sends a POST whose endpoint waits for a model's answer once: a brainstorm session, message, phase or task
    ///     generation, and a PRD. It gets 100 seconds, <see cref="HttpClient"/>'s own default limit, so the proxy never
    ///     cuts off a model answer the client would still wait for (#340). No <c>[Retry]</c>, as for a write.
    /// </summary>
    [Timeout(Ms = 100_000)]
    Task<HttpResponseMessage> AskModelAsync(Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct);

    /// <summary>What a read retries: a transient status, a request that got no answer, and an attempt that timed out.</summary>
    static bool IsTransient(Exception exception) =>
        exception is TransientStatusException or HttpRequestException or OperationCanceledException;
}

/// <summary>
///     A read answered with a status worth retrying: 408, 429 or 5xx. It never leaves <see cref="ApiCalls"/>'s proxy,
///     because the last attempt returns the answer instead, but only while that last attempt starts inside the 60 s total:
///     four attempts of 10 s plus a jittered backoff of at most 3 + 6 + 12 s is 51 s. A schedule change that breaks that
///     sum lets the total timeout end the loop on this exception.
/// </summary>
public sealed class TransientStatusException : Exception
{
    public TransientStatusException()
    {
    }

    public TransientStatusException(string message)
        : base(message)
    {
    }

    public TransientStatusException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public TransientStatusException(HttpStatusCode status)
        : base($"The API answered {(int)status} ({status}).") =>
        Status = status;

    /// <summary>The status the API answered.</summary>
    public HttpStatusCode Status { get; }

    /// <summary>408, 429 and every 5xx, the statuses the standard resilience handler treated as transient before phase 3.8.</summary>
    public static bool Covers(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;
}
