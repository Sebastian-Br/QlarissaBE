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
            return BadRequest(string.Join("; ", result.Errors.Select(e => e.Message)));
        }

        return Ok(result.Value);
    }

    [HttpGet]
    public async Task<ActionResult<Models.Security.Base.PubliclyTradedSecurityBase>> GetAsync([FromQuery] GetSecurityRequest request, CancellationToken cancellationToken)
    {
        var settings = request.SecurityGraphSettings?.ToDomainEntity();
        if (settings is null)
        {
            var user = await _userManager.GetAsync(User);
            if (user.IsFailed)
                return Unauthorized(string.Join("; ", user.Errors.Select(error => error.Message)));

            settings = (SecurityGraphSettings)await _settingsManager.GetGraphSettingAsync(user.Value.Id, GraphDataSource.Security);
        }

        var security = await _securityManager.GetSecurityAsync(request.Id, settings, cancellationToken);
        if (security == null)
        {
            return NotFound($"Security with ID '{request.Id}' not found.");
        }

        var webApiModel = Models.Security.Base.PubliclyTradedSecurityBase.FromDomainEntity(security);
        return Ok(webApiModel);
    }

    [HttpPost]
    public async Task<ActionResult<FluentResults.Result>> Update([FromQuery] int id, CancellationToken cancellationToken)
    {
        var result = await _securityManager.UpdateSecurityAsync(id, cancellationToken);
        if (result.IsFailed)
        {
            return BadRequest(string.Join(". ", result.Errors.Select(e => e.Message)));
        }
        return Ok();
    }
}