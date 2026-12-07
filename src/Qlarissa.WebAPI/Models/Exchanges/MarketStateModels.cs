using System.ComponentModel.DataAnnotations;
using Qlarissa.Domain.Securities;

namespace Qlarissa.WebAPI.Models.Exchanges;

public sealed class RecordMarketStateRequest
{
    /// <summary>Exchange short name (e.g. NMS); the exchange must already exist.</summary>
    [Required]
    public string? ExchangeShortName { get; set; }

    /// <summary>One of PREPRE, PRE, REGULAR, POST, POSTPOST, CLOSED.</summary>
    [Required]
    public string? State { get; set; }

    /// <summary>UTC time the state was observed (not necessarily when the exchange transitioned).</summary>
    [Required]
    public DateTimeOffset? ObservedAtUtc { get; set; }
}

public sealed class RecordMarketStateResponse
{
    /// <summary>False when the observed state equals the latest recorded state (idempotent no-op).</summary>
    public bool Recorded { get; set; }
}

public sealed class MarketStateObservation
{
    public long Id { get; set; }
    public string State { get; set; } = string.Empty;
    /// <summary>UTC time the state was observed by polling; not the exact transition time.</summary>
    public DateTime ObservedAtUtc { get; set; }

    public static MarketStateObservation FromDomainEntity(Domain.Securities.ExchangeMarketObservation entity) => new()
    {
        Id = entity.Id,
        State = entity.State.ToName(),
        ObservedAtUtc = entity.ObservedAtUtc
    };
}
