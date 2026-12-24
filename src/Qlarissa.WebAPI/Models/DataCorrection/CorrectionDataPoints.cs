using Qlarissa.WebAPI.Models.Security.MarketData;

namespace Qlarissa.WebAPI.Models.DataCorrection;

// Data points in correction requests are identified by their date within the security, so these shapes carry no "id".
// Daily prices reuse DailyPrice, which has no id either.

/// <summary>A dividend payout in a correction request (original or proposed), identified by its payout date.</summary>
public sealed class CorrectionDividendPayout : IMarketDataModel<CorrectionDividendPayout, Domain.Securities.MarketData.DividendPayout>
{
    public DateOnly PayoutDate { get; set; }

    public double PayoutAmount { get; set; }

    public static CorrectionDividendPayout FromDomain(Domain.Securities.MarketData.DividendPayout domainEntity) => new()
    {
        PayoutDate = domainEntity.PayoutDate,
        PayoutAmount = domainEntity.PayoutAmount,
    };

    public Domain.Securities.MarketData.DividendPayout ToDomain() => new()
    {
        PayoutDate = PayoutDate,
        PayoutAmount = PayoutAmount,
    };
}

/// <summary>A split in a correction request (original or proposed), identified by its date.</summary>
public sealed class CorrectionSplit : IMarketDataModel<CorrectionSplit, Domain.Securities.MarketData.Split>
{
    public DateOnly Date { get; set; }

    public double SplitRatio { get; set; }

    public static CorrectionSplit FromDomain(Domain.Securities.MarketData.Split domainEntity) => new()
    {
        Date = domainEntity.Date,
        SplitRatio = domainEntity.SplitRatio,
    };

    public Domain.Securities.MarketData.Split ToDomain() => new()
    {
        Date = Date,
        SplitRatio = SplitRatio,
    };
}
