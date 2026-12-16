using PowerPosition.Worker;
using Serilog;

const string ConsoleTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj} {Properties}{NewLine}{Exception}";

// A Windows service or a scheduled task starts in C:\Windows\System32. Work from the app folder so
// appsettings.json is found and relative paths (reports, logs) do not depend on how the app was started.
Directory.SetCurrentDirectory(AppContext.BaseDirectory);

// Bootstrap logger: reports failures that happen before the host's logger exists (e.g. invalid settings).
Log.Logger = new LoggerConfiguration().WriteTo.Console(outputTemplate: ConsoleTemplate).CreateBootstrapLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Configuration.AddCommandLine(args, CommandLineSwitches.Mappings);

    builder.Services.AddWindowsService(service => service.ServiceName = "PowerPosition");
    // Console is set in code, not only in appsettings.json, so the app is never silent.
    builder.Services.AddSerilog((services, logger) => logger
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .WriteTo.Console(outputTemplate: ConsoleTemplate));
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
