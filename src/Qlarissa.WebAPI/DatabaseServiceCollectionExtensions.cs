using Microsoft.EntityFrameworkCore;
using Qlarissa.Infrastructure.DB;

namespace Qlarissa.WebAPI;

public static class DatabaseServiceCollectionExtensions
{
    public const string SensitiveDataLoggingKey = "Database:EnableSensitiveDataLogging";
    public const string SqlCommandLoggingKey = "Database:LogSqlCommands";
    public const string SqlCommandCategory = "Microsoft.EntityFrameworkCore.Database.Command";

    /// <summary>
    /// Controls EF Core's SQL command output (category Microsoft.EntityFrameworkCore.Database.Command, Information and below) via
    /// Database:LogSqlCommands (default true). When false, only Warning and above of that category (e.g. command failures) is logged;
    /// all other categories are unaffected. Independent of sensitive data logging.
    /// </summary>
    public static ILoggingBuilder ConfigureSqlCommandLogging(this ILoggingBuilder logging, IConfiguration configuration)
    {
        if (!configuration.GetValue(SqlCommandLoggingKey, true))
            logging.AddFilter(SqlCommandCategory, LogLevel.Warning);
        return logging;
    }

    /// <summary>
    /// Registers the DbContext. Sensitive data logging (parameter values and entity key/property values in logs and exceptions)
    /// is only enabled when Database:EnableSensitiveDataLogging is true; it defaults to false.
    /// </summary>
    public static IServiceCollection AddApplicationDbContext(this IServiceCollection services, IConfiguration configuration)
    {
        var sensitive = configuration.GetValue(SensitiveDataLoggingKey, false);
        return services.AddDbContext<ApplicationDbContext>(options =>
        {
            options.UseSqlServer(configuration.GetConnectionString("DefaultConnection"));
            if (sensitive)
                options.EnableSensitiveDataLogging();
        });
    }
}
