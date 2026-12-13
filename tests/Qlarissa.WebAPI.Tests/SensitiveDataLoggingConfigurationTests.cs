using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Qlarissa.Infrastructure.DB;

namespace Qlarissa.WebAPI.Tests;

public class SensitiveDataLoggingConfigurationTests
{
    private static bool IsEnabled(string? value)
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = "Server=localhost;Database=x" };
        if (value is string)
            values[DatabaseServiceCollectionExtensions.SensitiveDataLoggingKey] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddApplicationDbContext(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return context.GetService<IDbContextOptions>().FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()!.IsSensitiveDataLoggingEnabled;
    }

    [Fact]
    public void IsDisabledByDefault() => Assert.False(IsEnabled(null));

    [Fact]
    public void IsDisabledWhenFalse() => Assert.False(IsEnabled("false"));

    [Fact]
    public void IsEnabledWhenTrue() => Assert.True(IsEnabled("true"));

    private sealed class ListLoggerProvider(List<string> messages) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            messages.Add($"{logLevel}:{formatter(state, exception)}");
    }

    private static List<string> LogThroughConfiguredPipeline(string? logSql, string? loggingLevelOverride = null)
    {
        var values = new Dictionary<string, string?> { ["Logging:LogLevel:Default"] = "Information" };
        if (logSql is string)
            values[DatabaseServiceCollectionExtensions.SqlCommandLoggingKey] = logSql;
        if (loggingLevelOverride is string)
            values["Logging:LogLevel:" + DatabaseServiceCollectionExtensions.SqlCommandCategory] = loggingLevelOverride;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var messages = new List<string>();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConfiguration(configuration.GetSection("Logging")).AddProvider(new ListLoggerProvider(messages)).ConfigureSqlCommandLogging(configuration));
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<ILoggerFactory>();
        var sql = factory.CreateLogger(DatabaseServiceCollectionExtensions.SqlCommandCategory);
        sql.LogInformation("Executed DbCommand");
        sql.LogError("Failed executing DbCommand");
        factory.CreateLogger("Qlarissa.Other").LogInformation("other info");
        return messages;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    public void SqlCommands_AreLoggedByDefaultOrWhenTrue(string? value) =>
        Assert.Equal(["Information:Executed DbCommand", "Error:Failed executing DbCommand", "Information:other info"], LogThroughConfiguredPipeline(value));

    [Fact]
    public void SqlCommands_WhenFalse_OnlySqlInformationIsSuppressed_ErrorsAndOtherLogsRemain() =>
        Assert.Equal(["Error:Failed executing DbCommand", "Information:other info"], LogThroughConfiguredPipeline("false"));

    [Fact]
    public void SqlCommands_WhenFalse_BeatsAnExplicitLoggingLevelOverrideForTheCategory() =>
        Assert.DoesNotContain("Information:Executed DbCommand", LogThroughConfiguredPipeline("false", "Information"));
}
