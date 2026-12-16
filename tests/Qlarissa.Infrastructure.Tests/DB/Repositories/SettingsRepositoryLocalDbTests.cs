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
}
