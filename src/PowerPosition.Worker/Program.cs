using PowerPosition.Worker;
using Serilog;

// Bootstrap logger: reports failures that happen before the host's logger exists (e.g. invalid settings).
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Configuration.AddCommandLine(args, new Dictionary<string, string>
    {
        ["--output"] = $"{ExtractOptions.SectionName}:{nameof(ExtractOptions.OutputFolder)}",
        ["--interval"] = $"{ExtractOptions.SectionName}:{nameof(ExtractOptions.IntervalMinutes)}",
    });

    builder.Services.AddSerilog((services, logger) => logger
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services));
    builder.Services.AddPowerPosition();

    builder.Build().Run();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "PowerPosition stopped because of an unhandled error");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}
