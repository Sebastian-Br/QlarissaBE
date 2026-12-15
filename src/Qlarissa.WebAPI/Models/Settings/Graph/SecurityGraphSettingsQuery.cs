using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace Qlarissa.WebAPI.Models.Settings.Graph;

/// <summary>
/// Optional security graph settings as flat query parameters
/// (<c>asTotalReturn</c>, <c>totalReturnBaseValue</c>, <c>startDate</c>, <c>endDate</c>, <c>start</c>, <c>end</c>).
/// Values are nullable so that "not supplied" can be told apart from a default value.
/// </summary>
public sealed class SecurityGraphSettingsQuery : IValidatableObject
{
    [FromQuery(Name = "asTotalReturn")]
    public bool? AsTotalReturn { get; init; }

    [FromQuery(Name = "totalReturnBaseValue")]
    public double? TotalReturnBaseValue { get; init; }

    [FromQuery(Name = "startDate")]
    public DateOnly? StartDate { get; init; }

    [FromQuery(Name = "endDate")]
    public DateOnly? EndDate { get; init; }

    [FromQuery(Name = "start")]
    public double? Start { get; init; }

    [FromQuery(Name = "end")]
    public double? End { get; init; }

    private bool HasBounds => StartDate is not null || EndDate is not null || Start is not null || End is not null;

    /// <summary>True when the request supplied no graph settings at all.</summary>
    public bool IsEmpty => AsTotalReturn is null && TotalReturnBaseValue is null && !HasBounds;

    /// <summary>Omitted values take the <see cref="SecurityGraphSettings"/> defaults.</summary>
    public SecurityGraphSettings ToSettings()
    {
        var settings = new SecurityGraphSettings
        {
            AsTotalReturn = AsTotalReturn ?? false,
            Bounds = HasBounds ? new Bounds { StartDate = StartDate, EndDate = EndDate, Start = Start, End = End } : null
        };
        if (TotalReturnBaseValue is double baseValue)
            settings.TotalReturnBaseValue = baseValue;
        return settings;
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var settings = ToSettings();
        return settings.Validate(new ValidationContext(settings));
    }
}
