namespace Qlarissa.WebAPI.Models.DataCorrection;

public interface IConfirmable
{
    public int Id { get; set; }

    public Domain.DataCorrection.CorrectionOperation Operation { get; set; }

    public Domain.DataCorrection.CorrectionStatus Status { get; set; }

    public DateTime OpenedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public string? ReviewerNote { get; set; }

    public string? ReviewedByUserId { get; set; }

    public string RequestedByUserId { get; set; }

    public static void ToDomain(IConfirmable presentation, Domain.DataCorrection.IConfirmable domain)
    {
        presentation.Id = domain.Id;
        presentation.Operation = domain.Operation;
        presentation.Status = domain.Status;
        presentation.OpenedAt = domain.OpenedAt;
        presentation.ClosedAt = domain.ClosedAt;
        presentation.ReviewerNote = domain.ReviewerNote;
        presentation.ReviewedByUserId = domain.ReviewedByUserId;
        presentation.RequestedByUserId = domain.RequestedByUserId;
    }

    public static void FromDomain(Domain.DataCorrection.IConfirmable domain, IConfirmable presentation)
    {
        presentation.Id = domain.Id;
        presentation.Operation = domain.Operation;
        presentation.Status = domain.Status;
        presentation.OpenedAt = domain.OpenedAt;
        presentation.ClosedAt = domain.ClosedAt;
        presentation.ReviewerNote = domain.ReviewerNote;
        presentation.ReviewedByUserId = domain.ReviewedByUserId;
        presentation.RequestedByUserId = domain.RequestedByUserId;
    }
}

