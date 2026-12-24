using System;
using System.Collections.Generic;
using System.Text;

namespace Qlarissa.Infrastructure.DB.Entities.DataCorrections;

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

    public static void ToDomain(IConfirmable db, Domain.DataCorrection.IConfirmable domain)
    {
        db.Id = domain.Id;
        db.Operation = domain.Operation;
        db.Status = domain.Status;
        db.OpenedAt = domain.OpenedAt;
        db.ClosedAt = domain.ClosedAt;
        db.ReviewerNote = domain.ReviewerNote;
        db.ReviewedByUserId = domain.ReviewedByUserId;
        db.RequestedByUserId = domain.RequestedByUserId;
    }

    public static void FromDomain(Domain.DataCorrection.IConfirmable domain, IConfirmable db)
    {
        db.Id = domain.Id;
        db.Operation = domain.Operation;
        db.Status = domain.Status;
        db.OpenedAt = domain.OpenedAt;
        db.ClosedAt = domain.ClosedAt;
        db.ReviewerNote = domain.ReviewerNote;
        db.ReviewedByUserId = domain.ReviewedByUserId;
        db.RequestedByUserId = domain.RequestedByUserId;
    }
}