using Qlarissa.WebAPI.Models.Settings.Graph;
using System.Text.Json;
using FluentResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using Qlarissa.WebAPI.Controllers;

namespace Qlarissa.WebAPI.Tests;

public class SettingsTests
{
    private static JsonSerializerOptions ApiJsonOptions
    {
        get
        {
            var options = new JsonOptions().JsonSerializerOptions;
            Program.ConfigureGraphSettingsJson(options);
            return options;
        }
    }

    [Theory]
    [InlineData("""{"dataSource":0,"plotType":1,"asTotalReturn":true,"bounds":{"endDate":"2025-01-01"}}""")]
    [InlineData("""{"plotType":1,"asTotalReturn":true,"bounds":{"endDate":"2025-01-01"},"dataSource":0}""")]
    public void SecurityGraphSettings_DeserializeAndMapThroughBase(string json)
    {
        var model = JsonSerializer.Deserialize<GraphSettingsBase>(json, ApiJsonOptions);
        var security = Assert.IsType<SecurityGraphSettings>(model);
        var domain = Assert.IsType<Domain.Settings.Graph.SecurityGraphSettings>(model.ToDomainEntity());
        Assert.True(security.AsTotalReturn);
        Assert.True(domain.AsTotalReturn);
        Assert.Equal(Domain.Settings.Graph.GraphDataSource.Security, domain.DataSource);
        Assert.Equal(new DateOnly(2025, 1, 1), domain.Bounds?.EndDate);
    }

    [Theory]
    [InlineData("""{"dataSource":1,"plotType":1,"isSynchronizedWithSecurityGraph":false,"bounds":{"startDate":"2024-01-01"}}""")]
    [InlineData("""{"plotType":1,"isSynchronizedWithSecurityGraph":false,"bounds":{"startDate":"2024-01-01"},"dataSource":1}""")]
    public void DividendGraphSettings_DeserializeAndMapThroughBase(string json)
    {
        var model = JsonSerializer.Deserialize<GraphSettingsBase>(json, ApiJsonOptions);
        var dividend = Assert.IsType<DividendPayoutGraphSettings>(model);
        var domain = Assert.IsType<Domain.Settings.Graph.DividendPayoutGraphSettings>(model.ToDomainEntity());
        Assert.False(dividend.IsSynchronizedWithSecurityGraph);
        Assert.False(domain.IsSynchronizedWithSecurityGraph);
        Assert.Equal(Domain.Settings.Graph.GraphDataSource.DividendPayouts, domain.DataSource);
        Assert.Equal(new DateOnly(2024, 1, 1), domain.Bounds?.StartDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GraphSettings_RoundTripUsesSingleCamelCaseDiscriminator(bool dividend)
    {
        Domain.Settings.Graph.GraphSettingBase domain = dividend
            ? new Domain.Settings.Graph.DividendPayoutGraphSettings { DataSource = Domain.Settings.Graph.GraphDataSource.DividendPayouts, IsSynchronizedWithSecurityGraph = false }
            : new Domain.Settings.Graph.SecurityGraphSettings { DataSource = Domain.Settings.Graph.GraphDataSource.Security, AsTotalReturn = true };
        var json = JsonSerializer.Serialize(GraphSettingsBase.FromDomainEntity(domain), ApiJsonOptions);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(1, document.RootElement.EnumerateObject().Count(property => property.Name.Equals("dataSource", StringComparison.OrdinalIgnoreCase)));
        Assert.True(document.RootElement.TryGetProperty("dataSource", out _));
        var restored = JsonSerializer.Deserialize<GraphSettingsBase>(json, ApiJsonOptions)!.ToDomainEntity();
        if (dividend)
            Assert.False(Assert.IsType<Domain.Settings.Graph.DividendPayoutGraphSettings>(restored).IsSynchronizedWithSecurityGraph);
        else
            Assert.True(Assert.IsType<Domain.Settings.Graph.SecurityGraphSettings>(restored).AsTotalReturn);
    }

    [Theory]
    [InlineData("""{"dataSource":5}""")]
    [InlineData("""{"dataSource":"0"}""")]
    public void GraphSettings_RejectsInvalidDiscriminators(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<GraphSettingsBase>(json, ApiJsonOptions));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"DataSource":0}""")]
    public void GraphSettings_WithoutDataSource_AreNotAValidSubtype(string json)
    {
        var model = JsonSerializer.Deserialize<GraphSettingsBase>(json, ApiJsonOptions)!;

        var error = Assert.Single(model.Validate(new System.ComponentModel.DataAnnotations.ValidationContext(model)));
        Assert.Equal("Graph settings require a valid dataSource.", error.ErrorMessage);
        Assert.Equal(new[] { "dataSource" }, error.MemberNames);
        Assert.Equal("Graph settings require a valid data source.",
            Assert.Throws<InvalidOperationException>(() => model.ToDomainEntity()).Message);
    }

    [Fact]
    public void GraphSettingsSubtypes_PassTheDataSourceRule()
    {
        GraphSettingsBase[] subtypes = [new SecurityGraphSettings(), new DividendPayoutGraphSettings()];

        Assert.All(subtypes, model => Assert.Empty(model.Validate(new System.ComponentModel.DataAnnotations.ValidationContext(model))));
    }

    [Fact]
    public async Task PutGraphSettings_PassesDerivedValuesToManager()
    {
        var users = new Mock<Application.Interfaces.IQlarissaUserManager>();
        users.Setup(manager => manager.GetAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal>()))
            .ReturnsAsync(Result.Ok(new Domain.QlarissaUser { Id = "user-1" }));
        var settings = new Mock<Application.Interfaces.ISettingsManager>();
        var controller = new SettingsController(users.Object, settings.Object, Options.Create(new Application.Settings.DisplaySettingsOptions()));
        var model = JsonSerializer.Deserialize<GraphSettingsBase>(
            """{"asTotalReturn":true,"dataSource":0,"plotType":1}""", ApiJsonOptions)!;

        Assert.IsType<OkResult>(await controller.AddOrUpdateGraphSettingAsync(model));
        settings.Verify(manager => manager.AddOrUpdateGraphSettingAsync("user-1",
            It.Is<Domain.Settings.Graph.GraphSettingBase>(setting =>
                setting is Domain.Settings.Graph.SecurityGraphSettings && ((Domain.Settings.Graph.SecurityGraphSettings)setting).AsTotalReturn)),
            Times.Once);
    }

    [Fact]
    public void GraphSettingsBase_ToDomainEntity_ResolvesType()
    {
        GraphSettingsBase apiModel = new DividendPayoutGraphSettings();
        var domainEntity = apiModel.ToDomainEntity() as Domain.Settings.Graph.DividendPayoutGraphSettings;
        Assert.NotNull(domainEntity);
    }

    [Fact]
    public void GraphSettingsBase_FromDomainEntity_ResolvesType()
    {
        Domain.Settings.Graph.GraphSettingBase domainEntity = new Domain.Settings.Graph.DividendPayoutGraphSettings();
        var apiModel = GraphSettingsBase.FromDomainEntity(domainEntity) as DividendPayoutGraphSettings;
        Assert.NotNull(apiModel);
    }

    [Fact]
    public void DividendPayoutGraphSettings_ToDomainEntity()
    {
        var apiModel = new DividendPayoutGraphSettings
        {
            IsSynchronizedWithSecurityGraph = false,
            Bounds = new Models.Settings.Bounds { StartDate = new DateOnly(2024, 1, 1) }
        };

        var domainEntity = apiModel.ToDomainEntity();

        Assert.Equal(apiModel.DataSource, domainEntity.DataSource);
        Assert.Equal(apiModel.IsSynchronizedWithSecurityGraph, domainEntity.IsSynchronizedWithSecurityGraph);
        Assert.Equal(apiModel.Bounds?.StartDate, domainEntity.Bounds?.StartDate);
    }

    [Fact]
    public void DividendPayoutGraphSettings_FromDomainEntity()
    {
        var domainEntity = new Domain.Settings.Graph.DividendPayoutGraphSettings
        {
            Id = 7,
            DataSource = Domain.Settings.Graph.GraphDataSource.DividendPayouts,
            IsSynchronizedWithSecurityGraph = false,
            Bounds = new Domain.Settings.Bounds { StartDate = new DateOnly(2024, 1, 1) }
        };

        var apiModel = GraphSettingsBase.FromDomainEntity(domainEntity) as DividendPayoutGraphSettings;

        Assert.NotNull(apiModel);
        Assert.Equal(domainEntity.DataSource, apiModel.DataSource);
        Assert.Equal(domainEntity.IsSynchronizedWithSecurityGraph, apiModel.IsSynchronizedWithSecurityGraph);
        Assert.Equal(domainEntity.Bounds?.StartDate, apiModel.Bounds?.StartDate);
    }

    [Fact]
    public void SecurityGraphSettings_ToDomainEntity()
    {
        var apiModel = new SecurityGraphSettings
        {
            AsTotalReturn = true,
            TotalReturnBaseValue = 250,
            Bounds = new Models.Settings.Bounds { EndDate = new DateOnly(2025, 1, 1) }
        };

        var domainEntity = apiModel.ToDomainEntity();

        Assert.Equal(apiModel.DataSource, domainEntity.DataSource);
        Assert.Equal(apiModel.AsTotalReturn, domainEntity.AsTotalReturn);
        Assert.Equal(250, domainEntity.TotalReturnBaseValue);
        Assert.Equal(apiModel.Bounds?.EndDate, domainEntity.Bounds?.EndDate);
    }

    [Fact]
    public void SecurityGraphSettings_FromDomainEntity()
    {
        var domainEntity = new Domain.Settings.Graph.SecurityGraphSettings
        {
            Id = 5,
            DataSource = Domain.Settings.Graph.GraphDataSource.Security,
            AsTotalReturn = true,
            TotalReturnBaseValue = 250,
            Bounds = new Domain.Settings.Bounds { EndDate = new DateOnly(2025, 1, 1) }
        };

        var apiModel = GraphSettingsBase.FromDomainEntity(domainEntity) as SecurityGraphSettings;

        Assert.NotNull(apiModel);
        Assert.Equal(domainEntity.DataSource, apiModel.DataSource);
        Assert.Equal(domainEntity.AsTotalReturn, apiModel.AsTotalReturn);
        Assert.Equal(250, apiModel.TotalReturnBaseValue);
        Assert.Equal(domainEntity.Bounds?.EndDate, apiModel.Bounds?.EndDate);
    }
}
