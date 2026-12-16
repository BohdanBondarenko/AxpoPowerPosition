using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PowerPosition.Worker;

namespace PowerPosition.Tests;

public sealed class HostConfigurationTests
{
    [Fact]
    public void Binds_valid_settings()
    {
        using var host = BuildHost(new() { ["Extract:OutputFolder"] = "out", ["Extract:IntervalMinutes"] = "15" });

        var options = host.Services.GetRequiredService<IOptions<ExtractOptions>>().Value;

        Assert.Equal(("out", 15), (options.OutputFolder, options.IntervalMinutes));
    }

    [Theory]
    [InlineData(null, "5")]
    [InlineData("out", null)]
    [InlineData("out", "0")]
    public async Task Fails_on_start_when_settings_are_missing_or_invalid(string? folder, string? interval)
    {
        using var host = BuildHost(new() { ["Extract:OutputFolder"] = folder, ["Extract:IntervalMinutes"] = interval });

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    private static IHost BuildHost(Dictionary<string, string?> settings)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddPowerPosition();
        return builder.Build();
    }
}
