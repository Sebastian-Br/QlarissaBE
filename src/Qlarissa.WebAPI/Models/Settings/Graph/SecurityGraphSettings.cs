namespace Qlarissa.WebAPI.Models.Settings.Graph;

public sealed class SecurityGraphSettings : GraphSettingsBase<Domain.Settings.Graph.SecurityGraphSettings>
{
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