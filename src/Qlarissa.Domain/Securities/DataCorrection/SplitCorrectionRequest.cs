using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>A correction request about one split data point of a security.</summary>
public sealed class SplitCorrectionRequest : SecurityDataCorrectionRequest<Split>
{
    public override CorrectionDataKind Kind => CorrectionDataKind.Split;
}
