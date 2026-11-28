using System.Text.Json.Serialization;

namespace Qlarissa.WebAPI.Models.Settings.Graph;

public sealed class SecurityGraphSettings : GraphSettingsBase<Domain.Settings.Graph.SecurityGraphSettings>
{
    [JsonIgnore]
    public override Domain.Settings.Graph.GraphDataSource DataSource => Domain.Settings.Graph.GraphDataSource.Security;

    public bool AsTotalReturn { get; set; }

    public SecurityGraphSettings() { }

    public SecurityGraphSettings(Domain.Settings.Graph.SecurityGraphSettings domainEntity)
    {
        FromDomainEntity(domainEntity);
        AsTotalReturn = domainEntity.AsTotalReturn;
    }

    public override Domain.Settings.Graph.SecurityGraphSettings ToDomainEntity()
    {
        var domainEntity = base.ToDomainEntity();
        domainEntity.AsTotalReturn = AsTotalReturn;
        return domainEntity;
    }
}