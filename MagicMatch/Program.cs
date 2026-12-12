using MagicMatch.Bot;
using MagicMatch.Configuration;
using MagicMatch.Services;
using Microsoft.Extensions.Logging;

using var loggerFactory = LoggerFactory.Create(builder =>
{
    builder.AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "HH:mm:ss ";
    });
});

var logger = loggerFactory.CreateLogger("MagicMatch");
var options = BotOptions.FromEnvironment();

var configErrors = options.Validate();
if (configErrors.Count > 0)
{
    foreach (var error in configErrors)
        logger.LogError("Config: {Error}", error);
    return 2;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var bot = new MagicMatchBot(options, new TinderApiService(options, logger), logger);

try
{
    if (options.IsProduction)
    {
        logger.LogInformation("Production mode: executing once{DryRun}.", options.DryRun ? " (DRY RUN)" : "");
        await bot.RunOnceAsync(cts.Token);
    }
    else
    {
        logger.LogInformation("Development mode: executing until stopped{DryRun}.", options.DryRun ? " (DRY RUN)" : "");
        await bot.RunForeverAsync(cts.Token);
    }

    return 0;
}
catch (OperationCanceledException) when (cts.IsCancellationRequested)
{
    logger.LogInformation("Stopped by user.");
    return 0;
}
catch (TinderApiException ex)
{
    logger.LogError("{Error}", ex.Message);
    return 1;
}
catch (Exception ex)
{
    logger.LogError(ex, "Execution failed.");
    return 1;
}
