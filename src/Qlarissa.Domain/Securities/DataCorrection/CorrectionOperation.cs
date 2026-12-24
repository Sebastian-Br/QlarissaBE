namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>What a revision proposes to do with the reported data point.</summary>
public enum CorrectionOperation
{
    /// <summary>The data point is missing and should be added.</summary>
    Add,

    /// <summary>The data point exists but its values are wrong.</summary>
    Update,

    /// <summary>The data point exists but should not exist at all.</summary>
    Delete
}
