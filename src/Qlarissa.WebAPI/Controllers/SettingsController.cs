using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Qlarissa.Application.Settings;
using Qlarissa.WebAPI.Models.Settings.Graph;

namespace Qlarissa.WebAPI.Controllers;

[ApiController]
[Route("api/[controller]/[action]")]
[Authorize]
public sealed class SettingsController(
    Application.Interfaces.IQlarissaUserManager userManager,
    Application.Interfaces.ISettingsManager settingsManager,
    IOptions<DisplaySettingsOptions> displaySettingsOptions) : ControllerBase
{
    private readonly Application.Interfaces.IQlarissaUserManager _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
    private readonly Application.Interfaces.ISettingsManager _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
    private readonly DisplaySettingsOptions _displaySettingsOptions = displaySettingsOptions.Value;

    /// <summary>
    /// Gets the stored graph settings for the given data sources, e.g. ?dataSources=0&amp;dataSources=1
    /// (values of the GraphDataSource enum). At least one value is required; unknown values are rejected, duplicates are ignored.
    /// Sources without stored settings are omitted from the result.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<IEnumerable<GraphSettingsBase>>> GetGraphSettingsAsync([FromQuery] int[]? dataSources)
    {
        if (dataSources is null || dataSources.Length == 0)
            return InvalidQuery(nameof(dataSources), "At least one data source is required.");

        if (dataSources.Any(source => !Enum.IsDefined((Domain.Settings.Graph.GraphDataSource)source)))
            return InvalidQuery(nameof(dataSources), "Unknown graph data source.");

        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);
        var requested = dataSources.Distinct().Select(source => (Domain.Settings.Graph.GraphDataSource)source).ToArray();
        var graphSettings = await _settingsManager.GetGraphSettingsAsync(user.Value.Id, requested);
        return graphSettings.Select(GraphSettingsBase.FromDomainEntity).ToArray();
    }

    [HttpPut]
    public async Task<IActionResult> AddOrUpdateGraphSettingAsync([FromBody] GraphSettingsBase graphSetting)
    {
        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);
        await _settingsManager.AddOrUpdateGraphSettingAsync(user.Value.Id, graphSetting.ToDomainEntity());
        return Ok();
    }

    [HttpGet]
    [EnableRateLimiting(DisplaySettingsRequestLimits.RateLimitPolicyName)]
    public async Task<ActionResult<Models.Settings.DisplaySettingsSnapshot>>
        GetDisplaySettingsAsync([FromQuery] Domain.Settings.DeviceProfile deviceProfile)
    {
        if (!Enum.IsDefined(deviceProfile))
            return InvalidQuery(nameof(deviceProfile), "Unknown device profile.");

        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);
        var settings = await _settingsManager.GetDisplaySettingsAsync(user.Value.Id, deviceProfile);
        return Ok(new Models.Settings.DisplaySettingsSnapshot(
            _displaySettingsOptions.SyncDebounceMilliseconds,
            _displaySettingsOptions.MaxChangedKeysPerRequest,
            settings.Select(setting =>
                new Models.Settings.DisplaySettingItem(setting.Key, setting.Value)).ToArray()));
    }

    /// <summary>
    /// Applies changed display settings atomically (a null value deletes the key). 400 for an invalid request or setting,
    /// 409 when the per-user quota would be exceeded, 413 for an oversized body, 429 when rate limited.
    /// </summary>
    [HttpPut]
    [EnableRateLimiting(DisplaySettingsRequestLimits.RateLimitPolicyName)]
    public async Task<IActionResult> SyncDisplaySettingsAsync([FromBody] Models.Settings.SyncDisplaySettingsRequest request)
    {
        var user = await _userManager.GetAsync(User);
        if (user.IsFailed)
            return this.ToProblem(user);
        var result = await _settingsManager.SyncDisplaySettingsAsync(
            user.Value.Id,
            request.DeviceProfile,
            request.Changes.Select(change => change.ToDomainEntity()).ToArray());

        return result.IsSuccess ? Ok() : this.ToProblem(result);
    }

    private ActionResult InvalidQuery(string parameter, string message)
    {
        ModelState.AddModelError(parameter, message);
        return ValidationProblem(ModelState);
    }
}
