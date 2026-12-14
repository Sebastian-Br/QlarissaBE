using Qlarissa.Domain.Settings;
using Qlarissa.Domain.Settings.Graph;
using FluentResults;

namespace Qlarissa.Application.Interfaces;

public interface ISettingsManager
{
    /// <summary>
    /// Gets the user's stored graph settings for the requested data sources. Sources without stored settings are omitted.
    /// </summary>
    Task<IReadOnlyList<GraphSettingBase>> GetGraphSettingsAsync(string userId, IReadOnlyCollection<GraphDataSource> dataSources);

    Task AddOrUpdateGraphSettingAsync(string userId, GraphSettingBase graphSetting);

    Task<IReadOnlyList<DisplaySetting>> GetDisplaySettingsAsync(string userId, DeviceProfile deviceProfile);

    /// <summary>
    /// Applies the changes atomically. Fails with <see cref="Settings.DisplaySettingsQuotaExceededError"/> when the per-user
    /// quota would be exceeded, or with a plain error when a key or value violates the stored limits.
    /// </summary>
    Task<Result> SyncDisplaySettingsAsync(
        string userId,
        DeviceProfile deviceProfile,
        IReadOnlyCollection<DisplaySettingChange> changes);
}
