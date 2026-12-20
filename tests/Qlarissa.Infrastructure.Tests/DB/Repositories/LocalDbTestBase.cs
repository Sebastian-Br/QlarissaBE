using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Qlarissa.Infrastructure.DB;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>
/// Creates a throw-away LocalDB database before each test and drops it afterwards. xUnit creates a new test class instance
/// for every test, so every test gets its own database; configured databases are never touched.
/// When LocalDB is unavailable, <see cref="LocalDbAvailable"/> is false and the tests return early.
/// </summary>
public abstract class LocalDbTestBase : IAsyncLifetime
{
    private const string Server = "(localdb)\\MSSQLLocalDB";
    private readonly string _database = "QlarissaTest_" + Guid.NewGuid().ToString("N");

    protected bool LocalDbAvailable { get; private set; }

    protected string ConnectionString => $"Server={Server};Database={_database};Integrated Security=true;TrustServerCertificate=true;Encrypt=false;Connect Timeout=10";

    public async Task InitializeAsync()
    {
        try
        {
            await using var master = new SqlConnection($"Server={Server};Database=master;Integrated Security=true;TrustServerCertificate=true;Encrypt=false;Connect Timeout=10");
            await master.OpenAsync();
            await using var cmd = master.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{_database}]";
            await cmd.ExecuteNonQueryAsync();
            LocalDbAvailable = true;
        }
        catch (Exception)
        {
            LocalDbAvailable = false;
        }
    }

    public async Task DisposeAsync()
    {
        if (!LocalDbAvailable) return;
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection($"Server={Server};Database=master;Integrated Security=true;TrustServerCertificate=true;Encrypt=false");
        await master.OpenAsync();
        await using var cmd = master.CreateCommand();
        cmd.CommandText = $"ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]";
        await cmd.ExecuteNonQueryAsync();
    }

    protected ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(ConnectionString).Options);
}
