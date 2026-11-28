using System.Text.Json.Serialization;

namespace Qlarissa.WebAPI.Models.Settings.Graph;

public class DividendPayoutGraphSettings : GraphSettingsBase<Domain.Settings.Graph.DividendPayoutGraphSettings>
{
    [JsonIgnore]
    public override Domain.Settings.Graph.GraphDataSource DataSource => Domain.Settings.Graph.GraphDataSource.DividendPayouts;

    public bool IsSynchronizedWithSecurityGraph { get; set; }

    /// <summary>
    /// Parameterless constructor required for deserialization.
    /// </summary>
    public DividendPayoutGraphSettings() { }

    public DividendPayoutGraphSettings(Domain.Settings.Graph.DividendPayoutGraphSettings domainEntity)
    {
        base.FromDomainEntity(domainEntity);
        IsSynchronizedWithSecurityGraph = domainEntity.IsSynchronizedWithSecurityGraph;
    }

    public override Domain.Settings.Graph.DividendPayoutGraphSettings ToDomainEntity()
    {
        var domainEntity = base.ToDomainEntity();
        domainEntity.IsSynchronizedWithSecurityGraph = IsSynchronizedWithSecurityGraph;
        return domainEntity;
    }
}
