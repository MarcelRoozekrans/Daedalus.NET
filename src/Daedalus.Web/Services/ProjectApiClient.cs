using System.Text.Json;
using Daedalus.Web.Auth;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace Daedalus.Web.Services;

/// <summary>
///     Implementation of project API client. A request that failed, was cancelled, timed out or was rejected by the
///     resilience handler, or whose body could not be written or read, is a failed Result with the exception's message;
///     any other exception is a defect and propagates.
/// </summary>
public sealed class ProjectApiClient(HttpClient httpClient, IApiCalls calls) : IProjectApiClient
{
    public async Task<Result<ProjectDto>> CreateProjectAsync(CreateProjectDto request, CancellationToken ct = default)
    {
        try
        {
            var response = await calls.WriteAsync(token => httpClient.PostAsJsonAsync("/api/projects", request, WebJsonContext.Default.CreateProjectDto, token), ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadRefusalAsync(response, ct).ConfigureAwait(false);
                return Result<ProjectDto>.Failure($"Failed to create project: {error}");
            }

            // The API answers in camelCase. The read goes through WebJsonContext, which has the web defaults, as ApiClient does.
            var result = await response.Content.ReadFromJsonAsync(WebJsonContext.Default.ProjectDto, ct).ConfigureAwait(false);
            return result is not null
                ? Result<ProjectDto>.Success(result)
                : Result<ProjectDto>.Failure("Failed to deserialize response");
        }
        catch (AccessTokenNotAvailableException)
        {
            return Result<ProjectDto>.Failure(SessionExpiry.SigningInAgain);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Not the caller: in production the IApiCalls proxy ran out of time.
            return Result<ProjectDto>.Failure($"Error creating project: {ApiTimeout.WriteSentence}");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or NotSupportedException)
        {
            return Result<ProjectDto>.Failure($"Error creating project: {ex.Message}");
        }
    }

    public async Task<Result<ProjectDto>> UpdateProjectAsync(Guid id, UpdateProjectDto request,
        CancellationToken ct = default)
    {
        try
        {
            var response = await calls.WriteAsync(token => httpClient.PutAsJsonAsync($"/api/projects/{id}", request, WebJsonContext.Default.UpdateProjectDto, token), ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadRefusalAsync(response, ct).ConfigureAwait(false);
                return Result<ProjectDto>.Failure($"Failed to update project: {error}");
            }

            // The API answers in camelCase. The read goes through WebJsonContext, which has the web defaults, as ApiClient does.
            var result = await response.Content.ReadFromJsonAsync(WebJsonContext.Default.ProjectDto, ct).ConfigureAwait(false);
            return result is not null
                ? Result<ProjectDto>.Success(result)
                : Result<ProjectDto>.Failure("Failed to deserialize response");
        }
        catch (AccessTokenNotAvailableException)
        {
            return Result<ProjectDto>.Failure(SessionExpiry.SigningInAgain);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Not the caller: in production the IApiCalls proxy ran out of time.
            return Result<ProjectDto>.Failure($"Error updating project: {ApiTimeout.WriteSentence}");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or NotSupportedException)
        {
            return Result<ProjectDto>.Failure($"Error updating project: {ex.Message}");
        }
    }

    public async Task<Result<bool>> DeleteProjectAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            var uri = new Uri($"/api/projects/{id}", UriKind.Relative);
            var response = await calls.WriteAsync(token => httpClient.DeleteAsync(uri, token), ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadRefusalAsync(response, ct).ConfigureAwait(false);
                return Result<bool>.Failure($"Failed to delete project: {error}");
            }

            return Result<bool>.Success(true);
        }
        catch (AccessTokenNotAvailableException)
        {
            return Result<bool>.Failure(SessionExpiry.SigningInAgain);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Not the caller: in production the IApiCalls proxy ran out of time.
            return Result<bool>.Failure($"Error deleting project: {ApiTimeout.WriteSentence}");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return Result<bool>.Failure($"Error deleting project: {ex.Message}");
        }
    }
    /// <summary>
    ///     The reason the server refused a write: the <c>error</c> of the <c>{ "error": "..." }</c> body the project
    ///     endpoints answer, such as a lost race's 409, or a ProblemDetails <c>detail</c>; a body in neither shape is
    ///     shown as it came. <c>ApiClient</c> reads the same two shapes.
    /// </summary>
    private static async Task<string> ReadRefusalAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            var refusal = JsonSerializer.Deserialize(body, WebJsonContext.Default.FailureBody);
            if (!string.IsNullOrWhiteSpace(refusal?.Detail))
            {
                return refusal.Detail;
            }

            return !string.IsNullOrWhiteSpace(refusal?.Error) ? refusal.Error : body;
        }
        catch (JsonException)
        {
            return body;
        }
    }
}
