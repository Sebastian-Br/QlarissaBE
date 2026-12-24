namespace Qlarissa.WebAPI.Models.Security.MarketData;

public sealed class DailyPrice : IMarketDataModel<DailyPrice, Domain.Securities.MarketData.DailyPrice>
{
    public double Open { get; set; }
    public double Close { get; set; }
    public double High { get; set; }
    public double Low { get; set; }
    public double Average { get; set; }
    public DateOnly Date { get; set; }

    public static DailyPrice FromDomain(Domain.Securities.MarketData.DailyPrice domainEntity)
    {
        return new DailyPrice
        {
            Open = domainEntity.Open,
            Close = domainEntity.Close,
            High = domainEntity.High,
            Low = domainEntity.Low,
            Average = domainEntity.Average,
            Date = domainEntity.Date
        };
    }

    public Domain.Securities.MarketData.DailyPrice ToDomain()
    {
        return new Domain.Securities.MarketData.DailyPrice
        {
            Open = Open,
            Close = Close,
            High = High,
            Low = Low,
            Average = Average,
            Date = Date
        };
    }
}