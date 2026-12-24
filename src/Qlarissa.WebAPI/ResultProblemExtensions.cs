using FluentResults;
using Microsoft.AspNetCore.Mvc;
using Qlarissa.Application;
using Qlarissa.Application.Settings;
using Qlarissa.Application.Updates;

namespace Qlarissa.WebAPI;

/// <summary>
/// Maps failed Application results to ProblemDetails responses. The Application layer only describes what went wrong
/// (typed errors); choosing the HTTP status is the Web API's job. Unexpected crashes are not results and stay with the
/// global exception handler, so a failed result never becomes a 500.
/// </summary>
public static class ResultProblemExtensions
{
    /// <summary>Separates multiple error messages in the "detail" field; clients may render it as a line break.</summary>
    public const string MessageSeparator = "\n";

    public static string JoinMessages(this ResultBase result) =>
        string.Join(MessageSeparator, result.Errors.Select(error => error.Message));

    /// <summary>
    /// 401 when the caller is not a known user, 403 when the caller may not perform the operation, 404 when the entity does
    /// not exist, 409 when the entity's state does not allow the operation or it was changed concurrently, 503 when an
    /// upstream is unreachable, 400 with code "no_new_history" when the upstream had nothing newer, 409 when the display
    /// settings quota would be exceeded, and 400 for every other failure (including validation errors).
    /// </summary>
    public static ObjectResult ToProblem(this ControllerBase controller, ResultBase result)
    {
        if (result.IsSuccess)
            throw new ArgumentException("Only failed results can be mapped to a problem.", nameof(result));

        var detail = result.JoinMessages();
        if (result.HasError<UnauthenticatedError>())
            return controller.Problem(detail, statusCode: StatusCodes.Status401Unauthorized);
        if (result.HasError<ForbiddenError>())
            return controller.Problem(detail, statusCode: StatusCodes.Status403Forbidden);
        if (result.HasError<NotFoundError>())
            return controller.Problem(detail, statusCode: StatusCodes.Status404NotFound);
        if (result.HasError<ConflictError>())
            return controller.Problem(detail, statusCode: StatusCodes.Status409Conflict);
        if (result.HasError<NetworkUnavailableError>())
            return controller.Problem(detail, statusCode: StatusCodes.Status503ServiceUnavailable);
        if (result.HasError<NoNewHistoryError>())
            return controller.Problem(detail, statusCode: StatusCodes.Status400BadRequest,
                extensions: ApiProblemDetails.WithCode(ApiProblemDetails.NoNewHistoryCode));
        if (result.HasError<DisplaySettingsQuotaExceededError>())
            return controller.Problem(detail, statusCode: StatusCodes.Status409Conflict);

        return controller.Problem(detail, statusCode: StatusCodes.Status400BadRequest);
    }
}
