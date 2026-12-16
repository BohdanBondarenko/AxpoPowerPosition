using PowerPosition.Worker;
using Serilog;
using Serilog.Events;

// A scheduled task or a service may start in C:\Windows\System32. Work from the app folder so
// appsettings.json is found and relative paths (reports, logs) do not depend on how the app was started.
Directory.SetCurrentDirectory(AppContext.BaseDirectory);

// R9: console and a daily log file, set up in one place before the host, so start-up errors are logged too.
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj} {Properties}{NewLine}{Exception}")
    .WriteTo.File("logs/power-position-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30, shared: true,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj} {Properties}{NewLine}{Exception}")
    .CreateLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddSerilog();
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
