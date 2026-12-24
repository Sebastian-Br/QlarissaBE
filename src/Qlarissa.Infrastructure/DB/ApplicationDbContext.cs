using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Entities.DataCorrections;
using Qlarissa.Infrastructure.DB.Entities.MarketData;
using Qlarissa.Infrastructure.DB.Entities.Settings;
using Qlarissa.Infrastructure.DB.Entities.Settings.Graph;
using Qlarissa.Infrastructure.DB.Entities.Watchlists;

namespace Qlarissa.Infrastructure.DB;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<Domain.QlarissaUser>(options)
{
    public DbSet<Portfolio> Portfolios { get; set; }
    public DbSet<Currency> Currencies { get; set; }
    public DbSet<DailyPrice> DailyPrices { get; set; }
    public DbSet<Exchange> Exchanges { get; set; }
    public DbSet<ExchangeHistory> ExchangeHistories { get; set; }
    public DbSet<ExchangeTransitionOutboxEntry> ExchangeTransitionOutbox { get; set; }
    public DbSet<Stock> Stocks { get; set; }
    public DbSet<ETF> ETFs { get; set; }
    public DbSet<CryptoCurrency> CryptoCurrencies { get; set; }
    public DbSet<CurrencyPair> CurrencyPairs { get; set; }
    public DbSet<WatchedSecurity> WatchedSecurities { get; set; }
    public DbSet<Watchlist> Watchlists { get; set; }
    public DbSet<GraphSettingsBase> GraphSettings { get; set; }
    public DbSet<UserDisplaySetting> DisplaySettings { get; set; }
    public DbSet<RefreshTokenSession> RefreshTokenSessions { get; set; }
    public DbSet<SecurityGraphSettings> SecurityGraphSettings { get; set; }
    public DbSet<DividendPayoutGraphSettings> DividendPayoutGraphSettings { get; set; }
    public DbSet<SecurityDataCorrectionRequest> SecurityDataCorrectionRequests { get; set; }
    public DbSet<CorrectionRequestSeenState> SecurityDataCorrectionSeenStates { get; set; }


    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if (property.ClrType == typeof(decimal) || property.ClrType == typeof(decimal?))
                {
                    property.SetPrecision(18);
                    property.SetScale(6);
                }
            }
        }

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }

}