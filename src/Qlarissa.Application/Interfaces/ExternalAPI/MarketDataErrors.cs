using FluentResults;

namespace Qlarissa.Application.Interfaces.ExternalAPI;

/// <summary>The market data provider could not be reached (no connection, connection refused or an upstream outage). Safe to retry later.</summary>
public sealed class MarketDataUnreachableError(string message) : Error(message);

/// <summary>The request to the market data provider timed out. Safe to retry later.</summary>
public sealed class MarketDataTimedOutError(string message) : Error(message);
