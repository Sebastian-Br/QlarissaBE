using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>A correction request about one dividend payout data point of a security.</summary>
public sealed class DividendPayoutCorrectionRequest : SecurityDataCorrectionRequest<DividendPayout>
{
    public override CorrectionDataKind Kind => CorrectionDataKind.DividendPayout;
}
