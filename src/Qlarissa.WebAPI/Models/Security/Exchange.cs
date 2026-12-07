namespace Qlarissa.WebAPI.Models.Security;

public class Exchange
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;

    public static Exchange FromDomainEntity(Domain.Securities.Exchange domainEntity)
    {
        ArgumentNullException.ThrowIfNull(domainEntity);
        return new Exchange
        {
            Id = domainEntity.Id,
            Name = domainEntity.Name,
            ShortName = domainEntity.ShortName,
        };
    }
}
