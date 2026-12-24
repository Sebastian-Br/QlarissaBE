using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>A correction request about one daily price data point of a security.</summary>
public sealed class DailyPriceCorrectionRequest : SecurityDataCorrectionRequest<DailyPrice>
{
    public override CorrectionDataKind Kind => CorrectionDataKind.DailyPrice;
}
