using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Entities.MarketData;
using Qlarissa.Infrastructure.DB.Entities.Watchlists;
using Qlarissa.Infrastructure.DB.Repositories;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>Throw-away LocalDB database per test class instance; tests return early when LocalDB is unavailable.</summary>
public sealed class WatchlistRepositoryLocalDbTests : IAsyncLifetime
{
    private const string Server = "(localdb)\\MSSQLLocalDB";
    private const string UserId = "watchlist-user";
    private const string OtherUserId = "other-user";
    private readonly string _database = "QlarissaTest_" + Guid.NewGuid().ToString("N");
    private bool _available;

    private string ConnectionString => $"Server={Server};Database={_database};Integrated Security=true;TrustServerCertificate=true;Encrypt=false;Connect Timeout=10";

    public async Task InitializeAsync()
    {
        try
        {
            await using var master = new SqlConnection($"Server={Server};Database=master;Integrated Security=true;TrustServerCertificate=true;Encrypt=false;Connect Timeout=10");
            await master.OpenAsync();
            await using var cmd = master.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{_database}]";
            await cmd.ExecuteNonQueryAsync();
            _available = true;
        }
        catch (Exception)
        {
            _available = false;
        }
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection($"Server={Server};Database=master;Integrated Security=true;TrustServerCertificate=true;Encrypt=false");
        await master.OpenAsync();
        await using var cmd = master.CreateCommand();
        cmd.CommandText = $"ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]";
        await cmd.ExecuteNonQueryAsync();
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(ConnectionString).Options);

    private WatchlistRepository NewRepository(ApplicationDbContext context) => new(NullLogger<WatchlistRepository>.Instance, context);

    private sealed record Seeded(int PricedSecurityId, int UnpricedSecurityId, int Daily, int Weekly, int Long);

    private async Task<Seeded> SeedAsync()
    {
        await using var context = NewContext();
        await context.Database.MigrateAsync();
        var currency = await context.Set<Currency>().OrderBy(c => c.Id).FirstAsync();
        context.Users.Add(new Domain.QlarissaUser { Id = UserId, UserName = UserId, DisplayCurrencyId = currency.Id });
        context.Users.Add(new Domain.QlarissaUser { Id = OtherUserId, UserName = OtherUserId, DisplayCurrencyId = currency.Id });
        var exchange = new Exchange { Name = "NMS name", ShortName = "NMS" };
        var priced = new Stock { Exchange = exchange, CurrencyId = currency.Id, Symbol = "AAA", Name = "Alpha", ShortName = "Alpha" };
        var unpriced = new Stock { Exchange = exchange, CurrencyId = currency.Id, Symbol = "BBB", Name = "Beta", ShortName = "Beta" };
        context.AddRange(priced, unpriced);
        await context.SaveChangesAsync();

        // Inserted out of date order: the previous close follows the date, not the insertion order (Id), because an approved data
        // correction can insert a missing day or move a day's date.
        foreach (var (day, close) in new[] { (3, 30.0), (1, 10.0), (2, 20.0) })
        {
            context.DailyPrices.Add(new DailyPrice { SecurityId = priced.Id, Date = new DateOnly(2026, 1, day), Close = close, Average = close });
            await context.SaveChangesAsync();
        }

        var longTerm = new Watchlist { UserId = UserId, Name = "Long", IsPinned = true, TrackedChangeDurationTradingDays = 4 };
        var daily = new Watchlist { UserId = UserId, Name = "Daily", IsPinned = true, IsPrimary = true, TrackedChangeDurationTradingDays = 1 };
        var weekly = new Watchlist { UserId = UserId, Name = "Weekly", IsSecondary = true, TrackedChangeDurationTradingDays = 2 };
        var otherUsers = new Watchlist { UserId = OtherUserId, Name = "Other", IsPinned = true };
        context.Watchlists.AddRange(longTerm, daily, weekly, otherUsers);
        await context.SaveChangesAsync();
        foreach (var watchlist in new[] { longTerm, daily, weekly, otherUsers })
            context.WatchedSecurities.Add(new WatchedSecurity { WatchlistId = watchlist.Id, SecurityId = priced.Id });
        context.WatchedSecurities.Add(new WatchedSecurity { WatchlistId = daily.Id, SecurityId = unpriced.Id });
        await context.SaveChangesAsync();

        return new Seeded(priced.Id, unpriced.Id, daily.Id, weekly.Id, longTerm.Id);
    }

    [Fact]
    public async Task Watchlists_ProjectWatchedSecuritiesWithTheCloseOfTheTrackedTradingDay()
    {
        if (!_available) return;
        var seeded = await SeedAsync();
        await using var context = NewContext();
        var currencySymbol = await context.Set<Currency>().OrderBy(c => c.Id).Select(c => c.Symbol).FirstAsync();

        var watchlists = (await NewRepository(context).GetWatchlistsAsync(UserId, default)).ToDictionary(w => w.Id);

        Assert.Equal(new[] { seeded.Daily, seeded.Weekly, seeded.Long }.Order(), watchlists.Keys.Order());
        var daily = watchlists[seeded.Daily];
        Assert.Equal(("Daily", true, false, true, 1), (daily.Name, daily.IsPrimary, daily.IsSecondary, daily.IsPinned, daily.TrackedChangeDurationTradingDays));
        var dailySecurities = daily.WatchedSecurities.OrderBy(s => s.SecurityId).ToList();
        Assert.Equal(2, dailySecurities.Count);
        var alpha = dailySecurities[0];
        Assert.Equal((seeded.PricedSecurityId, "Alpha", "AAA", currencySymbol, 30.0), (alpha.SecurityId, alpha.Name, alpha.Symbol, alpha.CurrencySymbol, alpha.PreviousClosePrice));
        // A security without prices has no previous close.
        Assert.Equal((seeded.UnpricedSecurityId, 0.0), (dailySecurities[1].SecurityId, dailySecurities[1].PreviousClosePrice));

        Assert.Equal(20.0, Assert.Single(watchlists[seeded.Weekly].WatchedSecurities).PreviousClosePrice);
        // Tracking more trading days than the history has yields no previous close.
        Assert.Equal(0.0, Assert.Single(watchlists[seeded.Long].WatchedSecurities).PreviousClosePrice);
    }

    [Fact]
    public async Task PinnedWatchlists_AreTheUsersPinnedOnesInIdOrder_WithTheSameProjection()
    {
        if (!_available) return;
        var seeded = await SeedAsync();
        await using var context = NewContext();
        var repository = NewRepository(context);

        var pinned = (await repository.GetPinnedWatchlistsAsync(UserId, default)).ToList();
        var all = (await repository.GetWatchlistsAsync(UserId, default)).ToDictionary(w => w.Id);

        Assert.Equal([seeded.Long, seeded.Daily], pinned.Select(w => w.Id));
        foreach (var watchlist in pinned)
        {
            var expected = all[watchlist.Id];
            Assert.Equal((expected.Name, expected.TrackedChangeDurationTradingDays), (watchlist.Name, watchlist.TrackedChangeDurationTradingDays));
            Assert.Equal(
                expected.WatchedSecurities.OrderBy(s => s.SecurityId).Select(s => (s.SecurityId, s.Name, s.Symbol, s.CurrencySymbol, s.PreviousClosePrice)),
                watchlist.WatchedSecurities.OrderBy(s => s.SecurityId).Select(s => (s.SecurityId, s.Name, s.Symbol, s.CurrencySymbol, s.PreviousClosePrice)));
        }
    }
}
