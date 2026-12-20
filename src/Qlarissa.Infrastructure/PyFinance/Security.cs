namespace Qlarissa.Infrastructure.PyFinance;

public class Security
{
    public SecurityInformation Info { get; set; }

    public List<DailyPrice> History { get; set; }

    /// <summary>
    /// Rows the client removed from the history whose split must still count as an event: the unfinished last row of an open market
    /// and rows with a non-finite price or payout. Their prices and dividends are not used.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<DailyPrice> DroppedSplitRows { get; } = [];

    // Zero is the provider's "no event" value; anything else (including negative or non-finite) is passed on so the domain validation rejects it. Duplicate dates are not merged either.
    private IEnumerable<Domain.Securities.MarketData.Split> GetSplits() => History.Concat(DroppedSplitRows)
        .Where(h => h.StockSplits != 0)
        .Select(h => new Domain.Securities.MarketData.Split { Date = h.Date, SplitRatio = h.StockSplits })
        .OrderBy(x => x.Date);

    /// <summary>
    /// Set for some ETFs/Stocks, usually US ones. Not set for Cryptocurrencies or CurrencyPairs.
    /// "-" is the default value the API returns when no ISIN is available.
    /// </summary>
    public string ISIN {  get; set; } = "-";

    public Domain.Securities.Base.PubliclyTradedSecurityBase ToDomainEntity()
    {
        Domain.Securities.Base.PubliclyTradedSecurityBase domainEntity = Info.QuoteType switch
        {
            QuoteType.Stock => CreateStock(),
            QuoteType.ETF => CreateEtf(),
            QuoteType.Cryptocurrency => CreateCryptoCurrency(),
            QuoteType.CurrencyPair => CreateCurrencyPair(),
            _ => throw new NotSupportedException($"QuoteType '{Info.QuoteType}' is not supported.")
        };

        CopySharedFieldsTo(domainEntity);
        return domainEntity;
    }

    private Domain.Securities.Stock CreateStock() => new()
    {
        SecurityType = Domain.Securities.Base.SecurityType.Stock,
        ISIN = ISIN,
        InvestorRelationsURL = Info.IrWebsite,
        BusinessSummary = Info.LongBusinessSummary,
        SharesOutstanding = Info.SharesOutstanding,
        DividendRate = Info.DividendRate,
        TargetMeanPrice = Info.TargetMeanPrice,
        RecommendationMean = Info.RecommendationMean,
        DividendPayouts = GetPayouts(),
        Splits = GetSplits().ToList()
    };

    private Domain.Securities.ETF CreateEtf() => new()
    {
        SecurityType = Domain.Securities.Base.SecurityType.ETF,
        ISIN = ISIN,
        NetExpenseRatio = Info.NetExpenseRatio,
        DividendYield = Info.DividendYield,
        // An ETF's payouts are its distribution events; they are read from the history exactly like a stock's dividends.
        DistributionEvents = GetPayouts(),
        Splits = GetSplits().ToList()
    };

    private Domain.Securities.CryptoCurrency CreateCryptoCurrency() => new()
    {
        SecurityType = Domain.Securities.Base.SecurityType.Cryptocurrency,
        MarketCapitalization = Info.MarketCap
    };

    private static Domain.Securities.CurrencyPair CreateCurrencyPair() => new()
    {
        SecurityType = Domain.Securities.Base.SecurityType.CurrencyPair
    };

    /// <summary>Every row with a positive dividend is a payout, sorted by date. Rows the client dropped from the history are not included.</summary>
    private List<Domain.Securities.MarketData.DividendPayout> GetPayouts() => History
        .Where(h => h.Dividends > 0)
        .Select(x => new Domain.Securities.MarketData.DividendPayout
        {
            PayoutDate = x.Date,
            PayoutAmount = x.Dividends
        })
        .OrderBy(x => x.PayoutDate).ToList();

    private void CopySharedFieldsTo(Domain.Securities.Base.PubliclyTradedSecurityBase domainEntity)
    {
        domainEntity.Name = Info.LongName;
        domainEntity.ShortName = Info.ShortName;
        domainEntity.Currency = new Domain.Currency { Symbol = Info.Currency }; // fully loaded later on in the application layer
        domainEntity.Exchange = new Domain.Securities.Exchange
        {
            Name = Info.FullExchangeName,
            ShortName = Info.Exchange
        };

        domainEntity.Symbol = Info.Symbol;
        domainEntity.PriceHistory = History.Select(h => h.ToDomainEntity()).OrderBy(h => h.Date).ToList();
        domainEntity.Price = Info.FullDayPrice;
        var now = DateTime.UtcNow;
        domainEntity.PriceLastUpdatedTime = now;
        domainEntity.LastUpdatedTimeUtc = now;
    }
}