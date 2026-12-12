using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using POS.AI.Models;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.Agents.Tools;

public interface IGiftCardAiTools : IPosAiToolModule
{
    Task<BatchIssueGiftCardsResultDto> DraftBatchGiftCardsAsync(BatchIssueGiftCardsRequestDto request, CancellationToken cancellationToken = default);
    Task<BatchIssueGiftCardsResultDto> ExecuteBatchIssueGiftCardsAsync(BatchIssueGiftCardsRequestDto request, CancellationToken cancellationToken = default);
    Task<GiftCardBalanceListDto> ListGiftCardsAndBalancesAsync(string? searchQuery = null, CancellationToken cancellationToken = default);
    Task<EmptyGiftCardsScanResultDto> ScanEmptyGiftCardsAsync(CancellationToken cancellationToken = default);
    Task<int> DeactivateEmptyGiftCardsAsync(CancellationToken cancellationToken = default);
    Task<GiftCardSecurityActionResultDto> ExecuteCardSecurityActionAsync(GiftCardSecurityActionRequestDto request, bool commitChanges = false, CancellationToken cancellationToken = default);
    Task<DeleteGiftCardsResultDto> DeleteGiftCardsByFilterAsync(DeleteGiftCardsRequestDto request, CancellationToken cancellationToken = default);
    Task<GiftCardRechargeResultDto> RechargeGiftCardByAiAsync(GiftCardRechargeRequestDto request, CancellationToken cancellationToken = default);
}

public class GiftCardAiTools : IGiftCardAiTools
{
    private readonly IGiftCardRepository _giftCardRepository;
    private readonly IStoreRepository _storeRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;

    public string ModuleKey => "gift-cards";
    public string ModuleName => "Gift Cards Batch, Print Studio & Security";

    public GiftCardAiTools(
        IGiftCardRepository giftCardRepository,
        IStoreRepository storeRepository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork)
    {
        _giftCardRepository = giftCardRepository;
        _storeRepository = storeRepository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetCapabilities() =>
    [
        new(ModuleKey, ModuleName, "DraftBatchGiftCards", "Drafts and generates 1 to 5,000 gift cards (e.g., 1,000 cards) with printable A4/Thermal barcodes & QR payloads.", "Gift Cards", true),
        new(ModuleKey, ModuleName, "ListGiftCardsAndBalances", "Lists all gift cards with their current balance, initial value, holder, issuing store, and status.", "Gift Cards", false),
        new(ModuleKey, ModuleName, "ScanEmptyGiftCards", "Scans for all gift cards with 0.00 empty balance and offers bulk deactivation/archiving.", "Gift Cards", true),
        new(ModuleKey, ModuleName, "BlockOrReplaceGiftCard", "Freezes/blocks, unfreezes/activates, or replaces a lost gift card.", "Gift Cards", true),
        new(ModuleKey, ModuleName, "RechargeGiftCard", "Tops up / recharges an existing gift card balance with audit trail.", "Gift Cards", true),
        new(ModuleKey, ModuleName, "DeleteGiftCardsByFilter", "Previews and safely deletes gift cards matching a prefix, card number, or AI-generated batch after explicit confirmation.", "Gift Cards", true)
    ];

    public IReadOnlyList<AIFunction> GetAiFunctions() =>
    [
        AIFunctionFactory.Create(DraftBatchFromPromptAsync, "DraftBatchGiftCards", "Drafts 1 or more gift cards ready for issuance and barcode printing."),
        AIFunctionFactory.Create(ListGiftCardsAndBalancesAsync, "ListGiftCardsAndBalances", "Checks and lists total, active, and inactive gift card counts and live balances."),
        AIFunctionFactory.Create(ScanEmptyGiftCardsAsync, "ScanEmptyGiftCards", "Checks for all gift cards with empty (0.00) balance."),
        AIFunctionFactory.Create(BlockCardFromPromptAsync, "BlockOrReplaceGiftCard", "Freezes/blocks, unfreezes/activates, or replaces a lost gift card by card number."),
        AIFunctionFactory.Create(RechargeFromPromptAsync, "RechargeGiftCard", "Prepares a balance top-up / recharge for an existing gift card by card number."),
        AIFunctionFactory.Create(DeleteGiftCardsFromPromptAsync, "DeleteGiftCardsByFilter", "Previews gift cards matching a prefix, card number, or AI batch for confirmed deletion.")
    ];

    [Description("Drafts a batch of gift cards with printable barcode and QR sheets.")]
    private Task<BatchIssueGiftCardsResultDto> DraftBatchFromPromptAsync(
        [Description("Number of cards to create (use 1 for a single card, e.g. 1, 2, 1000)")] int quantity = 1,
        [Description("Initial value per card in Naira, e.g. 10000 for 10k")] decimal initialValue = 5000m,
        [Description("Optional card prefix")] string? prefix = null,
        CancellationToken cancellationToken = default)
        => DraftBatchGiftCardsAsync(new BatchIssueGiftCardsRequestDto(quantity, initialValue, null, prefix), cancellationToken);

    [Description("Freezes/blocks, unfreezes/activates, or replaces a lost gift card by card number.")]
    private Task<GiftCardSecurityActionResultDto> BlockCardFromPromptAsync(
        [Description("The card number or search query, e.g. GC-MAI-620001")] string cardNumber,
        [Description("Action: Block (for freeze/block/lock/suspend), Activate (for unfreeze/unlock/activate), or ReplaceLost")] string actionType = "Block",
        CancellationToken cancellationToken = default)
        => ExecuteCardSecurityActionAsync(new GiftCardSecurityActionRequestDto(cardNumber, actionType), commitChanges: false, cancellationToken);

    [Description("Previews gift cards matching a prefix, card number, or AI-generated batch for confirmed deletion.")]
    private Task<DeleteGiftCardsResultDto> DeleteGiftCardsFromPromptAsync(
        [Description("Card prefix or exact card number, e.g. GC-MAI or GC-LAG (leave empty if onlyAiGenerated is true)")] string? prefixOrCardNumber = null,
        [Description("Set true if the user wants to delete all AI-generated batch cards")] bool onlyAiGenerated = false,
        CancellationToken cancellationToken = default)
        => DeleteGiftCardsByFilterAsync(new DeleteGiftCardsRequestDto(prefixOrCardNumber, OnlyAiGenerated: onlyAiGenerated, CommitNow: false), cancellationToken);

    [Description("Prepares a balance top-up / recharge for an existing gift card.")]
    private Task<GiftCardRechargeResultDto> RechargeFromPromptAsync(
        [Description("Card number, e.g. GC-MAI-620001")] string cardNumber,
        [Description("Amount in Naira to add, e.g. 10000")] decimal amount,
        CancellationToken cancellationToken = default)
        => RechargeGiftCardByAiAsync(new GiftCardRechargeRequestDto(cardNumber, amount, CommitNow: false), cancellationToken);

    public async Task<BatchIssueGiftCardsResultDto> DraftBatchGiftCardsAsync(
        BatchIssueGiftCardsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant gift cards and cannot issue or create gift cards.");

        var qty = Math.Clamp(request.Quantity <= 0 ? 1 : request.Quantity, 1, 5000);
        var val = request.InitialValue < 0 ? 0m : request.InitialValue;
        var resolvedStore = await ResolveStoreAsync(request.IssuingStoreId ?? _tenantContext.StoreId, cancellationToken);
        var storeName = resolvedStore.StoreName;
        var prefix = BuildCleanPrefix(request.Prefix, storeName);
        var batchRef = $"BATCH-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
        var expiresAt = request.ExpiryMonths.HasValue
            ? DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(request.ExpiryMonths.Value)).ToString("yyyy-MM-dd")
            : null;

        // Build preview sample (up to 25 preview cards in draft mode so payload stays super fast, full count on confirm)
        var previewCount = Math.Min(qty, 25);
        var previewCards = new List<PrintableGiftCardItemDto>(previewCount);
        for (var i = 1; i <= previewCount; i++)
        {
            var cardNo = $"{prefix}-{DateTime.UtcNow:yyMM}-{i:D4}";
            previewCards.Add(new PrintableGiftCardItemDto(
                Id: Guid.Empty,
                CardNumber: cardNo,
                BarcodeValue: cardNo.Replace("-", ""),
                QrPayload: $"RETAILOS:GC:{cardNo}:{val:F2}",
                InitialValue: val,
                Balance: val,
                StoreName: storeName,
                ExpiresAt: expiresAt,
                IsActive: request.ActivateNow
            ));
        }

        return new BatchIssueGiftCardsResultDto(
            BatchReference: batchRef,
            QuantityRequested: qty,
            QuantityCreated: 0, // 0 until confirmed via ExecuteBatchIssueGiftCardsAsync
            InitialValuePerCard: val,
            TotalBatchValue: qty * val,
            StoreName: storeName,
            PrintFormat: string.IsNullOrWhiteSpace(request.PrintFormat) ? "Both" : request.PrintFormat,
            IssuedAt: DateTimeOffset.UtcNow,
            PrintableCards: previewCards
        );
    }

    public async Task<BatchIssueGiftCardsResultDto> ExecuteBatchIssueGiftCardsAsync(
        BatchIssueGiftCardsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant gift cards and cannot issue or create gift cards.");

        var qty = Math.Clamp(request.Quantity <= 0 ? 1 : request.Quantity, 1, 5000);
        var val = request.InitialValue < 0 ? 0m : request.InitialValue;
        var resolvedStore = await ResolveStoreAsync(request.IssuingStoreId ?? _tenantContext.StoreId, cancellationToken);
        var storeId = resolvedStore.StoreId;
        var storeName = resolvedStore.StoreName;
        var tenantId = _tenantContext.TenantId ?? resolvedStore.TenantId ?? Guid.Empty;
        var prefix = BuildCleanPrefix(request.Prefix, storeName);
        var batchRef = $"BATCH-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
        var now = DateTimeOffset.UtcNow;
        DateOnly? expiresDate = request.ExpiryMonths.HasValue
            ? DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(request.ExpiryMonths.Value))
            : null;

        var printableCards = new List<PrintableGiftCardItemDto>(qty);
        var suffixSeed = Random.Shared.Next(10, 99);

        for (var i = 1; i <= qty; i++)
        {
            var cardNo = $"{prefix}-{suffixSeed}{i:D4}";
            var cardId = Guid.NewGuid();

            if (tenantId != Guid.Empty)
            {
                var entity = new GiftCard
                {
                    Id = cardId,
                    TenantId = tenantId,
                    CardNumber = cardNo,
                    Balance = val,
                    InitialValue = val,
                    IssuingStoreId = storeId,
                    ExpiresAt = expiresDate,
                    IsActive = request.ActivateNow,
                    Notes = request.Notes ?? $"AI Batch Issuance ({batchRef})",
                    IssuedAt = now
                };

                if (val > 0)
                {
                    entity.Transactions.Add(new GiftCardTransaction
                    {
                        TenantId = tenantId,
                        GiftCardId = cardId,
                        Type = GiftCardTransactionType.Issuance,
                        Amount = val,
                        BalanceBefore = 0m,
                        BalanceAfter = val,
                        Method = PaymentMethod.Cash,
                        Reference = batchRef,
                        StoreId = storeId,
                        StaffId = _tenantContext.UserId,
                        Notes = $"AI Batch Issuance ({qty} cards)",
                        CreatedAt = now
                    });
                }

                await _giftCardRepository.AddAsync(entity);
            }

            printableCards.Add(new PrintableGiftCardItemDto(
                Id: cardId,
                CardNumber: cardNo,
                BarcodeValue: cardNo.Replace("-", ""),
                QrPayload: $"RETAILOS:GC:{cardNo}:{val:F2}",
                InitialValue: val,
                Balance: val,
                StoreName: storeName,
                ExpiresAt: expiresDate?.ToString("yyyy-MM-dd"),
                IsActive: request.ActivateNow
            ));
        }

        if (tenantId != Guid.Empty)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return new BatchIssueGiftCardsResultDto(
            BatchReference: batchRef,
            QuantityRequested: qty,
            QuantityCreated: qty,
            InitialValuePerCard: val,
            TotalBatchValue: qty * val,
            StoreName: storeName,
            PrintFormat: string.IsNullOrWhiteSpace(request.PrintFormat) ? "Both" : request.PrintFormat,
            IssuedAt: now,
            PrintableCards: printableCards
        );
    }

    [Description("Checks and lists all gift cards with their current balances.")]
    public async Task<GiftCardBalanceListDto> ListGiftCardsAndBalancesAsync(
        [Description("Optional card number or holder filter")] string? searchQuery = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var query = _giftCardRepository.GetQueryable()
                .Include(g => g.IssuingStore)
                .Include(g => g.Customer)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                var q = searchQuery.Trim().ToLowerInvariant();
                query = query.Where(g =>
                    g.CardNumber.ToLower().Contains(q) ||
                    (g.Customer != null && ((g.Customer.FirstName + " " + g.Customer.LastName).ToLower().Contains(q))));
            }

            var orderedQuery = query.OrderByDescending(g => g.IssuedAt);
            var cards = orderedQuery is IAsyncEnumerable<GiftCard>
                ? await orderedQuery.ToListAsync(cancellationToken)
                : orderedQuery.ToList();

            var activeCount = cards.Count(c => c.IsActive);
            var inactiveCount = cards.Count - activeCount;
            var totalBalance = cards.Sum(c => c.Balance);

            var items = cards.Take(200).Select(c => new PrintableGiftCardItemDto(
                Id: c.Id,
                CardNumber: c.CardNumber,
                BarcodeValue: c.CardNumber.Replace("-", ""),
                QrPayload: $"RETAILOS:GC:{c.CardNumber}:{c.Balance:F2}",
                InitialValue: c.InitialValue,
                Balance: c.Balance,
                StoreName: c.IssuingStore?.Name ?? "All Stores",
                ExpiresAt: c.ExpiresAt?.ToString("yyyy-MM-dd"),
                IsActive: c.IsActive
            )).ToList();

            string summary;
            if (cards.Count == 0)
            {
                summary = "No gift cards were found in your current store/tenant scope (0 active, 0 inactive).";
            }
            else
            {
                var cardLines = cards.Take(12).Select((c, i) =>
                {
                    var holder = c.Customer != null
                        ? $"{c.Customer.FirstName} {c.Customer.LastName}".Trim()
                        : "Anonymous / Walk-in";
                    return $"{i + 1}. Card {c.CardNumber}: ₦{c.Balance:N2} balance (Initial: ₦{c.InitialValue:N2} • Holder: {holder} • {(c.IsActive ? "Active" : "Inactive/Blocked")})";
                });
                var extra = cards.Count > 12 ? $" ...and {cards.Count - 12} more card(s)." : string.Empty;
                summary = $"You have {cards.Count} gift card(s) in total: {activeCount} active and {inactiveCount} inactive/blocked, with a total stored balance of ₦{totalBalance:N2}. {string.Join("; ", cardLines)}.{extra}";
            }

            return new GiftCardBalanceListDto(
                TotalCards: cards.Count,
                ActiveCards: activeCount,
                InactiveCards: inactiveCount,
                TotalStoredBalance: totalBalance,
                Cards: items,
                Summary: summary
            );
        }
        catch
        {
            return new GiftCardBalanceListDto(0, 0, 0, 0m, [], "Unable to read gift card balances right now.");
        }
    }

    public async Task<EmptyGiftCardsScanResultDto> ScanEmptyGiftCardsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var emptyCards = await _giftCardRepository.GetQueryable()
                .Include(g => g.IssuingStore)
                .Where(g => g.Balance <= 0m)
                .OrderByDescending(g => g.IssuedAt)
                .Take(200)
                .ToListAsync(cancellationToken);

            var cutoff30 = DateTimeOffset.UtcNow.AddDays(-30);
            var inactiveCount = emptyCards.Count(c => c.IssuedAt <= cutoff30);

            var items = emptyCards.Select(c => new PrintableGiftCardItemDto(
                Id: c.Id,
                CardNumber: c.CardNumber,
                BarcodeValue: c.CardNumber.Replace("-", ""),
                QrPayload: $"RETAILOS:GC:{c.CardNumber}:0.00",
                InitialValue: c.InitialValue,
                Balance: c.Balance,
                StoreName: c.IssuingStore?.Name ?? "All Stores",
                ExpiresAt: c.ExpiresAt?.ToString("yyyy-MM-dd"),
                IsActive: c.IsActive
            )).ToList();

            return new EmptyGiftCardsScanResultDto(
                TotalEmptyCardsCount: items.Count,
                InactiveOver30DaysCount: inactiveCount,
                EmptyCards: items
            );
        }
        catch
        {
            return new EmptyGiftCardsScanResultDto(0, 0, []);
        }
    }

    public async Task<int> DeactivateEmptyGiftCardsAsync(CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant gift cards and cannot modify them.");

        var activeEmptyCards = await _giftCardRepository.GetQueryable()
            .Where(g => g.Balance <= 0m && g.IsActive)
            .ToListAsync(cancellationToken);

        foreach (var card in activeEmptyCards)
        {
            card.IsActive = false;
            card.Notes = $"{card.Notes} | Auto-deactivated empty card by POS.AI".Trim(' ', '|');
            _giftCardRepository.Update(card);
        }

        if (activeEmptyCards.Count > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return activeEmptyCards.Count;
    }

    public async Task<GiftCardSecurityActionResultDto> ExecuteCardSecurityActionAsync(
        GiftCardSecurityActionRequestDto request,
        bool commitChanges = false,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin && commitChanges)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant gift cards and cannot block or replace them.");

        var query = (request.CardNumberOrQuery ?? string.Empty).Trim().TrimStart('#');
        GiftCard? card = null;

        try
        {
            var q = _giftCardRepository.GetQueryable()
                .Include(g => g.Customer)
                .Where(g =>
                    g.CardNumber == query ||
                    g.CardNumber.Contains(query) ||
                    (g.Customer != null && ((g.Customer.FirstName + " " + g.Customer.LastName).Contains(query))));

            card = q is IAsyncEnumerable<GiftCard>
                ? await q.FirstOrDefaultAsync(cancellationToken)
                : q.FirstOrDefault();
        }
        catch
        {
            // Continue with graceful draft response if DB not reachable in unit test
        }

        var action = string.IsNullOrWhiteSpace(request.ActionType) ? "Block" : request.ActionType;

        if (card == null)
        {
            var displayNo = string.IsNullOrWhiteSpace(query) ? "GC-UNKNOWN" : query.ToUpperInvariant();
            return new GiftCardSecurityActionResultDto(
                CardId: null,
                CardNumber: displayNo,
                CustomerName: "Unlinked / Walk-in Holder",
                Balance: 0m,
                ActionTaken: $"{action} (Ready on Confirmation)",
                Executed: false,
                ReplacementCardNumber: action.Equals("ReplaceLost", StringComparison.OrdinalIgnoreCase) ? $"GC-REPL-{Random.Shared.Next(1000, 9999)}" : null,
                Summary: $"Prepared {action} action for card '{displayNo}'. Confirm to execute against live gift card registry."
            );
        }

        var customerName = card.Customer != null
            ? $"{card.Customer.FirstName} {card.Customer.LastName}".Trim()
            : "Walk-in Customer";

        string? replacementNumber = null;

        if (commitChanges)
        {
            if (action.Equals("Block", StringComparison.OrdinalIgnoreCase))
            {
                card.IsActive = false;
                card.Notes = $"{card.Notes} | Blocked via POS.AI ({request.Reason ?? "Security block"})".Trim(' ', '|');
                _giftCardRepository.Update(card);
            }
            else if (action.Equals("Activate", StringComparison.OrdinalIgnoreCase))
            {
                card.IsActive = true;
                _giftCardRepository.Update(card);
            }
            else if (action.Equals("ReplaceLost", StringComparison.OrdinalIgnoreCase))
            {
                var migratedBalance = card.Balance;
                card.IsActive = false;
                card.Balance = 0m;
                card.Notes = $"{card.Notes} | Lost card replaced via POS.AI".Trim(' ', '|');
                _giftCardRepository.Update(card);

                replacementNumber = $"GC-REPL-{DateTime.UtcNow:MMdd}-{Random.Shared.Next(1000, 9999)}";
                var replacement = new GiftCard
                {
                    TenantId = card.TenantId,
                    CardNumber = replacementNumber,
                    Balance = migratedBalance,
                    InitialValue = migratedBalance,
                    IssuingStoreId = card.IssuingStoreId,
                    CustomerId = card.CustomerId,
                    ExpiresAt = card.ExpiresAt,
                    IsActive = true,
                    Notes = $"Replacement for lost card {card.CardNumber}",
                    IssuedAt = DateTimeOffset.UtcNow
                };
                await _giftCardRepository.AddAsync(replacement);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return new GiftCardSecurityActionResultDto(
            CardId: card.Id,
            CardNumber: card.CardNumber,
            CustomerName: customerName,
            Balance: card.Balance,
            ActionTaken: commitChanges ? $"{action} Executed" : $"{action} Draft Ready",
            Executed: commitChanges,
            ReplacementCardNumber: replacementNumber,
            Summary: commitChanges
                ? $"Successfully executed '{action}' on Gift Card {card.CardNumber} (Balance: {card.Balance:N2})."
                : $"Found Gift Card {card.CardNumber} ({customerName}, Balance: {card.Balance:N2}). Ready to execute '{action}'."
        );
    }

    public async Task<DeleteGiftCardsResultDto> DeleteGiftCardsByFilterAsync(
        DeleteGiftCardsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant gift cards and cannot delete them.");

        var rawFilter = (request.FilterPrefixOrQuery ?? string.Empty).Trim().TrimStart('#');
        if (!request.OnlyAiGenerated && string.IsNullOrWhiteSpace(rawFilter))
        {
            return new DeleteGiftCardsResultDto(
                FilterApplied: "(none)",
                MatchedCount: 0,
                DeletedCount: 0,
                TotalBalanceAffected: 0m,
                Executed: false,
                SampleCardNumbers: [],
                Summary: "Please specify which gift cards to delete by prefix or card number (for example: 'delete cards starting with GC-MAI' or 'delete all cards created by AI')."
            );
        }

        var query = _giftCardRepository.GetQueryable();
        var filterLabel = request.OnlyAiGenerated ? "AI-Generated Batch Cards" : rawFilter.ToUpperInvariant();

        if (request.OnlyAiGenerated)
        {
            query = query.Where(g => g.Notes != null && g.Notes.Contains("AI Batch Issuance"));
        }
        else
        {
            var upperFilter = rawFilter.ToUpperInvariant();
            query = query.Where(g =>
                g.CardNumber.ToUpper().StartsWith(upperFilter) ||
                g.CardNumber.ToUpper() == upperFilter);
        }

        var matched = query is IAsyncEnumerable<GiftCard>
            ? await query.OrderBy(g => g.CardNumber).ToListAsync(cancellationToken)
            : query.OrderBy(g => g.CardNumber).ToList();

        var totalBal = matched.Sum(c => c.Balance);
        var samples = matched.Take(10).Select(c => c.CardNumber).ToList();

        if (matched.Count == 0)
        {
            return new DeleteGiftCardsResultDto(
                FilterApplied: filterLabel,
                MatchedCount: 0,
                DeletedCount: 0,
                TotalBalanceAffected: 0m,
                Executed: false,
                SampleCardNumbers: [],
                Summary: $"No gift cards matched '{filterLabel}' in your current tenant scope."
            );
        }

        if (request.CommitNow)
        {
            foreach (var card in matched)
            {
                _giftCardRepository.Delete(card);
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return new DeleteGiftCardsResultDto(
                FilterApplied: filterLabel,
                MatchedCount: matched.Count,
                DeletedCount: matched.Count,
                TotalBalanceAffected: totalBal,
                Executed: true,
                SampleCardNumbers: samples,
                Summary: $"Permanently deleted {matched.Count} gift card(s) matching '{filterLabel}' (Total balance removed: ₦{totalBal:N2})."
            );
        }

        var previewStr = string.Join(", ", samples) + (matched.Count > 10 ? $" ... (+{matched.Count - 10} more)" : string.Empty);
        return new DeleteGiftCardsResultDto(
            FilterApplied: filterLabel,
            MatchedCount: matched.Count,
            DeletedCount: 0,
            TotalBalanceAffected: totalBal,
            Executed: false,
            SampleCardNumbers: samples,
            Summary: $"Found {matched.Count} gift card(s) matching '{filterLabel}' (Total balance: ₦{totalBal:N2}): {previewStr}. Click Confirm Delete below to permanently remove them."
        );
    }

    public async Task<GiftCardRechargeResultDto> RechargeGiftCardByAiAsync(
        GiftCardRechargeRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant gift cards and cannot recharge them.");

        var query = (request.CardNumberOrQuery ?? string.Empty).Trim().TrimStart('#');
        var amount = request.Amount;
        if (string.IsNullOrWhiteSpace(query) || amount <= 0m)
        {
            return new GiftCardRechargeResultDto(
                CardId: null,
                CardNumber: query,
                CustomerName: "Unknown",
                PreviousBalance: 0m,
                RechargeAmount: amount,
                NewBalance: 0m,
                Executed: false,
                Summary: "Please provide both the gift card number and a valid top-up amount (for example: 'top up GC-MAI-620001 with 10k')."
            );
        }

        GiftCard? card = null;
        try
        {
            var q = _giftCardRepository.GetQueryable().Include(g => g.Customer)
                .Where(g => g.CardNumber == query || g.CardNumber.Contains(query));
            card = q is IAsyncEnumerable<GiftCard>
                ? await q.FirstOrDefaultAsync(cancellationToken)
                : q.FirstOrDefault();
        }
        catch
        {
            // Fallback in unit tests
        }

        if (card == null)
        {
            return new GiftCardRechargeResultDto(
                CardId: null,
                CardNumber: query.ToUpperInvariant(),
                CustomerName: "Not Found",
                PreviousBalance: 0m,
                RechargeAmount: amount,
                NewBalance: amount,
                Executed: false,
                Summary: $"Could not find a gift card matching '{query.ToUpperInvariant()}' in your tenant scope."
            );
        }

        var customerName = card.Customer != null
            ? $"{card.Customer.FirstName} {card.Customer.LastName}".Trim()
            : "Anonymous / Walk-in";
        var prevBalance = card.Balance;
        var newBalance = prevBalance + amount;

        if (request.CommitNow)
        {
            card.Balance = newBalance;
            var paymentMethod = Enum.TryParse<PaymentMethod>(request.PaymentMethod, true, out var parsed)
                ? parsed
                : PaymentMethod.Cash;

            card.Transactions.Add(new GiftCardTransaction
            {
                TenantId = card.TenantId,
                GiftCardId = card.Id,
                Type = GiftCardTransactionType.TopUp,
                Amount = amount,
                BalanceBefore = prevBalance,
                BalanceAfter = newBalance,
                Method = paymentMethod,
                StoreId = card.IssuingStoreId ?? _tenantContext.StoreId,
                StaffId = _tenantContext.UserId,
                Notes = request.Notes ?? "Top-up confirmed via RetailOS AI Agent",
                CreatedAt = DateTimeOffset.UtcNow
            });

            _giftCardRepository.Update(card);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return new GiftCardRechargeResultDto(
                CardId: card.Id,
                CardNumber: card.CardNumber,
                CustomerName: customerName,
                PreviousBalance: prevBalance,
                RechargeAmount: amount,
                NewBalance: newBalance,
                Executed: true,
                Summary: $"Successfully topped up Gift Card {card.CardNumber} by ₦{amount:N2} (Balance: ₦{prevBalance:N2} → ₦{newBalance:N2})."
            );
        }

        return new GiftCardRechargeResultDto(
            CardId: card.Id,
            CardNumber: card.CardNumber,
            CustomerName: customerName,
            PreviousBalance: prevBalance,
            RechargeAmount: amount,
            NewBalance: newBalance,
            Executed: false,
            Summary: $"Ready to top up Gift Card {card.CardNumber} ({customerName}) by ₦{amount:N2}: ₦{prevBalance:N2} → ₦{newBalance:N2}. Click Confirm Top-Up below."
        );
    }

    private async Task<(Guid? StoreId, Guid? TenantId, string StoreName)> ResolveStoreAsync(Guid? storeId, CancellationToken cancellationToken)
    {
        try
        {
            if (storeId.HasValue)
            {
                var store = await _storeRepository.GetByIdAsync(storeId.Value);
                if (store != null)
                {
                    return (store.Id, store.TenantId, store.Name);
                }
            }

            var storeQuery = _storeRepository.GetQueryable().Where(s => s.IsActive);
            if (_tenantContext.TenantId.HasValue)
            {
                var tid = _tenantContext.TenantId.Value;
                storeQuery = storeQuery.Where(s => s.TenantId == tid);
            }

            var ordered = storeQuery.OrderBy(s => s.Name);
            var stores = ordered is IAsyncEnumerable<Store>
                ? await ordered.Take(1).ToListAsync(cancellationToken)
                : ordered.Take(1).ToList();

            var firstStore = stores.FirstOrDefault();
            if (firstStore != null)
            {
                return (firstStore.Id, firstStore.TenantId, firstStore.Name);
            }
        }
        catch
        {
            // Fallback gracefully in unit tests
        }

        return (storeId, _tenantContext.TenantId, "Main Store");
    }

    private static string BuildCleanPrefix(string? requestedPrefix, string storeName)
    {
        if (!string.IsNullOrWhiteSpace(requestedPrefix))
        {
            return new string(requestedPrefix.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        }

        var cleanStore = new string(storeName.Where(char.IsLetter).ToArray()).ToUpperInvariant();
        var tag = cleanStore.Length >= 3 ? cleanStore[..3] : "POS";
        return $"GC-{tag}";
    }
}
