using Qlarissa.Domain.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Domain.Securities.DataCorrection;

public abstract class SecurityDataCorrectionRequest : IConfirmable
{
    public int Id { get; set; }
    public CorrectionOperation Operation { get; set; }
    public CorrectionStatus Status { get; set; }
    public DateTime OpenedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? ReviewerNote { get; set; }
    public string? ReviewedByUserId { get; set; }
    public string RequestedByUserId { get; set; }
    public int SecurityId { get; set; }
}

public class HistoryDataPointCorrectionRequest : SecurityDataCorrectionRequest
{
    public DailyPrice DailyPrice { get; set; }
}

public class PayoutCorrectionRequest : SecurityDataCorrectionRequest
{
    public DividendPayout DividendPayout { get; set; }
}

public class SplitCorrectionRequest : SecurityDataCorrectionRequest
{
    public Split Split { get; set; }
}
