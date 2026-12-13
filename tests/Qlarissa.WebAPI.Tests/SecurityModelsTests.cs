
namespace Qlarissa.WebAPI.Tests;

public class SecurityModelsTests
{
    [Fact]
    public void DailyPrices_FromDomainEntity()
    {
        Domain.Securities.MarketData.DailyPrice domainEntity = new()
        {
            Open = 10.0,
            Close = 9.9,
            High = 10.24,
            Low = 9.89,
            Average = 9.95,
            Date = new DateOnly(2022, 8, 30)
        };

        var apiModel = Models.Security.MarketData.DailyPrice.FromDomainEntity(domainEntity);

        Assert.NotNull(apiModel);
        Assert.Equal(domainEntity.Open, apiModel.Open);
        Assert.Equal(domainEntity.Close, apiModel.Close);
        Assert.Equal(domainEntity.High, apiModel.High);
        Assert.Equal(domainEntity.Low, apiModel.Low);
        Assert.Equal(domainEntity.Average, apiModel.Average);
        Assert.Equal(domainEntity.Date, apiModel.Date);
    }

    [Fact]
    public void DailyPrice_SerializedJson_HasNoId()
    {
        var apiModel = Models.Security.MarketData.DailyPrice.FromDomainEntity(new Domain.Securities.MarketData.DailyPrice
        {
            Open = 1,
            Close = 2,
            High = 3,
            Low = 0.5,
            Average = 1.5,
            Date = new DateOnly(2022, 8, 30)
        });

        var json = System.Text.Json.JsonSerializer.Serialize(apiModel, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        using var document = System.Text.Json.JsonDocument.Parse(json);

        Assert.False(document.RootElement.TryGetProperty("id", out _));
        Assert.Equal(
            ["average", "close", "date", "high", "low", "open"],
            document.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray());
    }

    [Fact]
    public void DividendPayout_FromDomainEntity()
    {
        Domain.Securities.MarketData.DividendPayout domainEntity = new()
        {
            Id = 1,
            PayoutDate = new DateOnly(2022, 8, 30),
            PayoutAmount = 1.2
        };

        var apiModel = Models.Security.MarketData.DividendPayout.FromDomainEntity(domainEntity);

        Assert.NotNull(apiModel);
        Assert.Equal(domainEntity.Id, apiModel.Id);
        Assert.Equal(domainEntity.PayoutDate, apiModel.PayoutDate);
        Assert.Equal(domainEntity.PayoutAmount, apiModel.PayoutAmount);
    }

    [Fact]
    public void Split_FromDomainEntity()
    {
        Domain.Securities.MarketData.Split domainEntity = new()
        {
            Id = 1,
            Date = new DateOnly(2022, 8, 30),
            SplitRatio = 2.0
        };

        var apiModel = Models.Security.MarketData.Split.FromDomainEntity(domainEntity);

        Assert.NotNull(apiModel);
        Assert.Equal(domainEntity.Id, apiModel.Id);
        Assert.Equal(domainEntity.Date, apiModel.Date);
        Assert.Equal(domainEntity.SplitRatio, apiModel.SplitRatio);
    }

    /// <summary>
    /// Only tests the shared PubliclyTradedSecurityBase properties.
    /// </summary>
    [Fact]
    public void PubliclyTradedSecurityBase_FromDomainEntity()
    {
        Domain.Securities.Stock domainEntity = new()
        {
            Id = 1,
            Name = "Some Company Inc.",
            ShortName = "Some Company",
            Currency = new Domain.Currency()
            {
                Id = 2,
                Symbol = "USD",
                Name = "United States Dollar"
            },
            SecurityType = Domain.Securities.Base.SecurityType.Stock,
            Exchange = new Domain.Securities.Exchange { Name = "Exchange", ShortName = "EXCHG" },
            Symbol = "SOCO",
            PriceHistory = GeneratePriceHistoryDomainEntity(),
            Price = 102.7,
            PriceLastUpdatedTime = DateTime.UtcNow,
            // PriceHistoryLastDataPointDate = new DateOnly(2022, 8, 30), -- duplicated not required for presentation layer
            LastUpdatedTimeUtc = new DateTime(2022, 8, 30, 12, 0, 0, DateTimeKind.Utc)
        };

        var apiModel = Models.Security.Base.PubliclyTradedSecurityBase.FromDomainEntity(domainEntity);

        Assert.NotNull(apiModel);
        Assert.Equal(domainEntity.Id, apiModel.Id);
        Assert.Equal(domainEntity.Name, apiModel.Name);
        Assert.Equal(domainEntity.ShortName, apiModel.ShortName);
        Assert.Equal(domainEntity.Currency.Id, apiModel.Currency.Id);
        Assert.Equal(domainEntity.Currency.Symbol, apiModel.Currency.Symbol);
        Assert.Equal(domainEntity.Currency.Name, apiModel.Currency.Name);
        Assert.Equal(domainEntity.SecurityType, apiModel.SecurityType);
        Assert.Equal(domainEntity.Exchange.Name, apiModel.Exchange.Name);
        Assert.Equal(domainEntity.Exchange.ShortName, apiModel.Exchange.ShortName);
        Assert.Equal(domainEntity.Symbol, apiModel.Symbol);

        var apiModelPriceHistoryArray = apiModel.PriceHistory.ToArray();
        var domainEntityPriceHistoryArray = domainEntity.PriceHistory.ToArray();

        for (int i = 0; i < domainEntity.PriceHistory.Count; i++)
        {
            Assert.Equal(domainEntityPriceHistoryArray[i].Open, apiModelPriceHistoryArray[i].Open);
            Assert.Equal(domainEntityPriceHistoryArray[i].Close, apiModelPriceHistoryArray[i].Close);
            Assert.Equal(domainEntityPriceHistoryArray[i].High, apiModelPriceHistoryArray[i].High);
            Assert.Equal(domainEntityPriceHistoryArray[i].Low, apiModelPriceHistoryArray[i].Low);
            Assert.Equal(domainEntityPriceHistoryArray[i].Average, apiModelPriceHistoryArray[i].Average);
            Assert.Equal(domainEntityPriceHistoryArray[i].Date, apiModelPriceHistoryArray[i].Date);
        }

        Assert.Equal(domainEntity.Price, apiModel.Price);
        Assert.Equal(domainEntity.PriceLastUpdatedTime, apiModel.PriceLastUpdatedTime);
        Assert.Equal(domainEntity.LastUpdatedTimeUtc, apiModel.LastUpdatedTimeUtc);
    }

    [Fact]
    public void Stock_FromDomainEntity()
    {
        Domain.Securities.Stock domainEntity = new()
        {
            Id = 1,
            Name = "Some Company Inc.",
            ShortName = "Some Company",
            Currency = new Domain.Currency()
            {
                Id = 2,
                Symbol = "USD",
                Name = "United States Dollar"
            },
            SecurityType = Domain.Securities.Base.SecurityType.Stock,
            Exchange = new Domain.Securities.Exchange { Name = "Exchange", ShortName = "EXCHG" },
            Symbol = "SOCO",
            PriceHistory = GeneratePriceHistoryDomainEntity(),
            Price = 102.7,
            PriceLastUpdatedTime = DateTime.UtcNow,
            // PriceHistoryLastDataPointDate = new DateOnly(2022, 8, 30), -- duplicated not required for presentation layer
            LastUpdatedTimeUtc = new DateTime(2022, 8, 30, 12, 0, 0, DateTimeKind.Utc),
            ISIN = "US1234567890",
            InvestorRelationsURL = "https://www.somecompany.com/investors",
            BusinessSummary = "Some Company is a leading acceptor of your cash.",
            SharesOutstanding = 1000000,
            DividendRate = 1.5,
            TargetMeanPrice = 120.0,
            RecommendationMean = 2.0,
            DividendPayouts = GenerateDividendHistory(),
            Splits = GenerateSplitHistory()
        };

        var apiModel = Models.Security.Base.PubliclyTradedSecurityBase.FromDomainEntity(domainEntity) as Models.Security.Stock;

        Assert.NotNull(apiModel);
        Assert.Equal(domainEntity.Id, apiModel.Id);
        Assert.Equal(domainEntity.Name, apiModel.Name);
        Assert.Equal(domainEntity.ShortName, apiModel.ShortName);
        Assert.Equal(domainEntity.Currency.Id, apiModel.Currency.Id);
        Assert.Equal(domainEntity.Currency.Symbol, apiModel.Currency.Symbol);
        Assert.Equal(domainEntity.Currency.Name, apiModel.Currency.Name);
        Assert.Equal(domainEntity.SecurityType, apiModel.SecurityType);
        Assert.Equal(domainEntity.Exchange.Name, apiModel.Exchange.Name);
        Assert.Equal(domainEntity.Exchange.ShortName, apiModel.Exchange.ShortName);
        Assert.Equal(domainEntity.Symbol, apiModel.Symbol);

        var apiModelPriceHistoryArray = apiModel.PriceHistory.ToArray();
        var domainEntityPriceHistoryArray = domainEntity.PriceHistory.ToArray();

        for (int i = 0; i < domainEntity.PriceHistory.Count; i++)
        {
            Assert.Equal(domainEntityPriceHistoryArray[i].Open, apiModelPriceHistoryArray[i].Open);
            Assert.Equal(domainEntityPriceHistoryArray[i].Close, apiModelPriceHistoryArray[i].Close);
            Assert.Equal(domainEntityPriceHistoryArray[i].High, apiModelPriceHistoryArray[i].High);
            Assert.Equal(domainEntityPriceHistoryArray[i].Low, apiModelPriceHistoryArray[i].Low);
            Assert.Equal(domainEntityPriceHistoryArray[i].Average, apiModelPriceHistoryArray[i].Average);
            Assert.Equal(domainEntityPriceHistoryArray[i].Date, apiModelPriceHistoryArray[i].Date);
        }

        Assert.Equal(domainEntity.Price, apiModel.Price);
        Assert.Equal(domainEntity.PriceLastUpdatedTime, apiModel.PriceLastUpdatedTime);
        Assert.Equal(domainEntity.LastUpdatedTimeUtc, apiModel.LastUpdatedTimeUtc);
        Assert.Equal(domainEntity.ISIN, apiModel.ISIN);
        Assert.Equal(domainEntity.InvestorRelationsURL, apiModel.InvestorRelationsURL);
        Assert.Equal(domainEntity.BusinessSummary, apiModel.BusinessSummary);
        Assert.Equal(domainEntity.SharesOutstanding, apiModel.SharesOutstanding);
        Assert.Equal(domainEntity.DividendRate, apiModel.DividendRate);
        Assert.Equal(domainEntity.TargetMeanPrice, apiModel.TargetMeanPrice);
        Assert.Equal(domainEntity.RecommendationMean, apiModel.RecommendationMean);

        for (int i = 0; i < domainEntity.DividendPayouts.Count; i++)
        {
            Assert.Equal(domainEntity.DividendPayouts.ElementAt(i).Id, apiModel.DividendPayouts.ElementAt(i).Id);
            Assert.Equal(domainEntity.DividendPayouts.ElementAt(i).PayoutDate, apiModel.DividendPayouts.ElementAt(i).PayoutDate);
            Assert.Equal(domainEntity.DividendPayouts.ElementAt(i).PayoutAmount, apiModel.DividendPayouts.ElementAt(i).PayoutAmount);
        }

        for (int i = 0; i < domainEntity.Splits.Count(); i++)
        {
            Assert.Equal(domainEntity.Splits.ElementAt(i).Id, apiModel.Splits.ElementAt(i).Id);
            Assert.Equal(domainEntity.Splits.ElementAt(i).Date, apiModel.Splits.ElementAt(i).Date);
            Assert.Equal(domainEntity.Splits.ElementAt(i).SplitRatio, apiModel.Splits.ElementAt(i).SplitRatio);
        }
    }

    private Domain.Securities.MarketData.DailyPrice[] GeneratePriceHistoryDomainEntity()
    {
        return [
                new()
                {
                    Open = 100.0,
                    Close = 102.0,
                    High = 102.4,
                    Low = 99.9,
                    Average = 101.0,
                    Date = new DateOnly(2022, 8, 29)
                },
                new()
                {
                    Open = 101.0,
                    Close = 102.0,
                    High = 102.4,
                    Low = 100.3,
                    Average = 101.5,
                    Date = new DateOnly(2022, 8, 30)
                }
            ];
    }

    private Domain.Securities.MarketData.DividendPayout[] GenerateDividendHistory()
    {
        return [
                new()
                {
                    Id = 1,
                    PayoutDate = new DateOnly(2022, 3, 22),
                    PayoutAmount = 1.02
                },
                new()
                {
                    Id = 2,
                    PayoutDate = new DateOnly(2022, 6, 22),
                    PayoutAmount = 1.03
                }
            ];
    }

    private Domain.Securities.MarketData.Split[] GenerateSplitHistory()
    {
        return [
                new()
                {
                    Id = 1,
                    Date = new DateOnly(2015, 7, 25),
                    SplitRatio = 10.0
                },
                new()
                {
                    Id = 2,
                    Date = new DateOnly(2025, 11, 24),
                    SplitRatio = 2.0
                }
            ];
    }
}
