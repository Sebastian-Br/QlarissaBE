using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Repositories;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>
/// Runs against a throw-away LocalDB database (created and dropped per test class instance); never touches configured databases.
/// Tests return early when LocalDB is unavailable.
/// </summary>
public sealed class ExchangeRepositoryLocalDbTests : IAsyncLifetime
{
    private const string Server = "(localdb)\\MSSQLLocalDB";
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

    private async Task SeedExchangesAsync(params string[] shortNames)
    {
        await using var ctx = NewContext();
        await ctx.Database.MigrateAsync();
        foreach (var s in shortNames) ctx.Exchanges.Add(new Infrastructure.DB.Entities.Exchange { Name = s + " name", ShortName = s });
        await ctx.SaveChangesAsync();
    }

    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private async Task<RecordObservationOutcome> RecordAsync(string exchange, MarketState state, int minutes, int max = 10_000)
    {
        await using var ctx = NewContext();
        return await new ExchangeRepository(ctx).RecordMarketStateAsync(exchange, state, T0.AddMinutes(minutes), max, CancellationToken.None);
    }

    private async Task<IReadOnlyList<ExchangeMarketObservation>?> RecentAsync(string exchange, int count = 100)
    {
        await using var ctx = NewContext();
        return await new ExchangeRepository(ctx).GetRecentMarketStatesAsync(exchange, count, CancellationToken.None);
    }

    [Fact]
    public async Task Record_UnknownExchange_IsRejectedAndNothingIsStored()
    {
        if (!_available) return;
        await SeedExchangesAsync("NMS");

        Assert.Equal(RecordObservationOutcome.UnknownExchange, await RecordAsync("XXX", MarketState.Regular, 0));
        Assert.Null(await RecentAsync("XXX"));
        Assert.Empty((await RecentAsync("NMS"))!);
    }

    [Fact]
    public async Task Record_DuplicateStateIsUnchanged_OlderObservationIsStale_NewestFirstOrdering()
    {
        if (!_available) return;
        await SeedExchangesAsync("NMS");

        Assert.Equal(RecordObservationOutcome.Recorded, await RecordAsync("NMS", MarketState.Pre, 0));
        Assert.Equal(RecordObservationOutcome.Unchanged, await RecordAsync("NMS", MarketState.Pre, 1));
        Assert.Equal(RecordObservationOutcome.Recorded, await RecordAsync("NMS", MarketState.Regular, 5));
        Assert.Equal(RecordObservationOutcome.Stale, await RecordAsync("NMS", MarketState.Closed, 2));

        var recent = (await RecentAsync("NMS"))!;
        Assert.Equal([MarketState.Regular, MarketState.Pre], recent.Select(o => o.State));
        Assert.All(recent, o => Assert.Equal(DateTimeKind.Utc, o.ObservedAtUtc.Kind));
        Assert.Single((await RecentAsync("NMS", 1))!);
    }

    [Fact]
    public async Task Record_RetainsOnlyNewestPerExchange_AndIsolatesExchanges()
    {
        if (!_available) return;
        await SeedExchangesAsync("NMS", "LSE");

        var states = new[] { MarketState.Pre, MarketState.Regular };
        for (var i = 0; i < 6; i++) await RecordAsync("NMS", states[i % 2], i, max: 3);
        await RecordAsync("LSE", MarketState.Closed, 0, max: 3);

        var nms = (await RecentAsync("NMS"))!;
        Assert.Equal(3, nms.Count);
        Assert.Equal([T0.AddMinutes(5), T0.AddMinutes(4), T0.AddMinutes(3)], nms.Select(o => o.ObservedAtUtc));
        Assert.Single((await RecentAsync("LSE"))!);
    }

    [Fact]
    public async Task Record_ConcurrentDuplicateObservations_StoreExactlyOne()
    {
        if (!_available) return;
        await SeedExchangesAsync("NMS");

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => RecordAsync("NMS", MarketState.Regular, 0)));

        Assert.Equal(1, outcomes.Count(o => o == RecordObservationOutcome.Recorded));
        Assert.Equal(11, outcomes.Count(o => o == RecordObservationOutcome.Unchanged));
        Assert.Single((await RecentAsync("NMS"))!);
    }

    [Fact]
    public async Task Record_ConcurrentDistinctObservations_NeverExceedCap()
    {
        if (!_available) return;
        await SeedExchangesAsync("NMS");

        // Alternating states at increasing times, submitted concurrently: whichever order they serialize in, the cap holds.
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            RecordAsync("NMS", i % 2 == 0 ? MarketState.Pre : MarketState.Regular, i, max: 5)));

        Assert.True((await RecentAsync("NMS"))!.Count <= 5);
    }

    private const string PreviousMigration = "20261128205225_AddTotalReturnBaseValueToSecurityGraphSettings";

    [Fact]
    public async Task Migration_PreservesLegacyExchangeValuesExactlyAndRestoresThemOnDowngrade()
    {
        if (!_available) return;

        await using (var ctx = NewContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            await InsertLegacyRowsAsync(ctx, ("A", "NMS", "NasdaqGS"), ("B", "NMS", "NasdaqGS"), ("C", " LSE", " London "));
        }

        await using (var ctx = NewContext())
            await ctx.Database.MigrateAsync();

        await using (var ctx = NewContext())
        {
            var securities = await ctx.Database
                .SqlQueryRaw<LegacyProbe>("SELECT s.[ShortName] AS [Security], e.[ShortName] AS [ExchangeShort], e.[Name] AS [ExchangeName] FROM [SecurityBase] s JOIN [Exchanges] e ON e.[Id] = s.[ExchangeId] ORDER BY s.[ShortName]")
                .ToListAsync();
            Assert.Equal(3, securities.Count);
            Assert.Equal(("NMS", "NasdaqGS"), (securities[0].ExchangeShort, securities[0].ExchangeName));
            Assert.Equal(("NMS", "NasdaqGS"), (securities[1].ExchangeShort, securities[1].ExchangeName));
            Assert.Equal((" LSE", " London "), (securities[2].ExchangeShort, securities[2].ExchangeName));
            Assert.Equal(2, await ctx.Exchanges.CountAsync());
        }

        await using (var ctx = NewContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            var legacy = await ctx.Database
                .SqlQueryRaw<LegacyProbe>("SELECT [ShortName] AS [Security], [ExchangeShortName] AS [ExchangeShort], [ExchangeName] AS [ExchangeName] FROM [SecurityBase] ORDER BY [ShortName]")
                .ToListAsync();
            Assert.Equal(("NMS", "NasdaqGS"), (legacy[0].ExchangeShort, legacy[0].ExchangeName));
            Assert.Equal((" LSE", " London "), (legacy[2].ExchangeShort, legacy[2].ExchangeName));
        }
    }

    public static TheoryData<string, string?, string?, string?, string?, string> UnsupportedLegacyData => new()
    {
        { "blank short name", "   ", "Name", null, null, "NULL/blank" },
        { "null name", "NMS", null, null, null, "NULL/blank" },
        { "overlength short name", new string('S', 65), "Name", null, null, "longer than 64" },
        { "overlength name", "NMS", new string('N', 257), null, null, "longer than 64" },
        { "case-colliding short names", "NMS", "Nasdaq", "nms", "Nasdaq", "differ only by case" },
        { "trailing-space colliding short names", "NMS", "Nasdaq", "NMS ", "Nasdaq", "differ only by case" },
        { "conflicting names", "NMS", "Nasdaq", "NMS", "NasdaqGS", "conflicting ExchangeName" },
    };

    [Theory]
    [MemberData(nameof(UnsupportedLegacyData))]
    public async Task Migration_FailsWithActionableErrorAndRollsBackUnchanged_ForUnsupportedLegacyData(
        string scenario, string? shortA, string? nameA, string? shortB, string? nameB, string expectedMessage)
    {
        if (!_available) return;
        _ = scenario;

        var rows = new List<(string, string?, string?)> { ("A", shortA, nameA) };
        if (shortB is not null) rows.Add(("B", shortB, nameB));

        await using (var ctx = NewContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            await InsertLegacyRowsAsync(ctx, rows.ToArray());
        }

        await using (var ctx = NewContext())
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => ctx.Database.MigrateAsync());
            Assert.Contains("Exchange migration aborted", error.ToString());
            Assert.Contains(expectedMessage, error.ToString());
        }

        await using (var ctx = NewContext())
        {
            // Nothing changed: no new tables/columns, migration not recorded, source values intact.
            Assert.Equal(PreviousMigration, (await ctx.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(0, await ctx.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.tables WHERE name IN ('Exchanges','ExchangeHistories')").SingleAsync());
            var legacy = await ctx.Database
                .SqlQueryRaw<LegacyProbe>("SELECT [ShortName] AS [Security], ISNULL([ExchangeShortName], N'<null>') AS [ExchangeShort], ISNULL([ExchangeName], N'<null>') AS [ExchangeName] FROM [SecurityBase] ORDER BY [ShortName]")
                .ToListAsync();
            Assert.Equal(rows.Count, legacy.Count);
            Assert.Equal((shortA ?? "<null>", nameA ?? "<null>"), (legacy[0].ExchangeShort, legacy[0].ExchangeName));
        }
    }

    [Fact]
    public async Task DeletingAnExchangeWithSecurities_IsRestricted_AndKeepsTheSecurities()
    {
        if (!_available) return;
        await using (var ctx = NewContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            await InsertLegacyRowsAsync(ctx, ("A", "NMS", "Nasdaq"));
        }

        await using (var ctx = NewContext())
        {
            await ctx.Database.MigrateAsync();
            await Assert.ThrowsAnyAsync<Exception>(() => ctx.Database.ExecuteSqlRawAsync("DELETE FROM [Exchanges]"));
            Assert.Equal(1, await ctx.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [SecurityBase]").SingleAsync());
        }
    }

    [Fact]
    public async Task ConcurrentGetOrCreateOfTheSameExchange_ConvergesOnASingleRow()
    {
        if (!_available) return;
        await using (var ctx = NewContext()) await ctx.Database.MigrateAsync();

        var method = typeof(SecurityRepository).GetMethod("GetOrUpdateExchangeAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var domain = new Domain.Securities.Exchange { Name = "Nasdaq", ShortName = "NMS" };

        await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var ctx = NewContext();
            var repository = new SecurityRepository(
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SecurityRepository>.Instance,
                new ZiggyCreatures.Caching.Fusion.FusionCache(new ZiggyCreatures.Caching.Fusion.FusionCacheOptions()),
                ctx);
            var exchange = await (Task<Infrastructure.DB.Entities.Exchange>)method.Invoke(repository, [domain, CancellationToken.None])!;
            Assert.Equal("NMS", exchange.ShortName);
            await ctx.SaveChangesAsync();
        }));

        await using var verify = NewContext();
        Assert.Equal(1, await verify.Exchanges.CountAsync());
    }

    [Fact]
    public async Task ModelHasNoPendingChanges_AndPlainMigrateSucceedsWithoutSuppression()
    {
        if (!_available) return;
        await using var ctx = NewContext();
        Assert.False(ctx.GetService<IMigrationsAssembly>().ModelSnapshot is null);
        await ctx.Database.MigrateAsync();
        Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
    }

    [Theory]
    [InlineData("Split", "duplicate Split rows")]
    [InlineData("DividendPayout", "duplicate DividendPayout rows")]
    public async Task UniqueIndexMigration_FailsOnDuplicates_WithoutDeletingAnything(string table, string expected)
    {
        if (!_available) return;
        const string exchangeMigration = "20261205200113_AddExchangesAndMarketStateHistory";

        await using (var ctx = NewContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(exchangeMigration);
            var conn = ctx.Database.GetDbConnection();
            await conn.OpenAsync();
            var exchangeId = await InsertAsync(conn, "Exchanges", new() { ["Name"] = "n", ["ShortName"] = "s" });
            var currencyId = await InsertAsync(conn, "Currencies", new());
            var securityId = await InsertAsync(conn, "SecurityBase", new() { ["CurrencyId"] = currencyId, ["ExchangeId"] = exchangeId, ["Discriminator"] = "Stock", ["Symbol"] = "A", ["ShortName"] = "A" });
            var row = new Dictionary<string, object> { ["SecurityId"] = securityId };
            await InsertAsync(conn, table, row);
            await InsertAsync(conn, table, row);
        }

        await using (var ctx = NewContext())
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => ctx.Database.MigrateAsync());
            Assert.Contains("Unique index migration aborted", error.ToString());
            Assert.Contains(expected, error.ToString());
        }

        await using (var ctx = NewContext())
        {
            Assert.Equal(2, await ctx.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [" + table + "]").SingleAsync());
            Assert.Equal(exchangeMigration, (await ctx.Database.GetAppliedMigrationsAsync()).Last());
        }
    }
    private sealed class LegacyProbe
    {
        public string Security { get; set; } = "";
        public string ExchangeShort { get; set; } = "";
        public string ExchangeName { get; set; } = "";
    }
    // Fills every NOT NULL column with a type-appropriate default so the test does not depend on unrelated columns.
    private static async Task InsertLegacyRowsAsync(ApplicationDbContext ctx, params (string Symbol, string? ShortName, string? Name)[] securities)
    {
        var conn = ctx.Database.GetDbConnection();
        await conn.OpenAsync();
        var currencyId = await InsertAsync(conn, "Currencies", new());
        foreach (var (symbol, shortName, name) in securities)
            await InsertAsync(conn, "SecurityBase", new() { ["CurrencyId"] = currencyId, ["Discriminator"] = "Stock", ["ShortName"] = symbol, ["Symbol"] = symbol, ["ExchangeShortName"] = shortName!, ["ExchangeName"] = name! });
    }

    private static async Task<int> InsertAsync(System.Data.Common.DbConnection conn, string table, Dictionary<string, object> overrides)
    {
            var cols = new List<(string Name, string Type)>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT c.name, ty.name FROM sys.columns c JOIN sys.types ty ON ty.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID('{table}') AND c.is_identity = 0 AND (c.is_nullable = 0 OR c.name IN ('ExchangeName','ExchangeShortName'))";
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) cols.Add((r.GetString(0), r.GetString(1)));
            }
            var names = string.Join(",", cols.Select(c => $"[{c.Name}]"));
            var values = string.Join(",", cols.Select(c => overrides.TryGetValue(c.Name, out var v)
                ? (v is null ? "NULL" : v is string s ? "N'" + s.Replace("'", "''") + "'" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture))
                : c.Type switch
                {
                    "nvarchar" or "varchar" => "N'x'",
                    "datetime2" or "datetime" or "date" => "'2020-01-01'",
                    "float" or "real" or "decimal" or "int" or "bigint" or "smallint" or "tinyint" or "bit" => "0",
                    "uniqueidentifier" => "NEWID()",
                    _ => throw new InvalidOperationException($"Unhandled type {c.Type} for {table}.{c.Name}")
                }));
            await using var insert = conn.CreateCommand();
            insert.CommandText = $"INSERT INTO [{table}] ({names}) VALUES ({values}); SELECT CAST(SCOPE_IDENTITY() AS int)";
            return (int)(await insert.ExecuteScalarAsync())!;
    }
}
