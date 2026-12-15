using MagicMatch.Hinge;
using Microsoft.Extensions.Logging;

using var loggerFactory = LoggerFactory.Create(builder =>
{
    builder.AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "HH:mm:ss ";
    });
});

var logger = loggerFactory.CreateLogger("MagicMatch.Hinge");
var options = HingeOptions.FromEnvironment();

var configErrors = options.Validate();
if (configErrors.Count > 0)
{
    foreach (var error in configErrors)
        logger.LogError("Config: {Error}", error);
    return 2;
}

using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(18));
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var page = new AndroidHingePage(options, new Adb(options.Adb, options.Device), logger);

try
{
    await page.OpenAsync(cts.Token);
    await new HingeBot(options, page, logger).RunAsync(cts.Token);
    if (page.Matches > 0)
        logger.LogInformation("[HINGE] New matches this run: {Matches}", page.Matches);
    return 0;
}
catch (DeviceStopException ex)
{
    logger.LogError("{Error}", ex.Message);
    return 1;
}
catch (OperationCanceledException)
{
    logger.LogWarning("Run stopped (time limit or Ctrl+C).");
    return 0;
}
catch (Exception ex)
{
    logger.LogError(ex, "Hinge run failed.");
    return 1;
}
