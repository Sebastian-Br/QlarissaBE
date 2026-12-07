using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Qlarissa.Application;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Repositories;
using Qlarissa.WebAPI.Authentication;
using Qlarissa.WebAPI.Models.Exchanges;

namespace Qlarissa.WebAPI.Controllers;

[ApiController]
[Route("api/[controller]/[action]")]
public sealed class ExchangeController(IExchangeManager exchangeManager) : ControllerBase
{
    private readonly IExchangeManager _exchangeManager = exchangeManager ?? throw new ArgumentNullException(nameof(exchangeManager));

    /// <summary>
    /// Service-only (X-Api-Key). Records an observed market state. 200 with recorded=true when stored, recorded=false when it
    /// equals the latest state (idempotent); 400 invalid input; 401 missing/invalid key; 404 unknown exchange;
    /// 409 the observation is older than the latest differing state.
    /// </summary>
    [HttpPost]
    [Authorize(AuthenticationSchemes = ServiceApiKeyOptions.SchemeName, Roles = ServiceApiKeyAuthenticationHandler.ServiceRole)]
    public async Task<ActionResult<RecordMarketStateResponse>> RecordMarketState(
        [FromBody] RecordMarketStateRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ObservedAtUtc is { } observed && observed.Offset != TimeSpan.Zero)
            return Problem("observedAtUtc must be UTC (offset 0).", statusCode: StatusCodes.Status400BadRequest);

        var result = await _exchangeManager.RecordMarketStateAsync(
            request.ExchangeShortName, request.State, request.ObservedAtUtc!.Value.UtcDateTime, cancellationToken);
        if (result.IsFailed)
            return ToProblem(result.Errors);

        return Ok(new RecordMarketStateResponse { Recorded = result.Value == RecordObservationOutcome.Recorded });
    }

    /// <summary>
    /// Latest observed market states of an exchange, newest first. count defaults to 10 and is bounded
    /// (400 when outside the allowed range). 404 for an unknown exchange.
    /// </summary>
    [HttpGet]
    [Authorize]
    public async Task<ActionResult<IEnumerable<MarketStateObservation>>> GetMarketStateHistory(
        [FromQuery] string? shortName,
        [FromQuery] int? count,
        CancellationToken cancellationToken)
    {
        var result = await _exchangeManager.GetRecentMarketStatesAsync(shortName, count, cancellationToken);
        if (result.IsFailed)
            return ToProblem(result.Errors);

        return Ok(result.Value.Select(MarketStateObservation.FromDomainEntity).ToArray());
    }

    private ActionResult ToProblem(IEnumerable<FluentResults.IError> errors)
    {
        var list = errors.ToList();
        var code = list.Select(e => e.Metadata.GetValueOrDefault("code") as string).FirstOrDefault(c => c is not null);
        var status = code switch
        {
            ExchangeErrors.UnknownExchange => StatusCodes.Status404NotFound,
            ExchangeErrors.Stale => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };
        return Problem(string.Join(" ", list.Select(e => e.Message)), statusCode: status);
    }
}
