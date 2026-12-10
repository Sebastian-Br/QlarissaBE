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
        if (request.ObservedAtUtc is DateTimeOffset observed && observed.Offset != TimeSpan.Zero)
            return Problem("observedAtUtc must be UTC (offset 0).", statusCode: StatusCodes.Status400BadRequest);

        var result = await _exchangeManager.RecordMarketStateAsync(
            request.ExchangeShortName, request.State, request.ObservedAtUtc!.Value.UtcDateTime, cancellationToken);
        if (result.IsFailed)
            return InvalidInput(result.Errors);

        return result.Value switch
        {
            RecordObservationOutcome.Recorded => Ok(new RecordMarketStateResponse { Recorded = true }),
            RecordObservationOutcome.Unchanged => Ok(new RecordMarketStateResponse { Recorded = false }),
            RecordObservationOutcome.Stale => Problem("The observation is older than the latest recorded state.", statusCode: StatusCodes.Status409Conflict),
            RecordObservationOutcome.UnknownExchange => UnknownExchange(request.ExchangeShortName),
            _ => throw new InvalidOperationException($"Unhandled outcome {result.Value}.")
        };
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
            return InvalidInput(result.Errors);
        if (result.Value is null)
            return UnknownExchange(shortName);

        return Ok(result.Value.Select(MarketStateObservation.FromDomainEntity).ToArray());
    }

    private ActionResult InvalidInput(IEnumerable<FluentResults.IError> errors) =>
        Problem(string.Join(" ", errors.Select(e => e.Message)), statusCode: StatusCodes.Status400BadRequest);

    private ActionResult UnknownExchange(string? shortName) =>
        Problem($"Exchange '{shortName}' does not exist.", statusCode: StatusCodes.Status404NotFound);
}