namespace Qlarissa.Application.Settings;

/// <summary>Settings of the security data correction requests, bound to the "DataCorrection" configuration section.</summary>
public sealed class DataCorrectionOptions
{
    public const string SectionName = "DataCorrection";

    /// <summary>The largest value <see cref="MaxMessageLength"/> may have; the database column holds this many characters.</summary>
    public const int LargestAllowedMaxMessageLength = 4000;

    /// <summary>The maximum length of a message, an explanation, or a rejection reason, after trimming.</summary>
    public int MaxMessageLength { get; set; } = 1000;

    public bool IsValid => MaxMessageLength is >= 1 and <= LargestAllowedMaxMessageLength;
}
