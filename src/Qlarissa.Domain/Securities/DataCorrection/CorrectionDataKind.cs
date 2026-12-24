namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>The kind of market data a correction request is about.</summary>
public enum CorrectionDataKind
{
    DailyPrice,
    DividendPayout,
    Split
}
