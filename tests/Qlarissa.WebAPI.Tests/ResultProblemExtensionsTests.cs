using FluentResults;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qlarissa.Application;
using Qlarissa.Application.Settings;
using Qlarissa.Application.Updates;

namespace Qlarissa.WebAPI.Tests;

public class ResultProblemExtensionsTests
{
    private sealed class TestController : ControllerBase;

    private static ProblemDetails ToProblem(Result result, out int? status)
    {
        var problemResult = new TestController().ToProblem(result);
        status = problemResult.StatusCode;
        return Assert.IsAssignableFrom<ProblemDetails>(problemResult.Value);
    }

    [Fact]
    public void TypedErrors_MapToTheirStatus_AndOtherFailuresTo400()
    {
        ToProblem(Result.Fail(new UnauthenticatedError("who?")), out var unauthenticatedStatus);
        Assert.Equal(StatusCodes.Status401Unauthorized, unauthenticatedStatus);

        var notFound = ToProblem(Result.Fail(new NotFoundError("Security with ID '1' not found.")), out var notFoundStatus);
        Assert.Equal(StatusCodes.Status404NotFound, notFoundStatus);
        Assert.Equal("Security with ID '1' not found.", notFound.Detail);

        var unavailable = ToProblem(Result.Fail(new NetworkUnavailableError("down")), out var unavailableStatus);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, unavailableStatus);
        Assert.DoesNotContain(ApiProblemDetails.CodeExtension, unavailable.Extensions.Keys);

        var noNewHistory = ToProblem(Result.Fail(new NoNewHistoryError("nothing newer")), out var noNewHistoryStatus);
        Assert.Equal(StatusCodes.Status400BadRequest, noNewHistoryStatus);
        Assert.Equal(ApiProblemDetails.NoNewHistoryCode, noNewHistory.Extensions[ApiProblemDetails.CodeExtension]);

        ToProblem(Result.Fail(new DisplaySettingsQuotaExceededError(3000)), out var quotaStatus);
        Assert.Equal(StatusCodes.Status409Conflict, quotaStatus);

        ToProblem(Result.Fail(new ForbiddenError("Only reviewers can do this.")), out var forbiddenStatus);
        Assert.Equal(StatusCodes.Status403Forbidden, forbiddenStatus);

        ToProblem(Result.Fail(new ConflictError("The request is already closed.")), out var conflictStatus);
        Assert.Equal(StatusCodes.Status409Conflict, conflictStatus);

        ToProblem(Result.Fail(new ValidationError("The message must not be empty.")), out var validationStatus);
        Assert.Equal(StatusCodes.Status400BadRequest, validationStatus);

        var other = ToProblem(Result.Fail("something else"), out var otherStatus);
        Assert.Equal(StatusCodes.Status400BadRequest, otherStatus);
        Assert.DoesNotContain(ApiProblemDetails.CodeExtension, other.Extensions.Keys);
    }

    [Fact]
    public void MultipleErrors_AreJoinedWithTheSharedSeparator()
    {
        var problem = ToProblem(Result.Fail("first").WithError(new NoNewHistoryError("second")), out var status);

        Assert.Equal(StatusCodes.Status400BadRequest, status);
        Assert.Equal("first\nsecond", problem.Detail);
    }

    [Fact]
    public void SuccessfulResult_IsRejected() =>
        Assert.Throws<ArgumentException>(() => new TestController().ToProblem(Result.Ok()));
}
