global using ZeroAlloc.Results;
using System.Net;
using System.Text.Json.Serialization.Metadata;
using Daedalus.Application.DTOs.Scheduling;
using Daedalus.Application.DTOs.WorkflowRuns;
using Daedalus.Web.Auth;
using Daedalus.Web.State.Runs;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace Daedalus.Web.Services;

/// <summary>
///     HTTP client service for communicating with the API. A request whose token cannot be refreshed has already sent
///     the user to sign in, through <see cref="SessionExpiryHandler"/>; it returns <see cref="SessionExpiry.SigningInAgain"/>.
/// </summary>
public sealed class ApiClient(HttpClient httpClient, IApiCalls calls)
{
    /// <summary>The failure a request whose caller's token was cancelled returns.</summary>
    public const string Cancelled = "Request was cancelled";

    /// <summary>
    ///     Executes an HTTP GET request with Result of T error handling and cancellation support.
    /// </summary>
    private async Task<Result<T>> GetAsync<T>(
        JsonTypeInfo<T> info,
        string url,
        CancellationToken ct = default) where T : class
    {
        try
        {
            using var response = await calls.ReadAsync(token => httpClient.GetAsync(new Uri(url, UriKind.Relative), token), ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync(info, ct);
            return result is not null
                ? Result<T>.Success(result)
                : Result<T>.Failure("No data returned from server");
        }
        catch (AccessTokenNotAvailableException)
        {
            return Result<T>.Failure(SessionExpiry.SigningInAgain);
        }
        catch (HttpRequestException ex)
        {
            return Result<T>.Failure($"API error: {ex.Message}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Result<T>.Failure(Cancelled);
        }
        catch (OperationCanceledException)
        {
            // Not the caller: in production the IApiCalls proxy ran out of time.
            return Result<T>.Failure(ApiTimeout.Read);
        }
        catch (Exception ex)
        {
            var message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            return Result<T>.Failure($"Unexpected error: {message}");
        }
    }

    // Tasks
    public async Task<Result<PagedResultDto<TaskDto>>> GetTasksAsync(
        int page = 1,
        int pageSize = 10,
        CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.PagedResultDtoTaskDto,
            $"/api/tasks?page={page}&pageSize={pageSize}",
            ct);

    public async Task<Result<TaskDto>> GetTaskAsync(
        Guid id,
        CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.TaskDto, $"/api/tasks/{id}", ct);

    // Projects
    public async Task<Result<PagedResultDto<ProjectDto>>> GetProjectsAsync(
        int page = 1,
        int pageSize = 10,
        CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.PagedResultDtoProjectDto,
            $"/api/projects?page={page}&pageSize={pageSize}",
            ct);

    public async Task<Result<ProjectDto>> GetProjectAsync(Guid id, CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.ProjectDto, $"/api/projects/{id}", ct);

    public async Task<Result<ProjectDto>> GetProjectWithTasksAsync(Guid id, CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.ProjectDto, $"/api/projects/{id}/with-tasks", ct);

    // Schedules
    public async Task<Result<List<RunDiagnosis>>> GetScheduleOverviewAsync(CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.ListRunDiagnosis, "/api/schedules", ct);

    public async Task<Result<List<RunDiagnosis>>> GetScheduleRunHistoryAsync(
        Guid scheduleId,
        int take = 20,
        CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.ListRunDiagnosis, $"/api/schedules/{scheduleId}/runs?take={take}", ct);

    // Write helpers
    private Task<Result<T>> PostAsync<TBody, T>(
        JsonTypeInfo<T> info, string url, TBody body, JsonTypeInfo<TBody> bodyInfo, CancellationToken ct = default)
        where T : class =>
        SendAsync(info, Write(token => httpClient.PostAsJsonAsync(url, body, bodyInfo, token)), ct);

    private Task<Result> PostAsync<TBody>(
        string url, TBody body, JsonTypeInfo<TBody> bodyInfo, CancellationToken ct = default) =>
        SendAsync(Write(token => httpClient.PostAsJsonAsync(url, body, bodyInfo, token)), ct);

    private Task<Result<T>> PutAsync<TBody, T>(
        JsonTypeInfo<T> info, string url, TBody body, JsonTypeInfo<TBody> bodyInfo, CancellationToken ct = default)
        where T : class =>
        SendAsync(info, Write(token => httpClient.PutAsJsonAsync(url, body, bodyInfo, token)), ct);

    private Task<Result> DeleteAsync(string url, CancellationToken ct = default) =>
        SendAsync(Write(token => httpClient.DeleteAsync(new Uri(url, UriKind.Relative), token)), ct);

    /// <summary>A POST, PUT or DELETE, sent once through <see cref="IApiCalls.WriteAsync"/>.</summary>
    private Func<CancellationToken, Task<HttpResponseMessage>> Write(Func<CancellationToken, Task<HttpResponseMessage>> send) =>
        token => calls.WriteAsync(send, token);

    /// <summary>A POST whose endpoint waits for a model, sent once with 100 s through <see cref="IApiCalls.AskModelAsync"/>.</summary>
    private Func<CancellationToken, Task<HttpResponseMessage>> AskModel(Func<CancellationToken, Task<HttpResponseMessage>> send) =>
        token => calls.AskModelAsync(send, token);

    private Task<Result<T>> AskModelAsync<TBody, T>(
        JsonTypeInfo<T> info, string url, TBody body, JsonTypeInfo<TBody> bodyInfo, CancellationToken ct = default)
        where T : class =>
        SendAsync(info, AskModel(token => httpClient.PostAsJsonAsync(url, body, bodyInfo, token)), ct);

    /// <summary>A GET, retried through <see cref="IApiCalls.ReadAsync"/> when production's proxy is in place.</summary>
    private Func<CancellationToken, Task<HttpResponseMessage>> Read(Func<CancellationToken, Task<HttpResponseMessage>> send) =>
        token => calls.ReadAsync(send, token);

    /// <summary>
    ///     Sends a request, a write or the runs read, and reads a <typeparamref name="T"/> body on success. Every expected failure is a Result and never
    ///     throws: a refusal carries the server's reason, a success body that is not JSON is a failure, and so is a
    ///     cancelled request.
    /// </summary>
    private static async Task<Result<T>> SendAsync<T>(
        JsonTypeInfo<T> info,
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken ct,
        string timedOut = ApiTimeout.Write) where T : class
    {
        try
        {
            using var response = await send(ct);
            if (!response.IsSuccessStatusCode)
            {
                return Result<T>.Failure(await ReadFailureReasonAsync(response, ct));
            }

            var value = await TryReadJsonAsync(info, response, ct);
            return value is not null
                ? Result<T>.Success(value)
                : Result<T>.Failure("No data returned from server");
        }
        catch (AccessTokenNotAvailableException)
        {
            return Result<T>.Failure(SessionExpiry.SigningInAgain);
        }
        catch (Exception ex) when (ex is HttpRequestException)
        {
            return Result<T>.Failure($"API error: {ex.Message}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Result<T>.Failure(Cancelled);
        }
        catch (OperationCanceledException)
        {
            // Not the caller: in production the IApiCalls proxy ran out of time.
            return Result<T>.Failure(timedOut);
        }
    }

    /// <summary>Sends a write whose success body is not read. Failures map as <see cref="SendAsync{T}"/> maps them.</summary>
    private static async Task<Result> SendAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken ct)
    {
        try
        {
            using var response = await send(ct);
            return response.IsSuccessStatusCode
                ? Result.Success()
                : Result.Failure(await ReadFailureReasonAsync(response, ct));
        }
        catch (AccessTokenNotAvailableException)
        {
            return Result.Failure(SessionExpiry.SigningInAgain);
        }
        catch (Exception ex) when (ex is HttpRequestException)
        {
            return Result.Failure($"API error: {ex.Message}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Result.Failure(Cancelled);
        }
        catch (OperationCanceledException)
        {
            // Not the caller: in production the IApiCalls proxy ran out of time.
            return Result.Failure(ApiTimeout.Write);
        }
    }

    // Task CRUD
    /// <summary>
    ///     Starts a manufacture run for the task. A refusal returns the server's problem detail, such as a repository that
    ///     is not allow-listed, so the page can show why.
    /// </summary>
    public Task<Result<StartWorkflowRunResponse>> ManufactureTaskAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(WebJsonContext.Default.StartWorkflowRunResponse,
            Write(token => httpClient.PostAsync(new Uri($"/api/tasks/{id}/manufacture", UriKind.Relative), content: null, token)),
            ct);

    // Workflow runs
    /// <summary>One page of runs, as <paramref name="query"/> asks for it.</summary>
    public Task<Result<WorkflowRunList>> GetRunsAsync(RunListQuery query, CancellationToken ct = default) =>
        SendAsync(WebJsonContext.Default.WorkflowRunList, Read(token => httpClient.GetAsync(new Uri(query.ToPath(), UriKind.Relative), token)), ct, ApiTimeout.Read);

    /// <summary>
    ///     One run's view. A run that does not exist and a run this user may not see are successes the page states
    ///     itself, 404 and 403; every other refusal carries the server's reason.
    /// </summary>
    public async Task<Result<RunLookup>> GetRunAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            using var response = await calls.ReadAsync(token => httpClient.GetAsync(new Uri($"/api/workflow-runs/{id}", UriKind.Relative), token), ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return Result<RunLookup>.Success(RunLookup.NotFound);
            }

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                return Result<RunLookup>.Success(RunLookup.Denied);
            }

            if (!response.IsSuccessStatusCode)
            {
                return Result<RunLookup>.Failure(await ReadFailureReasonAsync(response, ct));
            }

            return await TryReadJsonAsync(WebJsonContext.Default.WorkflowRunView, response, ct) is { } view
                ? Result<RunLookup>.Success(RunLookup.Found(view))
                : Result<RunLookup>.Failure("No data returned from server");
        }
        catch (AccessTokenNotAvailableException)
        {
            return Result<RunLookup>.Failure(SessionExpiry.SigningInAgain);
        }
        catch (Exception ex) when (ex is HttpRequestException)
        {
            return Result<RunLookup>.Failure($"API error: {ex.Message}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Result<RunLookup>.Failure(Cancelled);
        }
        catch (OperationCanceledException)
        {
            // Not the caller: in production the IApiCalls proxy ran out of time.
            return Result<RunLookup>.Failure(ApiTimeout.Read);
        }
    }

    /// <summary>Approves the run at its human gate, dropping the named deferred findings.</summary>
    public Task<Result> ApproveRunAsync(
        Guid id, IReadOnlyCollection<string> dropFindings, bool applyStandingInstructions, CancellationToken ct = default) =>
        PostAsync(
            $"/api/workflow-runs/{id}/resume",
            new ResumeWorkflowRunRequest(RunSignals.HumanApproval, Payload: null, applyStandingInstructions, [.. dropFindings]),
            WebJsonContext.Default.ResumeWorkflowRunRequest,
            ct);

    /// <summary>Cancels the run; a blank reason is sent as none, so the server records its default.</summary>
    public Task<Result> CancelRunAsync(Guid id, string? reason, CancellationToken ct = default) =>
        PostAsync(
            $"/api/workflow-runs/{id}/cancel",
            new CancelWorkflowRunRequest(string.IsNullOrWhiteSpace(reason) ? null : reason),
            WebJsonContext.Default.CancelWorkflowRunRequest,
            ct);

    /// <summary>Retries the run's failed node.</summary>
    public Task<Result> RetryRunAsync(Guid id, CancellationToken ct = default) =>
        SendAsync(
            Write(token => httpClient.PostAsync(new Uri($"/api/workflow-runs/{id}/retry", UriKind.Relative), content: null, token)),
            ct);

    private static async Task<T?> TryReadJsonAsync<T>(JsonTypeInfo<T> info, HttpResponseMessage response, CancellationToken ct)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(info, ct);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    ///     The reason a write was refused. The server answers in two shapes: a ProblemDetails <c>detail</c>, and the
    ///     <c>{ "error": "..." }</c> body most endpoints return. A body in neither shape gives the status line.
    /// </summary>
    private static async Task<string> ReadFailureReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await TryReadJsonAsync(WebJsonContext.Default.FailureBody, response, ct);
        if (!string.IsNullOrWhiteSpace(body?.Detail))
        {
            return body.Detail;
        }

        return !string.IsNullOrWhiteSpace(body?.Error)
            ? body.Error
            : $"API error: {HttpStatusText.Of(response)}";
    }

    public async Task<Result<TaskDto>> CreateTaskAsync(CreateTaskDto dto, CancellationToken ct = default) =>
        await PostAsync(WebJsonContext.Default.TaskDto, "/api/tasks", dto, WebJsonContext.Default.CreateTaskDto, ct);

    public async Task<Result<TaskDto>> UpdateTaskAsync(Guid id, UpdateTaskDto dto, CancellationToken ct = default) =>
        await PutAsync(WebJsonContext.Default.TaskDto, $"/api/tasks/{id}", dto, WebJsonContext.Default.UpdateTaskDto, ct);

    public async Task<Result> DeleteTaskAsync(Guid id, CancellationToken ct = default) =>
        await DeleteAsync($"/api/tasks/{id}", ct);

    // Cost Analytics
    public async Task<Result<CostSummaryDto>> GetCostSummaryAsync(CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.CostSummaryDto, "/api/cost-analytics/summary", ct);

    public async Task<Result<List<ProjectCostDto>>> GetCostsByProjectAsync(CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.ListProjectCostDto, "/api/cost-analytics/by-project", ct);

    public async Task<Result<List<TaskCostDto>>> GetCostsByProjectIdAsync(Guid projectId, CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.ListTaskCostDto, $"/api/cost-analytics/by-project/{projectId}", ct);

    public async Task<Result<CostEstimateDto>> EstimateCostAsync(
        string modelId, int maxIterations = 10, int estimatedPromptTokens = 4000,
        CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.CostEstimateDto,
            $"/api/cost-analytics/estimate?modelId={Uri.EscapeDataString(modelId)}&maxIterations={maxIterations}&estimatedPromptTokens={estimatedPromptTokens}",
            ct);

    public async Task<Result<List<ModelPricingDto>>> GetModelPricingAsync(CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.ListModelPricingDto, "/api/cost-analytics/pricing", ct);

    // Brainstorm Sessions
    public async Task<Result<BrainstormSessionDto>> CreateBrainstormSessionAsync(
        CreateBrainstormSessionDto dto, CancellationToken ct = default) =>
        await AskModelAsync(WebJsonContext.Default.BrainstormSessionDto, "/api/brainstorm/sessions", dto, WebJsonContext.Default.CreateBrainstormSessionDto, ct);

    public async Task<Result<BrainstormSessionDto>> GetBrainstormSessionAsync(
        Guid sessionId, CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.BrainstormSessionDto, $"/api/brainstorm/sessions/{sessionId}", ct);

    public async Task<Result<List<BrainstormSessionSummaryDto>>> GetBrainstormSessionsAsync(
        Guid projectId, CancellationToken ct = default) =>
        await GetAsync(WebJsonContext.Default.ListBrainstormSessionSummaryDto, $"/api/brainstorm/sessions?projectId={projectId}", ct);

    public async Task<Result<BrainstormMessageDto>> SendBrainstormMessageAsync(
        Guid sessionId, SendBrainstormMessageDto dto, CancellationToken ct = default) =>
        await AskModelAsync(WebJsonContext.Default.BrainstormMessageDto, $"/api/brainstorm/sessions/{sessionId}/messages", dto, WebJsonContext.Default.SendBrainstormMessageDto, ct);

    public async Task<Result<BrainstormSessionDto>> AdvanceBrainstormPhaseAsync(
        Guid sessionId, CancellationToken ct = default) =>
        await AskModelAsync(WebJsonContext.Default.BrainstormSessionDto, $"/api/brainstorm/sessions/{sessionId}/advance", EmptyBody.Instance, WebJsonContext.Default.EmptyBody, ct);

    public async Task<Result> AbandonBrainstormSessionAsync(
        Guid sessionId, CancellationToken ct = default) =>
        await PostAsync($"/api/brainstorm/sessions/{sessionId}/abandon", EmptyBody.Instance, WebJsonContext.Default.EmptyBody, ct);

    public async Task<Result<List<TaskDto>>> GenerateBrainstormTasksAsync(
        Guid sessionId, CancellationToken ct = default) =>
        await AskModelAsync(WebJsonContext.Default.ListTaskDto, $"/api/brainstorm/sessions/{sessionId}/generate-tasks", EmptyBody.Instance, WebJsonContext.Default.EmptyBody, ct);

    // PRD generator
    /// <summary>
    ///     Generates a PRD from the user's requirements. The API answers in camelCase, read with the web defaults; a
    ///     refusal carries the endpoint's <c>error</c>.
    /// </summary>
    public Task<Result<PrdResponseDto>> GeneratePrdAsync(PrdRequestDto request, CancellationToken ct = default) =>
        AskModelAsync(WebJsonContext.Default.PrdResponseDto, "/api/prd/generate", request, WebJsonContext.Default.PrdRequestDto, ct);

    /// <summary>Turns the selected PRD items into tasks; a refusal carries the endpoint's <c>error</c>.</summary>
    public Task<Result<List<TaskDto>>> ConvertPrdToTasksAsync(
        PrdConversionRequestDto request, CancellationToken ct = default) =>
        PostAsync(WebJsonContext.Default.ListTaskDto, "/api/prd/convert-to-tasks", request, WebJsonContext.Default.PrdConversionRequestDto, ct);

    // Schedules — resend
    /// <summary>
    ///     Requeues an undelivered run's message for redelivery.
    /// </summary>
    public async Task<Result> ResendScheduleRunAsync(
        Guid scheduleId, Guid executionId, CancellationToken ct = default) =>
        await PostAsync($"/api/schedules/{scheduleId}/runs/{executionId}/resend", EmptyBody.Instance, WebJsonContext.Default.EmptyBody, ct);
}
