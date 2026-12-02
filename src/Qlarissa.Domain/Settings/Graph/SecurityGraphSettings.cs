namespace Qlarissa.Domain.Settings.Graph;

public sealed class SecurityGraphSettings : GraphSettingBase
{
    public bool AsTotalReturn { get; set; }

    public const double DefaultTotalReturnBaseValue = 100;

    /// <summary>The value the first included data point is normalized to when <see cref="AsTotalReturn"/> is set.</summary>
    public double TotalReturnBaseValue { get; set; } = DefaultTotalReturnBaseValue;
}