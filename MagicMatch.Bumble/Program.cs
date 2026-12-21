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

using var cts = new CancellationTokenSource(PassLimit.FromEnvironment());
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var page = new AndroidBumblePage(options, new Adb(options.Adb, options.Device), logger);

try
{
    await page.OpenAsync(cts.Token); // clears popups first, so messaging starts from the app's main screen
    if (options.SendMessages)
    {
        var openers = Openers.Load(options.OpenersFile);
        if (openers.IsEmpty)
            logger.LogWarning("[BUMBLE] No openers in {File}: not messaging new matches.", options.OpenersFile);
        else
        {
            try
            {
                await new BumbleGreeter(new Adb(options.Adb, options.Device), openers, logger)
                    .GreetAsync(options.MaxMessagesPerExecution, options.MessageDelayMs, options.DryRun, cts.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("[BUMBLE] Messaging new matches failed: {Error}", ex.Message);
            }
        }
    }

    await page.OpenAsync(cts.Token);
    await new BumbleBot(options, page, logger).RunAsync(cts.Token);
    if (page.Matches > 0)
        logger.LogInformation("[BUMBLE] New matches this run: {Matches}", page.Matches);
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
    logger.LogError(ex, "Bumble run failed.");
    return 1;
}
