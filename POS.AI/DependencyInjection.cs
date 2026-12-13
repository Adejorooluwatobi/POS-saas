using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POS.AI.Agents;
using POS.AI.Agents.Tools;
using POS.AI.Configuration;
using POS.AI.Documents;
using POS.AI.History;
using POS.AI.MachineLearning;
using POS.AI.MachineLearning.AnomalyDetection;
using POS.AI.MachineLearning.Categorization;
using POS.AI.MachineLearning.Forecasting;
using POS.AI.MachineLearning.Intent;
using POS.AI.Providers;
using POS.AI.Storage;

namespace POS.AI;

public static class DependencyInjection
{
    public static IServiceCollection AddPosAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AiSettings>(configuration.GetSection(AiSettings.SectionName));

        services.AddHttpClient("PosAiLlmClient", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        // Phase 2: Custom ML.NET Training & Inference Services
        services.AddScoped<IProductCategorizerService, ProductCategorizerService>();
        services.AddScoped<IInventoryForecasterService, InventoryForecasterService>();
        services.AddScoped<IPriceAnomalyService, PriceAnomalyService>();
        services.AddScoped<IIntentClassifierService, IntentClassifierService>();

        // Phase 1: Multi-Provider Microsoft.Extensions.AI ChatClient (Gemini, Groq, GitHubModels, OpenAI, Ollama)
        services.AddScoped<MultiProviderChatClient>();
        services.AddScoped<IChatClient>(sp => sp.GetRequiredService<MultiProviderChatClient>());
        services.AddScoped<IAiProviderManager>(sp => sp.GetRequiredService<MultiProviderChatClient>());

        // Phase 3: Extensible Plug-In C# AI Tool Modules & Multi-Task Copilot Orchestrator
        services.AddScoped<GiftCardAiTools>();
        services.AddScoped<IGiftCardAiTools>(sp => sp.GetRequiredService<GiftCardAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<GiftCardAiTools>());

        services.AddScoped<OnboardingAiTools>();
        services.AddScoped<IOnboardingAiTools>(sp => sp.GetRequiredService<OnboardingAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<OnboardingAiTools>());

        services.AddScoped<CatalogInventoryAiTools>();
        services.AddScoped<ICatalogInventoryAiTools>(sp => sp.GetRequiredService<CatalogInventoryAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<CatalogInventoryAiTools>());

        services.AddScoped<AnalyticsAndOperationsAiTools>();
        services.AddScoped<IAnalyticsAndOperationsAiTools>(sp => sp.GetRequiredService<AnalyticsAndOperationsAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<AnalyticsAndOperationsAiTools>());

        services.AddScoped<TenantAndDirectoryAiTools>();
        services.AddScoped<ITenantAndDirectoryAiTools>(sp => sp.GetRequiredService<TenantAndDirectoryAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<TenantAndDirectoryAiTools>());

        services.AddScoped<PeopleAndOrgAiTools>();
        services.AddScoped<IPeopleAndOrgAiTools>(sp => sp.GetRequiredService<PeopleAndOrgAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<PeopleAndOrgAiTools>());

        services.AddScoped<MarketingAndSupplyChainAiTools>();
        services.AddScoped<IMarketingAndSupplyChainAiTools>(sp => sp.GetRequiredService<MarketingAndSupplyChainAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<MarketingAndSupplyChainAiTools>());

        services.AddScoped<OperationsAndIntelligenceAiTools>();
        services.AddScoped<IOperationsAndIntelligenceAiTools>(sp => sp.GetRequiredService<OperationsAndIntelligenceAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<OperationsAndIntelligenceAiTools>());

        services.AddScoped<DeepSystemIntelligenceAiTools>();
        services.AddScoped<IDeepSystemIntelligenceAiTools>(sp => sp.GetRequiredService<DeepSystemIntelligenceAiTools>());
        services.AddScoped<IPosAiToolModule>(sp => sp.GetRequiredService<DeepSystemIntelligenceAiTools>());

        services.AddScoped<IPosCopilotOrchestrator, PosCopilotOrchestrator>();
        services.AddScoped<IAiChatHistoryService, AiChatHistoryService>();
        services.AddScoped<IAiDocumentExtractorService, AiDocumentExtractorService>();
        services.AddScoped<IAiFileStorageProvider, CloudinaryAiFileStorageProvider>();
        services.AddHostedService<MlNetScheduledRetrainingService>();

        return services;
    }
}
