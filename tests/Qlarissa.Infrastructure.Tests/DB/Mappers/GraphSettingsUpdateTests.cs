using Microsoft.EntityFrameworkCore;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Entities.Settings;
using Qlarissa.Infrastructure.DB.Entities.Settings.Graph;

namespace Qlarissa.Infrastructure.Tests.DB.Mappers;

public sealed class GraphSettingsUpdateTests
{
    private static SecurityGraphSettings StoredSecuritySettings(Bounds? bounds) => new()
    {
        UserId = "user-1",
        DataSource = Domain.Settings.Graph.GraphDataSource.Security,
        PlotType = Domain.Settings.Graph.PlotType.Line,
        AsTotalReturn = false,
        TotalReturnBaseValue = 100,
        Bounds = bounds
    };

    [Fact]
    public void SecuritySettings_CopyEverySettingButTheKey()
    {
        var stored = StoredSecuritySettings(bounds: null);
        var incoming = new SecurityGraphSettings
        {
            UserId = "other-user",
            DataSource = Domain.Settings.Graph.GraphDataSource.DividendPayouts,
            PlotType = Domain.Settings.Graph.PlotType.Candlestick,
            AsTotalReturn = true,
            TotalReturnBaseValue = 250,
            Bounds = new Bounds { StartDate = new DateOnly(2024, 1, 1), EndDate = new DateOnly(2024, 2, 1), Start = 1, End = 2 }
        };

        UpdateLikeTheRepository(stored, incoming);

        Assert.Equal("user-1", stored.UserId);
        Assert.Equal(Domain.Settings.Graph.GraphDataSource.Security, stored.DataSource);
        Assert.Equal(Domain.Settings.Graph.PlotType.Candlestick, stored.PlotType);
        Assert.True(stored.AsTotalReturn);
        Assert.Equal(250, stored.TotalReturnBaseValue);
        Assert.NotNull(stored.Bounds);
        Assert.NotSame(incoming.Bounds, stored.Bounds);
        Assert.Equal(new DateOnly(2024, 1, 1), stored.Bounds.StartDate);
        Assert.Equal(new DateOnly(2024, 2, 1), stored.Bounds.EndDate);
        Assert.Equal(1, stored.Bounds.Start);
        Assert.Equal(2, stored.Bounds.End);
    }

    [Fact]
    public void DividendPayoutSettings_CopyEverySettingButTheKey()
    {
        var stored = new DividendPayoutGraphSettings
        {
            UserId = "user-1",
            DataSource = Domain.Settings.Graph.GraphDataSource.DividendPayouts,
            IsSynchronizedWithSecurityGraph = true
        };
        var incoming = new DividendPayoutGraphSettings
        {
            PlotType = Domain.Settings.Graph.PlotType.Candlestick,
            IsSynchronizedWithSecurityGraph = false,
            Bounds = new Bounds { End = 3 }
        };

        UpdateLikeTheRepository(stored, incoming);

        Assert.Equal("user-1", stored.UserId);
        Assert.Equal(Domain.Settings.Graph.PlotType.Candlestick, stored.PlotType);
        Assert.False(stored.IsSynchronizedWithSecurityGraph);
        Assert.Equal(3, stored.Bounds?.End);
    }

    [Fact]
    public void Bounds_ChangeAndClear()
    {
        GraphSettingsBase stored = StoredSecuritySettings(new Bounds { StartDate = new DateOnly(2024, 1, 1), End = 5 });

        UpdateLikeTheRepository(stored, StoredSecuritySettings(new Bounds { EndDate = new DateOnly(2025, 1, 1) }));
        Assert.NotNull(stored.Bounds);
        Assert.Null(stored.Bounds.StartDate);
        Assert.Equal(new DateOnly(2025, 1, 1), stored.Bounds.EndDate);
        Assert.Null(stored.Bounds.End);

        UpdateLikeTheRepository(stored, StoredSecuritySettings(bounds: null));
        Assert.Null(stored.Bounds);
    }

    [Fact]
    public void Bounds_AreUpdatedInPlaceOnTheTrackedOwnedEntity()
    {
        using var context = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=unused;Database=unused").Options);
        GraphSettingsBase stored = StoredSecuritySettings(new Bounds { StartDate = new DateOnly(2024, 1, 1) });
        context.Attach(stored);
        var trackedBounds = stored.Bounds;

        UpdateLikeTheRepository(stored, StoredSecuritySettings(new Bounds { EndDate = new DateOnly(2025, 1, 1) }));
        context.ChangeTracker.DetectChanges();

        Assert.Same(trackedBounds, stored.Bounds);
        var boundsEntry = context.Entry(stored).Reference(settings => settings.Bounds).TargetEntry!;
        Assert.Equal(EntityState.Modified, boundsEntry.State);
        Assert.True(boundsEntry.Property(nameof(Bounds.StartDate)).IsModified);
        Assert.True(boundsEntry.Property(nameof(Bounds.EndDate)).IsModified);
        Assert.False(boundsEntry.Property(nameof(Bounds.Start)).IsModified);
    }

    [Fact]
    public void MismatchedSubtype_IsRejected()
    {
        var stored = StoredSecuritySettings(bounds: null);

        var exception = Assert.Throws<NotImplementedException>(() => UpdateLikeTheRepository(stored, new DividendPayoutGraphSettings()));

        Assert.Equal("This GraphSettings type is unsupported " + typeof(DividendPayoutGraphSettings), exception.Message);
    }

    /// <summary>The repository only knows the stored and incoming settings by their base type.</summary>
    private static void UpdateLikeTheRepository(GraphSettingsBase stored, GraphSettingsBase incoming) =>
        stored.UpdateFromDbEntity(incoming);
}
