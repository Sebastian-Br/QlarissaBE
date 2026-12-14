using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Qlarissa.Application.Interfaces;
using Qlarissa.Domain.Settings.Graph;
using Qlarissa.WebAPI.Models.Security;

namespace Qlarissa.WebAPI.Controllers;

[ApiController]
[Route("api/[controller]/[action]")]
[Authorize]
public class SecurityController(ISecurityManager securityManager, IQlarissaUserManager userManager, ISettingsManager settingsManager) : ControllerBase
{
    private readonly ISecurityManager _securityManager = securityManager ?? throw new ArgumentNullException(nameof(securityManager));
    private readonly IQlarissaUserManager _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
    private readonly ISettingsManager _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));

    [HttpPost]
    public async Task<IActionResult> Add([FromQuery] string tickerSymbol, CancellationToken cancellationToken)
    {
        var result = await _securityManager.AddSecurityAsync(tickerSymbol, cancellationToken);

        if(result.IsFailed)
        {
            return Problem(string.Join("; ", result.Errors.Select(e => e.Message)), statusCode: StatusCodes.Status400BadRequest);
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// Gets a security. Graph settings are optional flat query parameters (asTotalReturn, totalReturnBaseValue,
    /// startDate, endDate, start, end); omitted values use their defaults. If none are supplied, the authenticated user's
    /// stored security graph settings are used. Date bounds apply inclusively to price history; missing bounds are unbounded.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<Models.Security.Base.PubliclyTradedSecurityBase>> GetAsync(
        [FromQuery] int id,
        [FromQuery] bool? asTotalReturn,
        [FromQuery] double? totalReturnBaseValue,
        [FromQuery] DateOnly? startDate,
        [FromQuery] DateOnly? endDate,
        [FromQuery] double? start,
        [FromQuery] double? end,
        CancellationToken cancellationToken)
    {
        SecurityGraphSettings? settings = null;
        if (new object?[] { asTotalReturn, totalReturnBaseValue, startDate, endDate, start, end }.Any(value => value is not null))
        {
            var queryModel = new Models.Settings.Graph.SecurityGraphSettings
            {
                AsTotalReturn = asTotalReturn ?? false,
                Bounds = startDate is null && endDate is null && start is null && end is null
                    ? null
                    : new Models.Settings.Bounds { StartDate = startDate, EndDate = endDate, Start = start, End = end }
            };
            if (totalReturnBaseValue is not null)
                queryModel.TotalReturnBaseValue = totalReturnBaseValue.Value;

            foreach (var error in queryModel.Validate(new ValidationContext(queryModel)))
                foreach (var member in error.MemberNames.DefaultIfEmpty(string.Empty))
                    ModelState.AddModelError(member, error.ErrorMessage ?? "Invalid graph settings.");
            if (!ModelState.IsValid)
                return ValidationProblem(ModelState);

            settings = queryModel.ToDomainEntity();
        }

        if (settings is null)
        {
            var user = await _userManager.GetAsync(User);
            if (user.IsFailed)
                return Problem(string.Join("; ", user.Errors.Select(error => error.Message)), statusCode: StatusCodes.Status401Unauthorized);

            var stored = await _settingsManager.GetGraphSettingsAsync(user.Value.Id, [GraphDataSource.Security]);
            settings = stored.OfType<SecurityGraphSettings>().FirstOrDefault() ?? new SecurityGraphSettings();
        }

        var security = await _securityManager.GetSecurityAsync(id, settings, cancellationToken);
        if (security == null)
        {
            return Problem($"Security with ID '{id}' not found.", statusCode: StatusCodes.Status404NotFound);
        }

        var webApiModel = Models.Security.Base.PubliclyTradedSecurityBase.FromDomainEntity(security);
        return Ok(webApiModel);
    }

    /// <summary>
    /// Updates a security from the upstream. 400 with <c>code: "no_new_history"</c> when the upstream had nothing newer
    /// (nothing changed), 503 when the upstream is unreachable, 400 for other failures.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Update([FromQuery] int id, CancellationToken cancellationToken)
    {
        var result = await _securityManager.UpdateSecurityAsync(id, cancellationToken);
        if (result.IsSuccess)
            return Ok();

        var message = string.Join(". ", result.Errors.Select(e => e.Message));
        if (result.HasError<Application.Updates.NetworkUnavailableError>())
            return Problem(message, statusCode: StatusCodes.Status503ServiceUnavailable);
        if (result.HasError<Application.Updates.NoNewHistoryError>())
            return Problem(message, statusCode: StatusCodes.Status400BadRequest,
                extensions: ApiProblemDetails.WithCode(ApiProblemDetails.NoNewHistoryCode));
        return Problem(message, statusCode: StatusCodes.Status400BadRequest);
    }
}