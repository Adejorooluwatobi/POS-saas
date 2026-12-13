using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using POS.AI.Configuration;
using POS.AI.MachineLearning.Categorization;
using POS.AI.MachineLearning.Forecasting;
using POS.AI.MachineLearning.Intent;

namespace POS.AI.MachineLearning;

/// <summary>
/// Lightweight background service that periodically retrains the 3 custom C# ML.NET models
/// (Product Categorizer, Demand Forecaster, and Intent Classifier) from fresh PostgreSQL data
/// so accuracy continuously improves as live POS sales and products grow.
/// </summary>
public class MlNetScheduledRetrainingService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AiSettings _settings;
    private readonly ILogger<MlNetScheduledRetrainingService> _logger;

    public MlNetScheduledRetrainingService(
        IServiceScopeFactory scopeFactory,
        IOptions<AiSettings> settings,
        ILogger<MlNetScheduledRetrainingService> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.EnableScheduledMlRetraining)
        {
            _logger.LogInformation("Scheduled ML.NET background retraining is disabled in AiSettings.");
            return;
        }

        // Wait 5 minutes after app startup so cold boots stay instant and never compete with migrations
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var intervalHours = Math.Clamp(_settings.ScheduledMlRetrainIntervalHours <= 0 ? 24 : _settings.ScheduledMlRetrainIntervalHours, 1, 168);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunRetrainingCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Scheduled ML.NET retraining cycle encountered a non-fatal error; will retry next interval.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromHours(intervalHours), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunRetrainingCycleAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var categorizer = scope.ServiceProvider.GetRequiredService<IProductCategorizerService>();
        var forecaster = scope.ServiceProvider.GetRequiredService<IInventoryForecasterService>();
        var intentClassifier = scope.ServiceProvider.GetRequiredService<IIntentClassifierService>();

        var catRes = await categorizer.TrainModelAsync(cancellationToken);
        var fcRes = await forecaster.TrainModelAsync(cancellationToken);
        var intRes = await intentClassifier.TrainModelAsync(cancellationToken);

        _logger.LogInformation(
            "Scheduled ML.NET auto-retraining completed: Categorizer={Cat}, Forecaster={Fc}, Intent={Int}",
            catRes.Summary, fcRes.Summary, intRes.Summary);
    }
}
