
using Qlarissa.Infrastructure.DB.Entities.Settings.Graph;

namespace Qlarissa.Infrastructure.Tests.DB.Mappers;

public sealed class SettingsTests
{
    [Fact]
    public void GraphSettingsBase_ToDomainEntity_ResolvesType()
    {
        GraphSettingsBase dbEntity = new DividendPayoutGraphSettings();
        var domainEntity = dbEntity.ToDomainEntity() as Domain.Settings.Graph.DividendPayoutGraphSettings;
        Assert.NotNull(domainEntity);
    }

    [Fact]
    public void GraphSettingsBase_FromDomainEntity_ResolvesType()
    {
        Domain.Settings.Graph.GraphSettingBase domainEntity = new Domain.Settings.Graph.DividendPayoutGraphSettings();
        var dbEntity = GraphSettingsBase.FromDomainEntity(domainEntity, "") as DividendPayoutGraphSettings;
        Assert.NotNull(dbEntity);
    }

    [Fact]
    public void SecurityGraph_ToDomainEntity()
    {
        var dbEntity = new SecurityGraphSettings
        {
            UserId = "user-123",
            DataSource = Domain.Settings.Graph.GraphDataSource.Security,
            AsTotalReturn = true,
            TotalReturnBaseValue = 250,
            Bounds = new Infrastructure.DB.Entities.Settings.Bounds { StartDate = new DateOnly(2024, 1, 1) }
        };

        var domainEntity = dbEntity.ToDomainEntity() as Domain.Settings.Graph.SecurityGraphSettings;

        Assert.NotNull(domainEntity);
        Assert.Equal(dbEntity.DataSource, domainEntity.DataSource);
        Assert.Equal(dbEntity.AsTotalReturn, domainEntity.AsTotalReturn);
        Assert.Equal(dbEntity.TotalReturnBaseValue, domainEntity.TotalReturnBaseValue);
        Assert.Equal(dbEntity.Bounds?.StartDate, domainEntity.Bounds?.StartDate);
    }

    [Fact]
    public void SecurityGraph_FromDomainEntity()
    {
        var domainEntity = new Domain.Settings.Graph.SecurityGraphSettings
        {
            Id = 6,
            DataSource = Domain.Settings.Graph.GraphDataSource.Security,
            AsTotalReturn = true,
            TotalReturnBaseValue = 250,
            Bounds = new Domain.Settings.Bounds { StartDate = new DateOnly(2024, 1, 1) }
        };

        var dbEntity = GraphSettingsBase.FromDomainEntity(domainEntity, "user-456") as SecurityGraphSettings;

        Assert.NotNull(dbEntity);
        Assert.Equal("user-456", dbEntity.UserId);
        Assert.Equal(domainEntity.DataSource, dbEntity.DataSource);
        Assert.Equal(domainEntity.AsTotalReturn, dbEntity.AsTotalReturn);
        Assert.Equal(domainEntity.TotalReturnBaseValue, dbEntity.TotalReturnBaseValue);
        Assert.Equal(domainEntity.Bounds?.StartDate, dbEntity.Bounds?.StartDate);
    }

    [Fact]
    public void DividendPayoutGraph_ToDomainEntity()
    {
        GraphSettingsBase dbEntity = new DividendPayoutGraphSettings
        {
            UserId = "user-789",
            DataSource = Domain.Settings.Graph.GraphDataSource.DividendPayouts,
            IsSynchronizedWithSecurityGraph = false,
            Bounds = new Infrastructure.DB.Entities.Settings.Bounds { EndDate = new DateOnly(2024, 1, 1) }
        };

        var domainEntity = Assert.IsType<Domain.Settings.Graph.DividendPayoutGraphSettings>(dbEntity.ToDomainEntity());

        Assert.NotNull(domainEntity);
        Assert.Equal(dbEntity.DataSource, domainEntity.DataSource);
        Assert.False(domainEntity.IsSynchronizedWithSecurityGraph);
        Assert.Equal(dbEntity.Bounds?.EndDate, domainEntity.Bounds?.EndDate);
    }

    [Fact]
    public void DividendPayoutGraph_FromDomainEntity()
    {
        var domainEntity = new Domain.Settings.Graph.DividendPayoutGraphSettings
        {
            Id = 8,
            DataSource = Domain.Settings.Graph.GraphDataSource.DividendPayouts,
            IsSynchronizedWithSecurityGraph = true,
            Bounds = new Domain.Settings.Bounds { EndDate = new DateOnly(2024, 1, 1) }
        };

        var dbEntity = GraphSettingsBase.FromDomainEntity(domainEntity, "user-101") as DividendPayoutGraphSettings;

        Assert.NotNull(dbEntity);
        Assert.Equal("user-101", dbEntity.UserId);
        Assert.Equal(domainEntity.DataSource, dbEntity.DataSource);
        Assert.Equal(domainEntity.IsSynchronizedWithSecurityGraph, dbEntity.IsSynchronizedWithSecurityGraph);
        Assert.Equal(domainEntity.Bounds?.EndDate, dbEntity.Bounds?.EndDate);
    }
}
