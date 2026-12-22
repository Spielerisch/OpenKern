using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace OpenKern.CrossCutting.ErrorHandling;

internal sealed class WorkspaceExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not WorkspaceProblemException failure)
            return false;

        context.Response.StatusCode = failure.Status;
        var details = new ProblemDetails { Status = failure.Status, Detail = failure.Message };
        details.Extensions["code"] = failure.Code;
        if (failure.Errors is not null) details.Extensions["errors"] = failure.Errors;
        if (failure.Diagnostics is not null) details.Extensions["diagnostics"] = failure.Diagnostics;
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = details
        });
        return true;
    }
}