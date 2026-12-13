using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using POS.AI.Agents.Tools;
using POS.AI.MachineLearning.Intent;
using POS.AI.Models;
using POS.AI.Providers;
using POS.Domain.Interfaces;

namespace POS.AI.Agents;

public interface IPosCopilotOrchestrator
{
    IReadOnlyList<AiToolCapabilityDto> GetAllRegisteredToolCapabilities();
    Task<CopilotChatResponseDto> ProcessPromptAsync(CopilotChatRequestDto request, CancellationToken cancellationToken = default);
    Task<CopilotChatResponseDto> ProcessPromptAsync(CopilotChatRequestDto request, Func<string, Task>? onProgressStep, CancellationToken cancellationToken = default);
}

public class PosCopilotOrchestrator : IPosCopilotOrchestrator
{
    private readonly IEnumerable<IPosAiToolModule> _toolModules;
    private readonly IGiftCardAiTools _giftCardTools;
    private readonly IOnboardingAiTools _onboardingTools;
    private readonly ICatalogInventoryAiTools _catalogInventoryTools;
    private readonly IAnalyticsAndOperationsAiTools _analyticsTools;
    private readonly ITenantAndDirectoryAiTools _directoryTools;
    private readonly ITenantContext _tenantContext;
    private readonly IChatClient _chatClient;
    private readonly IAiProviderManager _providerManager;
    private readonly IIntentClassifierService? _intentClassifier;
    private readonly IPeopleAndOrgAiTools? _peopleTools;
    private readonly IMarketingAndSupplyChainAiTools? _marketingTools;
    private readonly IOperationsAndIntelligenceAiTools? _opsTools;
    private readonly IDeepSystemIntelligenceAiTools? _deepTools;

    private static readonly JsonSerializerOptions ToolJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private const string SuperAdminReadOnlyMessage =
        "As a System Super Admin, you have read-only oversight over tenant operational records (gift cards, products, categories, customers, staff, roles, stores, inventory, promotions, and terminals). " +
        "You CAN create/suspend/activate/restore Tenants and manage Tenant Subscriptions, while tenant operational changes must be performed by a Tenant Admin or Store Staff account.";

    public PosCopilotOrchestrator(
        IEnumerable<IPosAiToolModule> toolModules,
        IGiftCardAiTools giftCardTools,
        IOnboardingAiTools onboardingTools,
        ICatalogInventoryAiTools catalogInventoryTools,
        IAnalyticsAndOperationsAiTools analyticsTools,
        ITenantAndDirectoryAiTools directoryTools,
        ITenantContext tenantContext,
        IChatClient chatClient,
        IAiProviderManager providerManager,
        IIntentClassifierService? intentClassifier = null,
        IPeopleAndOrgAiTools? peopleTools = null,
        IMarketingAndSupplyChainAiTools? marketingTools = null,
        IOperationsAndIntelligenceAiTools? opsTools = null,
        IDeepSystemIntelligenceAiTools? deepTools = null)
    {
        _toolModules = toolModules;
        _giftCardTools = giftCardTools;
        _onboardingTools = onboardingTools;
        _catalogInventoryTools = catalogInventoryTools;
        _analyticsTools = analyticsTools;
        _directoryTools = directoryTools;
        _tenantContext = tenantContext;
        _chatClient = chatClient;
        _providerManager = providerManager;
        _intentClassifier = intentClassifier;
        _peopleTools = peopleTools;
        _marketingTools = marketingTools;
        _opsTools = opsTools;
        _deepTools = deepTools;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetAllRegisteredToolCapabilities()
        => _toolModules.SelectMany(m => m.GetCapabilities()).ToList();

    public Task<CopilotChatResponseDto> ProcessPromptAsync(
        CopilotChatRequestDto request,
        CancellationToken cancellationToken = default)
        => ProcessPromptAsync(request, null, cancellationToken);

    public async Task<CopilotChatResponseDto> ProcessPromptAsync(
        CopilotChatRequestDto request,
        Func<string, Task>? onProgressStep,
        CancellationToken cancellationToken = default)
    {
        var prompt = (request.Prompt ?? string.Empty).Trim();
        var wantsOfflineOnly = string.Equals(request.PreferredProvider?.Trim(), "Offline", StringComparison.OrdinalIgnoreCase);

        // ── Layer 1 & 2: Live Native LLM Tool-Calling Loop (Gemini Primary → Groq Auto-Failover) ──
        var cloudFallbackTriggered = false;
        string? cloudQuotaFailureBanner = null;
        var allCloudQuotasExhausted = false;

        if (!wantsOfflineOnly && _providerManager.HasAnyLiveProviderConfigured())
        {
            if (onProgressStep != null)
            {
                var initMsg = !string.IsNullOrWhiteSpace(request.ImageBase64)
                    ? "📷 Analyzing uploaded image with Gemini Vision..."
                    : "🧠 Understanding your request & selecting live RetailOS tools...";
                await onProgressStep(initMsg);
            }

            var (nativeResult, failBanner, exhaustedAll) = await TryRunNativeLlmAgentLoopAsync(request, prompt, onProgressStep, cancellationToken);
            if (nativeResult != null)
            {
                return nativeResult;
            }
            cloudFallbackTriggered = true;
            cloudQuotaFailureBanner = failBanner;
            allCloudQuotasExhausted = exhaustedAll;
        }

        if (onProgressStep != null)
        {
            await onProgressStep("⚙️ Running Offline ML.NET & live PostgreSQL query engine...");
        }

        // ── Layer 3: Offline ML.NET + Rule-Based Engine (Zero-Key / Cloud-Outage Safety Net) ──
        return await ProcessOfflineMlNetAsync(
            request,
            prompt,
            cloudFallbackTriggered,
            cloudQuotaFailureBanner,
            allCloudQuotasExhausted,
            cancellationToken);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // LAYER 1 & 2: TRUE NATIVE LLM MULTI-STEP FUNCTION / TOOL-CALLING LOOP
    // ═══════════════════════════════════════════════════════════════════════════

    private async Task<(CopilotChatResponseDto? Response, string? FailureBanner, bool AllQuotasExhausted)> TryRunNativeLlmAgentLoopAsync(
        CopilotChatRequestDto request,
        string prompt,
        Func<string, Task>? onProgressStep,
        CancellationToken cancellationToken)
    {
        var isSuperAdmin = _tenantContext.IsSuperAdmin;
        var executedTools = new List<string>();
        var actionCards = new List<CopilotActionCardDto>();
        var toolSummaries = new List<string>();

        var allTools = _toolModules.SelectMany(m => m.GetAiFunctions()).Cast<AITool>().ToList();
        var chatOptions = new ChatOptions
        {
            Tools = allTools,
            Temperature = 0.2f
        };

        var hasImageAttachment = !string.IsNullOrWhiteSpace(request.ImageBase64);
        if (hasImageAttachment)
        {
            // Force Gemini Vision first whenever an invoice/waybill/shelf-tag photo is uploaded
            chatOptions.AdditionalProperties ??= new AdditionalPropertiesDictionary();
            chatOptions.AdditionalProperties["PreferredProvider"] = "Gemini";
        }
        else if (!string.IsNullOrWhiteSpace(request.PreferredProvider))
        {
            chatOptions.AdditionalProperties ??= new AdditionalPropertiesDictionary();
            chatOptions.AdditionalProperties["PreferredProvider"] = request.PreferredProvider.Trim();
        }

        var isCashier = string.Equals(_tenantContext.SystemRole, "Cashier", StringComparison.OrdinalIgnoreCase);
        var roleInstruction = isSuperAdmin
            ? "ACTIVE USER ROLE: System Super Admin. " +
              "CAN DO (WRITE): Create new Tenants (InteractiveCreateTenant), Suspend/Activate/SoftDelete/Restore Tenants (ExecuteTenantLifecycle), and View/Update Tenant Subscriptions & Quotas (ManageTenantSubscription). " +
              "CAN DO (READ-ONLY): Inspect tenants, stores, customers, staff, products, categories, inventory, gift cards, promotions, terminals, transactions, till sessions, analytics, and audit logs. " +
              "CANNOT DO: Never create/modify/deactivate tenant operational records (gift cards, products, categories, customers, staff, roles, stores, inventory, promotions, coupons, loyalty settings, terminals, requisitions, or inventory orders). Politely explain read-only oversight if asked."
            : (isCashier
                ? "ACTIVE USER ROLE: Cashier (Frontline Store Staff). " +
                  "CAN DO: Look up product selling prices, barcodes, stock levels, categories, customer profiles/loyalty points, gift card balances, and daily stock alerts. " +
                  "CANNOT DO: Cost prices, profit margins, staff/terminal sales leaderboards, till cash variances, executive profit reports, and security audit logs are restricted to Supervisors, Store Managers, and Admins."
                : $"ACTIVE USER ROLE: {(string.IsNullOrWhiteSpace(_tenantContext.SystemRole) ? "Tenant Admin / Manager" : _tenantContext.SystemRole)} (FULL OPERATIONAL ACCESS within tenant scope). " +
                  "CAN DO: Manage Customers, Staff (with auto-generated temp password & 4-digit POS PIN), Roles, Stores, Products, Categories, Inventory, Gift Cards, Promotions, Coupons, Loyalty settings, Stock Requisitions, Inventory Orders, POS Terminals, Executive Analytics, Leaderboards, Forensics, Daily Briefings, Vision Invoice Scanning, and Read-Only Transactions, Till Sessions, & Audit Logs. " +
                  "CANNOT DO: Cannot create/suspend Tenants or modify Subscriptions (SuperAdmin only). Transactions and Till Sessions are strictly READ-ONLY for financial safety. Never permanently purge records — always use Soft-Delete / Deactivate with confirmation.");

        var systemPrompt =
            "You are RetailOS AI Agent (Retail Agent), a smart, conversational, enterprise POS assistant connected to live PostgreSQL data, MediatR business commands, and custom ML.NET models.\n" +
            $"{roleInstruction}\n" +
            $"Current UI Page: {request.CurrentPage ?? "Dashboard"}.\n" +
            "OPERATING RULES:\n" +
            "1. For casual greetings, thank-yous, or general questions, respond warmly and naturally WITHOUT calling tools.\n" +
            "2. For ANY question about live business data or ANY operational request across Customers, Staff, Roles, Stores, Tenants, Subscriptions, Products, Categories, Inventory, Gift Cards, Promotions, Coupons, Loyalty, Requisitions, Orders, Terminals, Transactions, Till Sessions, Analytics, or Audit Logs — ALWAYS call the appropriate C# tool(s):\n" +
            "   - Specific Product details (stock left per store, selling price per store, barcodes, expiry date/batches, where it was delivered from / driver) -> ALWAYS call InspectProductDeepDetails(productQuery).\n" +
            "   - Specific Customer info by name/phone/email/loyalty card -> ALWAYS call InspectCustomerDeepProfile(customerQuery).\n" +
            "   - Categories breakdown (counts, stock, products inside) -> call InspectCategoriesDeep.\n" +
            "   - Best-selling staff / top cashier / staff sales performance -> ALWAYS call GetStaffPerformanceLeaderboard.\n" +
            "   - Best-selling terminal / POS register performance -> ALWAYS call GetTerminalPerformanceLeaderboard.\n" +
            "   - Till sessions / open shifts / cash drawer variances -> ALWAYS call InspectTillSessionsDeep.\n" +
            "   - 'Which staff or card purchased this?', 'Was it a registered customer or anonymous?' -> ALWAYS call InspectPurchaseAndCardForensics.\n" +
            "   - 'Who did this?' / security trail / what changed -> ALWAYS call InspectAuditLogsDeep.\n" +
            "   - Expiring soon / expired batches / recent deliveries -> ALWAYS call InspectExpiringBatchesAndDeliveries.\n" +
            "   - Morning briefing / daily alerts / what needs attention today -> ALWAYS call GetProactiveDailyBriefing.\n" +
            "   - Uploaded photo of a supplier invoice, delivery waybill, or shelf price tag -> carefully read EVERY product name, quantity, cost/selling price, batch number, and expiry date from the image, then IMMEDIATELY call MatchExtractedInvoiceItems with a JSON array of the extracted lines so the user gets a one-click confirmation card!\n" +
            "   - Nigerian English & Pidgin support: Understand natural retail phrasing like 'how many Fanta remain for Lagos shop?', 'how much we dey sell Fanta?', 'who sell pass this week?', 'which card dem use buy am?', 'who touch this item?' and call the exact matching C# tool(s), replying clearly.\n" +
            "3. Slot-Filling Creation Tools:\n" +
            "   - Creating a Customer -> call InteractiveCreateCustomer with any details provided; if FirstName or Phone/Email is missing, ask clearly and let the user fill the inline form.\n" +
            "   - Creating a Staff member -> call InteractiveCreateStaff with any details provided (including roleName like 'Store Manager' and storeName). If FirstName, LastName, or Email is missing, ask clearly and let the user fill the inline form. Remind them a one-time temporary login password & 4-digit POS PIN will be auto-generated upon confirmation.\n" +
            "   - Creating a Product -> call InteractiveCreateProduct with any details provided; ask for missing Name or SellingPrice.\n" +
            "   - Creating a Movement Order / Inventory Order / Transfer -> ALWAYS call InteractiveCreateInventoryOrder DIRECTLY with whatever store, product, and quantity the user mentioned (do NOT just call ListStoresAndBranches/ListProducts without calling InteractiveCreateInventoryOrder — it resolves the store & product automatically and renders the pre-filled inline Movement Order form!).\n" +
            "   - Creating a Stock Requisition -> ALWAYS call InteractiveCreateStockRequisition DIRECTLY with whatever store, product, and quantity the user mentioned.\n" +
            "   - Creating a Store / Role / Category / Promotion / Coupon / Terminal / Tenant -> ALWAYS call its InteractiveCreate* tool directly with whatever details were given so the inline form renders immediately.\n" +
            "4. Gift card vocabulary mapping:\n" +
            "   - 'freeze', 'block', 'lock', 'suspend', 'disable', 'pause' -> BlockOrReplaceGiftCard(cardNumber, actionType='Block').\n" +
            "   - 'unfreeze', 'unlock', 'activate', 'reactivate', 'enable' -> BlockOrReplaceGiftCard(cardNumber, actionType='Activate').\n" +
            "   - 'top up', 'recharge', 'reload', 'fund' -> RechargeGiftCard(cardNumber, amount).\n" +
            "   - 'create/issue a gift card' (singular) -> DraftBatchGiftCards(quantity=1, initialValue=...). Convert '10k'->10000, '50k'->50000.\n" +
            "5. SAFETY RULES:\n" +
            "   - Only Soft-Delete / Deactivate with mandatory Confirmation Card (never permanent purge).\n" +
            "   - Transactions & Till Sessions are strictly READ-ONLY (never fabricate, edit, or delete sales/shifts).\n" +
            "   - NEVER invent or hallucinate IDs, balances, counts, or revenue figures — always report exact tool outputs.\n" +
            "6. When a write tool prepares a Draft Confirmation Card or Inline Form, summarize the exact preview and guide the user to click the button below to confirm.";

        var messages = BuildLlmConversationMessages(systemPrompt, request.History, prompt, request.ImageBase64, request.ImageMimeType);

        string providerUsed = "Gemini";
        string modelId = "gemini-3.5-flash-lite";
        bool isFailover = false;
        bool isQuotaWarning = false;
        string? quotaAlertBanner = null;

        const int maxToolRounds = 4;
        for (var round = 0; round < maxToolRounds; round++)
        {
            var resp = await _chatClient.GetResponseAsync(messages, chatOptions, cancellationToken);

            if (resp.AdditionalProperties != null)
            {
                if (resp.AdditionalProperties.TryGetValue("AllCloudProvidersFailed", out var failedObj) &&
                    failedObj is true)
                {
                    var failReason = resp.AdditionalProperties.TryGetValue("FailoverReason", out var fr) ? fr?.ToString() : null;
                    var allEx = resp.AdditionalProperties.TryGetValue("AllCloudQuotasExhausted", out var exObj) && exObj is true;
                    return (null, failReason, allEx); // Fall back seamlessly to Offline ML.NET Engine
                }

                if (resp.AdditionalProperties.TryGetValue("ProviderUsed", out var provObj) && provObj is string pStr && !string.IsNullOrWhiteSpace(pStr))
                {
                    providerUsed = pStr;
                }

                if (resp.AdditionalProperties.TryGetValue("IsFailover", out var foObj) && foObj is bool foBool && foBool)
                {
                    isFailover = true;
                }

                if (resp.AdditionalProperties.TryGetValue("IsQuotaWarning", out var qwObj) && qwObj is bool qwBool && qwBool)
                {
                    isQuotaWarning = true;
                }

                if (resp.AdditionalProperties.TryGetValue("FailoverReason", out var bannerObj) && bannerObj is string bStr && !string.IsNullOrWhiteSpace(bStr))
                {
                    quotaAlertBanner = bStr;
                }
            }

            if (!string.IsNullOrWhiteSpace(resp.ModelId))
            {
                modelId = resp.ModelId;
            }

            if (!string.IsNullOrWhiteSpace(resp.Text) && resp.Text.Contains("API Key Not Set Yet", StringComparison.OrdinalIgnoreCase))
            {
                return (null, null, false);
            }

            var assistantMsg = resp.Messages.LastOrDefault();
            var functionCalls = assistantMsg?.Contents.OfType<FunctionCallContent>().ToList() ?? [];

            if (functionCalls.Count == 0)
            {
                var finalText = string.IsNullOrWhiteSpace(resp.Text)
                    ? (toolSummaries.Count > 0 ? string.Join(" ", toolSummaries) : BuildNaturalConversationalFallback(prompt.ToLowerInvariant()))
                    : resp.Text.Trim();

                return (new CopilotChatResponseDto(
                    Prompt: prompt,
                    Reply: finalText,
                    ProviderUsed: FormatProviderLabel(providerUsed, modelId, isFailover),
                    ExecutedTools: executedTools,
                    ActionCards: actionCards,
                    Timestamp: DateTimeOffset.UtcNow,
                    IsQuotaWarning: isQuotaWarning,
                    QuotaAlertBanner: quotaAlertBanner,
                    AllCloudQuotasExhausted: false
                ), null, false);
            }

            // Append assistant's tool-call turn and execute each requested C# tool with RBAC checks
            messages.Add(assistantMsg!);
            var toolResultContents = new List<AIContent>();

            foreach (var call in functionCalls)
            {
                if (onProgressStep != null)
                {
                    await onProgressStep(FormatToolProgressLabel(call.Name));
                }

                var (toolJson, toolSummary) = await DispatchLlmToolCallAsync(
                    call,
                    request,
                    executedTools,
                    actionCards,
                    cancellationToken);

                if (!string.IsNullOrWhiteSpace(toolSummary))
                {
                    toolSummaries.Add(toolSummary);
                }

                toolResultContents.Add(new FunctionResultContent(call.CallId, toolJson));
            }

            messages.Add(new ChatMessage(ChatRole.Tool, toolResultContents));
        }

        // Max rounds reached after tool execution — return grounded tool summaries
        return (new CopilotChatResponseDto(
            Prompt: prompt,
            Reply: toolSummaries.Count > 0
                ? string.Join(" ", toolSummaries)
                : "I completed your requested actions. Check the interactive cards below.",
            ProviderUsed: FormatProviderLabel(providerUsed, modelId, isFailover),
            ExecutedTools: executedTools,
            ActionCards: actionCards,
            Timestamp: DateTimeOffset.UtcNow,
            IsQuotaWarning: isQuotaWarning,
            QuotaAlertBanner: quotaAlertBanner,
            AllCloudQuotasExhausted: false
        ), null, false);
    }

    private async Task<(string JsonResult, string Summary)> DispatchLlmToolCallAsync(
        FunctionCallContent call,
        CopilotChatRequestDto request,
        List<string> executedTools,
        List<CopilotActionCardDto> actionCards,
        CancellationToken cancellationToken)
    {
        var isSuperAdmin = _tenantContext.IsSuperAdmin;
        var args = call.Arguments ?? new Dictionary<string, object?>();
        var fnName = (call.Name ?? string.Empty).Trim();

        try
        {
            switch (fnName)
            {
                case "DraftBatchGiftCards":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);

                    var qty = Math.Clamp(GetIntArg(args, "quantity", 1), 1, 5000);
                    var val = Math.Max(0m, GetDecimalArg(args, "initialValue", 5000m));
                    var prefix = GetStringArg(args, "prefix");

                    var draft = await _giftCardTools.DraftBatchGiftCardsAsync(
                        new BatchIssueGiftCardsRequestDto(qty, val, request.StoreId, prefix, PrintFormat: "Both"),
                        cancellationToken);

                    executedTools.Add("GiftCardAiTools.DraftBatchGiftCards");
                    var summary = $"Drafted {qty:N0} gift card(s) at ₦{val:N2} each (total ₦{draft.TotalBatchValue:N2}) for {draft.StoreName}, ready to confirm and print.";
                    actionCards.Add(BuildGiftCardBatchCard(qty, val, draft));
                    return (JsonSerializer.Serialize(new { draft.BatchReference, draft.StoreName, draft.QuantityRequested, draft.InitialValuePerCard, draft.TotalBatchValue, summary }, ToolJsonOptions), summary);
                }

                case "ListGiftCardsAndBalances":
                {
                    var search = GetStringArg(args, "searchQuery") ?? GetStringArg(args, "search");
                    var report = await _giftCardTools.ListGiftCardsAndBalancesAsync(search, cancellationToken);
                    executedTools.Add("GiftCardAiTools.ListGiftCardsAndBalances");
                    actionCards.Add(BuildGiftCardBalanceListCard(report));
                    return (JsonSerializer.Serialize(new
                    {
                        report.TotalCards,
                        report.ActiveCards,
                        report.InactiveCards,
                        report.TotalStoredBalance,
                        sampleCards = report.Cards.Take(15).ToList(),
                        report.Summary
                    }, ToolJsonOptions), report.Summary);
                }

                case "ScanEmptyGiftCards":
                {
                    var emptyScan = await _giftCardTools.ScanEmptyGiftCardsAsync(cancellationToken);
                    executedTools.Add("GiftCardAiTools.ScanEmptyGiftCards");
                    var summary = $"Scanned gift card registry: found {emptyScan.TotalEmptyCardsCount} card(s) with ₦0.00 balance ({emptyScan.InactiveOver30DaysCount} older than 30 days).";
                    actionCards.Add(BuildEmptyGiftCardsCard(emptyScan, isSuperAdmin));
                    return (JsonSerializer.Serialize(new
                    {
                        emptyScan.TotalEmptyCardsCount,
                        emptyScan.InactiveOver30DaysCount,
                        sampleEmptyCards = emptyScan.EmptyCards.Take(15).ToList(),
                        summary
                    }, ToolJsonOptions), summary);
                }

                case "BlockOrReplaceGiftCard":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);

                    var cardNo = GetStringArg(args, "cardNumber") ?? ParseCardNumber(request.Prompt);
                    var rawAction = GetStringArg(args, "actionType") ?? "Block";
                    var normalizedAction = NormalizeSecurityAction(rawAction);

                    var secResult = await _giftCardTools.ExecuteCardSecurityActionAsync(
                        new GiftCardSecurityActionRequestDto(cardNo, normalizedAction, "Requested via RetailOS AI Agent"),
                        commitChanges: false,
                        cancellationToken);

                    executedTools.Add("GiftCardAiTools.BlockOrReplaceGiftCard");
                    actionCards.Add(BuildGiftCardSecurityCard(secResult, normalizedAction));
                    return (JsonSerializer.Serialize(secResult, ToolJsonOptions), secResult.Summary);
                }

                case "RechargeGiftCard":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);

                    var cardNo = GetStringArg(args, "cardNumber") ?? ParseCardNumber(request.Prompt);
                    var amount = GetDecimalArg(args, "amount", 0m);
                    if (amount <= 0m) amount = ParseCardValue(request.Prompt.ToLowerInvariant());

                    var rechargeDraft = await _giftCardTools.RechargeGiftCardByAiAsync(
                        new GiftCardRechargeRequestDto(cardNo, amount, CommitNow: false),
                        cancellationToken);

                    executedTools.Add("GiftCardAiTools.RechargeGiftCard");
                    actionCards.Add(BuildGiftCardRechargeCard(rechargeDraft));
                    return (JsonSerializer.Serialize(rechargeDraft, ToolJsonOptions), rechargeDraft.Summary);
                }

                case "DeleteGiftCardsByFilter":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);

                    var prefixOrCard = GetStringArg(args, "prefixOrCardNumber");
                    var onlyAi = GetBoolArg(args, "onlyAiGenerated", false);

                    var delDraft = await _giftCardTools.DeleteGiftCardsByFilterAsync(
                        new DeleteGiftCardsRequestDto(prefixOrCard, onlyAi, CommitNow: false),
                        cancellationToken);

                    executedTools.Add("GiftCardAiTools.DeleteGiftCardsByFilter");
                    actionCards.Add(BuildGiftCardDeleteCard(prefixOrCard, onlyAi, delDraft));
                    return (JsonSerializer.Serialize(delDraft, ToolJsonOptions), delDraft.Summary);
                }

                case "InteractiveCreateProduct":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);

                    var name = GetStringArg(args, "name");
                    var sellingPrice = GetNullableDecimalArg(args, "sellingPrice");
                    var costPrice = GetNullableDecimalArg(args, "costPrice");
                    var initialStock = GetNullableIntArg(args, "initialStock");
                    var readyToCommit = !string.IsNullOrWhiteSpace(name) && sellingPrice is > 0m;

                    var prodResult = await _catalogInventoryTools.InteractiveCreateProductAsync(
                        new AiCreateProductRequestDto(
                            Name: name,
                            SellingPrice: sellingPrice,
                            CostPrice: costPrice,
                            InitialStockQuantity: initialStock,
                            StoreId: request.StoreId,
                            CommitNow: readyToCommit),
                        cancellationToken);

                    executedTools.Add("CatalogInventoryAiTools.InteractiveCreateProduct");
                    actionCards.Add(BuildProductCreationCard(prodResult));
                    return (JsonSerializer.Serialize(prodResult, ToolJsonOptions), prodResult.PromptQuestionOrSummary);
                }

                case "InteractiveCreateCategory":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);

                    var name = GetStringArg(args, "name");
                    var catResult = await _catalogInventoryTools.InteractiveCreateCategoryAsync(
                        new AiCreateCategoryRequestDto(name, CommitNow: !string.IsNullOrWhiteSpace(name)),
                        cancellationToken);

                    executedTools.Add("CatalogInventoryAiTools.InteractiveCreateCategory");
                    actionCards.Add(BuildCategoryCreationCard(catResult));
                    return (JsonSerializer.Serialize(catResult, ToolJsonOptions), catResult.Summary);
                }

                case "GetInventoryLedger":
                {
                    var search = GetStringArg(args, "search");
                    var ledger = await _catalogInventoryTools.GetInventoryLedgerAsync(request.StoreId, search, cancellationToken);
                    executedTools.Add("CatalogInventoryAiTools.GetInventoryLedger");
                    actionCards.Add(BuildInventoryLedgerCard(ledger));
                    return (JsonSerializer.Serialize(new
                    {
                        ledger.TotalRecords,
                        ledger.TotalUnitsAvailable,
                        ledger.LowStockCount,
                        ledger.OutOfStockCount,
                        sampleItems = ledger.Items.Take(15).ToList(),
                        ledger.Summary
                    }, ToolJsonOptions), ledger.Summary);
                }

                case "InteractiveUpdateInventory":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);

                    var prodName = GetStringArg(args, "productNameOrSku");
                    var qty = GetNullableIntArg(args, "quantity");
                    var mode = GetStringArg(args, "mode") ?? "Add";
                    var readyToCommit = !string.IsNullOrWhiteSpace(prodName) && qty is >= 0;

                    var invResult = await _catalogInventoryTools.InteractiveUpdateInventoryAsync(
                        new AiInventoryUpdateRequestDto(prodName, qty, mode, request.StoreId, CommitNow: readyToCommit),
                        cancellationToken);

                    executedTools.Add("CatalogInventoryAiTools.InteractiveUpdateInventory");
                    actionCards.Add(BuildInventoryUpdateCard(invResult));
                    return (JsonSerializer.Serialize(invResult, ToolJsonOptions), invResult.PromptQuestionOrSummary);
                }

                case "DraftBulkPriceUpdate":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);

                    var catOrKw = GetStringArg(args, "categoryOrKeyword");
                    var pct = GetDecimalArg(args, "percentageChange", 10m);

                    var priceDraft = await _catalogInventoryTools.DraftBulkPriceUpdateAsync(
                        new BulkPriceUpdateDraftRequestDto(catOrKw, pct),
                        cancellationToken);

                    executedTools.Add("CatalogInventoryAiTools.DraftBulkPriceUpdate (ML.NET Anomaly Guard)");
                    actionCards.Add(BuildBulkPriceCard(pct, priceDraft));
                    return (JsonSerializer.Serialize(new
                    {
                        priceDraft.FilterApplied,
                        priceDraft.PercentageChange,
                        priceDraft.TotalMatchedVariants,
                        priceDraft.AnomalyCount,
                        priceDraft.Summary
                    }, ToolJsonOptions), priceDraft.Summary);
                }

                case "ForecastStockoutsAndDraftRequisition":
                {
                    var reqDraft = await _catalogInventoryTools.DraftSmartStockRequisitionAsync(request.StoreId, cancellationToken);
                    executedTools.Add("CatalogInventoryAiTools.ForecastStockoutsAndDraftRequisition (ML.NET)");
                    actionCards.Add(BuildStockRequisitionCard(reqDraft));
                    return (JsonSerializer.Serialize(new
                    {
                        reqDraft.StoreName,
                        reqDraft.DraftRequisitionNumber,
                        reqDraft.TotalAtRiskItems,
                        reqDraft.EstimatedTotalRestockCost,
                        sampleAtRisk = reqDraft.Items.Take(10).ToList(),
                        reqDraft.Summary
                    }, ToolJsonOptions), reqDraft.Summary);
                }

                case "CompareStorePerformance":
                {
                    var days = GetIntArg(args, "lookbackDays", 30);
                    var storeReport = await _analyticsTools.CompareStorePerformanceAsync(days, cancellationToken);
                    executedTools.Add("AnalyticsAndOperationsAiTools.CompareStorePerformance");
                    actionCards.Add(BuildStorePerformanceCard(storeReport));
                    return (JsonSerializer.Serialize(storeReport, ToolJsonOptions), storeReport.AiInsightSummary);
                }

                case "ListRegisteredTenants":
                {
                    var search = GetStringArg(args, "searchQuery");
                    var tenantReport = await _directoryTools.ListRegisteredTenantsAsync(search, cancellationToken);
                    executedTools.Add("TenantAndDirectoryAiTools.ListRegisteredTenants");
                    actionCards.Add(BuildTenantDirectoryCard(tenantReport));
                    return (JsonSerializer.Serialize(tenantReport, ToolJsonOptions), tenantReport.Summary);
                }

                case "ListStoresAndBranches":
                {
                    var storeDirectory = await _directoryTools.ListStoresAndBranchesAsync(null, cancellationToken);
                    executedTools.Add("TenantAndDirectoryAiTools.ListStoresAndBranches");
                    actionCards.Add(BuildStoreDirectoryCard(storeDirectory));
                    return (JsonSerializer.Serialize(storeDirectory, ToolJsonOptions), storeDirectory.Summary);
                }

                case "GetRetailNetworkOverview":
                {
                    var overview = await _directoryTools.GetRetailNetworkOverviewAsync(cancellationToken);
                    executedTools.Add("TenantAndDirectoryAiTools.GetRetailNetworkOverview");
                    actionCards.Add(BuildRetailOverviewCard(overview));
                    return (JsonSerializer.Serialize(overview, ToolJsonOptions), overview.Summary);
                }

                case "ExtractCompanyOnboardingDraft":
                {
                    var desc = GetStringArg(args, "businessDescription") ?? request.Prompt;
                    var onboardDraft = await _onboardingTools.ExtractOnboardingDraftAsync(
                        new OnboardingExtractRequestDto(desc),
                        cancellationToken);

                    executedTools.Add("OnboardingAiTools.ExtractCompanyOnboardingDraft (ML.NET Categorizer)");
                    actionCards.Add(BuildOnboardingCard(onboardDraft));
                    return (JsonSerializer.Serialize(onboardDraft, ToolJsonOptions), onboardDraft.Summary);
                }

                // ── Wave 1: Customers, Staff, Roles, Stores, Tenants & Subscriptions ──

                case "ListCustomers":
                {
                    if (_peopleTools == null) break;
                    var rep = await _peopleTools.ListCustomersAsync(GetStringArg(args, "searchQuery"), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.ListCustomers");
                    actionCards.Add(new CopilotActionCardDto("CustomerDirectory", $"Customers ({rep.TotalCustomers})", $"{rep.ActiveCustomers} active customer(s) in CRM", "Live Database", "Primary", "Open Customers Page", "/api/customers", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InteractiveCreateCustomer":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.InteractiveCreateCustomerAsync(new AiCreateCustomerRequestDto(
                        FirstName: GetStringArg(args, "firstName"),
                        LastName: GetStringArg(args, "lastName"),
                        Phone: GetStringArg(args, "phone"),
                        Email: GetStringArg(args, "email"),
                        StoreId: request.StoreId,
                        CommitNow: false), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.InteractiveCreateCustomer");
                    actionCards.Add(new CopilotActionCardDto(
                        "CustomerCreationWizard",
                        res.IsComplete ? $"Confirm New Customer: {res.FirstName} {res.LastName}".Trim() : "Create New Customer — Details Needed",
                        res.IsComplete ? $"{res.Phone ?? res.Email} • Loyalty Card auto-generated on save" : $"Missing: {string.Join(", ", res.MissingFields)}",
                        res.IsComplete ? "Ready to Confirm" : "Waiting for Input",
                        "Primary",
                        "Confirm & Create Customer",
                        "/api/ai/customers/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.PromptQuestionOrSummary);
                }

                case "SoftDeactivateCustomer":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.SoftDeactivateCustomerAsync(GetStringArg(args, "customerQuery") ?? "", commitNow: false, cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.SoftDeactivateCustomer");
                    actionCards.Add(BuildSoftDeactivateCard(res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "GetCustomerTransactions":
                {
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.GetCustomerTransactionsAsync(GetStringArg(args, "customerQuery") ?? "", cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.GetCustomerTransactions");
                    actionCards.Add(new CopilotActionCardDto("TransactionReadOnlyList", $"Customer Orders: {res.CustomerName}", $"{res.TotalTransactions} order(s) • Total ₦{res.TotalSpent:N2}", "Read-Only", "Primary", "Open Transactions", "/api/transactions", res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "ListStaffMembers":
                {
                    if (_peopleTools == null) break;
                    var rep = await _peopleTools.ListStaffMembersAsync(GetStringArg(args, "searchQuery"), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.ListStaffMembers");
                    actionCards.Add(new CopilotActionCardDto("StaffDirectory", $"Staff Roster ({rep.TotalStaff})", $"{rep.ActiveStaff} active staff member(s)", "Live Database", "Primary", "Open Staff Page", "/api/staff", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InteractiveCreateStaff":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.InteractiveCreateStaffAsync(new AiCreateStaffRequestDto(
                        FirstName: GetStringArg(args, "firstName"),
                        LastName: GetStringArg(args, "lastName"),
                        Email: GetStringArg(args, "email"),
                        RoleName: GetStringArg(args, "roleName"),
                        StoreId: request.StoreId,
                        StoreName: GetStringArg(args, "storeName"),
                        CommitNow: false), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.InteractiveCreateStaff");
                    actionCards.Add(new CopilotActionCardDto(
                        "StaffCreationWizard",
                        res.IsComplete ? $"Confirm New Staff: {res.FirstName} {res.LastName}" : "Create New Staff — Details Needed",
                        res.IsComplete
                            ? $"Role: {res.ResolvedRoleName} • Store: {res.ResolvedStoreName ?? "All Stores"} • Auto-generates Temp Password & POS PIN"
                            : $"Pre-selected Role: {res.ResolvedRoleName} • Store: {res.ResolvedStoreName ?? "Select Store"} • Missing: {string.Join(", ", res.MissingFields)}",
                        res.IsComplete ? "Confirm & Generate Credentials" : "Waiting for Input",
                        "Primary",
                        "Confirm & Create Staff",
                        "/api/ai/staff/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.PromptQuestionOrSummary);
                }

                case "ExecuteStaffLifecycle":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.ExecuteStaffLifecycleAsync(new AiStaffLifecycleRequestDto(
                        GetStringArg(args, "staffQuery") ?? "",
                        GetStringArg(args, "action") ?? "SoftDelete",
                        CommitNow: false), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.ExecuteStaffLifecycle");
                    actionCards.Add(new CopilotActionCardDto(
                        "StaffLifecycleConfirm",
                        $"{res.Action}: {res.StaffName}",
                        res.Summary,
                        res.StaffId.HasValue ? "Requires Confirmation" : "Not Found",
                        res.Action == "SoftDelete" ? "Danger" : "Primary",
                        res.StaffId.HasValue ? $"Confirm {res.Action}" : "Open Staff Page",
                        "/api/ai/staff/lifecycle",
                        new { staffQuery = res.Email ?? res.StaffName, action = res.Action, staffFound = res.StaffId.HasValue }));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "ListRoles":
                {
                    if (_peopleTools == null) break;
                    var rep = await _peopleTools.ListRolesAsync(cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.ListRoles");
                    actionCards.Add(new CopilotActionCardDto("RoleDirectory", $"Staff Roles ({rep.TotalRoles})", rep.Summary, "Live Database", "Primary", "Open Roles Page", "/api/roles", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InteractiveCreateRole":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.InteractiveCreateRoleAsync(new AiCreateRoleRequestDto(
                        GetStringArg(args, "name"), GetStringArg(args, "systemRole"), GetStringArg(args, "description"), CommitNow: false), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.InteractiveCreateRole");
                    actionCards.Add(new CopilotActionCardDto(
                        "RoleCreateConfirm",
                        res.IsComplete ? $"Create Role: {res.Name}" : "Create Custom Role",
                        res.Summary,
                        res.IsComplete ? "Ready to Confirm" : "Input Needed",
                        "Primary",
                        "Confirm Create Role",
                        "/api/ai/roles/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "InteractiveCreateStore":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.InteractiveCreateStoreAsync(new AiCreateStoreRequestDto(
                        GetStringArg(args, "name"), GetStringArg(args, "code"), GetStringArg(args, "city"),
                        GetStringArg(args, "address"), GetStringArg(args, "phone"), CommitNow: false), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.InteractiveCreateStore");
                    actionCards.Add(new CopilotActionCardDto(
                        "StoreCreationWizard",
                        res.IsComplete ? $"Create Store Branch: {res.Name}" : "Create New Store — Details Needed",
                        res.IsComplete ? $"{res.Code} • {res.City} • {res.Address}" : $"Missing: {string.Join(", ", res.MissingFields)}",
                        res.IsComplete ? "Ready to Confirm" : "Waiting for Input",
                        "Primary",
                        "Confirm & Create Store",
                        "/api/ai/stores/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.PromptQuestionOrSummary);
                }

                case "SoftDeactivateStore":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.SoftDeactivateStoreAsync(GetStringArg(args, "storeQuery") ?? "", commitNow: false, cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.SoftDeactivateStore");
                    actionCards.Add(BuildSoftDeactivateCard(res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "InteractiveCreateTenant":
                {
                    if (!isSuperAdmin) return DenySuperAdminOnlyAction(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.InteractiveCreateTenantAsync(new AiCreateTenantRequestDto(
                        BusinessName: GetStringArg(args, "businessName"),
                        ContactEmail: GetStringArg(args, "contactEmail"),
                        AdminFirstName: GetStringArg(args, "adminFirstName"),
                        AdminLastName: GetStringArg(args, "adminLastName"),
                        AdminEmail: GetStringArg(args, "adminEmail"),
                        Plan: GetStringArg(args, "plan") ?? "Starter",
                        DurationType: GetStringArg(args, "durationType") ?? "30_DAYS",
                        CommitNow: false), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.InteractiveCreateTenant");
                    actionCards.Add(new CopilotActionCardDto(
                        "TenantCreationWizard",
                        res.IsComplete ? $"Onboard Tenant: {res.BusinessName}" : "Create New Tenant — Details Needed",
                        res.IsComplete ? $"Plan: {res.Plan} • Owner: {res.AdminFirstName} {res.AdminLastName} ({res.AdminEmail})" : $"Missing: {string.Join(", ", res.MissingFields)}",
                        res.IsComplete ? "SuperAdmin Confirm" : "Waiting for Input",
                        "Primary",
                        "Confirm & Create Tenant",
                        "/api/ai/tenants/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.PromptQuestionOrSummary);
                }

                case "ExecuteTenantLifecycle":
                {
                    if (!isSuperAdmin) return DenySuperAdminOnlyAction(executedTools);
                    if (_peopleTools == null) break;
                    var res = await _peopleTools.ExecuteTenantLifecycleAsync(new AiTenantLifecycleRequestDto(
                        GetStringArg(args, "tenantQuery") ?? "",
                        GetStringArg(args, "action") ?? "Suspend",
                        CommitNow: false), cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.ExecuteTenantLifecycle");
                    actionCards.Add(new CopilotActionCardDto(
                        "TenantLifecycleConfirm",
                        $"{res.Action} Tenant: {res.BusinessName}",
                        res.Summary,
                        res.TenantId.HasValue ? "SuperAdmin Confirm" : "Not Found",
                        res.Action is "Suspend" or "SoftDelete" ? "Danger" : "Success",
                        res.TenantId.HasValue ? $"Confirm {res.Action}" : "Open Tenants Page",
                        "/api/ai/tenants/lifecycle",
                        new { tenantQuery = res.BusinessName, action = res.Action, tenantFound = res.TenantId.HasValue }));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "ManageTenantSubscription":
                {
                    if (!isSuperAdmin) return DenySuperAdminOnlyAction(executedTools);
                    if (_peopleTools == null) break;
                    var reqDto = new AiManageSubscriptionRequestDto(
                        TenantQuery: GetStringArg(args, "tenantQuery") ?? "",
                        Plan: GetStringArg(args, "plan"),
                        Status: GetStringArg(args, "status"),
                        MaxStores: GetNullableIntArg(args, "maxStores"),
                        MaxStaff: GetNullableIntArg(args, "maxStaff"),
                        MaxTerminals: GetNullableIntArg(args, "maxTerminals"),
                        CommitNow: false);
                    var res = await _peopleTools.ManageTenantSubscriptionAsync(reqDto, cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.ManageTenantSubscription");
                    actionCards.Add(new CopilotActionCardDto(
                        "TenantSubscriptionConfirm",
                        $"Subscription: {res.TenantName} ({res.CurrentPlan})",
                        $"Status: {res.CurrentStatus} • Quotas: {res.MaxStores} stores / {res.MaxStaff} staff / {res.MaxTerminals} terminals",
                        res.HasProposedChanges ? "Confirm Plan Update" : "Live Subscription",
                        "Primary",
                        res.HasProposedChanges ? "Confirm Subscription Update" : "Open Tenants Page",
                        "/api/ai/subscriptions/manage",
                        new { request = reqDto, result = res }));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                // ── Wave 2: Catalog Read/Deactivate, Promos, Coupons, Loyalty, Supply Chain & Gift Card Extras ──

                case "ListProducts":
                {
                    if (_marketingTools == null) break;
                    var rep = await _marketingTools.ListProductsAsync(GetStringArg(args, "searchQuery"), cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.ListProducts");
                    actionCards.Add(new CopilotActionCardDto("ProductDirectory", $"Products ({rep.TotalProducts})", $"{rep.ActiveProducts} active SKU(s) in catalog", "Live Database", "Primary", "Open Products Page", "/api/products", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "ListCategories":
                {
                    if (_marketingTools == null) break;
                    var rep = await _marketingTools.ListCategoriesAsync(cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.ListCategories");
                    actionCards.Add(new CopilotActionCardDto("CategoryDirectory", $"Categories ({rep.TotalCategories})", rep.Summary, "Live Database", "Primary", "Open Categories Page", "/api/categories", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "SoftDeactivateCatalogItem":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var res = await _marketingTools.SoftDeactivateCatalogItemAsync(new AiSoftDeactivateRequestDto(
                        GetStringArg(args, "entityType") ?? "Product",
                        GetStringArg(args, "targetQuery") ?? "", CommitNow: false), cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.SoftDeactivateCatalogItem");
                    actionCards.Add(BuildSoftDeactivateCard(res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "ListPromotionsAndCoupons":
                {
                    if (_marketingTools == null) break;
                    var rep = await _marketingTools.ListPromotionsAndCouponsAsync(cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.ListPromotionsAndCoupons");
                    actionCards.Add(new CopilotActionCardDto("PromotionDirectory", $"Promotions ({rep.TotalPromotions})", $"{rep.ActivePromotions} active promotion(s)", "Live Database", "Primary", "Open Promotions Page", "/api/promotions", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InteractiveCreatePromotion":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var res = await _marketingTools.InteractiveCreatePromotionAsync(new AiCreatePromotionRequestDto(
                        Name: GetStringArg(args, "name"),
                        Type: GetStringArg(args, "type") ?? "Percent",
                        Value: GetNullableDecimalArg(args, "value"),
                        Code: GetStringArg(args, "code"),
                        MinPurchase: GetNullableDecimalArg(args, "minPurchase"),
                        DurationDays: GetNullableIntArg(args, "durationDays") ?? 30,
                        StoreId: request.StoreId,
                        CommitNow: false), cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.InteractiveCreatePromotion");
                    actionCards.Add(new CopilotActionCardDto(
                        "PromotionCreationWizard",
                        res.IsComplete ? $"Create Promotion: {res.Name}" : "Create New Promotion — Details Needed",
                        res.PromptQuestionOrSummary,
                        res.IsComplete ? "Ready to Confirm" : "Waiting for Input",
                        "Primary",
                        "Confirm & Create Promotion",
                        "/api/ai/promotions/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.PromptQuestionOrSummary);
                }

                case "InteractiveCreateCoupon":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var reqDto = new AiCreateCouponRequestDto(
                        GetStringArg(args, "promotionNameOrCode"),
                        GetStringArg(args, "couponCode"),
                        GetIntArg(args, "maxUses", 50),
                        CommitNow: false);
                    var res = await _marketingTools.InteractiveCreateCouponAsync(reqDto, cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.InteractiveCreateCoupon");
                    actionCards.Add(new CopilotActionCardDto(
                        "CouponCreateConfirm",
                        $"Create Coupon: {res.CouponCode ?? "New"}",
                        res.Summary,
                        res.IsComplete ? "Ready to Confirm" : "Input Needed",
                        "Primary",
                        res.IsComplete ? "Confirm Create Coupon" : "Open Promotions Page",
                        "/api/ai/coupons/create-interactive",
                        new { request = reqDto, result = res }));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "SoftDeactivatePromotionOrCoupon":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var res = await _marketingTools.SoftDeactivatePromotionOrCouponAsync(new AiSoftDeactivateRequestDto(
                        GetStringArg(args, "entityType") ?? "Promotion",
                        GetStringArg(args, "targetQuery") ?? "", CommitNow: false), cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.SoftDeactivatePromotionOrCoupon");
                    actionCards.Add(BuildSoftDeactivateCard(res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "GetLoyaltyOverview":
                {
                    if (_marketingTools == null) break;
                    var rep = await _marketingTools.GetLoyaltyOverviewAsync(cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.GetLoyaltyOverview");
                    actionCards.Add(new CopilotActionCardDto("LoyaltyOverview", "Loyalty Program & Ledger", rep.Summary, rep.LoyaltyProgramEnabled ? "Enabled" : "Disabled", "Primary", "Open Loyalty Page", "/api/loyalty/settings", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "UpdateLoyaltySettings":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var reqDto = new AiUpdateLoyaltySettingsRequestDto(
                        Enabled: TryGetArgCaseInsensitive(args, "enabled", out var en) && en != null ? GetBoolArg(args, "enabled", true) : null,
                        EarnRate: GetNullableDecimalArg(args, "earnRate"),
                        RedeemRate: GetNullableDecimalArg(args, "redeemRate"),
                        MinRedemptionPoints: GetNullableIntArg(args, "minRedemptionPoints"),
                        CommitNow: false);
                    var res = await _marketingTools.UpdateLoyaltySettingsAsync(reqDto, cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.UpdateLoyaltySettings");
                    actionCards.Add(new CopilotActionCardDto("LoyaltySettingsConfirm", "Update Loyalty Settings", res.Summary, "Confirm Update", "Primary", "Confirm Loyalty Settings", "/api/ai/loyalty/update-settings", reqDto));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "ListStockRequisitions":
                {
                    if (_marketingTools == null) break;
                    var rep = await _marketingTools.ListStockRequisitionsAsync(cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.ListStockRequisitions");
                    actionCards.Add(new CopilotActionCardDto("StockRequisitionList", $"Stock Requisitions ({rep.TotalCount})", rep.Summary, "Live Database", "Primary", "Open Requisitions", "/api/stock-requisitions", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InteractiveCreateStockRequisition":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var res = await _marketingTools.InteractiveCreateStockRequisitionAsync(new AiCreateStockRequisitionRequestDto(
                        RequestingStoreName: GetStringArg(args, "requestingStoreName"),
                        RequestingStoreId: request.StoreId,
                        ProductNameOrSku: GetStringArg(args, "productNameOrSku"),
                        Quantity: GetNullableIntArg(args, "quantity"),
                        Notes: GetStringArg(args, "notes"),
                        CommitNow: false), cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.InteractiveCreateStockRequisition");
                    actionCards.Add(new CopilotActionCardDto(
                        "StockRequisitionCreationWizard",
                        res.IsComplete ? $"Confirm Stock Requisition: {res.ProductName}" : "Create Stock Requisition — Details Needed",
                        res.IsComplete
                            ? $"{res.Quantity} unit(s) of {res.ProductName} ({res.ProductSku}) → {res.RequestingStoreName}"
                            : $"Missing: {string.Join(", ", res.MissingFields)}",
                        res.IsComplete ? "Ready to Confirm" : "Waiting for Input",
                        "Primary",
                        "Confirm & Create Requisition",
                        "/api/ai/requisitions/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.PromptQuestionOrSummary);
                }

                case "ActOnStockRequisition":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var reqDto = new AiRequisitionActionRequestDto(
                        GetStringArg(args, "requisitionNumberOrId") ?? "",
                        GetStringArg(args, "action") ?? "Approve",
                        GetStringArg(args, "reason"),
                        CommitNow: false);
                    var res = await _marketingTools.ActOnStockRequisitionAsync(reqDto, cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.ActOnStockRequisition");
                    actionCards.Add(new CopilotActionCardDto("RequisitionActionConfirm", $"{res.Action} Requisition {res.RequisitionNumber}", res.Summary, res.RequisitionId.HasValue ? "Confirm Action" : "Not Found", "Warning", res.RequisitionId.HasValue ? $"Confirm {res.Action}" : "Open Requisitions", "/api/ai/requisitions/action", new { request = reqDto, found = res.RequisitionId.HasValue }));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "ListInventoryOrders":
                {
                    if (_marketingTools == null) break;
                    var rep = await _marketingTools.ListInventoryOrdersAsync(cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.ListInventoryOrders");
                    actionCards.Add(new CopilotActionCardDto("InventoryOrderList", $"Movement / Inventory Orders ({rep.TotalCount})", rep.Summary, "Live Database", "Primary", "Open Movement Orders", "/api/inventory-orders", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InteractiveCreateInventoryOrder":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var res = await _marketingTools.InteractiveCreateInventoryOrderAsync(new AiCreateInventoryOrderRequestDto(
                        TransferType: GetStringArg(args, "transferType") ?? "HqToStore",
                        SourceStoreName: GetStringArg(args, "sourceStoreName"),
                        DestinationStoreName: GetStringArg(args, "destinationStoreName"),
                        DestinationStoreId: request.StoreId,
                        ProductNameOrSku: GetStringArg(args, "productNameOrSku"),
                        Quantity: GetNullableIntArg(args, "quantity"),
                        DriverName: GetStringArg(args, "driverName"),
                        DriverPhone: GetStringArg(args, "driverPhone"),
                        VehiclePlateNumber: GetStringArg(args, "vehiclePlateNumber"),
                        Notes: GetStringArg(args, "notes"),
                        CommitNow: false), cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.InteractiveCreateInventoryOrder");
                    actionCards.Add(new CopilotActionCardDto(
                        "InventoryOrderCreationWizard",
                        res.IsComplete ? $"Confirm Movement Order: {res.ProductName}" : "Create Movement Order — Details Needed",
                        res.IsComplete
                            ? $"{res.Quantity} unit(s) of {res.ProductName} ({res.ProductSku}) → {res.DestinationStoreName} ({res.TransferType})"
                            : $"Store: {res.DestinationStoreName ?? "Select"} • Product: {res.ProductName ?? "Select"} • Missing: {string.Join(", ", res.MissingFields)}",
                        res.IsComplete ? "Ready to Confirm" : "Enter Quantity & Confirm",
                        "Primary",
                        "Confirm & Create Movement Order",
                        "/api/ai/inventory-orders/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.PromptQuestionOrSummary);
                }

                case "ActOnInventoryOrder":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var reqDto = new AiInventoryOrderActionRequestDto(
                        GetStringArg(args, "orderNumberOrId") ?? "",
                        GetStringArg(args, "action") ?? "Dispatch",
                        GetStringArg(args, "notes"),
                        CommitNow: false);
                    var res = await _marketingTools.ActOnInventoryOrderAsync(reqDto, cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.ActOnInventoryOrder");
                    actionCards.Add(new CopilotActionCardDto("InventoryOrderActionConfirm", $"{res.Action} Order {res.OrderNumber}", res.Summary, res.OrderId.HasValue ? "Confirm Action" : "Not Found", "Warning", res.OrderId.HasValue ? $"Confirm {res.Action}" : "Open Inventory", "/api/ai/inventory-orders/action", new { request = reqDto, found = res.OrderId.HasValue }));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "LinkOrUnlinkGiftCardCustomer":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var reqDto = new AiGiftCardLinkRequestDto(
                        GetStringArg(args, "cardNumber") ?? "",
                        GetStringArg(args, "customerQuery"),
                        GetBoolArg(args, "unlink", false),
                        CommitNow: false);
                    var res = await _marketingTools.LinkOrUnlinkGiftCardCustomerAsync(reqDto, cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.LinkOrUnlinkGiftCardCustomer");
                    actionCards.Add(new CopilotActionCardDto("GiftCardLinkConfirm", res.Unlink ? $"Unlink Card #{res.CardNumber}" : $"Link Card #{res.CardNumber}", res.Summary, res.CardId.HasValue ? "Confirm" : "Not Found", "Primary", res.CardId.HasValue ? (res.Unlink ? "Confirm Unlink" : "Confirm Link Customer") : "Open Gift Cards", "/api/ai/gift-cards/link-customer", new { request = reqDto, ready = res.CardId.HasValue && (res.Unlink || res.CustomerId.HasValue) }));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "TransferGiftCardBalance":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_marketingTools == null) break;
                    var reqDto = new AiGiftCardTransferRequestDto(
                        GetStringArg(args, "sourceCardNumber") ?? "",
                        GetStringArg(args, "destinationCardNumber") ?? "",
                        GetDecimalArg(args, "amount", 0m),
                        CommitNow: false);
                    var res = await _marketingTools.TransferGiftCardBalanceAsync(reqDto, cancellationToken);
                    executedTools.Add("MarketingAndSupplyChainAiTools.TransferGiftCardBalance");
                    actionCards.Add(new CopilotActionCardDto("GiftCardTransferConfirm", $"Transfer ₦{res.Amount:N2} ({res.SourceCardNumber} → {res.DestinationCardNumber})", res.Summary, "Confirm Transfer", "Warning", "Confirm Balance Transfer", "/api/ai/gift-cards/transfer", reqDto));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                // ── Wave 3: Terminals, Read-Only Transactions & Tills, Executive Analytics, Audit Logs ──

                case "ListTerminals":
                {
                    if (_opsTools == null) break;
                    var rep = await _opsTools.ListTerminalsAsync(GetStringArg(args, "storeQuery"), cancellationToken);
                    executedTools.Add("OperationsAndIntelligenceAiTools.ListTerminals");
                    actionCards.Add(new CopilotActionCardDto("TerminalDirectory", $"POS Terminals ({rep.TotalTerminals})", $"{rep.OnlineTerminals} online terminal(s)", "Live Database", "Primary", "Open Terminals Page", "/api/terminals", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InteractiveCreateTerminal":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_opsTools == null) break;
                    var reqDto = new AiCreateTerminalRequestDto(
                        GetStringArg(args, "label"),
                        GetStringArg(args, "storeName"),
                        request.StoreId,
                        CommitNow: false);
                    var res = await _opsTools.InteractiveCreateTerminalAsync(reqDto, cancellationToken);
                    executedTools.Add("OperationsAndIntelligenceAiTools.InteractiveCreateTerminal");
                    actionCards.Add(new CopilotActionCardDto(
                        "TerminalCreationWizard",
                        res.IsComplete ? $"Register Terminal: {res.Label}" : "Register POS Terminal — Details Needed",
                        res.Summary,
                        res.IsComplete ? "Confirm & Generate Pairing Code" : "Waiting for Input",
                        "Primary",
                        "Confirm & Register Terminal",
                        "/api/ai/terminals/create-interactive",
                        res));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "ManageTerminalAction":
                {
                    if (isSuperAdmin) return DenySuperAdminWrite(executedTools);
                    if (_opsTools == null) break;
                    var reqDto = new AiTerminalActionRequestDto(
                        GetStringArg(args, "terminalQuery") ?? "",
                        GetStringArg(args, "action") ?? "ReconnectPin",
                        CommitNow: false);
                    var res = await _opsTools.ManageTerminalActionAsync(reqDto, cancellationToken);
                    executedTools.Add("OperationsAndIntelligenceAiTools.ManageTerminalAction");
                    actionCards.Add(new CopilotActionCardDto("TerminalActionConfirm", $"{res.Action}: {res.TerminalLabel}", res.Summary, res.TerminalId.HasValue ? "Confirm" : "Not Found", res.Action == "Disconnect" ? "Danger" : "Primary", res.TerminalId.HasValue ? $"Confirm {res.Action}" : "Open Terminals", "/api/ai/terminals/action", new { request = reqDto, found = res.TerminalId.HasValue }));
                    return (JsonSerializer.Serialize(res, ToolJsonOptions), res.Summary);
                }

                case "SearchTransactionsReadOnly":
                {
                    if (_opsTools == null) break;
                    var rep = await _opsTools.SearchTransactionsReadOnlyAsync(GetStringArg(args, "searchQuery"), GetIntArg(args, "limit", 20), cancellationToken);
                    executedTools.Add("OperationsAndIntelligenceAiTools.SearchTransactionsReadOnly");
                    actionCards.Add(new CopilotActionCardDto("TransactionReadOnlyList", $"Transactions ({rep.TotalMatched})", $"Total Volume: ₦{rep.TotalVolume:N2} • Read-Only Financial Oversight", "Read-Only", "Primary", "Open Transactions Page", "/api/transactions", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "ListTillSessionsReadOnly":
                {
                    if (_opsTools == null) break;
                    var rep = await _opsTools.ListTillSessionsReadOnlyAsync(GetIntArg(args, "limit", 20), cancellationToken);
                    executedTools.Add("OperationsAndIntelligenceAiTools.ListTillSessionsReadOnly");
                    actionCards.Add(new CopilotActionCardDto("TillSessionReadOnlyList", $"Till Sessions ({rep.TotalSessions})", $"{rep.OpenSessions} open shift(s) • Read-Only", "Read-Only", "Primary", "Open Till Sessions", "/api/till-sessions", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "GetExecutiveAnalytics":
                {
                    if (_opsTools == null) break;
                    var rep = await _opsTools.GetExecutiveAnalyticsAsync(
                        GetStringArg(args, "reportType") ?? "All",
                        GetIntArg(args, "lookbackDays", 30),
                        request.StoreId,
                        cancellationToken);
                    executedTools.Add("OperationsAndIntelligenceAiTools.GetExecutiveAnalytics");
                    actionCards.Add(new CopilotActionCardDto("ExecutiveAnalyticsReport", $"Executive Analytics ({rep.LookbackDays} Days)", rep.Summary, "Live Analytics", "Success", "Open Analytics & Reports", "/api/analytics/top-products", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "SearchAuditLogsReadOnly":
                {
                    if (_opsTools == null) break;
                    var rep = await _opsTools.SearchAuditLogsReadOnlyAsync(GetStringArg(args, "searchQuery"), GetIntArg(args, "limit", 25), cancellationToken);
                    executedTools.Add("OperationsAndIntelligenceAiTools.SearchAuditLogsReadOnly");
                    actionCards.Add(new CopilotActionCardDto("AuditLogReadOnlyList", $"Audit Trail ({rep.TotalEntries} Entries)", rep.Summary, "Read-Only Audit", "Primary", "Open Audit Logs", "/api/audit-logs", rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                // ── Deep Full-System 360° Intelligence Tools ──────────────
                case "InspectProductDeepDetails":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.InspectProductDeepDetailsAsync(GetStringArg(args, "productQuery") ?? "", cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectProductDeepDetails");
                    actionCards.Add(BuildProductDeepProfileCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InspectCustomerDeepProfile":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.InspectCustomerDeepProfileAsync(GetStringArg(args, "customerQuery") ?? "", cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectCustomerDeepProfile");
                    actionCards.Add(BuildCustomerDeepProfileCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InspectCategoriesDeep":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.InspectCategoriesDeepAsync(GetStringArg(args, "categoryQuery"), cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectCategoriesDeep");
                    actionCards.Add(BuildCategoryDeepListCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "GetStaffPerformanceLeaderboard":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.GetStaffPerformanceLeaderboardAsync(
                        GetIntArg(args, "lookbackDays", 30),
                        GetStringArg(args, "storeOrStaffQuery"),
                        cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.GetStaffPerformanceLeaderboard");
                    actionCards.Add(BuildStaffLeaderboardCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "GetTerminalPerformanceLeaderboard":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.GetTerminalPerformanceLeaderboardAsync(
                        GetIntArg(args, "lookbackDays", 30),
                        GetStringArg(args, "storeQuery"),
                        cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.GetTerminalPerformanceLeaderboard");
                    actionCards.Add(BuildTerminalLeaderboardCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InspectTillSessionsDeep":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.InspectTillSessionsDeepAsync(
                        GetStringArg(args, "filterQuery"),
                        GetIntArg(args, "limit", 20),
                        cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectTillSessionsDeep");
                    actionCards.Add(BuildTillSessionDeepCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InspectPurchaseAndCardForensics":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.InspectPurchaseAndCardForensicsAsync(
                        GetStringArg(args, "searchQuery"),
                        GetIntArg(args, "limit", 20),
                        cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectPurchaseAndCardForensics");
                    actionCards.Add(BuildPurchaseForensicsCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InspectAuditLogsDeep":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.InspectAuditLogsDeepAsync(
                        GetStringArg(args, "searchQuery"),
                        GetIntArg(args, "limit", 25),
                        cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectAuditLogsDeep");
                    actionCards.Add(BuildAuditLogDeepCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "InspectExpiringBatchesAndDeliveries":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.InspectExpiringBatchesAndDeliveriesAsync(
                        GetStringArg(args, "storeOrProductQuery"),
                        GetIntArg(args, "expiringWithinDays", 60),
                        cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectExpiringBatchesAndDeliveries");
                    actionCards.Add(BuildExpiringBatchesCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "GetProactiveDailyBriefing":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.GetProactiveDailyBriefingAsync(cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.GetProactiveDailyBriefing");
                    actionCards.Add(BuildDailyBriefingCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                case "MatchExtractedInvoiceItems":
                {
                    if (_deepTools == null) break;
                    var rep = await _deepTools.MatchExtractedInvoiceItemsAsync(
                        GetStringArg(args, "supplierName"),
                        GetStringArg(args, "documentReference"),
                        GetStringArg(args, "itemsJsonOrText") ?? "",
                        cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.MatchExtractedInvoiceItems");
                    actionCards.Add(BuildInvoiceScanDraftCard(rep));
                    return (JsonSerializer.Serialize(rep, ToolJsonOptions), rep.Summary);
                }

                default:
                    return (JsonSerializer.Serialize(new { error = $"Unknown tool '{fnName}'." }, ToolJsonOptions), string.Empty);
            }

            return (JsonSerializer.Serialize(new { error = $"Tool module for '{fnName}' is not registered." }, ToolJsonOptions), string.Empty);
        }
        catch (UnauthorizedAccessException uaEx)
        {
            executedTools.Add("PolicyGuard.SuperAdminReadOnly");
            return (JsonSerializer.Serialize(new { denied = true, reason = uaEx.Message }, ToolJsonOptions), uaEx.Message);
        }
        catch (Exception ex)
        {
            return (JsonSerializer.Serialize(new { error = ex.Message }, ToolJsonOptions), $"Tool '{fnName}' encountered an issue: {ex.Message}");
        }
    }

    private static (string JsonResult, string Summary) DenySuperAdminWrite(List<string> executedTools)
    {
        if (!executedTools.Contains("PolicyGuard.SuperAdminReadOnly"))
        {
            executedTools.Add("PolicyGuard.SuperAdminReadOnly");
        }
        return (JsonSerializer.Serialize(new { denied = true, reason = SuperAdminReadOnlyMessage }, ToolJsonOptions), SuperAdminReadOnlyMessage);
    }

    private static (string JsonResult, string Summary) DenySuperAdminOnlyAction(List<string> executedTools)
    {
        const string msg = "Only a System Super Admin can create/suspend/activate Tenant organizations or manage Tenant Subscriptions.";
        if (!executedTools.Contains("PolicyGuard.SuperAdminOnly"))
        {
            executedTools.Add("PolicyGuard.SuperAdminOnly");
        }
        return (JsonSerializer.Serialize(new { denied = true, reason = msg }, ToolJsonOptions), msg);
    }

    private static CopilotActionCardDto BuildSoftDeactivateCard(AiSoftDeactivateResultDto res) =>
        new(
            CardType: "SoftDeactivateConfirm",
            Title: $"Soft-Deactivate {res.EntityType}: {res.EntityLabel}",
            Subtitle: res.Summary,
            StatusBadge: res.EntityId.HasValue ? "Confirm Soft-Deactivate" : "Not Found",
            Severity: "Danger",
            PrimaryActionLabel: res.EntityId.HasValue ? $"Confirm Deactivate {res.EntityType}" : "Close",
            PrimaryActionEndpoint: "/api/ai/soft-deactivate",
            Payload: new { entityType = res.EntityType, targetQuery = res.EntityLabel, found = res.EntityId.HasValue }
        );

    private static string FormatProviderLabel(string provider, string modelId, bool isFailover)
    {
        return isFailover
            ? $"{provider} ({modelId}) [Auto-Failover]"
            : $"{provider} ({modelId}) Live";
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // LAYER 3: OFFLINE ML.NET INTENT CLASSIFIER + RULE-BASED FALLBACK ENGINE
    // ═══════════════════════════════════════════════════════════════════════════

    private async Task<CopilotChatResponseDto> ProcessOfflineMlNetAsync(
        CopilotChatRequestDto request,
        string prompt,
        bool cloudFallbackTriggered,
        string? cloudQuotaFailureBanner,
        bool allCloudQuotasExhausted,
        CancellationToken cancellationToken)
    {
        var normalizedPrompt = NormalizeLocalRetailPhrasing(prompt);
        var lower = normalizedPrompt.ToLowerInvariant();
        var executedTools = new List<string>();
        var actionCards = new List<CopilotActionCardDto>();
        var summaryParts = new List<string>();

        if (!string.IsNullOrWhiteSpace(request.ImageBase64) && string.IsNullOrWhiteSpace(prompt))
        {
            summaryParts.Add("📷 Image scanning requires live Gemini Vision. Check that `GEMINI_API_KEY` is active and click **↻ Retry Cloud**.");
            executedTools.Add("VisionGuard.RequiresLiveGemini");
        }

        if (_deepTools != null && (lower.Contains("briefing") || lower.Contains("morning report") || lower.Contains("what needs attention") || lower.Contains("daily alert")))
        {
            var brief = await _deepTools.GetProactiveDailyBriefingAsync(cancellationToken);
            executedTools.Add("DeepSystemIntelligenceAiTools.GetProactiveDailyBriefing");
            summaryParts.Add(brief.Summary);
            actionCards.Add(BuildDailyBriefingCard(brief));
        }

        var lastAssistantText = request.History?
            .LastOrDefault(m => m.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase))?
            .Content ?? string.Empty;

        var isGreeting = IsGreetingOrChitChat(lower);
        var isReadQuery = IsReadOrListQuery(lower);
        var isExplicitOnboarding = IsExplicitOnboardingRequest(lower);
        var hasExplicitCardNo = HasExplicitCardNumber(prompt);

        var isSwitchingTopic = isGreeting ||
            lower.Contains("gift card") || lower.Contains("giftcard") || hasExplicitCardNo ||
            lower.Contains("tenant") || lower.Contains("compan") ||
            lower.Contains("which store") || lower.Contains("compare store") || isExplicitOnboarding;

        var isProductFollowUp = !isSwitchingTopic &&
            (lastAssistantText.Contains("create your new product", StringComparison.OrdinalIgnoreCase) ||
             lastAssistantText.Contains("Selling Price in ₦", StringComparison.OrdinalIgnoreCase));

        var isInventoryFollowUp = !isSwitchingTopic && !isProductFollowUp &&
            (lastAssistantText.Contains("Which product would you like to stock", StringComparison.OrdinalIgnoreCase) ||
             lastAssistantText.Contains("couldn't find a product matching", StringComparison.OrdinalIgnoreCase));

        var isProductCreateIntent = isProductFollowUp ||
            Regex.IsMatch(lower, @"\b(create|add|new|setup|set up|make|register)\b.*\bproducts?\b");

        var isCategoryCreateIntent = !isProductCreateIntent &&
            Regex.IsMatch(lower, @"\b(create|add|new|setup|set up|make)\b.*\bcategor(y|ies)\b");

        var isInventoryUpdateIntent = isInventoryFollowUp ||
            (!isProductCreateIntent && Regex.IsMatch(lower, @"\b(add|seed|update|adjust|restock|put|set)\b.*\b(inventor(y|ies)|stock|units)\b"));

        var isSuperAdmin = _tenantContext.IsSuperAdmin;
        var isGiftCardMention = lower.Contains("card") || lower.Contains("gift") || hasExplicitCardNo;

        // ── 1. Gift Card Delete Intent ────────────────────────────────────
        var isDeleteCardIntent = isGiftCardMention &&
            (lower.Contains("delete") || lower.Contains("remove") || lower.Contains("clear") || lower.Contains("purge"));

        if (isDeleteCardIntent)
        {
            await RunOfflineDeleteGiftCardAsync(prompt, lower, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
        }

        // ── 2. Gift Card Recharge / Top-Up Intent ─────────────────────────
        var isRechargeCardIntent = isGiftCardMention && !isDeleteCardIntent &&
            Regex.IsMatch(lower, @"\b(top\s*up|top-up|recharge|reload|fund)\b") &&
            !Regex.IsMatch(lower, @"\b(create|issue|generate|print)\b");

        if (isRechargeCardIntent)
        {
            await RunOfflineRechargeGiftCardAsync(prompt, lower, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
        }

        // ── 3. Gift Card Batch Creation & Printing Intent ─────────────────
        var isGiftCardCreate = isGiftCardMention && !isDeleteCardIntent && !isRechargeCardIntent &&
            (lower.Contains("create") || lower.Contains("issue") || lower.Contains("generate") ||
             lower.Contains("print") || lower.Contains("setup") || lower.Contains("set up") ||
             lower.Contains("make") || lower.Contains("put") || lower.Contains("thousand") ||
             Regex.IsMatch(lower, @"\b\d[\d,]*\s*(?:thousand\s*)?(?:gift\s*cards?|giftcards?|cards?)\b"));

        if (isGiftCardCreate)
        {
            await RunOfflineCreateGiftCardAsync(request, lower, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
        }

        // ── 4. Empty (0.00) Gift Card Balance Audit Intent ────────────────
        var isEmptyCardIntent = isGiftCardMention &&
            (lower.Contains("empty") || lower.Contains("zero") || lower.Contains("0.00") || lower.Contains("unused"));

        if (isEmptyCardIntent)
        {
            var emptyScan = await _giftCardTools.ScanEmptyGiftCardsAsync(cancellationToken);
            executedTools.Add("GiftCardAiTools.ScanEmptyGiftCards");
            summaryParts.Add($"Scanned gift card registry: found {emptyScan.TotalEmptyCardsCount} card(s) with ₦0.00 balance ({emptyScan.InactiveOver30DaysCount} older than 30 days).");
            actionCards.Add(BuildEmptyGiftCardsCard(emptyScan, isSuperAdmin));
        }

        // ── 5. Freeze / Block / Unfreeze / Activate / Replace Lost Card ───
        var hasFreezeWord = Regex.IsMatch(lower, @"\b(block|freeze|lock|suspend|disable|pause|deactivate)\b");
        var hasUnfreezeWord = Regex.IsMatch(lower, @"\b(unfreeze|unlock|reactivate|enable|activate)\b");
        var hasReplaceWord = Regex.IsMatch(lower, @"\b(lost|replace)\b");
        var isSecurityCardIntent = isGiftCardMention && !isDeleteCardIntent && !isRechargeCardIntent &&
            (hasFreezeWord || hasUnfreezeWord || hasReplaceWord) &&
            !(isEmptyCardIntent && !hasExplicitCardNo);

        if (isSecurityCardIntent)
        {
            var actionType = hasReplaceWord
                ? "ReplaceLost"
                : (hasUnfreezeWord && !hasFreezeWord ? "Activate" : "Block");
            await RunOfflineSecurityCardAsync(prompt, actionType, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
        }

        // ── 6. Check Live Gift Card Counts, Active/Inactive Status & Balances ──
        var isGiftCardReadIntent = isGiftCardMention &&
            !isDeleteCardIntent && !isRechargeCardIntent && !isGiftCardCreate && !isEmptyCardIntent && !isSecurityCardIntent &&
            (isReadQuery || lower.Contains("balance") || lower.Contains("balnce") || lower.Contains("balce") ||
             lower.Contains("active") || lower.Contains("inactive") || lower.Contains("blocked") ||
             lower.Contains("status") || lower.Contains("each") || lower.Contains("tell me") ||
             lower.Contains("how many") || lower.Contains("do we have"));

        if (isGiftCardReadIntent)
        {
            var balanceReport = await _giftCardTools.ListGiftCardsAndBalancesAsync(null, cancellationToken);
            executedTools.Add("GiftCardAiTools.ListGiftCardsAndBalances");
            summaryParts.Add(balanceReport.Summary);
            actionCards.Add(BuildGiftCardBalanceListCard(balanceReport));
        }

        // ── 7. Interactive Product Creation ───────────────────────────────
        if (isProductCreateIntent)
        {
            await RunOfflineCreateProductAsync(request, prompt, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
        }

        // ── 8. Interactive Category Creation ──────────────────────────────
        if (isCategoryCreateIntent)
        {
            if (isSuperAdmin)
            {
                AddSuperAdminDenialOnce(executedTools, summaryParts);
            }
            else
            {
                var catName = ParseCategoryNameFromPrompt(prompt);
                var catResult = await _catalogInventoryTools.InteractiveCreateCategoryAsync(
                    new AiCreateCategoryRequestDto(catName, CommitNow: !string.IsNullOrWhiteSpace(catName)),
                    cancellationToken);

                executedTools.Add("CatalogInventoryAiTools.InteractiveCreateCategory");
                summaryParts.Add(catResult.Summary);
                actionCards.Add(BuildCategoryCreationCard(catResult));
            }
        }

        // ── 9. Interactive Inventory Seeding / Stock Update ───────────────
        if (isInventoryUpdateIntent)
        {
            await RunOfflineUpdateInventoryAsync(request, prompt, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
        }

        // ── 10. Deep Product 360°, Inventory Ledger, Expiring Batches & ML.NET Forecaster ──
        var wantsExpiringOrDeliveries = lower.Contains("expiring") || lower.Contains("expired") ||
            (lower.Contains("recent") && lower.Contains("deliver"));

        var wantsForecastOrRequisition = lower.Contains("track inventor") || lower.Contains("forecast") ||
            lower.Contains("stockout") || lower.Contains("requisition") || lower.Contains("run out") ||
            lower.Contains("reorder") || lower.Contains("low stock") || lower.Contains("low inventor");

        var mentionsProductDetailCue = lower.Contains("barcode") || lower.Contains("expiry") || lower.Contains("expire") ||
            lower.Contains("delivered from") || lower.Contains("where was") || lower.Contains("stock level") ||
            lower.Contains("quantity left") || lower.Contains("how many left") || lower.Contains("how much does") ||
            lower.Contains("each store sell") || lower.Contains("product detail") || lower.Contains("find product") ||
            lower.Contains("about product") || Regex.IsMatch(lower, @"\b(sku-[a-z0-9\-]+)\b");

        var extractedProductQuery = (!isProductCreateIntent && !isInventoryUpdateIntent && !isGiftCardMention)
            ? ExtractProductQueryFromPrompt(normalizedPrompt)
            : null;

        var isListAllProductsIntent = !isProductCreateIntent && !isInventoryUpdateIntent && !isGiftCardMention &&
            string.IsNullOrWhiteSpace(extractedProductQuery) &&
            (Regex.IsMatch(lower, @"\b(list|all|show|view|get|see)\b.*\bproducts?\b") || lower == "products" || lower == "list of products");

        var isSpecificProductLookup = !isProductCreateIntent && !isInventoryUpdateIntent && !isGiftCardMention &&
            !isListAllProductsIntent &&
            !string.IsNullOrWhiteSpace(extractedProductQuery) &&
            (mentionsProductDetailCue || lower.Contains("stock") || lower.Contains("inventor") ||
             lower.Contains("product") || lower.Contains("price") || lower.Contains("find ") || lower.Contains("info"));

        if (_deepTools != null && isSpecificProductLookup && !wantsForecastOrRequisition)
        {
            var prodProfile = await _deepTools.InspectProductDeepDetailsAsync(extractedProductQuery!, cancellationToken);
            executedTools.Add("DeepSystemIntelligenceAiTools.InspectProductDeepDetails");
            summaryParts.Add(prodProfile.Summary);
            actionCards.Add(BuildProductDeepProfileCard(prodProfile));
        }
        else if (isListAllProductsIntent && _marketingTools != null)
        {
            var prodList = await _marketingTools.ListProductsAsync(null, cancellationToken);
            executedTools.Add("MarketingAndSupplyChainAiTools.ListProducts");
            summaryParts.Add(prodList.Summary);
            actionCards.Add(new CopilotActionCardDto("ProductCatalogList", $"Products ({prodList.TotalProducts})", $"{prodList.ActiveProducts} active SKU(s) in catalog", "Live Database", "Primary", "Open Products Page", "/api/products", prodList));
        }
        else if (_deepTools != null && wantsExpiringOrDeliveries)
        {
            var expReport = await _deepTools.InspectExpiringBatchesAndDeliveriesAsync(extractedProductQuery, 60, cancellationToken);
            executedTools.Add("DeepSystemIntelligenceAiTools.InspectExpiringBatchesAndDeliveries");
            summaryParts.Add(expReport.Summary);
            actionCards.Add(BuildExpiringBatchesCard(expReport));
        }

        var wantsInventoryLedger = !isInventoryUpdateIntent && !isProductCreateIntent && !isSpecificProductLookup &&
            (lower.Contains("inventor") || lower.Contains("stock")) &&
            (isReadQuery || lower.Contains("level") || lower.Contains("left")) &&
            !wantsForecastOrRequisition && !wantsExpiringOrDeliveries;

        if (wantsInventoryLedger)
        {
            var ledger = await _catalogInventoryTools.GetInventoryLedgerAsync(request.StoreId, null, cancellationToken);
            executedTools.Add("CatalogInventoryAiTools.GetInventoryLedger");
            summaryParts.Add(ledger.Summary);
            actionCards.Add(BuildInventoryLedgerCard(ledger));
        }

        if (wantsForecastOrRequisition)
        {
            var reqDraft = await _catalogInventoryTools.DraftSmartStockRequisitionAsync(request.StoreId, cancellationToken);
            executedTools.Add("CatalogInventoryAiTools.ForecastStockoutsAndDraftRequisition (ML.NET)");
            summaryParts.Add(reqDraft.Summary);
            actionCards.Add(BuildStockRequisitionCard(reqDraft));
        }

        // ── 10b. Deep Customer 360°, Categories, Staff/Terminal Leaderboards, Till Sessions, Forensics & Audit Logs ──
        var ranDeepLeaderboardOrForensics = false;
        if (_deepTools != null)
        {
            var isBestStaffIntent = (lower.Contains("best") || lower.Contains("top") || lower.Contains("leaderboard") || lower.Contains("perform")) &&
                (lower.Contains("staff") || lower.Contains("cashier") || lower.Contains("employee") || lower.Contains("seller"));

            var isBestTerminalIntent = (lower.Contains("best") || lower.Contains("top") || lower.Contains("leaderboard") || lower.Contains("perform") || lower.Contains("status") || lower.Contains("online")) &&
                (lower.Contains("terminal") || lower.Contains("register") || lower.Contains("pos machine"));

            var isTillIntent = lower.Contains("till") || lower.Contains("cash drawer") || lower.Contains("variance") || lower.Contains("shift");

            var isAuditIntent = lower.Contains("audit") || lower.Contains("who did") || lower.Contains("who changed") ||
                lower.Contains("who modified") || lower.Contains("who deleted") || lower.Contains("who created") || lower.Contains("activity log");

            var isPurchaseForensicsIntent = lower.Contains("anonymous") || lower.Contains("walk-in") || lower.Contains("walk in") ||
                (lower.Contains("who") && (lower.Contains("bought") || lower.Contains("purchas") || lower.Contains("used") || lower.Contains("paid"))) ||
                ((lower.Contains("which staff") || lower.Contains("which card") || lower.Contains("registered")) && (lower.Contains("purchas") || lower.Contains("bought") || lower.Contains("card") || lower.Contains("sale")));

            var isCategoryReadIntent = !isCategoryCreateIntent && lower.Contains("categor") && (isReadQuery || lower.Contains("categor"));

            var isCustomerLookupIntent = lower.Contains("customer") && !lower.Contains("create") && !lower.Contains("add ") && !lower.Contains("new ") &&
                !isPurchaseForensicsIntent;

            if (isBestStaffIntent)
            {
                ranDeepLeaderboardOrForensics = true;
                try
                {
                    var rep = await _deepTools.GetStaffPerformanceLeaderboardAsync(30, null, cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.GetStaffPerformanceLeaderboard");
                    summaryParts.Add(rep.Summary);
                    actionCards.Add(BuildStaffLeaderboardCard(rep));
                }
                catch (UnauthorizedAccessException ua)
                {
                    executedTools.Add("PolicyGuard.RoleRestricted");
                    summaryParts.Add(ua.Message);
                }
            }

            if (isBestTerminalIntent)
            {
                ranDeepLeaderboardOrForensics = true;
                try
                {
                    var rep = await _deepTools.GetTerminalPerformanceLeaderboardAsync(30, null, cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.GetTerminalPerformanceLeaderboard");
                    summaryParts.Add(rep.Summary);
                    actionCards.Add(BuildTerminalLeaderboardCard(rep));
                }
                catch (UnauthorizedAccessException ua)
                {
                    executedTools.Add("PolicyGuard.RoleRestricted");
                    summaryParts.Add(ua.Message);
                }
            }

            if (isTillIntent)
            {
                ranDeepLeaderboardOrForensics = true;
                try
                {
                    var tillFilter = lower.Contains("open") ? "open" : (lower.Contains("variance") ? "variance" : null);
                    var rep = await _deepTools.InspectTillSessionsDeepAsync(tillFilter, 20, cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectTillSessionsDeep");
                    summaryParts.Add(rep.Summary);
                    actionCards.Add(BuildTillSessionDeepCard(rep));
                }
                catch (UnauthorizedAccessException ua)
                {
                    executedTools.Add("PolicyGuard.RoleRestricted");
                    summaryParts.Add(ua.Message);
                }
            }

            if (isPurchaseForensicsIntent)
            {
                ranDeepLeaderboardOrForensics = true;
                var fQuery = ExtractForensicsQueryFromPrompt(prompt, lower);
                var rep = await _deepTools.InspectPurchaseAndCardForensicsAsync(fQuery, 20, cancellationToken);
                executedTools.Add("DeepSystemIntelligenceAiTools.InspectPurchaseAndCardForensics");
                summaryParts.Add(rep.Summary);
                actionCards.Add(BuildPurchaseForensicsCard(rep));
            }

            if (isAuditIntent)
            {
                ranDeepLeaderboardOrForensics = true;
                try
                {
                    var aQuery = ExtractAuditQueryFromPrompt(prompt);
                    var rep = await _deepTools.InspectAuditLogsDeepAsync(aQuery, 25, cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectAuditLogsDeep");
                    summaryParts.Add(rep.Summary);
                    actionCards.Add(BuildAuditLogDeepCard(rep));
                }
                catch (UnauthorizedAccessException ua)
                {
                    executedTools.Add("PolicyGuard.RoleRestricted");
                    summaryParts.Add(ua.Message);
                }
            }

            if (isCategoryReadIntent)
            {
                var catQuery = ParseCategoryOrKeyword(prompt);
                var rep = await _deepTools.InspectCategoriesDeepAsync(catQuery, cancellationToken);
                executedTools.Add("DeepSystemIntelligenceAiTools.InspectCategoriesDeep");
                summaryParts.Add(rep.Summary);
                actionCards.Add(BuildCategoryDeepListCard(rep));
            }

            if (isCustomerLookupIntent)
            {
                var custQuery = ExtractCustomerQueryFromPrompt(prompt);
                if (!string.IsNullOrWhiteSpace(custQuery))
                {
                    var rep = await _deepTools.InspectCustomerDeepProfileAsync(custQuery, cancellationToken);
                    executedTools.Add("DeepSystemIntelligenceAiTools.InspectCustomerDeepProfile");
                    summaryParts.Add(rep.Summary);
                    actionCards.Add(BuildCustomerDeepProfileCard(rep));
                }
                else if (_peopleTools != null)
                {
                    var list = await _peopleTools.ListCustomersAsync(null, cancellationToken);
                    executedTools.Add("PeopleAndOrgAiTools.ListCustomers");
                    summaryParts.Add(list.Summary);
                    actionCards.Add(new CopilotActionCardDto("CustomerDirectory", $"Customers ({list.TotalCustomers})", $"{list.ActiveCustomers} active customer(s)", "Live Database", "Primary", "Open Customers Page", "/api/customers", list));
                }
            }
        }

        // ── 11. Multi-Store Transaction & Performance Comparison Intent ───
        if (!ranDeepLeaderboardOrForensics && !isSpecificProductLookup &&
            (lower.Contains("transaction") || lower.Contains("which store") || lower.Contains("better") ||
             lower.Contains("perform") || lower.Contains("compare") || lower.Contains("sales") || lower.Contains("revenue")))
        {
            var storeReport = await _analyticsTools.CompareStorePerformanceAsync(30, cancellationToken);
            executedTools.Add("AnalyticsAndOperationsAiTools.CompareStorePerformance");
            summaryParts.Add(storeReport.AiInsightSummary);
            actionCards.Add(BuildStorePerformanceCard(storeReport));
        }

        // ── 12. Bulk Product Price Update & ML.NET Anomaly Guard Intent (Explicit Write Only!) ──
        var isExplicitBulkPriceWrite = !isProductCreateIntent && !isSpecificProductLookup &&
            (lower.Contains("increase") || lower.Contains("decrease") || lower.Contains("raise") ||
             lower.Contains("lower") || lower.Contains("discount") || lower.Contains("update price") ||
             lower.Contains("change price") || lower.Contains("bulk price") || Regex.IsMatch(lower, @"[+-]?\d+\s*%"));

        if (isExplicitBulkPriceWrite)
        {
            if (isSuperAdmin)
            {
                AddSuperAdminDenialOnce(executedTools, summaryParts);
            }
            else
            {
                var pct = ParsePercentage(lower);
                var catFilter = ParseCategoryOrKeyword(prompt);
                var priceDraft = await _catalogInventoryTools.DraftBulkPriceUpdateAsync(
                    new BulkPriceUpdateDraftRequestDto(catFilter, pct),
                    cancellationToken);

                executedTools.Add("CatalogInventoryAiTools.DraftBulkPriceUpdate (ML.NET Anomaly Guard)");
                summaryParts.Add(priceDraft.Summary);
                actionCards.Add(BuildBulkPriceCard(pct, priceDraft));
            }
        }

        // ── 13. Registered Tenants / Companies Directory Query ────────────
        if ((lower.Contains("tenant") || lower.Contains("compan") || lower.Contains("organization") || lower.Contains("retailer") || lower.Contains("business")) &&
            (isReadQuery || !isExplicitOnboarding))
        {
            var tenantReport = await _directoryTools.ListRegisteredTenantsAsync(null, cancellationToken);
            executedTools.Add("TenantAndDirectoryAiTools.ListRegisteredTenants");
            summaryParts.Add(tenantReport.Summary);
            actionCards.Add(BuildTenantDirectoryCard(tenantReport));
        }

        // ── 14. Stores / Branches Directory Query ─────────────────────────
        if (executedTools.Count == 0 &&
            (lower.Contains("store") || lower.Contains("branch")) &&
            isReadQuery &&
            !lower.Contains("better") && !lower.Contains("perform") && !lower.Contains("compare") &&
            !lower.Contains("transaction") && !lower.Contains("revenue") && !lower.Contains("sales") &&
            !lower.Contains("for my store") && !isExplicitOnboarding)
        {
            var storeDirectory = await _directoryTools.ListStoresAndBranchesAsync(null, cancellationToken);
            executedTools.Add("TenantAndDirectoryAiTools.ListStoresAndBranches");
            summaryParts.Add(storeDirectory.Summary);
            actionCards.Add(BuildStoreDirectoryCard(storeDirectory));
        }

        // ── 15. Network Overview Fallback Query (Only if no specific deep tool ran) ──
        if (executedTools.Count == 0 &&
            !isProductCreateIntent && !isCategoryCreateIntent && !isInventoryUpdateIntent &&
            (lower.Contains("overview") || lower.Contains("summary") || lower.Contains("dashboard") ||
             (isReadQuery && (lower.Contains("staff") || lower.Contains("cashier")))) &&
            !isExplicitOnboarding)
        {
            var overview = await _directoryTools.GetRetailNetworkOverviewAsync(cancellationToken);
            executedTools.Add("TenantAndDirectoryAiTools.GetRetailNetworkOverview");
            summaryParts.Add(overview.Summary);
            actionCards.Add(BuildRetailOverviewCard(overview));
        }

        // ── 16. Explicit Company / Retailer Onboarding Draft Creation ─────
        if (isExplicitOnboarding)
        {
            var onboardDraft = await _onboardingTools.ExtractOnboardingDraftAsync(
                new OnboardingExtractRequestDto(prompt),
                cancellationToken);

            executedTools.Add("OnboardingAiTools.ExtractCompanyOnboardingDraft (ML.NET Categorizer)");
            summaryParts.Add(onboardDraft.Summary);
            actionCards.Add(BuildOnboardingCard(onboardDraft));
        }

        // ── 17. Custom ML.NET Intent Classifier Fallback (3rd Custom Model) ──
        if (executedTools.Count == 0 && !isGreeting && _intentClassifier != null && !string.IsNullOrWhiteSpace(prompt))
        {
            var mlIntent = await _intentClassifier.PredictIntentAsync(prompt, cancellationToken);
            if (mlIntent.Confidence >= 0.55f)
            {
                switch (mlIntent.Intent)
                {
                    case "GiftCardFreeze":
                        await RunOfflineSecurityCardAsync(prompt, "Block", isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
                        break;
                    case "GiftCardUnfreeze":
                        await RunOfflineSecurityCardAsync(prompt, "Activate", isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
                        break;
                    case "GiftCardRecharge":
                        await RunOfflineRechargeGiftCardAsync(prompt, lower, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
                        break;
                    case "GiftCardDelete":
                        await RunOfflineDeleteGiftCardAsync(prompt, lower, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
                        break;
                    case "GiftCardCreate":
                        await RunOfflineCreateGiftCardAsync(request, lower, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
                        break;
                    case "GiftCardBalance":
                    {
                        var rep = await _giftCardTools.ListGiftCardsAndBalancesAsync(null, cancellationToken);
                        executedTools.Add("GiftCardAiTools.ListGiftCardsAndBalances (ML.NET Intent)");
                        summaryParts.Add(rep.Summary);
                        actionCards.Add(BuildGiftCardBalanceListCard(rep));
                        break;
                    }
                    case "ProductCreate":
                        await RunOfflineCreateProductAsync(request, prompt, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
                        break;
                    case "InventoryCheck":
                    {
                        var ledger = await _catalogInventoryTools.GetInventoryLedgerAsync(request.StoreId, null, cancellationToken);
                        executedTools.Add("CatalogInventoryAiTools.GetInventoryLedger (ML.NET Intent)");
                        summaryParts.Add(ledger.Summary);
                        actionCards.Add(BuildInventoryLedgerCard(ledger));
                        break;
                    }
                    case "InventoryUpdate":
                        await RunOfflineUpdateInventoryAsync(request, prompt, isSuperAdmin, executedTools, actionCards, summaryParts, cancellationToken);
                        break;
                    case "StoreAnalytics":
                    {
                        var report = await _analyticsTools.CompareStorePerformanceAsync(30, cancellationToken);
                        executedTools.Add("AnalyticsAndOperationsAiTools.CompareStorePerformance (ML.NET Intent)");
                        summaryParts.Add(report.AiInsightSummary);
                        actionCards.Add(BuildStorePerformanceCard(report));
                        break;
                    }
                    case "TenantDirectory":
                    {
                        var tenants = await _directoryTools.ListRegisteredTenantsAsync(null, cancellationToken);
                        executedTools.Add("TenantAndDirectoryAiTools.ListRegisteredTenants (ML.NET Intent)");
                        summaryParts.Add(tenants.Summary);
                        actionCards.Add(BuildTenantDirectoryCard(tenants));
                        break;
                    }
                }
            }
        }

        var combinedSummary = executedTools.Count == 0
            ? BuildNaturalConversationalFallback(lower)
            : string.Join(" ", summaryParts);

        var providerLabel = cloudFallbackTriggered
            ? "Offline ML.NET (Cloud Failover Safety Net)"
            : "Offline ML.NET";

        return new CopilotChatResponseDto(
            Prompt: prompt,
            Reply: combinedSummary,
            ProviderUsed: providerLabel,
            ExecutedTools: executedTools,
            ActionCards: actionCards,
            Timestamp: DateTimeOffset.UtcNow,
            IsQuotaWarning: cloudFallbackTriggered && !string.IsNullOrWhiteSpace(cloudQuotaFailureBanner),
            QuotaAlertBanner: cloudQuotaFailureBanner,
            AllCloudQuotasExhausted: allCloudQuotasExhausted
        );
    }

    // ── Offline Helper Runners (avoid duplication between rule pass & ML.NET Intent pass) ──

    private async Task RunOfflineDeleteGiftCardAsync(
        string prompt, string lower, bool isSuperAdmin,
        List<string> executedTools, List<CopilotActionCardDto> actionCards, List<string> summaryParts,
        CancellationToken ct)
    {
        if (isSuperAdmin)
        {
            AddSuperAdminDenialOnce(executedTools, summaryParts);
            return;
        }

        var (prefixFilter, onlyAi) = ParseGiftCardDeleteFilter(prompt, lower);
        var delDraft = await _giftCardTools.DeleteGiftCardsByFilterAsync(
            new DeleteGiftCardsRequestDto(prefixFilter, onlyAi, CommitNow: false), ct);

        executedTools.Add("GiftCardAiTools.DeleteGiftCardsByFilter");
        summaryParts.Add(delDraft.Summary);
        actionCards.Add(BuildGiftCardDeleteCard(prefixFilter, onlyAi, delDraft));
    }

    private async Task RunOfflineRechargeGiftCardAsync(
        string prompt, string lower, bool isSuperAdmin,
        List<string> executedTools, List<CopilotActionCardDto> actionCards, List<string> summaryParts,
        CancellationToken ct)
    {
        if (isSuperAdmin)
        {
            AddSuperAdminDenialOnce(executedTools, summaryParts);
            return;
        }

        var cardNo = ParseCardNumber(prompt);
        var amount = ParseCardValue(lower);
        var draft = await _giftCardTools.RechargeGiftCardByAiAsync(
            new GiftCardRechargeRequestDto(cardNo, amount, CommitNow: false), ct);

        executedTools.Add("GiftCardAiTools.RechargeGiftCard");
        summaryParts.Add(draft.Summary);
        actionCards.Add(BuildGiftCardRechargeCard(draft));
    }

    private async Task RunOfflineCreateGiftCardAsync(
        CopilotChatRequestDto request, string lower, bool isSuperAdmin,
        List<string> executedTools, List<CopilotActionCardDto> actionCards, List<string> summaryParts,
        CancellationToken ct)
    {
        if (isSuperAdmin)
        {
            AddSuperAdminDenialOnce(executedTools, summaryParts);
            return;
        }

        var qty = ParseCardQuantity(lower);
        var val = ParseCardValue(lower);
        var batchDraft = await _giftCardTools.DraftBatchGiftCardsAsync(new BatchIssueGiftCardsRequestDto(
            Quantity: qty,
            InitialValue: val,
            IssuingStoreId: request.StoreId,
            PrintFormat: "Both"
        ), ct);

        executedTools.Add("GiftCardAiTools.DraftBatchGiftCards");
        summaryParts.Add($"Drafted {qty:N0} gift card(s) at ₦{val:N2} each (total ₦{batchDraft.TotalBatchValue:N2}) for {batchDraft.StoreName}, ready to confirm and print.");
        actionCards.Add(BuildGiftCardBatchCard(qty, val, batchDraft));
    }

    private async Task RunOfflineSecurityCardAsync(
        string prompt, string actionType, bool isSuperAdmin,
        List<string> executedTools, List<CopilotActionCardDto> actionCards, List<string> summaryParts,
        CancellationToken ct)
    {
        if (isSuperAdmin)
        {
            AddSuperAdminDenialOnce(executedTools, summaryParts);
            return;
        }

        var cardNo = ParseCardNumber(prompt);
        var secResult = await _giftCardTools.ExecuteCardSecurityActionAsync(
            new GiftCardSecurityActionRequestDto(cardNo, actionType, "Requested via RetailOS AI Agent"),
            commitChanges: false, ct);

        executedTools.Add("GiftCardAiTools.BlockOrReplaceGiftCard");
        summaryParts.Add(secResult.Summary);
        actionCards.Add(BuildGiftCardSecurityCard(secResult, actionType));
    }

    private async Task RunOfflineCreateProductAsync(
        CopilotChatRequestDto request, string prompt, bool isSuperAdmin,
        List<string> executedTools, List<CopilotActionCardDto> actionCards, List<string> summaryParts,
        CancellationToken ct)
    {
        if (isSuperAdmin)
        {
            AddSuperAdminDenialOnce(executedTools, summaryParts);
            return;
        }

        var parsed = ParseProductCreationFields(prompt);
        var readyToCommit = !string.IsNullOrWhiteSpace(parsed.Name) && parsed.SellingPrice is > 0m;

        var prodResult = await _catalogInventoryTools.InteractiveCreateProductAsync(
            new AiCreateProductRequestDto(
                Name: parsed.Name,
                SellingPrice: parsed.SellingPrice,
                CostPrice: parsed.CostPrice,
                InitialStockQuantity: parsed.InitialStock,
                StoreId: request.StoreId,
                CommitNow: readyToCommit), ct);

        executedTools.Add("CatalogInventoryAiTools.InteractiveCreateProduct");
        summaryParts.Add(prodResult.PromptQuestionOrSummary);
        actionCards.Add(BuildProductCreationCard(prodResult));
    }

    private async Task RunOfflineUpdateInventoryAsync(
        CopilotChatRequestDto request, string prompt, bool isSuperAdmin,
        List<string> executedTools, List<CopilotActionCardDto> actionCards, List<string> summaryParts,
        CancellationToken ct)
    {
        if (isSuperAdmin)
        {
            AddSuperAdminDenialOnce(executedTools, summaryParts);
            return;
        }

        var invParsed = ParseInventoryUpdateFields(prompt);
        var readyToCommit = !string.IsNullOrWhiteSpace(invParsed.ProductNameOrSku) && invParsed.Quantity is >= 0;

        var invResult = await _catalogInventoryTools.InteractiveUpdateInventoryAsync(
            new AiInventoryUpdateRequestDto(
                ProductNameOrSku: invParsed.ProductNameOrSku,
                Quantity: invParsed.Quantity,
                Mode: invParsed.Mode,
                StoreId: request.StoreId,
                CommitNow: readyToCommit), ct);

        executedTools.Add("CatalogInventoryAiTools.InteractiveUpdateInventory");
        summaryParts.Add(invResult.PromptQuestionOrSummary);
        actionCards.Add(BuildInventoryUpdateCard(invResult));
    }

    private static void AddSuperAdminDenialOnce(List<string> executedTools, List<string> summaryParts)
    {
        if (!summaryParts.Contains(SuperAdminReadOnlyMessage))
        {
            summaryParts.Add(SuperAdminReadOnlyMessage);
        }
        if (!executedTools.Contains("PolicyGuard.SuperAdminReadOnly"))
        {
            executedTools.Add("PolicyGuard.SuperAdminReadOnly");
        }
    }

    // ── Reusable Action Card Builders (shared by Native LLM + Offline Engine) ──

    private static CopilotActionCardDto BuildGiftCardBatchCard(int qty, decimal val, BatchIssueGiftCardsResultDto batchDraft) =>
        new(
            CardType: "GiftCardBatchPrint",
            Title: qty == 1 ? "Issue & Print 1 Gift Card" : $"Batch Issue & Print {qty:N0} Gift Cards",
            Subtitle: $"Store: {batchDraft.StoreName} • Value: ₦{val:N2} each • Total: ₦{batchDraft.TotalBatchValue:N2}",
            StatusBadge: "Draft Ready to Print",
            Severity: "Primary",
            PrimaryActionLabel: qty == 1 ? "Confirm & Print 1 Card" : $"Confirm & Print {qty:N0} Cards",
            PrimaryActionEndpoint: "/api/ai/gift-cards/batch-issue",
            Payload: batchDraft
        );

    private static CopilotActionCardDto BuildGiftCardDeleteCard(string? prefixFilter, bool onlyAi, DeleteGiftCardsResultDto delDraft) =>
        new(
            CardType: "GiftCardDeleteDraft",
            Title: $"Delete Gift Cards: {delDraft.FilterApplied} ({delDraft.MatchedCount} Matched)",
            Subtitle: delDraft.MatchedCount > 0
                ? $"{delDraft.MatchedCount} card(s) • Total Balance: ₦{delDraft.TotalBalanceAffected:N2} • Requires confirmation"
                : $"No cards matched '{delDraft.FilterApplied}'",
            StatusBadge: delDraft.MatchedCount > 0 ? "Confirm Permanent Delete" : "0 Matched",
            Severity: "Danger",
            PrimaryActionLabel: delDraft.MatchedCount > 0 ? $"Confirm Delete {delDraft.MatchedCount} Card(s)" : "Open Gift Cards Page",
            PrimaryActionEndpoint: "/api/ai/gift-cards/delete-by-filter",
            Payload: new
            {
                filterPrefixOrQuery = prefixFilter,
                onlyAiGenerated = onlyAi,
                matchedCount = delDraft.MatchedCount,
                totalBalanceAffected = delDraft.TotalBalanceAffected,
                sampleCardNumbers = delDraft.SampleCardNumbers
            }
        );

    private static CopilotActionCardDto BuildGiftCardRechargeCard(GiftCardRechargeResultDto draft) =>
        new(
            CardType: "GiftCardRechargeDraft",
            Title: $"Top Up Gift Card #{draft.CardNumber} (+₦{draft.RechargeAmount:N2})",
            Subtitle: draft.CardId.HasValue
                ? $"Holder: {draft.CustomerName} • ₦{draft.PreviousBalance:N2} → ₦{draft.NewBalance:N2}"
                : draft.Summary,
            StatusBadge: draft.CardId.HasValue ? "Top-Up Ready" : "Card Not Found",
            Severity: draft.CardId.HasValue ? "Success" : "Warning",
            PrimaryActionLabel: draft.CardId.HasValue ? $"Confirm Top-Up (+₦{draft.RechargeAmount:N2})" : "Open Gift Cards Page",
            PrimaryActionEndpoint: "/api/ai/gift-cards/recharge",
            Payload: new
            {
                cardNumberOrQuery = draft.CardNumber,
                amount = draft.RechargeAmount,
                paymentMethod = "Cash",
                notes = "Top-up confirmed via RetailOS AI Agent",
                cardFound = draft.CardId.HasValue
            }
        );

    private static CopilotActionCardDto BuildGiftCardSecurityCard(GiftCardSecurityActionResultDto secResult, string actionType) =>
        new(
            CardType: "GiftCardSecurityAction",
            Title: $"{actionType} Gift Card #{secResult.CardNumber}",
            Subtitle: $"Holder: {secResult.CustomerName} • Current Balance: ₦{secResult.Balance:N2}",
            StatusBadge: $"{actionType} Ready",
            Severity: actionType.Equals("Activate", StringComparison.OrdinalIgnoreCase) ? "Success" : "Danger",
            PrimaryActionLabel: $"Confirm {actionType}",
            PrimaryActionEndpoint: "/api/ai/gift-cards/security-action",
            Payload: new GiftCardSecurityActionRequestDto(secResult.CardNumber, actionType, "Confirmed via RetailOS AI Agent")
        );

    private static CopilotActionCardDto BuildEmptyGiftCardsCard(EmptyGiftCardsScanResultDto emptyScan, bool isSuperAdmin) =>
        new(
            CardType: isSuperAdmin ? "GiftCardBalanceList" : "EmptyGiftCardsAudit",
            Title: $"Empty Balance Audit ({emptyScan.TotalEmptyCardsCount} Cards @ ₦0.00)",
            Subtitle: isSuperAdmin
                ? $"{emptyScan.InactiveOver30DaysCount} cards inactive >30 days (SuperAdmin Read-Only View)"
                : $"{emptyScan.InactiveOver30DaysCount} cards inactive >30 days ready for bulk deactivation",
            StatusBadge: $"{emptyScan.TotalEmptyCardsCount} Empty Cards",
            Severity: "Warning",
            PrimaryActionLabel: isSuperAdmin ? "Open Gift Cards Page" : "Deactivate Empty Cards",
            PrimaryActionEndpoint: isSuperAdmin ? "/api/ai/gift-cards/empty-balances" : "/api/ai/gift-cards/deactivate-empty",
            Payload: emptyScan
        );

    private static CopilotActionCardDto BuildGiftCardBalanceListCard(GiftCardBalanceListDto balanceReport) =>
        new(
            CardType: "GiftCardBalanceList",
            Title: $"Gift Cards Overview ({balanceReport.TotalCards} Total)",
            Subtitle: $"{balanceReport.ActiveCards} active • {balanceReport.InactiveCards} inactive • Total Stored Float: ₦{balanceReport.TotalStoredBalance:N2}",
            StatusBadge: "Live Database",
            Severity: "Primary",
            PrimaryActionLabel: "Open Gift Cards Page",
            PrimaryActionEndpoint: "/api/ai/gift-cards/balances",
            Payload: balanceReport
        );

    private static CopilotActionCardDto BuildProductCreationCard(AiCreateProductResultDto prodResult) =>
        new(
            CardType: "ProductCreationWizard",
            Title: prodResult.WasCreated
                ? $"Created Product: {prodResult.Name}"
                : (prodResult.IsComplete ? $"Product Ready: {prodResult.Name}" : "Create New Product — Details Needed"),
            Subtitle: prodResult.WasCreated
                ? $"SKU: {prodResult.MasterSku} • Category: {prodResult.PredictedCategory} • Price: ₦{prodResult.SellingPrice:N2}"
                : (prodResult.IsComplete
                    ? $"SKU: {prodResult.MasterSku} • Category: {prodResult.PredictedCategory}"
                    : $"Missing required: {string.Join(", ", prodResult.MissingFields)}"),
            StatusBadge: prodResult.WasCreated ? "Saved to PostgreSQL" : (prodResult.IsComplete ? "Ready" : "Waiting for Input"),
            Severity: prodResult.WasCreated ? "Success" : "Primary",
            PrimaryActionLabel: prodResult.WasCreated ? "Open Products Catalog" : "Create Product & Seed Stock",
            PrimaryActionEndpoint: "/api/ai/products/create-interactive",
            Payload: prodResult
        );

    private static CopilotActionCardDto BuildCategoryCreationCard(AiCreateCategoryResultDto catResult) =>
        new(
            CardType: "CategoryCreationWizard",
            Title: catResult.WasCreated ? $"Created Category: {catResult.Name}" : "Create Category",
            Subtitle: catResult.Summary,
            StatusBadge: catResult.WasCreated ? "Saved" : "Waiting for Name",
            Severity: catResult.WasCreated ? "Success" : "Primary",
            PrimaryActionLabel: "Open Categories",
            PrimaryActionEndpoint: "/api/ai/categories/create-interactive",
            Payload: catResult
        );

    private static CopilotActionCardDto BuildInventoryUpdateCard(AiInventoryUpdateResultDto invResult) =>
        new(
            CardType: "InventoryUpdateWizard",
            Title: invResult.WasUpdated ? $"Inventory Updated: {invResult.ProductName}" : "Update Store Inventory",
            Subtitle: invResult.WasUpdated
                ? $"{invResult.StoreName}: {invResult.PreviousQuantity} → {invResult.NewQuantity} units"
                : invResult.PromptQuestionOrSummary,
            StatusBadge: invResult.WasUpdated ? "Updated" : "Input Needed",
            Severity: invResult.WasUpdated ? "Success" : "Warning",
            PrimaryActionLabel: invResult.WasUpdated ? "View Inventory Ledger" : "Apply Stock Update",
            PrimaryActionEndpoint: "/api/ai/inventory/update-interactive",
            Payload: invResult
        );

    private static CopilotActionCardDto BuildInventoryLedgerCard(InventoryLedgerReportDto ledger) =>
        new(
            CardType: "InventoryLedger",
            Title: $"Live Inventory Ledger ({ledger.TotalRecords} SKUs)",
            Subtitle: $"{ledger.TotalUnitsAvailable:N0} units available • {ledger.LowStockCount} low • {ledger.OutOfStockCount} out of stock",
            StatusBadge: "Live Database",
            Severity: "Primary",
            PrimaryActionLabel: "Open Inventory Page",
            PrimaryActionEndpoint: "/api/ai/inventory/ledger",
            Payload: ledger
        );

    private static CopilotActionCardDto BuildStockRequisitionCard(StockRequisitionDraftResultDto reqDraft) =>
        new(
            CardType: "StockRequisitionDraft",
            Title: $"ML.NET Stockout Forecast & Requisition ({reqDraft.TotalAtRiskItems} Items)",
            Subtitle: $"Draft #{reqDraft.DraftRequisitionNumber} • Store: {reqDraft.StoreName} • Est. Cost: ₦{reqDraft.EstimatedTotalRestockCost:N2}",
            StatusBadge: $"{reqDraft.TotalAtRiskItems} At-Risk SKUs",
            Severity: "Warning",
            PrimaryActionLabel: "Open & Approve Requisition",
            PrimaryActionEndpoint: "/api/ai/inventory/draft-requisition",
            Payload: reqDraft
        );

    private static CopilotActionCardDto BuildStorePerformanceCard(StorePerformanceComparisonReportDto storeReport) =>
        new(
            CardType: "StorePerformanceComparison",
            Title: $"Top Performing Store: {storeReport.WinningStoreName}",
            Subtitle: $"Winner Revenue: ₦{storeReport.WinningStoreRevenue:N2} • Network Total: ₦{storeReport.TotalNetworkRevenue:N2} ({storeReport.TotalNetworkTransactions} txns)",
            StatusBadge: $"Winner: {storeReport.WinningStoreName}",
            Severity: "Success",
            PrimaryActionLabel: "View Store Analytics",
            PrimaryActionEndpoint: "/api/ai/analytics/store-comparison",
            Payload: storeReport
        );

    private static CopilotActionCardDto BuildBulkPriceCard(decimal pct, BulkPriceUpdateDraftResultDto priceDraft) =>
        new(
            CardType: "BulkPriceUpdateDraft",
            Title: $"Bulk Price Update Preview ({pct:+#.##;-#.##;0}% on {priceDraft.FilterApplied})",
            Subtitle: $"{priceDraft.TotalMatchedVariants} variant(s) matched • {priceDraft.AnomalyCount} ML.NET anomaly alert(s)",
            StatusBadge: "Preview Ready",
            Severity: priceDraft.AnomalyCount > 0 ? "Warning" : "Primary",
            PrimaryActionLabel: "Apply Price Updates",
            PrimaryActionEndpoint: "/api/ai/products/apply-bulk-price",
            Payload: priceDraft
        );

    private static CopilotActionCardDto BuildTenantDirectoryCard(TenantDirectoryReportDto tenantReport) =>
        new(
            CardType: "TenantDirectory",
            Title: $"Registered Tenants ({tenantReport.TotalTenants})",
            Subtitle: $"{tenantReport.ActiveTenants} active tenant organization(s) in PostgreSQL",
            StatusBadge: "Live Database",
            Severity: "Primary",
            PrimaryActionLabel: "Open Tenants Page",
            PrimaryActionEndpoint: "/api/ai/directory/tenants",
            Payload: tenantReport
        );

    private static CopilotActionCardDto BuildStoreDirectoryCard(StoreDirectoryReportDto storeDirectory) =>
        new(
            CardType: "StoreDirectory",
            Title: $"Store Branches ({storeDirectory.TotalStores})",
            Subtitle: $"{storeDirectory.TotalStores} store branch(es) found in PostgreSQL",
            StatusBadge: "Live Database",
            Severity: "Primary",
            PrimaryActionLabel: "Open Stores Page",
            PrimaryActionEndpoint: "/api/ai/directory/stores",
            Payload: storeDirectory
        );

    private static CopilotActionCardDto BuildRetailOverviewCard(RetailNetworkOverviewDto overview) =>
        new(
            CardType: "RetailOverview",
            Title: "Retail Network Overview",
            Subtitle: $"{overview.TotalTenants} Tenant(s) • {overview.TotalStores} Store(s) • {overview.TotalProducts} Product(s)",
            StatusBadge: "Live Database",
            Severity: "Primary",
            PrimaryActionLabel: "Open Catalog",
            PrimaryActionEndpoint: "/api/ai/directory/overview",
            Payload: overview
        );

    private static CopilotActionCardDto BuildOnboardingCard(OnboardingDraftResultDto onboardDraft) =>
        new(
            CardType: "OnboardingDraft",
            Title: $"Retailer Setup Draft: {onboardDraft.BusinessName}",
            Subtitle: $"{onboardDraft.Stores.Count} Store(s) • {onboardDraft.Categories.Count} Categories • {onboardDraft.Products.Count} ML.NET Classified Products",
            StatusBadge: "Auto-Fill Ready",
            Severity: "Primary",
            PrimaryActionLabel: "Pre-Fill Onboarding Form",
            PrimaryActionEndpoint: "/api/ai/onboarding/extract",
            Payload: onboardDraft
        );

    // ── Tool Argument Extraction Helpers ──────────────────────────────────

    private static string? GetStringArg(IDictionary<string, object?> args, string key)
    {
        if (!TryGetArgCaseInsensitive(args, key, out var val) || val == null)
            return null;
        var s = val.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static int GetIntArg(IDictionary<string, object?> args, string key, int defaultValue)
        => GetNullableIntArg(args, key) ?? defaultValue;

    private static int? GetNullableIntArg(IDictionary<string, object?> args, string key)
    {
        if (!TryGetArgCaseInsensitive(args, key, out var val) || val == null)
            return null;
        return val switch
        {
            int i => i,
            long l => (int)l,
            decimal d => (int)d,
            double db => (int)db,
            JsonElement je when je.ValueKind == JsonValueKind.Number => je.TryGetInt32(out var ji) ? ji : (int)je.GetDecimal(),
            _ => int.TryParse(val.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        };
    }

    private static decimal GetDecimalArg(IDictionary<string, object?> args, string key, decimal defaultValue)
        => GetNullableDecimalArg(args, key) ?? defaultValue;

    private static decimal? GetNullableDecimalArg(IDictionary<string, object?> args, string key)
    {
        if (!TryGetArgCaseInsensitive(args, key, out var val) || val == null)
            return null;
        return val switch
        {
            decimal d => d,
            int i => i,
            long l => l,
            double db => (decimal)db,
            float f => (decimal)f,
            JsonElement je when je.ValueKind == JsonValueKind.Number => je.GetDecimal(),
            _ => decimal.TryParse(val.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        };
    }

    private static bool GetBoolArg(IDictionary<string, object?> args, string key, bool defaultValue)
    {
        if (!TryGetArgCaseInsensitive(args, key, out var val) || val == null)
            return defaultValue;
        return val switch
        {
            bool b => b,
            JsonElement je when je.ValueKind == JsonValueKind.True => true,
            JsonElement je when je.ValueKind == JsonValueKind.False => false,
            _ => bool.TryParse(val.ToString(), out var parsed) ? parsed : defaultValue
        };
    }

    private static bool TryGetArgCaseInsensitive(IDictionary<string, object?> args, string key, out object? value)
    {
        if (args.TryGetValue(key, out value))
            return true;
        foreach (var kv in args)
        {
            if (kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    private static string NormalizeSecurityAction(string rawAction)
    {
        var lower = rawAction.Trim().ToLowerInvariant();
        if (lower.Contains("replace") || lower.Contains("lost"))
            return "ReplaceLost";
        if (lower.Contains("unfreeze") || lower.Contains("unlock") || lower.Contains("reactivate") ||
            lower.Contains("enable") || lower == "activate")
            return "Activate";
        return "Block";
    }

    // ── Conversation & Parsing Helpers ────────────────────────────────────

    private static List<ChatMessage> BuildLlmConversationMessages(
        string systemPrompt,
        List<CopilotHistoryMessageDto>? history,
        string finalUserMessage,
        string? imageBase64 = null,
        string? imageMimeType = null)
    {
        var list = new List<ChatMessage> { new(ChatRole.System, systemPrompt) };

        if (history != null)
        {
            foreach (var h in history.Where(x => !string.IsNullOrWhiteSpace(x.Content)).TakeLast(8))
            {
                var role = h.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)
                    ? ChatRole.Assistant
                    : ChatRole.User;
                list.Add(new ChatMessage(role, h.Content));
            }
        }

        if (!string.IsNullOrWhiteSpace(imageBase64))
        {
            try
            {
                var cleanBase64 = imageBase64.Contains(',') ? imageBase64[(imageBase64.IndexOf(',') + 1)..] : imageBase64;
                var bytes = Convert.FromBase64String(cleanBase64.Trim());
                if (bytes.Length > 0 && bytes.Length <= 5 * 1024 * 1024)
                {
                    var mime = string.IsNullOrWhiteSpace(imageMimeType) ? "image/jpeg" : imageMimeType.Trim();
                    var userText = string.IsNullOrWhiteSpace(finalUserMessage)
                        ? "Please scan this uploaded image (supplier invoice, waybill, or shelf tag), extract all products, quantities, costs, batch numbers, and expiry dates, and call MatchExtractedInvoiceItems."
                        : finalUserMessage;
                    var contents = new List<AIContent>
                    {
                        new TextContent(userText),
                        new DataContent(bytes, mime)
                    };
                    list.Add(new ChatMessage(ChatRole.User, contents));
                    return list;
                }
            }
            catch
            {
                // Ignore malformed base64 and fall back to text-only message
            }
        }

        list.Add(new ChatMessage(ChatRole.User, finalUserMessage));
        return list;
    }

    private static bool IsGreetingOrChitChat(string lower)
    {
        var trimmed = Regex.Replace(lower, @"[^\w\s]", "").Trim();
        string[] exactGreetings =
        [
            "hello", "hi", "hey", "heyy", "yo", "sup", "good morning", "good afternoon",
            "good evening", "how are you", "how are u", "how far", "whats up", "what is up",
            "thanks", "thank you", "ok", "okay", "cool", "nice", "great"
        ];

        if (exactGreetings.Contains(trimmed))
            return true;

        return trimmed.StartsWith("hello ") || trimmed.StartsWith("hi ") || trimmed.StartsWith("hey ") ||
               trimmed.Contains("what can you do") || trimmed.Contains("who are you") || trimmed == "help";
    }

    private static string BuildNaturalConversationalFallback(string lower)
    {
        if (lower.Contains("thank"))
        {
            return "You're welcome! Let me know whenever you'd like to check gift cards, create products, manage inventory, or review store performance.";
        }

        if (lower.Contains("what can you do") || lower.Contains("who are you") || lower == "help")
        {
            return "I'm RetailOS AI Agent. I can inspect your live registered tenants and stores, create new products (with ML.NET category classification), check or update store inventory, issue & print gift card batches, freeze/unfreeze or top up cards, check card balances, and compare store sales performance.";
        }

        if (IsGreetingOrChitChat(lower))
        {
            return "Hello! I'm doing great and ready to help. What would you like to do today—check registered companies, create a product, manage inventory, or work with gift cards?";
        }

        return "I'm not sure which action you'd like me to run yet. You can ask me to list registered tenants, create a new product, check or update inventory, check gift card balances, freeze/top up/delete gift cards, or compare store performance.";
    }

    private static int ParseCardQuantity(string lower)
    {
        if (Regex.IsMatch(lower, @"\b(?:1\s*thousand|one\s*thousand|1,000|1000)\s*(?:gift\s*cards?|giftcards?|cards?)\b", RegexOptions.IgnoreCase))
            return 1000;

        var m = Regex.Match(lower, @"\b(\d[\d,]*)\s*(?:thousand\s*)?(?:gift\s*cards?|giftcards?|cards?)\b", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var raw = m.Groups[1].Value.Replace(",", "");
            if (int.TryParse(raw, out var n))
            {
                if (m.Value.Contains("thousand", StringComparison.OrdinalIgnoreCase))
                    n *= 1000;
                return Math.Clamp(n, 1, 5000);
            }
        }

        if (Regex.IsMatch(lower, @"\b(?:two)\s+(?:gift\s*cards?|giftcards?|cards?)\b", RegexOptions.IgnoreCase)) return 2;
        if (Regex.IsMatch(lower, @"\b(?:three)\s+(?:gift\s*cards?|giftcards?|cards?)\b", RegexOptions.IgnoreCase)) return 3;
        if (Regex.IsMatch(lower, @"\b(?:four)\s+(?:gift\s*cards?|giftcards?|cards?)\b", RegexOptions.IgnoreCase)) return 4;
        if (Regex.IsMatch(lower, @"\b(?:five)\s+(?:gift\s*cards?|giftcards?|cards?)\b", RegexOptions.IgnoreCase)) return 5;
        if (Regex.IsMatch(lower, @"\b(?:ten)\s+(?:gift\s*cards?|giftcards?|cards?)\b", RegexOptions.IgnoreCase)) return 10;

        return 1;
    }

    private static decimal ParseCardValue(string lower)
    {
        // Strip card numbers first so digits inside GC-MAI-620001 or RLTG292026355935 are never parsed as Naira amounts
        var stripped = Regex.Replace(lower, @"#?[a-z]{2,6}[-_][a-z0-9\-_]{3,20}", " ", RegexOptions.IgnoreCase);
        stripped = Regex.Replace(stripped, @"#?[a-z]{2,6}\d{6,20}", " ", RegexOptions.IgnoreCase);
        stripped = Regex.Replace(stripped, @"\b\d[\d,]*\s*(?:thousand\s*)?(?:gift\s*cards?|giftcards?|cards?)\b", " ", RegexOptions.IgnoreCase);

        var shorthand = Regex.Match(stripped, @"(\d[\d,]*(?:\.\d+)?)\s*(k|thousand|m|million)\b", RegexOptions.IgnoreCase);
        if (shorthand.Success && decimal.TryParse(shorthand.Groups[1].Value.Replace(",", ""), out var baseVal))
        {
            var unit = shorthand.Groups[2].Value.ToLowerInvariant();
            var mult = (unit == "m" || unit == "million") ? 1_000_000m : 1_000m;
            return baseVal * mult;
        }

        var postfix = Regex.Match(stripped, @"(\d[\d,]*(?:\.\d+)?)\s*(?:naira|ngn|each|bal(?:ance|nce|ce)?|per\s*card)\b", RegexOptions.IgnoreCase);
        if (postfix.Success && decimal.TryParse(postfix.Groups[1].Value.Replace(",", ""), out var postVal))
        {
            return postVal;
        }

        var prefix = Regex.Match(stripped, @"(?:₦|ngn|\$|put|with|value\s*(?:of)?|worth|at|load|by|balance\s*(?:of)?)\s*(\d[\d,]*(?:\.\d+)?)\b", RegexOptions.IgnoreCase);
        if (prefix.Success && decimal.TryParse(prefix.Groups[1].Value.Replace(",", ""), out var preVal))
        {
            return preVal;
        }

        var anyNum = Regex.Match(stripped, @"\b(\d[\d,]*(?:\.\d+)?)\b");
        if (anyNum.Success && decimal.TryParse(anyNum.Groups[1].Value.Replace(",", ""), out var fallbackVal) && fallbackVal >= 100m)
        {
            return fallbackVal;
        }

        return 5000m;
    }

    private static (string? Name, decimal? SellingPrice, decimal? CostPrice, int? InitialStock) ParseProductCreationFields(string prompt)
    {
        var lower = prompt.ToLowerInvariant().Trim();

        var strippedCmd = Regex.Replace(lower, @"^(?:please\s+)?(?:can\s+you\s+)?(?:create|add|setup|set\s+up|make|register)\s+(?:a\s+)?(?:new\s+)?products?\b", "", RegexOptions.IgnoreCase).Trim();
        if (string.IsNullOrWhiteSpace(strippedCmd))
        {
            return (null, null, null, null);
        }

        decimal? sellingPrice = null;
        decimal? costPrice = null;
        int? stockQty = null;

        var costMatch = Regex.Match(prompt, @"(?:cost(?:\s*price)?)\s*(?:is|=|:|of)?\s*₦?\s*(\d[\d,]*(?:\.\d+)?)\s*(k)?", RegexOptions.IgnoreCase);
        if (costMatch.Success && decimal.TryParse(costMatch.Groups[1].Value.Replace(",", ""), out var cVal))
        {
            costPrice = costMatch.Groups[2].Success ? cVal * 1000m : cVal;
        }

        var sellMatch = Regex.Match(prompt, @"(?:selling\s*price|sell(?:ing)?\s*(?:at|for)?|price)\s*(?:is|=|:|of|at)?\s*₦?\s*(\d[\d,]*(?:\.\d+)?)\s*(k)?", RegexOptions.IgnoreCase);
        if (sellMatch.Success && decimal.TryParse(sellMatch.Groups[1].Value.Replace(",", ""), out var sVal))
        {
            sellingPrice = sellMatch.Groups[2].Success ? sVal * 1000m : sVal;
        }
        else
        {
            var nairaMatch = Regex.Match(prompt, @"(?:₦\s*(\d[\d,]*(?:\.\d+)?)\s*(k)?|(\d[\d,]*(?:\.\d+)?)\s*(k)?\s*(?:naira|ngn))", RegexOptions.IgnoreCase);
            if (nairaMatch.Success)
            {
                var raw = nairaMatch.Groups[1].Success ? nairaMatch.Groups[1].Value : nairaMatch.Groups[3].Value;
                var hasK = nairaMatch.Groups[2].Success || nairaMatch.Groups[4].Success;
                if (decimal.TryParse(raw.Replace(",", ""), out var nVal))
                {
                    sellingPrice = hasK ? nVal * 1000m : nVal;
                }
            }
        }

        var stockMatch = Regex.Match(prompt, @"(?:(?:initial\s*)?stock(?:\s*(?:qty|quantity))?\s*(?:is|=|:|of)?\s*(\d[\d,]*)|(?:put|add|with)\s*(\d[\d,]*)\s*(?:in\s*stock|units?|pcs|pieces))", RegexOptions.IgnoreCase);
        if (stockMatch.Success)
        {
            var raw = stockMatch.Groups[1].Success ? stockMatch.Groups[1].Value : stockMatch.Groups[2].Value;
            if (int.TryParse(raw.Replace(",", ""), out var qVal))
            {
                stockQty = qVal;
            }
        }

        string? name = null;
        var explicitNameMatch = Regex.Match(prompt, @"(?:product\s*name|name|called|titled)\s*(?:is|=|:)?\s*([^,;\n]+)", RegexOptions.IgnoreCase);
        if (explicitNameMatch.Success)
        {
            name = explicitNameMatch.Groups[1].Value.Trim();
        }
        else
        {
            var cleaned = Regex.Replace(prompt, @"^(?:please\s+)?(?:can\s+you\s+)?(?:create|add|setup|set\s+up|make|register)\s+(?:a\s+)?(?:new\s+)?products?\s*(?:called|named)?\s*", "", RegexOptions.IgnoreCase);
            var firstSegment = Regex.Split(cleaned, @",|\b(?:selling\s*price|cost\s*price|cost|price|stock|put\s+\d+|at\s+₦?\d+)\b", RegexOptions.IgnoreCase)[0].Trim();
            if (!string.IsNullOrWhiteSpace(firstSegment) && !decimal.TryParse(firstSegment.Replace(",", ""), out _))
            {
                name = firstSegment;
            }
        }

        if (!sellingPrice.HasValue && prompt.Contains(','))
        {
            var parts = prompt.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 2 && decimal.TryParse(parts[1].Replace("₦", "").Replace(",", "").Trim(), out var secondNum))
            {
                sellingPrice = secondNum;
            }
        }

        return (string.IsNullOrWhiteSpace(name) ? null : name, sellingPrice, costPrice, stockQty);
    }

    private static string? ParseCategoryNameFromPrompt(string prompt)
    {
        var m = Regex.Match(prompt, @"(?:called|named|:)\s*([A-Za-z0-9&\-\s]{2,40})", RegexOptions.IgnoreCase);
        if (m.Success)
            return m.Groups[1].Value.Trim();

        var stripped = Regex.Replace(prompt, @"^(?:please\s+)?(?:can\s+you\s+)?(?:create|add|setup|make)\s+(?:a\s+)?(?:new\s+)?categor(?:y|ies)\s*", "", RegexOptions.IgnoreCase).Trim();
        return string.IsNullOrWhiteSpace(stripped) ? null : stripped;
    }

    private static (string? ProductNameOrSku, int? Quantity, string Mode) ParseInventoryUpdateFields(string prompt)
    {
        var lower = prompt.ToLowerInvariant();
        var mode = lower.Contains("set ") ? "Set" : "Add";
        int? qty = null;
        string? product = null;

        var qtyMatch = Regex.Match(prompt, @"\b(\d[\d,]*)\s*(?:units?|pcs|pieces|items?|packs?|cartons?|of)?\b", RegexOptions.IgnoreCase);
        if (qtyMatch.Success && int.TryParse(qtyMatch.Groups[1].Value.Replace(",", ""), out var qVal))
        {
            qty = qVal;
        }

        var prodMatch = Regex.Match(prompt, @"(?:for|of|product|sku)\s+([A-Za-z0-9\-\s]{2,40}?)(?:\s+(?:with|by|to|in)\s+\d+|\s*$)", RegexOptions.IgnoreCase);
        if (prodMatch.Success)
        {
            var candidate = prodMatch.Groups[1].Value.Trim();
            if (!candidate.Equals("inventory", StringComparison.OrdinalIgnoreCase) &&
                !candidate.Equals("stock", StringComparison.OrdinalIgnoreCase))
            {
                product = candidate;
            }
        }

        return (product, qty, mode);
    }

    private static (string? PrefixFilter, bool OnlyAiGenerated) ParseGiftCardDeleteFilter(string prompt, string lower)
    {
        var startWithMatch = Regex.Match(prompt, @"(?:start(?:s|ing)?\s+with|prefix(?:\s+of)?|matching|named|like)\s+[#""']?([A-Za-z0-9\-_]{2,30})[""']?", RegexOptions.IgnoreCase);
        if (startWithMatch.Success)
        {
            return (startWithMatch.Groups[1].Value.Trim(), false);
        }

        var tokenMatch = Regex.Match(prompt, @"#?([A-Za-z]{2,5}[-_][A-Za-z0-9\-_]{2,25})");
        if (tokenMatch.Success)
        {
            return (tokenMatch.Groups[1].Value.Trim(), false);
        }

        var codeMatch = Regex.Match(prompt, @"#?([A-Za-z]{2,6}\d{6,20})");
        if (codeMatch.Success)
        {
            return (codeMatch.Groups[1].Value.Trim(), false);
        }

        if (lower.Contains("you created") || lower.Contains("it created") || lower.Contains("ai created") ||
            lower.Contains("ai generated") || lower.Contains("ai-generated") || lower.Contains("batch"))
        {
            return (null, true);
        }

        return (null, false);
    }

    private static bool HasExplicitCardNumber(string prompt)
    {
        return Regex.IsMatch(prompt, @"#?[A-Za-z]{2,5}[-_][A-Za-z0-9\-_]{3,20}") ||
               Regex.IsMatch(prompt, @"#?[A-Za-z]{2,6}\d{6,20}");
    }

    private static string ParseCardNumber(string prompt)
    {
        var hyphenMatch = Regex.Match(prompt, @"#?([A-Za-z]{2,5}[-_][A-Za-z0-9\-_]{3,20})");
        if (hyphenMatch.Success)
            return hyphenMatch.Groups[1].Value.ToUpperInvariant();

        var alnumMatch = Regex.Match(prompt, @"#?([A-Za-z]{2,6}\d{6,20})");
        if (alnumMatch.Success)
            return alnumMatch.Groups[1].Value.ToUpperInvariant();

        return "GC-8842";
    }

    private static decimal ParsePercentage(string lower)
    {
        var m = Regex.Match(lower, @"([+-]?\d+(?:\.\d+)?)\s*%");
        if (m.Success && decimal.TryParse(m.Groups[1].Value, out var pct))
        {
            if ((lower.Contains("decrease") || lower.Contains("reduce") || lower.Contains("discount")) && pct > 0)
                return -pct;
            return pct;
        }
        return 10m;
    }

    private static bool IsReadOrListQuery(string lower)
    {
        string[] readMarkers =
        [
            "can i see", "list", "show", "what ", "what's", "whats ", "which ", "who ", "how many", "how much",
            "registered", "existing", "all tenant", "all compan", "see the", "find ", "lookup", "search ",
            "directory", "count", "display", "view ", "get ", "check", "tell me", "do we have",
            "level", "left", "info", "detail", "barcode", "expiry", "expire", "delivered", "best", "top "
        ];
        return readMarkers.Any(lower.Contains);
    }

    private static string? ExtractProductQueryFromPrompt(string prompt)
    {
        // Check explicit SKU pattern first (e.g., SKU-DAI-FAN-693)
        var skuMatch = Regex.Match(prompt, @"\b(SKU-[A-Za-z0-9\-]+)\b", RegexOptions.IgnoreCase);
        if (skuMatch.Success)
            return skuMatch.Groups[1].Value.Trim();

        // Check numeric barcode (8-14 digits)
        var barcodeMatch = Regex.Match(prompt, @"\b(\d{8,14})\b");
        if (barcodeMatch.Success)
            return barcodeMatch.Groups[1].Value.Trim();

        // Strip store/location prepositional clauses like "for Lagos store" or "in Abuja branch"
        var withoutStoreClause = Regex.Replace(prompt, @"\b(?:for|in|at|from)\s+[A-Za-z0-9\s]{2,30}\b(?:store|stores|branch|branches|shop|mall|warehouse|outlet)\b", " ", RegexOptions.IgnoreCase);
        // Strip common retail question words to isolate product name (e.g. "What's the stock level of Fanta products for all stores..." -> "Fanta")
        var cleaned = Regex.Replace(withoutStoreClause, @"[?!,.:;""'()]", " ");
        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "what", "whats", "is", "are", "the", "a", "an", "of", "for", "in", "on", "at", "to", "from", "by", "with",
            "stock", "stocks", "level", "levels", "inventory", "inventories", "quantity", "qty", "left", "remaining",
            "product", "products", "item", "items", "sku", "skus", "all", "store", "stores", "branch", "branches",
            "and", "or", "how", "much", "many", "does", "do", "did", "each", "every", "sell", "sells", "selling",
            "price", "prices", "cost", "margin", "barcode", "barcodes", "expiry", "expire", "expires", "expiration",
            "date", "dates", "batch", "batches", "where", "was", "were", "it", "they", "them", "delivered", "delivery",
            "deliveries", "origin", "came", "come", "record", "records", "detail", "details", "info", "information",
            "about", "find", "search", "lookup", "check", "show", "get", "list", "give", "tell", "me", "my", "our",
            "can", "you", "please", "want", "know", "see", "view", "display", "current", "available", "today", "now",
            "expiring", "expired", "soon", "recent", "low", "out", "customer", "customers", "staff", "cashier",
            "terminal", "terminals", "till", "session", "sessions", "audit", "log", "logs", "category", "categories",
            "best", "top", "who", "which", "card", "cards", "gift", "registered", "anonymous", "purchased", "bought",
            "sales", "revenue", "report", "summary", "overview", "compare", "better", "performing", "company", "tenant", "tenants"
        };

        var tokens = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2 && !stopWords.Contains(t))
            .ToList();

        if (tokens.Count == 0)
            return null;

        return string.Join(" ", tokens.Take(3));
    }

    private static string? ExtractCustomerQueryFromPrompt(string prompt)
    {
        var explicitMatch = Regex.Match(prompt, @"(?:customer|for|named|called|about|find|get|info(?:\s+for|\s+on)?)\s+([A-Za-z][A-Za-z0-9@\.\-]{1,30}(?:\s+[A-Za-z][A-Za-z0-9@\.\-]{1,30})?)", RegexOptions.IgnoreCase);
        if (explicitMatch.Success)
        {
            var cand = explicitMatch.Groups[1].Value.Trim();
            var stop = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "info", "information", "details", "profile", "list", "all", "by", "name", "names", "history", "transactions", "customers", "customer", "me", "please" };
            var words = cand.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !stop.Contains(w)).ToList();
            if (words.Count > 0) return string.Join(" ", words);
        }

        var cleaned = Regex.Replace(prompt, @"[?!,.:;""'()]", " ");
        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "get", "find", "show", "lookup", "search", "check", "tell", "me", "about", "customer", "customers",
            "info", "information", "details", "profile", "by", "name", "names", "for", "the", "a", "an", "all",
            "list", "of", "our", "my", "please", "can", "you", "who", "is", "registered", "points", "loyalty"
        };
        var tokens = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length >= 2 && !stopWords.Contains(t)).ToList();
        return tokens.Count > 0 ? string.Join(" ", tokens.Take(2)) : null;
    }

    private static string? ExtractForensicsQueryFromPrompt(string prompt, string lower)
    {
        if (HasExplicitCardNumber(prompt)) return ParseCardNumber(prompt);
        if (lower.Contains("anonymous") || lower.Contains("walk-in") || lower.Contains("walk in")) return "anonymous";
        if (lower.Contains("registered") && !lower.Contains("anonymous")) return "registered";
        if (lower.Contains("gift card") || lower.Contains("giftcard")) return "gift card";
        return null;
    }

    private static string? ExtractAuditQueryFromPrompt(string prompt)
    {
        string[] entities = ["Product", "Inventory", "GiftCard", "Customer", "Staff", "Store", "Order", "Promotion", "Terminal", "Category", "Transaction"];
        foreach (var e in entities)
        {
            if (prompt.Contains(e, StringComparison.OrdinalIgnoreCase))
                return e;
        }
        return null;
    }

    // ── Deep System Intelligence Action Card Builders ─────────────────────

    private static CopilotActionCardDto BuildProductDeepProfileCard(AiProductDeepProfileDto rep) =>
        new(
            CardType: "ProductDeepProfile",
            Title: rep.Found ? $"{rep.Name} ({rep.MasterSku})" : $"Product Lookup: {rep.Name}",
            Subtitle: rep.Found
                ? $"{rep.CategoryName} • {rep.TotalQuantityAvailable:N0} units across {rep.StoreBreakdowns.Count} store(s) • Base ₦{rep.BasePrice:N2}"
                : "No matching product found",
            StatusBadge: rep.Found ? $"{rep.TotalQuantityAvailable:N0} In Stock" : "Not Found",
            Severity: !rep.Found ? "Warning" : (rep.TotalQuantityAvailable <= 0 ? "Danger" : "Success"),
            PrimaryActionLabel: "Open Products Page",
            PrimaryActionEndpoint: "/api/ai/intelligence/product",
            Payload: rep
        );

    private static CopilotActionCardDto BuildCustomerDeepProfileCard(AiCustomerDeepProfileDto rep) =>
        new(
            CardType: "CustomerDeepProfile",
            Title: rep.Found ? $"Customer: {rep.FullName}" : $"Customer Lookup: {rep.FullName}",
            Subtitle: rep.Found
                ? $"{rep.Tier} Tier • {rep.PointsBalance:N0} pts • Lifetime Spend: ₦{rep.LifetimeSpend:N2} ({rep.TotalTransactions} sales)"
                : "No matching customer found",
            StatusBadge: rep.Found ? rep.Tier : "Not Found",
            Severity: rep.Found ? "Primary" : "Warning",
            PrimaryActionLabel: "Open Customers Page",
            PrimaryActionEndpoint: "/api/ai/intelligence/customer",
            Payload: rep
        );

    private static CopilotActionCardDto BuildCategoryDeepListCard(AiCategoryDeepReportDto rep) =>
        new(
            CardType: "CategoryDeepList",
            Title: $"Categories Breakdown ({rep.TotalCategories})",
            Subtitle: $"{rep.TotalProducts} active product(s) • {rep.TotalStockUnits:N0} total units in stock",
            StatusBadge: "Live Database",
            Severity: "Primary",
            PrimaryActionLabel: "Open Categories Page",
            PrimaryActionEndpoint: "/api/ai/intelligence/categories",
            Payload: rep
        );

    private static CopilotActionCardDto BuildStaffLeaderboardCard(AiStaffLeaderboardReportDto rep) =>
        new(
            CardType: "StaffPerformanceLeaderboard",
            Title: $"Staff Sales Leaderboard ({rep.LookbackDays} Days)",
            Subtitle: rep.TopSellerRevenue > 0
                ? $"🏆 Top Seller: {rep.TopSellerName} (₦{rep.TopSellerRevenue:N2}) • Network: ₦{rep.NetworkRevenue:N2}"
                : $"{rep.Staff.Count} active staff tracked • Network: ₦{rep.NetworkRevenue:N2}",
            StatusBadge: rep.TopSellerRevenue > 0 ? $"🏆 {rep.TopSellerName}" : "Live Analytics",
            Severity: "Success",
            PrimaryActionLabel: "Open Staff Page",
            PrimaryActionEndpoint: "/api/ai/intelligence/staff-leaderboard",
            Payload: rep
        );

    private static CopilotActionCardDto BuildTerminalLeaderboardCard(AiTerminalLeaderboardReportDto rep) =>
        new(
            CardType: "TerminalPerformanceLeaderboard",
            Title: $"Terminal Sales Leaderboard ({rep.LookbackDays} Days)",
            Subtitle: rep.TopTerminalRevenue > 0
                ? $"🏆 Top Terminal: {rep.TopTerminalLabel} (₦{rep.TopTerminalRevenue:N2}) • {rep.OnlineTerminalsCount}/{rep.TotalTerminalsCount} Online"
                : $"{rep.OnlineTerminalsCount}/{rep.TotalTerminalsCount} terminal(s) online",
            StatusBadge: $"{rep.OnlineTerminalsCount}/{rep.TotalTerminalsCount} Online",
            Severity: "Success",
            PrimaryActionLabel: "Open Terminals Page",
            PrimaryActionEndpoint: "/api/ai/intelligence/terminal-leaderboard",
            Payload: rep
        );

    private static CopilotActionCardDto BuildTillSessionDeepCard(AiTillSessionDeepReportDto rep) =>
        new(
            CardType: "TillSessionDeepList",
            Title: $"Till Sessions Audit ({rep.TotalSessions})",
            Subtitle: $"{rep.OpenSessions} open • {rep.DiscrepancyCount} cash variance(s) • Net Variance: ₦{rep.TotalVariance:N2}",
            StatusBadge: rep.DiscrepancyCount > 0 ? $"{rep.DiscrepancyCount} Variance" : "Read-Only Audit",
            Severity: rep.DiscrepancyCount > 0 ? "Warning" : "Primary",
            PrimaryActionLabel: "Open Till Sessions",
            PrimaryActionEndpoint: "/api/ai/intelligence/till-sessions",
            Payload: rep
        );

    private static CopilotActionCardDto BuildPurchaseForensicsCard(AiPurchaseForensicsReportDto rep) =>
        new(
            CardType: "PurchaseCardForensics",
            Title: $"Purchase & Card Forensics ({rep.TotalMatched})",
            Subtitle: $"{rep.RegisteredCustomerCount} Registered • {rep.AnonymousBuyerCount} Anonymous/Walk-in • Total: ₦{rep.TotalAmount:N2}",
            StatusBadge: "Forensic Audit",
            Severity: "Primary",
            PrimaryActionLabel: "Open Transactions Page",
            PrimaryActionEndpoint: "/api/ai/intelligence/purchase-forensics",
            Payload: rep
        );

    private static CopilotActionCardDto BuildAuditLogDeepCard(AiAuditLogDeepReportDto rep) =>
        new(
            CardType: "AuditLogDeepList",
            Title: $"Security Audit Trail ({rep.TotalEntries} Entries)",
            Subtitle: "Live actor, store, terminal & decoded change log (Read-Only)",
            StatusBadge: "Read-Only Audit",
            Severity: "Primary",
            PrimaryActionLabel: "Open Audit Logs",
            PrimaryActionEndpoint: "/api/ai/intelligence/audit-logs",
            Payload: rep
        );

    private static CopilotActionCardDto BuildExpiringBatchesCard(AiExpiringAndDeliveryReportDto rep) =>
        new(
            CardType: "ExpiringBatchesReport",
            Title: $"Batch Expiry & Deliveries ({rep.TotalBatchesChecked} Batches)",
            Subtitle: $"{rep.ExpiredBatchCount} expired • {rep.ExpiringSoonCount} expiring soon • {rep.RecentDeliveryCount} recent delivery(ies)",
            StatusBadge: rep.ExpiredBatchCount > 0 ? $"{rep.ExpiredBatchCount} Expired" : "Batch Health",
            Severity: rep.ExpiredBatchCount > 0 ? "Danger" : (rep.ExpiringSoonCount > 0 ? "Warning" : "Success"),
            PrimaryActionLabel: "Open Inventory Page",
            PrimaryActionEndpoint: "/api/ai/intelligence/expiring-deliveries",
            Payload: rep
        );

    private static CopilotActionCardDto BuildDailyBriefingCard(AiDailyBriefingReportDto rep) =>
        new(
            CardType: "DailyBriefingCard",
            Title: $"Daily Retail Briefing ({rep.TotalAlerts} Alert(s))",
            Subtitle: rep.TotalAlerts == 0
                ? $"All clear across your {rep.RoleScope} scope"
                : $"{rep.CriticalAlerts} critical • {rep.ExpiringWithin14DaysCount} expiry • {rep.StockoutRiskCount} low stock • {rep.PendingDeliveryCount} pending deliveries",
            StatusBadge: rep.CriticalAlerts > 0 ? $"{rep.CriticalAlerts} Critical" : (rep.TotalAlerts > 0 ? "Attention" : "All Clear"),
            Severity: rep.CriticalAlerts > 0 ? "Danger" : (rep.TotalAlerts > 0 ? "Warning" : "Success"),
            PrimaryActionLabel: "Open Dashboard",
            PrimaryActionEndpoint: "/api/ai/intelligence/daily-briefing",
            Payload: rep
        );

    private static CopilotActionCardDto BuildInvoiceScanDraftCard(AiInvoiceScanDraftResultDto rep) =>
        new(
            CardType: "InvoiceScanDraft",
            Title: $"Scanned Document ({rep.TotalLinesExtracted} Line(s))",
            Subtitle: $"{rep.MatchedCatalogCount} matched SKU(s) • {rep.NewProductCount} new product(s)" +
                      (!string.IsNullOrWhiteSpace(rep.SupplierName) ? $" • Supplier: {rep.SupplierName}" : ""),
            StatusBadge: "Vision Scan Ready",
            Severity: "Primary",
            PrimaryActionLabel: "Open Inventory Page",
            PrimaryActionEndpoint: "/api/ai/inventory/update-interactive",
            Payload: rep
        );

    private static string NormalizeLocalRetailPhrasing(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return string.Empty;
        var p = prompt;
        // Map common Nigerian English & Pidgin retail phrasings to standard intents cleanly
        p = Regex.Replace(p, @"\bwho\s+sell\s+pass\b", "who is best selling staff", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bwhich\s+staff\s+sell\s+pass\b", "who is best selling staff", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bwhich\s+shop\s+sell\s+pass\b", "which store performs better", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bwhich\s+branch\s+sell\s+pass\b", "which store performs better", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bhow\s+much\s+we\s+dey\s+sell\b", "what is the selling price of", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bhow\s+much\s+be\b", "what is the selling price of", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bremain\s+for\b", "stock level left in", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bdey\s+ground\b", "stock level available", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bwhich\s+card\s+dem\s+use\s+buy\b", "which card purchased", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bwho\s+touch\b", "who modified audit log", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bwho\s+run\s+am\b", "who did this audit log", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"\bshop\b", "store", RegexOptions.IgnoreCase);
        return p;
    }

    private static string FormatToolProgressLabel(string toolName) => toolName switch
    {
        "InspectProductDeepDetails" => "📦 Checking store stock, prices, barcodes, expiry & deliveries...",
        "InspectCustomerDeepProfile" => "👤 Loading customer 360° profile, loyalty & gift cards...",
        "InspectCategoriesDeep" => "🗂️ Calculating category stock & valuation...",
        "GetStaffPerformanceLeaderboard" => "🏆 Ranking staff & cashier sales performance...",
        "GetTerminalPerformanceLeaderboard" => "🖥️ Ranking POS terminal sales & live status...",
        "InspectTillSessionsDeep" => "💵 Auditing till sessions & cash drawer variances...",
        "InspectPurchaseAndCardForensics" => "🔎 Tracing buyers, cashiers & gift cards (Registered vs Anonymous)...",
        "InspectAuditLogsDeep" => "🛡️ Searching security audit trail & field changes...",
        "InspectExpiringBatchesAndDeliveries" => "⏰ Scanning batch expiry dates & recent deliveries...",
        "GetProactiveDailyBriefing" => "☀️ Compiling live Daily Retail Briefing...",
        "MatchExtractedInvoiceItems" => "📄 Matching scanned invoice lines against catalog SKUs...",
        _ => $"⚡ Executing {toolName}..."
    };

    private static bool IsExplicitOnboardingRequest(string lower)
    {
        if (lower.Contains("registered") && !lower.Contains("onboard"))
            return false;

        string[] onboardingMarkers =
        [
            "onboard a", "onboard new", "onboard company", "onboard tenant",
            "create a tenant", "create tenant", "create a company", "create company",
            "register a new", "register new", "we are opening", "i am opening",
            "opening a ", "set up a company", "setup a company", "new company", "new retail"
        ];
        return onboardingMarkers.Any(lower.Contains);
    }

    private static string? ParseCategoryOrKeyword(string prompt)
    {
        string[] known = ["Dairy", "Beverages", "Bakery", "Groceries", "Pharmacy", "Electronics", "Snacks", "Household", "Personal Care"];
        foreach (var k in known)
        {
            if (prompt.Contains(k, StringComparison.OrdinalIgnoreCase))
                return k;
        }
        return null;
    }
}
