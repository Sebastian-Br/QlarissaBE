namespace Qlarissa.WebAPI.Models.Security.MarketData;

public sealed class Split
{
    public int Id { get; set; }

    public DateOnly Date { get; set; }

    public double SplitRatio { get; set; }

    public static Split FromDomain(Domain.Securities.MarketData.Split domainEntity)
    {
        return new Split
        {
            Id = domainEntity.Id,
            Date = domainEntity.Date,
            SplitRatio = domainEntity.SplitRatio
        };
    }

    public Domain.Securities.MarketData.Split ToDomain()
    {
        return new Domain.Securities.MarketData.Split
        {
            Id = Id,
            Date = Date,
            SplitRatio = SplitRatio
        };
    }
}