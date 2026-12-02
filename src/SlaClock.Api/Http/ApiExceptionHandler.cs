using Microsoft.AspNetCore.Diagnostics;
using SlaClock.Application.Common;

namespace SlaClock.Api.Http;

/// <summary>
/// Maps the few expected exceptions to problem details. Anything else falls through to the default
/// 500 response.
/// </summary>
internal sealed class ApiExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            ConcurrencyConflictException => (StatusCodes.Status409Conflict, "Concurrent update"),
            DuplicateDataException => (StatusCodes.Status409Conflict, "Duplicate data"),
            BadHttpRequestException badRequest => (badRequest.StatusCode, "Bad request"),
            _ => (0, null),
        };

        if (status == 0)
        {
            return false;
        }

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = { Status = status, Title = title, Detail = exception.Message },
        });
    }
}
