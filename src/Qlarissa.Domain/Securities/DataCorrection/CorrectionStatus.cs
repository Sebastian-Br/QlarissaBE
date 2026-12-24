namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>The lifecycle state of a data correction request. Every status other than Pending is final.</summary>
public enum CorrectionStatus
{
    Pending,

    /// <summary>A reviewer approved a revision that the requester authored.</summary>
    Approved,

    /// <summary>A reviewer approved a revision that someone other than the requester authored.</summary>
    ApprovedWithChanges,

    Rejected,

    /// <summary>The requester withdrew the request before a reviewer decided on it.</summary>
    Withdrawn
}
