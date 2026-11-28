using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Qlarissa.WebAPI.Models.Settings.Graph;

public sealed class SecurityGraphSettings : GraphSettingsBase<Domain.Settings.Graph.SecurityGraphSettings>
{
    [JsonIgnore]
    public override Domain.Settings.Graph.GraphDataSource DataSource => Domain.Settings.Graph.GraphDataSource.Security;

    public bool AsTotalReturn { get; set; }

    public double TotalReturnBaseValue { get; set; } = Domain.Settings.Graph.SecurityGraphSettings.DefaultTotalReturnBaseValue;

    public SecurityGraphSettings() { }

    public SecurityGraphSettings(Domain.Settings.Graph.SecurityGraphSettings domainEntity)
    {
        FromDomainEntity(domainEntity);
        AsTotalReturn = domainEntity.AsTotalReturn;
        TotalReturnBaseValue = domainEntity.TotalReturnBaseValue;
    }

    public override Domain.Settings.Graph.SecurityGraphSettings ToDomainEntity()
    {
        var domainEntity = base.ToDomainEntity();
        domainEntity.AsTotalReturn = AsTotalReturn;
        domainEntity.TotalReturnBaseValue = TotalReturnBaseValue;
        return domainEntity;
    }

    public override IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var result in base.Validate(validationContext))
            yield return result;

        if (!double.IsFinite(TotalReturnBaseValue) || TotalReturnBaseValue <= 0)
            yield return new ValidationResult("totalReturnBaseValue must be a finite number greater than 0.", [nameof(TotalReturnBaseValue)]);
    }
}
