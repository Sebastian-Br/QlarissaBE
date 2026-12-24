using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qlarissa.Infrastructure.DB.Entities.Base;
using Qlarissa.Infrastructure.DB.Entities.DataCorrections;
using Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.DB.Entities.Securities.DataCorrections;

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

    public static void ToDomain(SecurityDataCorrectionRequest db, Domain.Securities.DataCorrection.SecurityDataCorrectionRequest domain)
    {
        IConfirmable.ToDomain(db, domain);
        domain.SecurityId = db.SecurityId;
    }

    public static void FromDomain(Domain.Securities.DataCorrection.SecurityDataCorrectionRequest domain, SecurityDataCorrectionRequest db)
    {
        IConfirmable.FromDomain(domain, db);
        db.SecurityId = domain.SecurityId;
    }
}

public class SecurityDataCorrectionRequestConfiguration : IEntityTypeConfiguration<SecurityDataCorrectionRequest>
{
    public void Configure(EntityTypeBuilder<SecurityDataCorrectionRequest> builder)
    {
        builder.HasDiscriminator<string>("RequestType")
            .HasValue<HistoryDataPointCorrectionRequest>("HistoryDataPointCorrectionRequest")
            .HasValue<PayoutCorrectionRequest>("PayoutCorrectionRequest")
            .HasValue<SplitCorrectionRequest>("SplitCorrectionRequest");

        builder.HasOne<PubliclyTradedSecurityBase>()
            .WithMany()
            .HasForeignKey(x => x.SecurityId)
            .OnDelete(DeleteBehavior.Cascade);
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
            DailyPrice = DailyPrice.FromDomain(domain.DailyPrice, domain.SecurityId)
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
            DividendPayout = DividendPayout.FromDomain(domain.DividendPayout, domain.SecurityId)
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
            Split = Split.FromDomain(domain.Split, domain.SecurityId)
        };
        SecurityDataCorrectionRequest.FromDomain(domain, presentation);
        return presentation;
    }
}