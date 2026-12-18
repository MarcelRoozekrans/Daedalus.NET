using System.Runtime.ExceptionServices;
using ZeroAlloc.Resilience;

namespace Daedalus.Web.Services;

/// <summary>Sends each call as it is; the resilience lives in the proxy production wraps around it.</summary>
public sealed class ApiCalls : IApiCalls
{
    public async Task<HttpResponseMessage> ReadAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> send, int attempt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(send);

        var response = await send(ct).ConfigureAwait(false);
        if (attempt < IApiCalls.ReadAttempts - 1 && TransientStatusException.Covers(response.StatusCode))
        {
            var status = response.StatusCode;
            response.Dispose();
            throw new TransientStatusException(status);
        }

        return response;
    }

    public Task<HttpResponseMessage> WriteAsync(Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(send);
        return send(ct);
    }

    /// <summary>The same single send as <see cref="WriteAsync"/>; only the proxy's timeout differs.</summary>
    public Task<HttpResponseMessage> AskModelAsync(Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct) =>
        WriteAsync(send, ct);
}

/// <summary>How the API clients read.</summary>
public static class ApiCallsExtensions
{
    /// <summary>
    ///     Sends a GET through <paramref name="calls"/>. When the attempts run out on an exception, the proxy wraps it in a
    ///     <see cref="ResilienceException"/>; this rethrows the exception the last attempt threw, so a client maps a read
    ///     that failed after retries exactly as it maps one that failed once. A timeout with nothing inside becomes a
    ///     <see cref="TaskCanceledException"/>, as <see cref="HttpClient.Timeout"/> reports one.
    /// </summary>
    public static async Task<HttpResponseMessage> ReadAsync(
        this IApiCalls calls, Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(calls);

        try
        {
            // The proxy replaces the attempt with its own count. Without it, as in test mode, this one attempt is the last,
            // so a transient status comes back as the answer instead of an exception nothing would retry.
            return await calls.ReadAsync(send, attempt: IApiCalls.ReadAttempts - 1, ct).ConfigureAwait(false);
        }
        catch (ResilienceException ex) when (ex.InnerException is { } inner)
        {
            ExceptionDispatchInfo.Throw(inner);
            throw;
        }
        catch (ResilienceException ex)
        {
            throw new TaskCanceledException(ex.Message, ex);
        }
    }
}

/// <summary>
///     What a client says when <see cref="IApiCalls"/>' proxy gave up on time, as opposed to the caller cancelling. A
///     write that timed out may still have been applied on the server, so it says so before the user sends it again.
/// </summary>
public static class ApiTimeout
{
    /// <summary>A write that ran out of time, without the client's own prefix.</summary>
    public const string WriteSentence = "the request timed out. It may still have been applied: check before sending it again.";

    /// <summary>A read that ran out of time.</summary>
    public const string Read = "API error: the request timed out.";

    /// <summary>A write that ran out of time.</summary>
    public const string Write = "API error: " + WriteSentence;
}
