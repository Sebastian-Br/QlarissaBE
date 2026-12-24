namespace Qlarissa.WebAPI.Models.Security.MarketData;

/// <summary>
/// A market data model of the API that converts to and from its domain type. Lets generic models (for example the data
/// correction models) handle every kind of market data alike.
/// </summary>
public interface IMarketDataModel<TModel, TDomain>
    where TModel : IMarketDataModel<TModel, TDomain>
{
    static abstract TModel FromDomain(TDomain domainEntity);

    TDomain ToDomain();
}
