using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.AspNetCore.Diagnostics;

internal sealed class StorageLeaseExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not StorageLeaseTimeoutException)
        {
            return false;
        }

        await Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Storage is busy. Please retry.").ExecuteAsync(httpContext);
        return true;
    }
}
