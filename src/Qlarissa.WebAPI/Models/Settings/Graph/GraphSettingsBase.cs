using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Qlarissa.WebAPI.Models.Settings.Graph;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "dataSource")]
[JsonDerivedType(typeof(SecurityGraphSettings), (int)Domain.Settings.Graph.GraphDataSource.Security)]
[JsonDerivedType(typeof(DividendPayoutGraphSettings), (int)Domain.Settings.Graph.GraphDataSource.DividendPayouts)]
public class GraphSettingsBase : IValidatableObject
{
    [JsonIgnore]
    public virtual Domain.Settings.Graph.GraphDataSource DataSource => default;

    public Domain.Settings.Graph.PlotType PlotType { get; set; }

    public Bounds? Bounds { get; set; }

    public static GraphSettingsBase FromDomainEntity(Domain.Settings.Graph.GraphSettingBase domainEntity) => domainEntity switch
    {
        Domain.Settings.Graph.SecurityGraphSettings securityGraphSettings => new SecurityGraphSettings(securityGraphSettings),
        Domain.Settings.Graph.DividendPayoutGraphSettings dividendPayoutGraphSettings => new DividendPayoutGraphSettings(dividendPayoutGraphSettings),
        _ => throw new NotSupportedException($"Unsupported graph settings type: {domainEntity.GetType().Name}")
    };

    public virtual Domain.Settings.Graph.GraphSettingBase ToDomainEntity() =>
        throw new InvalidOperationException("Graph settings require a valid data source.");

    /// <summary>
    /// False only for this base type. System.Text.Json creates it when a request body has no dataSource discriminator;
    /// every graph settings type for a known data source overrides this with true.
    /// </summary>
    protected virtual bool HasKnownDataSource => false;

    public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!HasKnownDataSource)
            yield return new ValidationResult("Graph settings require a valid dataSource.", ["dataSource"]);
    }
}

public abstract class GraphSettingsBase<TGraphSettings> : GraphSettingsBase where TGraphSettings : Domain.Settings.Graph.GraphSettingBase, new()
{
    protected override bool HasKnownDataSource => true;

    public override TGraphSettings ToDomainEntity() => new()
    {
        DataSource = DataSource,
        PlotType = PlotType,
        Bounds = Bounds?.ToDomainEntity()
    };

    internal virtual void FromDomainEntity(TGraphSettings domainEntity)
    {
        PlotType = domainEntity.PlotType;
        Bounds = Bounds.FromDomainEntity(domainEntity.Bounds);
    }
}
