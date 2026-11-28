namespace Qlarissa.WebAPI.Models.Settings.Graph;

public class DividendPayoutGraphSettings : GraphSettingsBase<Domain.Settings.Graph.DividendPayoutGraphSettings>
{
    public bool IsSynchronizedWithSecurityGraph { get; set; }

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
