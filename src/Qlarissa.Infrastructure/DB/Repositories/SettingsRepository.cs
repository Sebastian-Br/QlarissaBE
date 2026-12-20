using System.Data;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Qlarissa.Application.Repositories;
using Qlarissa.Infrastructure.DB.Entities.Settings.Graph;
using Qlarissa.Infrastructure.DB.Entities.Settings;

namespace Qlarissa.Infrastructure.DB.Repositories;

public sealed class SettingsRepository(ApplicationDbContext context) : ISettingsRepository
{
    private readonly ApplicationDbContext _context = context;

    public async Task AddOrUpdateGraphSettingAsync(string userId, Domain.Settings.Graph.GraphSettingBase graphSetting)
    {
        var existingEntity = await _context.GraphSettings
                                .FirstOrDefaultAsync(x => x.UserId == userId && (int)x.DataSource == (int)graphSetting.DataSource);

        var incomingDbEntity = GraphSettingsBase.FromDomainEntity(graphSetting, userId);
        if (existingEntity is null)
        {
            _context.GraphSettings.Add(incomingDbEntity);
            await _context.SaveChangesAsync();
            return;
        }

        existingEntity.UpdateFromDbEntity(incomingDbEntity);
        await _context.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<Domain.Settings.Graph.GraphSettingBase>> GetGraphSettingsAsync(string userId, IReadOnlyCollection<Domain.Settings.Graph.GraphDataSource> dataSources)
    {
        var requested = dataSources.Select(source => (int)source).Distinct().ToArray();
        var dbEntities = await _context.GraphSettings
                                    .AsNoTracking()
                                    .Where(x => x.UserId == userId && requested.Contains((int)x.DataSource))
                                    .ToListAsync();

        return dbEntities.Select(x => x.ToDomainEntity()).ToArray();
    }

    public async Task<IReadOnlyList<Domain.Settings.DisplaySetting>> GetDisplaySettingsAsync(
        string userId,
        Domain.Settings.DeviceProfile deviceProfile)
    {
        var storedSettings = await _context.DisplaySettings
            .AsNoTracking()
            .Where(setting => setting.UserId == userId && setting.DeviceProfile == deviceProfile)
            .Select(setting => new { setting.Key, setting.Value })
            .ToListAsync();

        return storedSettings
            .Select(setting => new Domain.Settings.DisplaySetting(setting.Key, setting.Value))
            .ToList();
    }

    public async Task<Result> SyncDisplaySettingsAsync(
        string userId,
        Domain.Settings.DeviceProfile deviceProfile,
        IReadOnlyCollection<Domain.Settings.DisplaySettingChange> changes,
        int maxRowsPerUser)
    {
        if (changes.Count == 0)
            return Result.Ok();

        // Serializable: the quota counts all of the user's rows, so no concurrent sync may add rows between this read and the save.
        await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var userSettings = await _context.DisplaySettings
            .Where(setting => setting.UserId == userId)
            .ToListAsync();

        var userRowCountAfterChanges = ApplyDisplaySettingChanges(userId, deviceProfile, changes, userSettings);
        if (userRowCountAfterChanges > maxRowsPerUser)
        {
            // Nothing is saved: the staged changes are never written and the transaction is rolled back when it is disposed.
            return Result.Fail(new Application.Settings.DisplaySettingsQuotaExceededError(maxRowsPerUser));
        }

        await _context.SaveChangesAsync();
        await transaction.CommitAsync();
        return Result.Ok();
    }

    /// <summary>
    /// Stages the changes for one device profile, in the given order: a null value deletes the key, any other value updates or adds it.
    /// Returns how many settings the user has across all device profiles once the changes are applied.
    /// </summary>
    private int ApplyDisplaySettingChanges(
        string userId,
        Domain.Settings.DeviceProfile deviceProfile,
        IReadOnlyCollection<Domain.Settings.DisplaySettingChange> changes,
        IReadOnlyCollection<UserDisplaySetting> userSettings)
    {
        var profileSettings = userSettings
            .Where(setting => setting.DeviceProfile == deviceProfile)
            .ToDictionary(setting => setting.Key, StringComparer.Ordinal);
        var otherProfilesRowCount = userSettings.Count - profileSettings.Count;

        foreach (var change in changes)
        {
            if (change.Value is null)
            {
                if (profileSettings.Remove(change.Key, out var removed))
                    _context.DisplaySettings.Remove(removed);
            }
            else if (profileSettings.TryGetValue(change.Key, out var existing))
            {
                existing.Value = change.Value;
            }
            else
            {
                var added = new UserDisplaySetting
                {
                    UserId = userId,
                    DeviceProfile = deviceProfile,
                    Key = change.Key,
                    Value = change.Value
                };
                profileSettings.Add(change.Key, added);
                _context.DisplaySettings.Add(added);
            }
        }

        return otherProfilesRowCount + profileSettings.Count;
    }
}
