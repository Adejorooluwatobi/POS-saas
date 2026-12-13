using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using POS.AI.Models;
using POS.Application.Commands.Terminal.Create;
using POS.Application.Commands.Terminal.Disconnect;
using POS.Application.Commands.Terminal.ReconnectPin;
using POS.Application.DTOs;
using POS.Application.Queries.Analytics;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.Agents.Tools;

public interface IOperationsAndIntelligenceAiTools : IPosAiToolModule
{
    Task<AiTerminalListReportDto> ListTerminalsAsync(string? storeQuery = null, CancellationToken cancellationToken = default);
    Task<AiCreateTerminalResultDto> InteractiveCreateTerminalAsync(AiCreateTerminalRequestDto request, CancellationToken cancellationToken = default);
    Task<AiTerminalActionResultDto> ManageTerminalActionAsync(AiTerminalActionRequestDto request, CancellationToken cancellationToken = default);

    // Strictly Read-Only Financial & Governance Tools
    Task<AiTransactionReadOnlyReportDto> SearchTransactionsReadOnlyAsync(string? searchQuery = null, int limit = 20, CancellationToken cancellationToken = default);
    Task<AiTillSessionReadOnlyReportDto> ListTillSessionsReadOnlyAsync(int limit = 20, CancellationToken cancellationToken = default);
    Task<AiExecutiveAnalyticsReportDto> GetExecutiveAnalyticsAsync(string reportType = "All", int lookbackDays = 30, Guid? storeId = null, CancellationToken cancellationToken = default);
    Task<AiAuditLogReadOnlyReportDto> SearchAuditLogsReadOnlyAsync(string? searchQuery = null, int limit = 25, CancellationToken cancellationToken = default);
}

public class OperationsAndIntelligenceAiTools : IOperationsAndIntelligenceAiTools
{
    private readonly IMediator _mediator;
    private readonly ITerminalRepository _terminalRepository;
    private readonly IStoreRepository _storeRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly ITillSessionRepository _tillSessionRepository;
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly ITenantContext _tenantContext;

    public string ModuleKey => "operations-intelligence";
    public string ModuleName => "Terminals, Read-Only Financial Oversight, Executive Analytics & Audit Logs";

    public OperationsAndIntelligenceAiTools(
        IMediator mediator,
        ITerminalRepository terminalRepository,
        IStoreRepository storeRepository,
        ITransactionRepository transactionRepository,
        ITillSessionRepository tillSessionRepository,
        IAuditLogRepository auditLogRepository,
        ITenantContext tenantContext)
    {
        _mediator = mediator;
        _terminalRepository = terminalRepository;
        _storeRepository = storeRepository;
        _transactionRepository = transactionRepository;
        _tillSessionRepository = tillSessionRepository;
        _auditLogRepository = auditLogRepository;
        _tenantContext = tenantContext;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetCapabilities() =>
    [
        new(ModuleKey, ModuleName, "ListTerminals", "Lists POS terminals, pairing codes, online/offline statuses, and stores.", "Terminals", false),
        new(ModuleKey, ModuleName, "InteractiveCreateTerminal", "Registers a new POS terminal under a store and returns its pairing code.", "Terminals", true),
        new(ModuleKey, ModuleName, "ManageTerminalAction", "Generates a fresh reconnect PIN or disconnects a terminal after confirmation.", "Terminals", true),
        new(ModuleKey, ModuleName, "SearchTransactionsReadOnly", "Read-only search of sales receipts, amounts, cashiers, and customers (no write/delete for financial safety).", "Transactions (Read-Only)", false),
        new(ModuleKey, ModuleName, "ListTillSessionsReadOnly", "Read-only inspection of open/closed cashier shifts and cash drawer variances.", "Till Sessions (Read-Only)", false),
        new(ModuleKey, ModuleName, "GetExecutiveAnalytics", "Runs top-selling products, busiest shopping hours, and profit margin reports.", "Analytics", false),
        new(ModuleKey, ModuleName, "SearchAuditLogsReadOnly", "Read-only inspection of the security audit trail (who changed what and when).", "Audit Logs", false)
    ];

    public IReadOnlyList<AIFunction> GetAiFunctions() =>
    [
        AIFunctionFactory.Create(ListTerminalsAsync, "ListTerminals", "Lists POS terminals, status, store assignment, and pairing codes."),
        AIFunctionFactory.Create(CreateTerminalToolAsync, "InteractiveCreateTerminal", "Registers a new POS terminal under a store branch."),
        AIFunctionFactory.Create(ManageTerminalToolAsync, "ManageTerminalAction", "Prepares confirmation to generate a ReconnectPin or Disconnect a POS terminal."),
        AIFunctionFactory.Create(SearchTransactionsReadOnlyAsync, "SearchTransactionsReadOnly", "READ-ONLY: Searches recent sales transactions and receipts by receipt number, cashier, store, or customer."),
        AIFunctionFactory.Create(ListTillSessionsReadOnlyAsync, "ListTillSessionsReadOnly", "READ-ONLY: Lists open and closed cashier till sessions, opening floats, and variances."),
        AIFunctionFactory.Create(GetExecutiveAnalyticsFromPromptAsync, "GetExecutiveAnalytics", "Gets top-selling products, busiest hours, and profit margin analytics reports."),
        AIFunctionFactory.Create(SearchAuditLogsReadOnlyAsync, "SearchAuditLogsReadOnly", "READ-ONLY: Searches audit logs by entity type (Product, GiftCard, Staff, etc.), action, or actor.")
    ];

    // ── Tool Wrappers ─────────────────────────────────────────────────────

    [Description("Registers a new POS terminal under a store.")]
    private Task<AiCreateTerminalResultDto> CreateTerminalToolAsync(
        [Description("Terminal label, e.g. Front Counter Lane 1")] string? label = null,
        [Description("Optional store branch name")] string? storeName = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateTerminalAsync(new AiCreateTerminalRequestDto(label, storeName, CommitNow: false), cancellationToken);

    [Description("Gets top-selling products, busiest hours, and profit margin analytics reports.")]
    private Task<AiExecutiveAnalyticsReportDto> GetExecutiveAnalyticsFromPromptAsync(
        [Description("Report type: All, TopProducts, BusiestHours, or ProfitMargin")] string reportType = "All",
        [Description("Lookback days (default 30)")] int lookbackDays = 30,
        CancellationToken cancellationToken = default)
        => GetExecutiveAnalyticsAsync(reportType, lookbackDays, null, cancellationToken);

    [Description("Prepares confirmation to generate a ReconnectPin or Disconnect a POS terminal.")]
    private Task<AiTerminalActionResultDto> ManageTerminalToolAsync(
        [Description("Terminal code or label")] string terminalQuery,
        [Description("Action: ReconnectPin or Disconnect")] string action = "ReconnectPin",
        CancellationToken cancellationToken = default)
        => ManageTerminalActionAsync(new AiTerminalActionRequestDto(terminalQuery, action, CommitNow: false), cancellationToken);

    // ═════════════════════════════════════════════════════════════════════
    // 1. TERMINALS
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiTerminalListReportDto> ListTerminalsAsync(string? storeQuery = null, CancellationToken cancellationToken = default)
    {
        var query = _terminalRepository.GetQueryable().Include(t => t.Store).AsQueryable();
        if (!string.IsNullOrWhiteSpace(storeQuery))
        {
            var q = storeQuery.Trim().ToLowerInvariant();
            query = query.Where(t => t.Store.Name.ToLower().Contains(q) || t.TerminalCode.ToLower().Contains(q));
        }

        var list = await SafeToListAsync(query.OrderBy(t => t.TerminalCode).Take(40), cancellationToken);
        var items = list.Select(t => new AiTerminalItemDto(
            t.Id, t.TerminalCode, t.Label ?? t.TerminalCode, t.Store?.Name ?? "Store",
            t.Status.ToString(), t.PairingCode, t.LastPingAt)).ToList();

        var online = items.Count(x => x.Status.Equals("Online", StringComparison.OrdinalIgnoreCase));
        var summary = items.Count == 0
            ? "No POS terminals registered yet."
            : $"Found {items.Count} POS terminal(s) ({online} online): {string.Join("; ", items.Take(8).Select(t => $"{t.Label} [{t.TerminalCode}] ({t.StoreName}, {t.Status})"))}.";

        return new AiTerminalListReportDto(items.Count, online, items, summary);
    }

    public async Task<AiCreateTerminalResultDto> InteractiveCreateTerminalAsync(
        AiCreateTerminalRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only oversight over tenant POS terminals and cannot register terminals.");

        var stores = await SafeToListAsync(_storeRepository.GetQueryable().Where(s => s.IsActive).OrderBy(s => s.Name), cancellationToken);
        var availableStores = stores.Select(s => s.Name).ToList();
        var store = request.StoreId.HasValue
            ? stores.FirstOrDefault(s => s.Id == request.StoreId.Value)
            : (!string.IsNullOrWhiteSpace(request.StoreName)
                ? stores.FirstOrDefault(s => s.Name.Contains(request.StoreName.Trim(), StringComparison.OrdinalIgnoreCase))
                : stores.FirstOrDefault());

        if (store == null)
            return new AiCreateTerminalResultDto(false, false, null, null, request.Label, null, null, "No active store branch found to assign this terminal to. Create a store branch first.", availableStores);

        var label = request.Label?.Trim();
        if (string.IsNullOrWhiteSpace(label))
        {
            return new AiCreateTerminalResultDto(false, false, null, null, null, store.Name, null, $"Please enter a Terminal Label (e.g. 'Front Counter Lane 1') for **{store.Name}** in the form below.", availableStores);
        }

        if (!request.CommitNow)
        {
            return new AiCreateTerminalResultDto(true, false, null, null, label, store.Name, null, $"Ready to register POS terminal **{label}** at **{store.Name}**. Click Confirm & Register Terminal below.", availableStores);
        }

        var created = await _mediator.Send(new CreateTerminalCommand(store.Id, new CreateTerminalDto
        {
            Label = label,
            IpAddress = request.IpAddress
        }), cancellationToken);

        return new AiCreateTerminalResultDto(
            true, true, created.Id, created.TerminalCode, created.Label ?? label, store.Name, created.PairingCode,
            $"Registered terminal **{created.Label ?? label}** (`{created.TerminalCode}`) at **{store.Name}**. Pairing Code: **`{created.PairingCode}`**.", availableStores);
    }

    public async Task<AiTerminalActionResultDto> ManageTerminalActionAsync(
        AiTerminalActionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only oversight over tenant POS terminals.");

        var q = (request.TerminalQuery ?? string.Empty).Trim().ToLowerInvariant();
        var terminals = await SafeToListAsync(_terminalRepository.GetQueryable(), cancellationToken);
        var match = terminals.FirstOrDefault(t =>
            t.TerminalCode.ToLowerInvariant().Equals(q) ||
            (t.Label != null && t.Label.ToLowerInvariant().Contains(q)));

        if (match == null)
            return new AiTerminalActionResultDto(null, request.TerminalQuery, request.Action, null, false, $"No terminal matched '{request.TerminalQuery}'.");

        var isDisconnect = request.Action.Contains("disconnect", StringComparison.OrdinalIgnoreCase);
        var action = isDisconnect ? "Disconnect" : "ReconnectPin";
        var label = match.Label ?? match.TerminalCode;

        if (!request.CommitNow)
        {
            var desc = isDisconnect
                ? $"Ready to disconnect terminal **{label}** (`{match.TerminalCode}`) and revoke its active device token."
                : $"Ready to generate a fresh 6-digit Reconnect PIN for terminal **{label}** (`{match.TerminalCode}`).";
            return new AiTerminalActionResultDto(match.Id, label, action, null, false, desc + " Click Confirm below.");
        }

        if (isDisconnect)
        {
            await _mediator.Send(new DisconnectTerminalCommand(match.Id), cancellationToken);
            return new AiTerminalActionResultDto(match.Id, label, action, null, true, $"Disconnected terminal **{label}** (`{match.TerminalCode}`).");
        }

        var res = await _mediator.Send(new GenerateTerminalReconnectPinCommand(match.Id), cancellationToken);
        var pinStr = res?.GetType().GetProperty("PairingCode")?.GetValue(res)?.ToString()
                     ?? res?.GetType().GetProperty("ReconnectPin")?.GetValue(res)?.ToString()
                     ?? res?.ToString();
        return new AiTerminalActionResultDto(match.Id, label, action, pinStr, true, $"Generated fresh Reconnect PIN for terminal **{label}** (`{match.TerminalCode}`): **`{pinStr}`**.");
    }

    // ═════════════════════════════════════════════════════════════════════
    // 2. READ-ONLY TRANSACTIONS, TILL SESSIONS, ANALYTICS & AUDIT LOGS
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiTransactionReadOnlyReportDto> SearchTransactionsReadOnlyAsync(
        string? searchQuery = null,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit <= 0 ? 20 : limit, 1, 50);
        var query = _transactionRepository.GetQueryable()
            .Include(t => t.Store)
            .Include(t => t.Cashier)
            .Include(t => t.Customer)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var q = searchQuery.Trim().ToLowerInvariant();
            query = query.Where(t =>
                t.ReceiptNumber.ToLower().Contains(q) ||
                t.Store.Name.ToLower().Contains(q) ||
                t.Cashier.FirstName.ToLower().Contains(q) ||
                t.Cashier.LastName.ToLower().Contains(q) ||
                (t.Customer != null && ((t.Customer.FirstName ?? "").ToLower().Contains(q) || (t.Customer.LastName ?? "").ToLower().Contains(q))));
        }

        var list = await SafeToListAsync(query.OrderByDescending(t => t.CreatedAt).Take(take), cancellationToken);
        var items = list.Select(t => new AiTransactionSummaryItemDto(
            t.Id, t.ReceiptNumber, t.Store?.Name ?? "Store", t.Cashier?.FullName ?? "Cashier",
            t.Customer != null ? $"{t.Customer.FirstName} {t.Customer.LastName}".Trim() : "Walk-in",
            t.Status.ToString(), t.GrandTotal, t.CreatedAt)).ToList();

        var totalVol = items.Sum(x => x.GrandTotal);
        var summary = items.Count == 0
            ? "No transactions matched in your current scope."
            : $"Found {items.Count} transaction(s) totaling **₦{totalVol:N2}** (Read-Only Financial View).";

        return new AiTransactionReadOnlyReportDto(items.Count, totalVol, items, summary);
    }

    public async Task<AiTillSessionReadOnlyReportDto> ListTillSessionsReadOnlyAsync(
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(_tenantContext.SystemRole, "Cashier", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Till Session cash drawer & variance reports are restricted to Supervisors, Store Managers, and Admins.");
        var take = Math.Clamp(limit <= 0 ? 20 : limit, 1, 50);
        var list = await SafeToListAsync(
            _tillSessionRepository.GetQueryable()
                .Include(s => s.Terminal)
                .Include(s => s.Staff)
                .OrderByDescending(s => s.OpenedAt)
                .Take(take),
            cancellationToken);

        var items = list.Select(s => new AiTillSessionItemDto(
            s.Id, s.Terminal?.Label ?? s.Terminal?.TerminalCode ?? "Terminal", s.Staff?.FullName ?? "Cashier",
            s.Status.ToString(), s.OpeningFloat, s.ClosingCash, s.Variance, s.OpenedAt, s.ClosedAt)).ToList();

        var openCount = items.Count(x => x.Status.Equals("Open", StringComparison.OrdinalIgnoreCase));
        var summary = items.Count == 0
            ? "No till sessions recorded yet."
            : $"Found {items.Count} till session(s) ({openCount} currently open) — Read-Only Financial Oversight.";

        return new AiTillSessionReadOnlyReportDto(items.Count, openCount, items, summary);
    }

    public async Task<AiExecutiveAnalyticsReportDto> GetExecutiveAnalyticsAsync(
        string reportType = "All",
        int lookbackDays = 30,
        Guid? storeId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(_tenantContext.SystemRole, "Cashier", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Executive profit margin & revenue analytics are restricted to Supervisors, Store Managers, and Admins.");
        var days = Math.Clamp(lookbackDays <= 0 ? 30 : lookbackDays, 1, 365);
        var end = DateTimeOffset.UtcNow;
        var start = end.AddDays(-days);
        var effectiveStore = storeId ?? _tenantContext.StoreId;
        var mode = (reportType ?? "All").Trim();

        object? topProducts = null;
        object? busiestHours = null;
        object? profitMargin = null;
        var highlights = new List<string>();

        try
        {
            if (mode.Equals("All", StringComparison.OrdinalIgnoreCase) || mode.Contains("Top", StringComparison.OrdinalIgnoreCase) || mode.Contains("Product", StringComparison.OrdinalIgnoreCase))
            {
                topProducts = await _mediator.Send(new GetTopSellingProductsQuery { StoreId = effectiveStore, StartDate = start, EndDate = end, Limit = 10 }, cancellationToken);
                highlights.Add($"Loaded Top Selling Products report (last {days} days).");
            }
            if (mode.Equals("All", StringComparison.OrdinalIgnoreCase) || mode.Contains("Busy", StringComparison.OrdinalIgnoreCase) || mode.Contains("Hour", StringComparison.OrdinalIgnoreCase))
            {
                busiestHours = await _mediator.Send(new GetBusiestHoursQuery { StoreId = effectiveStore, StartDate = start, EndDate = end }, cancellationToken);
                highlights.Add($"Loaded Busiest Hours traffic breakdown (last {days} days).");
            }
            if (mode.Equals("All", StringComparison.OrdinalIgnoreCase) || mode.Contains("Profit", StringComparison.OrdinalIgnoreCase) || mode.Contains("Margin", StringComparison.OrdinalIgnoreCase))
            {
                profitMargin = await _mediator.Send(new GetProfitMarginReportQuery { StoreId = effectiveStore, StartDate = start, EndDate = end }, cancellationToken);
                highlights.Add($"Loaded Profit Margin report (last {days} days).");
            }
        }
        catch (Exception ex)
        {
            highlights.Add($"Analytics note: {ex.Message}");
        }

        var summary = highlights.Count > 0
            ? string.Join(" ", highlights)
            : $"Generated executive analytics report ({mode}) over the last {days} days.";

        return new AiExecutiveAnalyticsReportDto(mode, days, highlights, topProducts, busiestHours, profitMargin, summary);
    }

    public async Task<AiAuditLogReadOnlyReportDto> SearchAuditLogsReadOnlyAsync(
        string? searchQuery = null,
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(_tenantContext.SystemRole, "Cashier", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Security Audit Trail inspection is restricted to Supervisors, Store Managers, and Admins.");
        var take = Math.Clamp(limit <= 0 ? 25 : limit, 1, 50);
        var query = _auditLogRepository.GetQueryable().Include(a => a.User).AsQueryable();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var q = searchQuery.Trim().ToLowerInvariant();
            query = query.Where(a =>
                a.EntityType.ToLower().Contains(q) ||
                a.EntityId.ToLower().Contains(q) ||
                (a.RequestPath != null && a.RequestPath.ToLower().Contains(q)) ||
                (a.User != null && (a.User.FirstName.ToLower().Contains(q) || a.User.LastName.ToLower().Contains(q) || a.User.Email.ToLower().Contains(q))));
        }

        var list = await SafeToListAsync(query.OrderByDescending(a => a.CreatedAt).Take(take), cancellationToken);
        var items = list.Select(a => new AiAuditLogItemDto(
            a.Id, a.Action.ToString(), a.EntityType, a.EntityId,
            a.User?.FullName ?? "System", a.RequestPath, a.CreatedAt)).ToList();

        var summary = items.Count == 0
            ? "No audit log entries matched that filter."
            : $"Found {items.Count} audit trail entry(ies): {string.Join("; ", items.Take(6).Select(a => $"{a.Action} {a.EntityType} by {a.ActorName} at {a.CreatedAt:MMM dd HH:mm}"))}.";

        return new AiAuditLogReadOnlyReportDto(items.Count, items, summary);
    }

    private static async Task<List<T>> SafeToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
        => query is IAsyncEnumerable<T> ? await query.ToListAsync(cancellationToken) : query.ToList();
}
