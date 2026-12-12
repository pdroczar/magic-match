using MagicMatch.Bumble;
using Microsoft.Extensions.Logging;

using var loggerFactory = LoggerFactory.Create(builder =>
{
    builder.AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "HH:mm:ss ";
    });
});

var logger = loggerFactory.CreateLogger("MagicMatch.Bumble");
var options = BumbleOptions.FromEnvironment();

var configErrors = options.Validate();
if (configErrors.Count > 0)
{
    foreach (var error in configErrors)
        logger.LogError("Config: {Error}", error);
    return 2;
}

using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(25));
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

await using var page = new PlaywrightBumblePage(options, logger);

try
{
    await page.OpenAsync(cts.Token);
    await new BumbleBot(options, page, logger).RunAsync(cts.Token);
    return 0;
}
catch (BumbleStopException ex)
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
    logger.LogError(ex, "Bumble run failed.");
    return 1;
}
