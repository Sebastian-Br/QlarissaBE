using Microsoft.Extensions.Options;
using Qlarissa.Infrastructure.PyFinance.Options;

namespace Qlarissa.WebAPI.PythonServices;

public static class PythonServicesServiceCollectionExtensions
{
    public static IServiceCollection AddPythonServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PythonServicesOptions>().Bind(configuration.GetSection(PythonServicesOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<PythonServicesOptions>, PythonServicesOptionsValidator>();
        services.AddHostedService<PythonServicesHostedService>();
        return services;
    }
}
