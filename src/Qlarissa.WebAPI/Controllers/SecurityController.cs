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
            return this.ToProblem(result);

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
        [FromQuery] Models.Settings.Graph.SecurityGraphSettingsQuery graphSettings,
        CancellationToken cancellationToken)
    {
        SecurityGraphSettings settings;
        if (graphSettings.HasAnySettings())
            settings = graphSettings.ToSettings().ToDomainEntity();
        else
        {
            var user = await _userManager.GetAsync(User);
            if (user.IsFailed)
                return this.ToProblem(user);

            var stored = await _settingsManager.GetGraphSettingsAsync(user.Value.Id, [GraphDataSource.Security]);
            settings = stored.OfType<SecurityGraphSettings>().FirstOrDefault() ?? new SecurityGraphSettings();
        }

        var security = await _securityManager.GetSecurityAsync(id, settings, cancellationToken);
        if (security.IsFailed)
            return this.ToProblem(security);

        return Ok(Models.Security.Base.PubliclyTradedSecurityBase.FromDomainEntity(security.Value));
    }

    /// <summary>
    /// Updates a security from the upstream. 400 with code "no_new_history" when the upstream had nothing newer
    /// (nothing changed), 503 when the upstream is unreachable, 400 for other failures.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Update([FromQuery] int id, CancellationToken cancellationToken)
    {
        var result = await _securityManager.UpdateSecurityAsync(id, cancellationToken);
        return result.IsSuccess ? Ok() : this.ToProblem(result);
    }
}