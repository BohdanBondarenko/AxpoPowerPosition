using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PowerPosition.Worker;
using PowerPosition.Worker.Configuration;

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
    public async Task Fails_on_start_when_the_retry_pause_is_zero()
    {
        using var host = BuildHost(new()
        {
            ["Extract:OutputFolder"] = _folder, ["Extract:IntervalMinutes"] = "5",
            ["Retry:InitialDelay"] = "00:00:00",
        });

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("InitialDelay", error.Message);
    }

    [Fact]
    public async Task Fails_on_start_when_MaxDelay_is_less_than_InitialDelay()
    {
        using var host = BuildHost(new()
        {
            ["Extract:OutputFolder"] = _folder, ["Extract:IntervalMinutes"] = "5",
            ["Retry:InitialDelay"] = "00:00:05",
            ["Retry:MaxDelay"] = "00:00:01",
        });

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("MaxDelay", error.Message);
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("1.00:00:01")]
    public async Task Fails_on_start_when_MaxRetryWindow_is_out_of_range(string maxRetryWindow)
    {
        using var host = BuildHost(new()
        {
            ["Extract:OutputFolder"] = _folder, ["Extract:IntervalMinutes"] = "5",
            ["Retry:MaxRetryWindow"] = maxRetryWindow,
        });

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("MaxRetryWindow", error.Message);
    }

    [Theory]
    [InlineData("00:00:05", "00:00:02")]
    [InlineData("00:00:01", "00:00:01")]
    public async Task Fails_on_start_when_MaxRetryWindow_is_not_greater_than_InitialDelay(string initialDelay, string maxRetryWindow)
    {
        using var host = BuildHost(new()
        {
            ["Extract:OutputFolder"] = _folder, ["Extract:IntervalMinutes"] = "5",
            ["Retry:InitialDelay"] = initialDelay,
            ["Retry:MaxDelay"] = initialDelay,
            ["Retry:MaxRetryWindow"] = maxRetryWindow,
        });

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("MaxRetryWindow", error.Message);
    }

    [Fact]
    public async Task Reports_an_unwritable_output_folder_by_name()
    {
        using var host = BuildHost(new() { ["Extract:OutputFolder"] = "C:\\bad|name<>", ["Extract:IntervalMinutes"] = "5" });

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("C:\\bad|name<>", error.Message);
    }

    [Fact]
    public void Command_line_overrides_the_config_file()
    {
        using var host = BuildHost(
            new() { ["Extract:OutputFolder"] = "from-config", ["Extract:IntervalMinutes"] = "5" },
            [$"--Extract:OutputFolder={_folder}", "--Extract:IntervalMinutes=7"]);

        var options = host.Services.GetRequiredService<IOptions<ExtractOptions>>().Value;

        Assert.Equal((_folder, 7), (options.OutputFolder, options.IntervalMinutes));
    }

    private static IHost BuildHost(Dictionary<string, string?> settings, string[]? args = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Configuration.AddCommandLine(args ?? []);
        builder.Services.AddPowerPosition();
        return builder.Build();
    }
}
