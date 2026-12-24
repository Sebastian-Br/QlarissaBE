namespace Qlarissa.WebAPI.Models.Security.MarketData;

public sealed class DividendPayout
{
    public int Id { get; set; }

    public DateOnly PayoutDate { get; set; }

    public double PayoutAmount { get; set; }

    public static DividendPayout FromDomain(Domain.Securities.MarketData.DividendPayout domainEntity)
    {
        return new DividendPayout
        {
            Id = domainEntity.Id,
            PayoutDate = domainEntity.PayoutDate,
            PayoutAmount = domainEntity.PayoutAmount
        };
    }

    public Domain.Securities.MarketData.DividendPayout ToDomain()
    {
        return new Domain.Securities.MarketData.DividendPayout
        {
            Id = Id,
            PayoutDate = PayoutDate,
            PayoutAmount = PayoutAmount
        };
    }
}