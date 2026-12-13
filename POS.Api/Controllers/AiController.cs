using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using POS.AI.Agents;
using POS.AI.Agents.Tools;
using POS.AI.History;
using POS.AI.MachineLearning.AnomalyDetection;
using POS.AI.MachineLearning.Categorization;
using POS.AI.MachineLearning.Forecasting;
using POS.AI.MachineLearning.Intent;
using POS.AI.Models;
using POS.AI.Providers;

namespace POS.Api.Controllers;

[ApiController]
[Route("api/ai")]
[Authorize(Policy = "StaffOnly")]
public class AiController : ControllerBase
{
    private readonly IAiProviderManager _providerManager;
    private readonly IProductCategorizerService _categorizerService;
    private readonly IInventoryForecasterService _forecasterService;
    private readonly IPriceAnomalyService _priceAnomalyService;
    private readonly IIntentClassifierService _intentClassifierService;
    private readonly IPosCopilotOrchestrator _copilotOrchestrator;
    private readonly IGiftCardAiTools _giftCardTools;
    private readonly IOnboardingAiTools _onboardingTools;
    private readonly ICatalogInventoryAiTools _catalogInventoryTools;
    private readonly IAnalyticsAndOperationsAiTools _analyticsTools;
    private readonly ITenantAndDirectoryAiTools _directoryTools;
    private readonly IPeopleAndOrgAiTools _peopleTools;
    private readonly IMarketingAndSupplyChainAiTools _marketingTools;
    private readonly IOperationsAndIntelligenceAiTools _opsTools;
    private readonly IDeepSystemIntelligenceAiTools _deepTools;
    private readonly IAiChatHistoryService _chatHistoryService;

    public AiController(
        IAiProviderManager providerManager,
        IProductCategorizerService categorizerService,
        IInventoryForecasterService forecasterService,
        IPriceAnomalyService priceAnomalyService,
        IIntentClassifierService intentClassifierService,
        IPosCopilotOrchestrator copilotOrchestrator,
        IGiftCardAiTools giftCardTools,
        IOnboardingAiTools onboardingTools,
        ICatalogInventoryAiTools catalogInventoryTools,
        IAnalyticsAndOperationsAiTools analyticsTools,
        ITenantAndDirectoryAiTools directoryTools,
        IPeopleAndOrgAiTools peopleTools,
        IMarketingAndSupplyChainAiTools marketingTools,
        IOperationsAndIntelligenceAiTools opsTools,
        IDeepSystemIntelligenceAiTools deepTools,
        IAiChatHistoryService chatHistoryService)
    {
        _providerManager = providerManager;
        _categorizerService = categorizerService;
        _forecasterService = forecasterService;
        _priceAnomalyService = priceAnomalyService;
        _intentClassifierService = intentClassifierService;
        _copilotOrchestrator = copilotOrchestrator;
        _giftCardTools = giftCardTools;
        _onboardingTools = onboardingTools;
        _catalogInventoryTools = catalogInventoryTools;
        _analyticsTools = analyticsTools;
        _directoryTools = directoryTools;
        _peopleTools = peopleTools;
        _marketingTools = marketingTools;
        _opsTools = opsTools;
        _deepTools = deepTools;
        _chatHistoryService = chatHistoryService;
    }

    // ── Phase 1: System & Multi-Provider Status ────────────────────────────

    [HttpGet("status")]
    public IActionResult GetStatus()
        => Ok(_providerManager.GetSystemStatus());

    [HttpGet("tools")]
    public IActionResult GetRegisteredToolCapabilities()
        => Ok(_copilotOrchestrator.GetAllRegisteredToolCapabilities());

    // ── Phase 2: Custom ML.NET Model Training & Inference ──────────────────

    [HttpPost("ml/train/categorizer")]
    public async Task<IActionResult> TrainCategorizer(CancellationToken cancellationToken)
        => Ok(await _categorizerService.TrainModelAsync(cancellationToken));

    [HttpPost("ml/predict/category")]
    public async Task<IActionResult> PredictCategory(
        [FromBody] CategoryPredictionRequestDto request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ProductName))
            return BadRequest(new { message = "ProductName is required." });

        return Ok(await _categorizerService.PredictCategoryAsync(request, cancellationToken));
    }

    [HttpPost("ml/train/forecaster")]
    public async Task<IActionResult> TrainForecaster(CancellationToken cancellationToken)
        => Ok(await _forecasterService.TrainModelAsync(cancellationToken));

    [HttpPost("ml/train/intent")]
    public async Task<IActionResult> TrainIntentClassifier(CancellationToken cancellationToken)
        => Ok(await _intentClassifierService.TrainModelAsync(cancellationToken));

    [HttpPost("failover/reset")]
    public IActionResult ResetFailoverCooldowns()
    {
        _providerManager.ResetFailoverCooldowns();
        return Ok(_providerManager.GetSystemStatus());
    }

    [HttpGet("ml/forecast/stockouts")]
    public async Task<IActionResult> ForecastStockouts(
        [FromQuery] Guid? storeId = null,
        CancellationToken cancellationToken = default)
        => Ok(await _forecasterService.ForecastStockoutsAsync(storeId, cancellationToken));

    [HttpPost("ml/check-price-anomaly")]
    public IActionResult CheckPriceAnomaly([FromBody] PriceAnomalyCheckRequestDto request)
        => Ok(_priceAnomalyService.CheckPriceAnomaly(request));

    // ── Phase 3: Multi-Task Copilot & Domain C# AI Tool Endpoints ──────────

    /// <summary>
    /// Multi-Task AI Copilot endpoint: processes single or compound prompts
    /// (e.g., "Create 1,000 gift cards ready to print, check low inventory, and compare stores")
    /// and returns conversational summary + interactive confirmation Action Cards.
    /// </summary>
    [HttpPost("copilot/chat")]
    public async Task<IActionResult> CopilotChat(
        [FromBody] CopilotChatRequestDto request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt))
            return BadRequest(new { message = "Prompt is required." });

        var response = await _copilotOrchestrator.ProcessPromptAsync(request, cancellationToken);

        try
        {
            var savedSessionId = await _chatHistoryService.SaveTurnAsync(
                request.SessionId,
                request.StoreId,
                request.Prompt,
                response,
                cancellationToken);

            if (savedSessionId.HasValue)
            {
                response = response with { SessionId = savedSessionId };
            }
        }
        catch
        {
            // Never block AI chat response if history persistence hits a transient issue
        }

        return Ok(response);
    }

    // ── Account-Synced PostgreSQL AI Chat History Endpoints ───────────────

    [HttpGet("history/sessions")]
    public async Task<IActionResult> GetChatHistorySessions(
        [FromQuery] string? search = null,
        [FromQuery] int limit = 30,
        CancellationToken cancellationToken = default)
        => Ok(await _chatHistoryService.ListSessionsAsync(search, limit, cancellationToken));

    [HttpGet("history/sessions/{sessionId:guid}")]
    public async Task<IActionResult> GetChatHistorySessionDetail(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var detail = await _chatHistoryService.GetSessionDetailAsync(sessionId, cancellationToken);
        return detail == null ? NotFound() : Ok(detail);
    }

    [HttpPost("history/sessions/{sessionId:guid}/messages")]
    public async Task<IActionResult> AppendChatHistoryMessage(
        Guid sessionId,
        [FromBody] AppendAiChatMessageRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var ok = await _chatHistoryService.AppendMessageAsync(sessionId, request, cancellationToken);
        return ok ? Ok(new { saved = true }) : NotFound();
    }

    [HttpDelete("history/sessions/{sessionId:guid}")]
    public async Task<IActionResult> ArchiveChatHistorySession(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var ok = await _chatHistoryService.ArchiveSessionAsync(sessionId, cancellationToken);
        return ok ? Ok(new { archived = true }) : NotFound();
    }

    [HttpDelete("history/sessions")]
    public async Task<IActionResult> ClearAllChatHistorySessions(
        CancellationToken cancellationToken = default)
    {
        var archivedCount = await _chatHistoryService.ArchiveAllSessionsAsync(cancellationToken);
        return Ok(new { archivedCount });
    }

    // 1. Gift Cards Batch (1-5,000 cards), Print Sheets, Empty Balance Audit & Block/Replace
    [HttpPost("gift-cards/batch-draft")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> DraftBatchGiftCards(
        [FromBody] BatchIssueGiftCardsRequestDto request,
        CancellationToken cancellationToken)
        => Ok(await _giftCardTools.DraftBatchGiftCardsAsync(request, cancellationToken));

    [HttpPost("gift-cards/batch-issue")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> ExecuteBatchIssueGiftCards(
        [FromBody] BatchIssueGiftCardsRequestDto request,
        CancellationToken cancellationToken)
        => Ok(await _giftCardTools.ExecuteBatchIssueGiftCardsAsync(request, cancellationToken));

    [HttpGet("gift-cards/balances")]
    public async Task<IActionResult> GetGiftCardBalances(
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
        => Ok(await _giftCardTools.ListGiftCardsAndBalancesAsync(search, cancellationToken));

    [HttpGet("gift-cards/empty-balances")]
    public async Task<IActionResult> ScanEmptyGiftCards(CancellationToken cancellationToken)
        => Ok(await _giftCardTools.ScanEmptyGiftCardsAsync(cancellationToken));

    [HttpPost("gift-cards/deactivate-empty")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> DeactivateEmptyGiftCards(CancellationToken cancellationToken)
    {
        var count = await _giftCardTools.DeactivateEmptyGiftCardsAsync(cancellationToken);
        return Ok(new { deactivatedCount = count, message = $"Deactivated {count} empty-balance gift card(s)." });
    }

    [HttpPost("gift-cards/security-action")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> ExecuteGiftCardSecurityAction(
        [FromBody] GiftCardSecurityActionRequestDto request,
        [FromQuery] bool commit = true,
        CancellationToken cancellationToken = default)
        => Ok(await _giftCardTools.ExecuteCardSecurityActionAsync(request, commit, cancellationToken));

    [HttpPost("gift-cards/recharge")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> RechargeGiftCardByAi(
        [FromBody] GiftCardRechargeRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _giftCardTools.RechargeGiftCardByAiAsync(request, cancellationToken));

    [HttpPost("gift-cards/delete-by-filter")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> DeleteGiftCardsByFilter(
        [FromBody] DeleteGiftCardsRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _giftCardTools.DeleteGiftCardsByFilterAsync(request, cancellationToken));

    // 2. Company & Store Onboarding Automation
    [HttpPost("onboarding/extract")]
    [AllowAnonymous]
    public async Task<IActionResult> ExtractOnboardingDraft(
        [FromBody] OnboardingExtractRequestDto request,
        CancellationToken cancellationToken)
        => Ok(await _onboardingTools.ExtractOnboardingDraftAsync(request, cancellationToken));

    // 3. Bulk Product Price Updates, Interactive Creation & Smart Inventory Automation
    [HttpPost("products/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreateProductInteractive(
        [FromBody] AiCreateProductRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _catalogInventoryTools.InteractiveCreateProductAsync(request, cancellationToken));

    [HttpPost("categories/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreateCategoryInteractive(
        [FromBody] AiCreateCategoryRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _catalogInventoryTools.InteractiveCreateCategoryAsync(request, cancellationToken));

    [HttpGet("inventory/ledger")]
    public async Task<IActionResult> GetInventoryLedger(
        [FromQuery] Guid? storeId = null,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
        => Ok(await _catalogInventoryTools.GetInventoryLedgerAsync(storeId, search, cancellationToken));

    [HttpPost("inventory/update-interactive")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> UpdateInventoryInteractive(
        [FromBody] AiInventoryUpdateRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _catalogInventoryTools.InteractiveUpdateInventoryAsync(request, cancellationToken));

    [HttpPost("products/draft-bulk-price")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> DraftBulkPriceUpdate(
        [FromBody] BulkPriceUpdateDraftRequestDto request,
        CancellationToken cancellationToken)
        => Ok(await _catalogInventoryTools.DraftBulkPriceUpdateAsync(request, cancellationToken));

    [HttpPost("products/apply-bulk-price")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> ApplyBulkPriceUpdate(
        [FromBody] ApplyBulkPriceUpdateRequestDto request,
        CancellationToken cancellationToken)
    {
        var updatedCount = await _catalogInventoryTools.ApplyBulkPriceUpdateAsync(request, cancellationToken);
        return Ok(new { updatedCount, message = $"Applied price updates to {updatedCount} product variant(s)." });
    }

    [HttpPost("inventory/draft-requisition")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> DraftSmartStockRequisition(
        [FromQuery] Guid? storeId = null,
        CancellationToken cancellationToken = default)
        => Ok(await _catalogInventoryTools.DraftSmartStockRequisitionAsync(storeId, cancellationToken));

    // 4. Multi-Store Transaction & Revenue Performance Comparison
    [HttpGet("analytics/store-comparison")]
    public async Task<IActionResult> CompareStorePerformance(
        [FromQuery] int lookbackDays = 30,
        CancellationToken cancellationToken = default)
        => Ok(await _analyticsTools.CompareStorePerformanceAsync(lookbackDays, cancellationToken));

    // 5. Live Tenant, Store & Retail Network Directory
    [HttpGet("directory/tenants")]
    public async Task<IActionResult> GetRegisteredTenantsDirectory(
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
        => Ok(await _directoryTools.ListRegisteredTenantsAsync(search, cancellationToken));

    [HttpGet("directory/stores")]
    public async Task<IActionResult> GetStoresDirectory(
        [FromQuery] Guid? tenantId = null,
        CancellationToken cancellationToken = default)
        => Ok(await _directoryTools.ListStoresAndBranchesAsync(tenantId, cancellationToken));

    [HttpGet("directory/overview")]
    public async Task<IActionResult> GetRetailNetworkOverview(CancellationToken cancellationToken = default)
        => Ok(await _directoryTools.GetRetailNetworkOverviewAsync(cancellationToken));

    // ── Wave 1: Customers, Staff, Roles, Stores, Tenants & Subscriptions ──

    [HttpPost("customers/create-interactive")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> CreateCustomerInteractive(
        [FromBody] AiCreateCustomerRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _peopleTools.InteractiveCreateCustomerAsync(request, cancellationToken));

    [HttpPost("staff/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreateStaffInteractive(
        [FromBody] AiCreateStaffRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _peopleTools.InteractiveCreateStaffAsync(request, cancellationToken));

    [HttpPost("staff/lifecycle")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> ExecuteStaffLifecycle(
        [FromBody] AiStaffLifecycleRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _peopleTools.ExecuteStaffLifecycleAsync(request, cancellationToken));

    [HttpPost("roles/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreateRoleInteractive(
        [FromBody] AiCreateRoleRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _peopleTools.InteractiveCreateRoleAsync(request, cancellationToken));

    [HttpPost("stores/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreateStoreInteractive(
        [FromBody] AiCreateStoreRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _peopleTools.InteractiveCreateStoreAsync(request, cancellationToken));

    [HttpPost("tenants/create-interactive")]
    [Authorize(Policy = "SuperAdminOnly")]
    public async Task<IActionResult> CreateTenantInteractive(
        [FromBody] AiCreateTenantRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _peopleTools.InteractiveCreateTenantAsync(request, cancellationToken));

    [HttpPost("tenants/lifecycle")]
    [Authorize(Policy = "SuperAdminOnly")]
    public async Task<IActionResult> ExecuteTenantLifecycle(
        [FromBody] AiTenantLifecycleRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _peopleTools.ExecuteTenantLifecycleAsync(request, cancellationToken));

    [HttpPost("subscriptions/manage")]
    [Authorize(Policy = "SuperAdminOnly")]
    public async Task<IActionResult> ManageTenantSubscription(
        [FromBody] AiManageSubscriptionRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _peopleTools.ManageTenantSubscriptionAsync(request, cancellationToken));

    // ── Wave 2: Soft-Deactivate, Promotions, Coupons, Loyalty, Supply Chain & Gift Card Extras ──

    [HttpPost("soft-deactivate")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> SoftDeactivateEntity(
        [FromBody] AiSoftDeactivateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        return request.EntityType.Trim().ToLowerInvariant() switch
        {
            "customer" => Ok(await _peopleTools.SoftDeactivateCustomerAsync(request.TargetQuery, request.CommitNow, cancellationToken)),
            "store" => Ok(await _peopleTools.SoftDeactivateStoreAsync(request.TargetQuery, request.CommitNow, cancellationToken)),
            "product" or "category" => Ok(await _marketingTools.SoftDeactivateCatalogItemAsync(request, cancellationToken)),
            "promotion" or "coupon" => Ok(await _marketingTools.SoftDeactivatePromotionOrCouponAsync(request, cancellationToken)),
            _ => BadRequest(new { message = $"Unsupported entity type '{request.EntityType}'." })
        };
    }

    [HttpPost("promotions/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreatePromotionInteractive(
        [FromBody] AiCreatePromotionRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.InteractiveCreatePromotionAsync(request, cancellationToken));

    [HttpPost("coupons/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreateCouponInteractive(
        [FromBody] AiCreateCouponRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.InteractiveCreateCouponAsync(request, cancellationToken));

    [HttpPost("loyalty/update-settings")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> UpdateLoyaltySettingsByAi(
        [FromBody] AiUpdateLoyaltySettingsRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.UpdateLoyaltySettingsAsync(request, cancellationToken));

    [HttpPost("requisitions/create-interactive")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> CreateStockRequisitionInteractive(
        [FromBody] AiCreateStockRequisitionRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.InteractiveCreateStockRequisitionAsync(request, cancellationToken));

    [HttpPost("requisitions/action")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> ActOnRequisitionByAi(
        [FromBody] AiRequisitionActionRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.ActOnStockRequisitionAsync(request, cancellationToken));

    [HttpPost("inventory-orders/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreateInventoryOrderInteractive(
        [FromBody] AiCreateInventoryOrderRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.InteractiveCreateInventoryOrderAsync(request, cancellationToken));

    [HttpPost("inventory-orders/action")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> ActOnInventoryOrderByAi(
        [FromBody] AiInventoryOrderActionRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.ActOnInventoryOrderAsync(request, cancellationToken));

    [HttpPost("gift-cards/link-customer")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> LinkGiftCardCustomerByAi(
        [FromBody] AiGiftCardLinkRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.LinkOrUnlinkGiftCardCustomerAsync(request, cancellationToken));

    [HttpPost("gift-cards/transfer")]
    [Authorize(Policy = "TenantStaffOnly")]
    public async Task<IActionResult> TransferGiftCardBalanceByAi(
        [FromBody] AiGiftCardTransferRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _marketingTools.TransferGiftCardBalanceAsync(request, cancellationToken));

    // ── Wave 3: Terminals ──

    [HttpPost("terminals/create-interactive")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> CreateTerminalInteractive(
        [FromBody] AiCreateTerminalRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _opsTools.InteractiveCreateTerminalAsync(request, cancellationToken));

    [HttpPost("terminals/action")]
    [Authorize(Policy = "TenantAdminOnly")]
    public async Task<IActionResult> ManageTerminalActionByAi(
        [FromBody] AiTerminalActionRequestDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _opsTools.ManageTerminalActionAsync(request, cancellationToken));

    // ── Deep Full-System 360° Read-Only Intelligence Endpoints ────────────

    [HttpGet("intelligence/product")]
    public async Task<IActionResult> InspectProductDeep(
        [FromQuery] string query,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.InspectProductDeepDetailsAsync(query, cancellationToken));

    [HttpGet("intelligence/customer")]
    public async Task<IActionResult> InspectCustomerDeep(
        [FromQuery] string query,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.InspectCustomerDeepProfileAsync(query, cancellationToken));

    [HttpGet("intelligence/categories")]
    public async Task<IActionResult> InspectCategoriesDeep(
        [FromQuery] string? query = null,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.InspectCategoriesDeepAsync(query, cancellationToken));

    [HttpGet("intelligence/staff-leaderboard")]
    public async Task<IActionResult> GetStaffLeaderboard(
        [FromQuery] int lookbackDays = 30,
        [FromQuery] string? filter = null,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.GetStaffPerformanceLeaderboardAsync(lookbackDays, filter, cancellationToken));

    [HttpGet("intelligence/terminal-leaderboard")]
    public async Task<IActionResult> GetTerminalLeaderboard(
        [FromQuery] int lookbackDays = 30,
        [FromQuery] string? store = null,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.GetTerminalPerformanceLeaderboardAsync(lookbackDays, store, cancellationToken));

    [HttpGet("intelligence/till-sessions")]
    public async Task<IActionResult> InspectTillSessionsDeep(
        [FromQuery] string? filter = null,
        [FromQuery] int limit = 20,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.InspectTillSessionsDeepAsync(filter, limit, cancellationToken));

    [HttpGet("intelligence/purchase-forensics")]
    public async Task<IActionResult> InspectPurchaseForensics(
        [FromQuery] string? query = null,
        [FromQuery] int limit = 20,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.InspectPurchaseAndCardForensicsAsync(query, limit, cancellationToken));

    [HttpGet("intelligence/audit-logs")]
    public async Task<IActionResult> InspectAuditLogsDeep(
        [FromQuery] string? query = null,
        [FromQuery] int limit = 25,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.InspectAuditLogsDeepAsync(query, limit, cancellationToken));

    [HttpGet("intelligence/expiring-deliveries")]
    public async Task<IActionResult> InspectExpiringAndDeliveries(
        [FromQuery] string? query = null,
        [FromQuery] int expiringWithinDays = 60,
        CancellationToken cancellationToken = default)
        => Ok(await _deepTools.InspectExpiringBatchesAndDeliveriesAsync(query, expiringWithinDays, cancellationToken));
}
