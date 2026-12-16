using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Qlarissa.Infrastructure.DB.Entities.Settings.Graph;

public abstract class GraphSettingsBase
{
    public string UserId { get; set; } = string.Empty;

    public Domain.Settings.Graph.GraphDataSource DataSource { get; set; }

    public Domain.Settings.Graph.PlotType PlotType { get; set; }

    public Bounds? Bounds { get; set; }

    public static GraphSettingsBase FromDomainEntity(Domain.Settings.Graph.GraphSettingBase domainEntity, string userId) => domainEntity switch
    {
        Domain.Settings.Graph.SecurityGraphSettings securityGraphSettings => new SecurityGraphSettings(securityGraphSettings, userId),
        Domain.Settings.Graph.DividendPayoutGraphSettings dividendPayoutGraphSettings => new DividendPayoutGraphSettings(dividendPayoutGraphSettings, userId),
        _ => throw new NotSupportedException($"Unsupported graph settings type: {domainEntity.GetType().Name}")
    };

    public abstract Domain.Settings.Graph.GraphSettingBase ToDomainEntity();

    /// <summary>
    /// Copies the incoming settings onto this tracked entity. The key (UserId and DataSource) stays unchanged.
    /// Throws when the incoming settings are of a different graph settings type.
    /// </summary>
    public abstract void UpdateFromDbEntity(GraphSettingsBase dbEntity);

    protected static NotImplementedException UnsupportedSettingsType(GraphSettingsBase dbEntity) =>
        new("This GraphSettings type is unsupported " + dbEntity.GetType());
}

/// <summary>
/// Used for mapping.
/// </summary>
/// <typeparam name="TGraphSettings">The domain GraphSettings type.</typeparam>
public abstract class GraphSettingsBase<TGraphSettings> : GraphSettingsBase 
                        where TGraphSettings : Domain.Settings.Graph.GraphSettingBase, new()
{
    public override TGraphSettings ToDomainEntity()
    {
        return new TGraphSettings
        {
            DataSource = DataSource,
            PlotType = PlotType,
            Bounds = Bounds?.ToDomainEntity()
        };
    }

    protected virtual void FromDomainEntity(TGraphSettings domainEntity, string userId)
    {
        UserId = userId;
        DataSource = domainEntity.DataSource;
        PlotType = domainEntity.PlotType;
        Bounds = Bounds.FromDomainEntity(domainEntity.Bounds);
    }

    public override void UpdateFromDbEntity(GraphSettingsBase dbEntity)
    {
        PlotType = dbEntity.PlotType;
        CopyBoundsFrom(dbEntity.Bounds);
        CopySpecificSettingsFrom(dbEntity);
    }

    /// <summary>Copies the settings only this graph settings type has; throws via <see cref="GraphSettingsBase.UnsupportedSettingsType"/> for another type.</summary>
    protected abstract void CopySpecificSettingsFrom(GraphSettingsBase dbEntity);

    private void CopyBoundsFrom(Bounds? incomingBounds)
    {
        if (incomingBounds is null)
        {
            Bounds = null;
            return;
        }

        // Bounds is owned by this entity in EF Core, so the tracked instance is updated instead of replaced.
        Bounds ??= new Bounds();
        Bounds.CopyFrom(incomingBounds);
    }
}

public class GraphSettingsBaseConfiguration : IEntityTypeConfiguration<GraphSettingsBase>
{
    public void Configure(EntityTypeBuilder<GraphSettingsBase> builder)
    {
        // querying by unique UserId x DataSource
        builder.HasKey(x => new { x.UserId, x.DataSource });

        builder.OwnsOne(x => x.Bounds, bounds =>
        {
            bounds.Property(x => x.StartDate).HasColumnName("Bounds_StartDate");
            bounds.Property(x => x.EndDate).HasColumnName("Bounds_EndDate");
            bounds.Property(x => x.Start).HasColumnName("Bounds_Start");
            bounds.Property(x => x.End).HasColumnName("Bounds_End");
        });
        builder.Navigation(x => x.Bounds).IsRequired(false);
    }
}