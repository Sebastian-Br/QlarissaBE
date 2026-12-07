namespace Qlarissa.Application.Settings;

public sealed class ExchangeHistoryOptions
{
    public const string SectionName = "ExchangeHistory";
    public const int AbsoluteMaxObservationsPerExchange = 1_000_000;

    /// <summary>Observations kept per exchange; the oldest are pruned beyond this.</summary>
    public int MaxObservationsPerExchange { get; set; } = 10_000;

    public int DefaultRecentCount { get; set; } = 10;

    public int MaxRecentCount { get; set; } = 100;

    /// <summary>How far an observation timestamp may lie ahead of the server clock.</summary>
    public int MaxClockSkewSeconds { get; set; } = 300;

    public bool IsValid =>
        MaxObservationsPerExchange is >= 1 and <= AbsoluteMaxObservationsPerExchange
        && MaxRecentCount >= 1
        && DefaultRecentCount >= 1 && DefaultRecentCount <= MaxRecentCount
        && MaxClockSkewSeconds is >= 0 and <= 3600;
}
