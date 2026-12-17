using Microsoft.Extensions.Options;
using PowerPosition.Worker.Configuration;
using PowerPosition.Worker.Services;

namespace PowerPosition.Worker;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddPowerPosition(this IServiceCollection services)
    {
        services.AddOptions<ExtractOptions>()
            .BindConfiguration(ExtractOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ExtractOptions>, OutputFolderValidator>();

        services.AddOptions<RetryOptions>()
            .BindConfiguration(RetryOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // All singletons are stateless, so overlapping extracts can share them safely.
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ITradeSource, PowerServiceTradeSource>();
        services.AddSingleton<IPositionWriter, CsvPositionWriter>();
        services.AddSingleton<PositionExtractor>();
        services.AddHostedService<ExtractScheduler>();
        return services;
    }
}
