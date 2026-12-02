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

    Task<Result> SyncDisplaySettingsAsync(
        string userId,
        DeviceProfile deviceProfile,
        IReadOnlyCollection<DisplaySettingChange> changes);
}
