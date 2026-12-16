using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PowerPosition.Worker;

namespace PowerPosition.Tests;

public sealed class HostConfigurationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PowerPositionTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Binds_valid_settings_and_creates_the_output_folder()
    {
        using var host = BuildHost(new() { ["Extract:OutputFolder"] = _folder, ["Extract:IntervalMinutes"] = "15" });

        var options = host.Services.GetRequiredService<IOptions<ExtractOptions>>().Value;

        Assert.Equal((_folder, 15), (options.OutputFolder, options.IntervalMinutes));
        Assert.Empty(Directory.GetFiles(_folder)); // the write check cleans up after itself
    }

    [Theory]
    [InlineData(null, "5")]
    [InlineData("", "5")]
    [InlineData("valid", null)]
    [InlineData("valid", "0")]
    [InlineData("valid", "1441")]
    [InlineData("valid", "abc")]
    [InlineData("C:\\bad|name<>", "5")]
    public async Task Fails_on_start_when_settings_are_missing_or_invalid(string? folder, string? interval)
    {
        using var host = BuildHost(new() { ["Extract:OutputFolder"] = folder == "valid" ? _folder : folder, ["Extract:IntervalMinutes"] = interval });

        await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());
    }

    [Fact]
    public async Task Fails_on_start_when_MaxDelay_is_below_InitialDelay()
    {
        using var host = BuildHost(new()
        {
            ["Extract:OutputFolder"] = _folder, ["Extract:IntervalMinutes"] = "5",
            ["Retry:InitialDelay"] = "00:00:05", ["Retry:MaxDelay"] = "00:00:00.5",
        });

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("MaxDelay", error.Message);
    }

    [Fact]
    public async Task Reports_an_unwritable_output_folder_by_name()
    {
        using var host = BuildHost(new() { ["Extract:OutputFolder"] = "C:\\bad|name<>", ["Extract:IntervalMinutes"] = "5" });

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("C:\\bad|name<>", error.Message);
    }

    [Fact]
    public void Command_line_switches_override_the_config_file()
    {
        using var host = BuildHost(
            new() { ["Extract:OutputFolder"] = "from-config", ["Extract:IntervalMinutes"] = "5" },
            ["--output", _folder, "--interval", "7"]);

        var options = host.Services.GetRequiredService<IOptions<ExtractOptions>>().Value;

        Assert.Equal((_folder, 7), (options.OutputFolder, options.IntervalMinutes));
    }

    [Fact]
    public async Task Rejects_a_missing_value_after_output()
    {
        using var host = BuildHost(new() { ["Extract:IntervalMinutes"] = "5" }, ["--output", "--interval", "1"]);

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("--output", error.Message);
        Assert.False(Directory.Exists("--interval"));
    }

    private static IHost BuildHost(Dictionary<string, string?> settings, string[]? args = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Configuration.AddCommandLine(args ?? [], CommandLineSwitches.Mappings);
        builder.Services.AddPowerPosition();
        return builder.Build();
    }
}
