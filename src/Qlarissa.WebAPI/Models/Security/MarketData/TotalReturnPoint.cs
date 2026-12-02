namespace Qlarissa.WebAPI.Models.Security.MarketData;

public sealed class TotalReturnPoint
{
    public DateOnly Date { get; set; }
    public double Value { get; set; }
    public double Average { get; set; }

    public static TotalReturnPoint FromDomainEntity(Domain.Securities.MarketData.TotalReturnPoint domainEntity) => new()
    {
        Date = domainEntity.Date,
        Value = domainEntity.Value,
        Average = domainEntity.Average
    };
}

