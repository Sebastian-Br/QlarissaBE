using Qlarissa.WebAPI.Models.DataCorrection;
using Qlarissa.WebAPI.Models.Security.MarketData;

namespace Qlarissa.WebAPI.Models.Security.DataCorrection;

public abstract class SecurityDataCorrectionRequest : IConfirmable
{
    public int Id { get; set; }
    public Domain.DataCorrection.CorrectionOperation Operation { get; set; }
    public Domain.DataCorrection.CorrectionStatus Status { get; set; }
    public DateTime OpenedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? ReviewerNote { get; set; }
    public string? ReviewedByUserId { get; set; }
    public string RequestedByUserId { get; set; }
    public int SecurityId { get; set; }

    public static void ToDomain(SecurityDataCorrectionRequest presentation, Domain.Securities.DataCorrection.SecurityDataCorrectionRequest domain)
    {
        IConfirmable.ToDomain(presentation, domain);
        domain.SecurityId = presentation.SecurityId;
    }

    public static void FromDomain(Domain.Securities.DataCorrection.SecurityDataCorrectionRequest domain, SecurityDataCorrectionRequest presentation)
    {
        IConfirmable.FromDomain(domain, presentation);
        presentation.SecurityId = domain.SecurityId;
    }
}

public class HistoryDataPointCorrectionRequest : SecurityDataCorrectionRequest
{
    public DailyPrice DailyPrice { get; set; }

    public Domain.Securities.DataCorrection.HistoryDataPointCorrectionRequest ToDomain()
    {
        var domain = new Domain.Securities.DataCorrection.HistoryDataPointCorrectionRequest
        {
            DailyPrice = DailyPrice.ToDomain()
        };
        SecurityDataCorrectionRequest.ToDomain(this, domain);
        return domain;
    }

    public static HistoryDataPointCorrectionRequest FromDomain(Domain.Securities.DataCorrection.HistoryDataPointCorrectionRequest domain)
    {
        var presentation = new HistoryDataPointCorrectionRequest
        {
            DailyPrice = DailyPrice.FromDomain(domain.DailyPrice)
        };
        SecurityDataCorrectionRequest.FromDomain(domain, presentation);
        return presentation;
    }
}

public class PayoutCorrectionRequest : SecurityDataCorrectionRequest
{
    public DividendPayout DividendPayout { get; set; }

    public Domain.Securities.DataCorrection.PayoutCorrectionRequest ToDomain()
    {
        var domain = new Domain.Securities.DataCorrection.PayoutCorrectionRequest
        {
            DividendPayout = DividendPayout.ToDomain()
        };
        SecurityDataCorrectionRequest.ToDomain(this, domain);
        return domain;
    }

    public static PayoutCorrectionRequest FromDomain(Domain.Securities.DataCorrection.PayoutCorrectionRequest domain)
    {
        var presentation = new PayoutCorrectionRequest
        {
            DividendPayout = DividendPayout.FromDomain(domain.DividendPayout)
        };
        SecurityDataCorrectionRequest.FromDomain(domain, presentation);
        return presentation;
    }
}

public class SplitCorrectionRequest : SecurityDataCorrectionRequest
{
    public Split Split { get; set; }

    public Domain.Securities.DataCorrection.SplitCorrectionRequest ToDomain()
    {
        var domain = new Domain.Securities.DataCorrection.SplitCorrectionRequest
        {
            Split = Split.ToDomain()
        };
        SecurityDataCorrectionRequest.ToDomain(this, domain);
        return domain;
    }

    public static SplitCorrectionRequest FromDomain(Domain.Securities.DataCorrection.SplitCorrectionRequest domain)
    {
        var presentation = new SplitCorrectionRequest
        {
            Split = Split.FromDomain(domain.Split)
        };
        SecurityDataCorrectionRequest.FromDomain(domain, presentation);
        return presentation;
    }
}
