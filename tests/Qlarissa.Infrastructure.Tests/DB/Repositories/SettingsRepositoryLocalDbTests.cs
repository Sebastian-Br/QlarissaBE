using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Qlarissa.Domain.Settings;
using Qlarissa.Domain.Settings.Graph;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Repositories;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>Throw-away LocalDB database per test class instance; tests return early when LocalDB is unavailable.</summary>
public sealed class SettingsRepositoryLocalDbTests : IAsyncLifetime
{
    private const string Server = "(localdb)\\MSSQLLocalDB";
    private const string UserId = "graph-settings-user";
    private readonly string _database = "QlarissaTest_" + Guid.NewGuid().ToString("N");
    private bool _available;

    private string ConnectionString => $"Server={Server};Database={_database};Integrated Security=true;TrustServerCertificate=true;Encrypt=false;Connect Timeout=10";

    public async Task InitializeAsync()
    {
        try
        {
            await using var master = new SqlConnection($"Server={Server};Database=master;Integrated Security=true;TrustServerCertificate=true;Encrypt=false;Connect Timeout=10");
            await master.OpenAsync();
            await using var cmd = master.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{_database}]";
            await cmd.ExecuteNonQueryAsync();
            _available = true;
        }
        catch (Exception)
        {
            _available = false;
        }
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection($"Server={Server};Database=master;Integrated Security=true;TrustServerCertificate=true;Encrypt=false");
        await master.OpenAsync();
        await using var cmd = master.CreateCommand();
        cmd.CommandText = $"ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]";
        await cmd.ExecuteNonQueryAsync();
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(ConnectionString).Options);

    private async Task SaveAsync(GraphSettingBase settings)
    {
        await using var context = NewContext();
        await new SettingsRepository(context).AddOrUpdateGraphSettingAsync(UserId, settings);
    }

    private async Task<SecurityGraphSettings> LoadSecuritySettingsAsync()
    {
        await using var context = NewContext();
        var stored = await new SettingsRepository(context).GetGraphSettingsAsync(UserId, [GraphDataSource.Security]);
        return Assert.IsType<SecurityGraphSettings>(Assert.Single(stored));
    }

    private static SecurityGraphSettings SecuritySettings(bool asTotalReturn, Bounds? bounds) => new()
    {
        DataSource = GraphDataSource.Security,
        PlotType = PlotType.Line,
        AsTotalReturn = asTotalReturn,
        TotalReturnBaseValue = asTotalReturn ? 250 : 100,
        Bounds = bounds
    };

    [Fact]
    public async Task AddOrUpdate_PersistsEveryBoundsTransition()
    {
        if (!_available) return;
        await using (var context = NewContext())
            await context.Database.MigrateAsync();

        await SaveAsync(SecuritySettings(asTotalReturn: false, bounds: null));
        Assert.Null((await LoadSecuritySettingsAsync()).Bounds);

        await SaveAsync(SecuritySettings(asTotalReturn: true, new Bounds { StartDate = new DateOnly(2024, 1, 1), End = 5 }));
        var withBounds = await LoadSecuritySettingsAsync();
        Assert.True(withBounds.AsTotalReturn);
        Assert.Equal(250, withBounds.TotalReturnBaseValue);
        Assert.Equal(new DateOnly(2024, 1, 1), withBounds.Bounds?.StartDate);
        Assert.Equal(5, withBounds.Bounds?.End);

        await SaveAsync(SecuritySettings(asTotalReturn: true, new Bounds { EndDate = new DateOnly(2025, 1, 1) }));
        var changedBounds = await LoadSecuritySettingsAsync();
        Assert.Null(changedBounds.Bounds?.StartDate);
        Assert.Equal(new DateOnly(2025, 1, 1), changedBounds.Bounds?.EndDate);
        Assert.Null(changedBounds.Bounds?.End);

        await SaveAsync(SecuritySettings(asTotalReturn: false, bounds: null));
        var cleared = await LoadSecuritySettingsAsync();
        Assert.False(cleared.AsTotalReturn);
        Assert.Null(cleared.Bounds);
    }

    private const string OtherUserId = "other-display-user";

    private async Task<FluentResults.Result> SyncAsync(DeviceProfile profile, int maxRowsPerUser, params DisplaySettingChange[] changes)
    {
        await using var context = NewContext(new TransactionRecorder());
        return await new SettingsRepository(context).SyncDisplaySettingsAsync(UserId, profile, changes, maxRowsPerUser);
    }

    private async Task<List<(DeviceProfile Profile, string Key, string Value)>> StoredDisplaySettingsAsync(string userId = UserId)
    {
        await using var context = NewContext();
        var rows = await context.DisplaySettings.Where(setting => setting.UserId == userId).ToListAsync();
        return rows.Select(setting => (setting.DeviceProfile, setting.Key, setting.Value)).OrderBy(row => row.DeviceProfile).ThenBy(row => row.Key, StringComparer.Ordinal).ToList();
    }

    private async Task MigrateAsync()
    {
        await using var context = NewContext();
        await context.Database.MigrateAsync();
    }

    [Fact]
    public async Task SyncDisplaySettings_AddsUpdatesAndDeletesWithinTheProfileOnly()
    {
        if (!_available) return;
        await MigrateAsync();
        Assert.True((await SyncAsync(DeviceProfile.Desktop, 10, new("a", "1"), new("b", "1"), new("keep", "d"))).IsSuccess);
        Assert.True((await SyncAsync(DeviceProfile.Mobile, 10, new DisplaySettingChange("a", "m"))).IsSuccess);

        var result = await SyncAsync(DeviceProfile.Desktop, 10, new("a", "2"), new("b", null), new("missing", null), new("c", "new"));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [(DeviceProfile.Desktop, "a", "2"), (DeviceProfile.Desktop, "c", "new"), (DeviceProfile.Desktop, "keep", "d"), (DeviceProfile.Mobile, "a", "m")],
            await StoredDisplaySettingsAsync());
    }

    [Fact]
    public async Task SyncDisplaySettings_AppliesChangesInOrder_IncludingRepeatedKeys()
    {
        if (!_available) return;
        await MigrateAsync();

        Assert.True((await SyncAsync(DeviceProfile.Desktop, 10, new("a", "1"), new("a", "2"), new("b", "1"), new("b", null), new("c", null), new("c", "3"))).IsSuccess);

        Assert.Equal([(DeviceProfile.Desktop, "a", "2"), (DeviceProfile.Desktop, "c", "3")], await StoredDisplaySettingsAsync());
    }

    [Fact]
    public async Task SyncDisplaySettings_QuotaCountsAllProfilesOfTheUser_AfterApplyingTheWholeBatch()
    {
        if (!_available) return;
        await MigrateAsync();
        await using (var context = NewContext())
        {
            await new SettingsRepository(context).SyncDisplaySettingsAsync(OtherUserId, DeviceProfile.Desktop, [new("x", "1"), new("y", "1"), new("z", "1")], 3);
        }
        Assert.True((await SyncAsync(DeviceProfile.Mobile, 3, new DisplaySettingChange("m", "1"))).IsSuccess);

        // Exactly at the limit (other users do not count); deleting in the same batch frees room for an addition.
        Assert.True((await SyncAsync(DeviceProfile.Desktop, 3, new("a", "1"), new("b", "1"))).IsSuccess);
        Assert.True((await SyncAsync(DeviceProfile.Desktop, 3, new("c", "1"), new("a", null))).IsSuccess);
        // Updating an existing key does not count as a new row.
        Assert.True((await SyncAsync(DeviceProfile.Mobile, 3, new DisplaySettingChange("m", "2"))).IsSuccess);

        Assert.Equal(
            [(DeviceProfile.Desktop, "b", "1"), (DeviceProfile.Desktop, "c", "1"), (DeviceProfile.Mobile, "m", "2")],
            await StoredDisplaySettingsAsync());
    }

    [Fact]
    public async Task SyncDisplaySettings_OverQuota_FailsAndSavesNothingFromTheBatch()
    {
        if (!_available) return;
        await MigrateAsync();
        Assert.True((await SyncAsync(DeviceProfile.Desktop, 2, new("a", "1"), new("b", "1"))).IsSuccess);
        var before = await StoredDisplaySettingsAsync();

        var recorder = new TransactionRecorder();
        FluentResults.Result result;
        await using (var context = NewContext(recorder))
        {
            result = await new SettingsRepository(context).SyncDisplaySettingsAsync(UserId, DeviceProfile.Mobile,
                [new("a", "changed-elsewhere"), new("new", "1")], 2);
        }

        var error = Assert.IsType<Application.Settings.DisplaySettingsQuotaExceededError>(Assert.Single(result.Errors));
        Assert.Equal(new Application.Settings.DisplaySettingsQuotaExceededError(2).Message, error.Message);
        Assert.Equal(before, await StoredDisplaySettingsAsync());
        Assert.Equal([System.Data.IsolationLevel.Serializable], recorder.StartedIsolationLevels);
        Assert.Equal(0, recorder.Commits);
    }

    [Fact]
    public async Task SyncDisplaySettings_RunsInOneSerializableTransaction_AndSkipsEmptyBatches()
    {
        if (!_available) return;
        await MigrateAsync();

        var recorder = new TransactionRecorder();
        await using (var context = NewContext(recorder))
        {
            var repository = new SettingsRepository(context);
            Assert.True((await repository.SyncDisplaySettingsAsync(UserId, DeviceProfile.Desktop, [], 1)).IsSuccess);
            Assert.Empty(recorder.StartedIsolationLevels);

            Assert.True((await repository.SyncDisplaySettingsAsync(UserId, DeviceProfile.Desktop, [new("a", "1")], 1)).IsSuccess);
        }

        Assert.Equal([System.Data.IsolationLevel.Serializable], recorder.StartedIsolationLevels);
        Assert.Equal(1, recorder.Commits);
    }

    private ApplicationDbContext NewContext(TransactionRecorder recorder) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(ConnectionString).AddInterceptors(recorder).Options);

    private sealed class TransactionRecorder : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor
    {
        public List<System.Data.IsolationLevel> StartedIsolationLevels { get; } = [];
        public int Commits { get; private set; }

        public override ValueTask<System.Data.Common.DbTransaction> TransactionStartedAsync(System.Data.Common.DbConnection connection,
            Microsoft.EntityFrameworkCore.Diagnostics.TransactionEndEventData eventData, System.Data.Common.DbTransaction result, CancellationToken cancellationToken = default)
        {
            StartedIsolationLevels.Add(result.IsolationLevel);
            return ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(System.Data.Common.DbTransaction transaction,
            Microsoft.EntityFrameworkCore.Diagnostics.TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Commits++;
            return Task.CompletedTask;
        }
    }
}
