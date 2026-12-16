
namespace Qlarissa.Infrastructure.DB.Entities.Settings.Graph;

public sealed class SecurityGraphSettings : GraphSettingsBase<Domain.Settings.Graph.SecurityGraphSettings>
{
    public bool AsTotalReturn { get; set; }

    public double TotalReturnBaseValue { get; set; } = Domain.Settings.Graph.SecurityGraphSettings.DefaultTotalReturnBaseValue;

    public SecurityGraphSettings() { }

    // ~ FromDomainEntity
    public SecurityGraphSettings(Domain.Settings.Graph.SecurityGraphSettings? domainEntity = null, string userId = "")
    {
        if (domainEntity == null)
            return;

        FromDomainEntity(domainEntity, userId);
        AsTotalReturn = domainEntity.AsTotalReturn;

        if (domainEntity.TotalReturnBaseValue < 0 || !double.IsFinite(domainEntity.TotalReturnBaseValue))
        {
            throw new ArgumentOutOfRangeException(nameof(domainEntity.TotalReturnBaseValue));
        }

        TotalReturnBaseValue = domainEntity.TotalReturnBaseValue;
    }

    public override Domain.Settings.Graph.SecurityGraphSettings ToDomainEntity()
    {
        var domainEntity = base.ToDomainEntity();
        domainEntity.AsTotalReturn = AsTotalReturn;
        domainEntity.TotalReturnBaseValue = TotalReturnBaseValue;
        return domainEntity;
    }

    protected override void CopySpecificSettingsFrom(GraphSettingsBase dbEntity)
    {
        if (dbEntity is not SecurityGraphSettings incoming)
            throw UnsupportedSettingsType(dbEntity);

        AsTotalReturn = incoming.AsTotalReturn;
        TotalReturnBaseValue = incoming.TotalReturnBaseValue;
    }
}
