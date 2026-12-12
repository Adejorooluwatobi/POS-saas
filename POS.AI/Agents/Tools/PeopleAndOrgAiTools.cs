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
using POS.Application.Commands.Customer.Create;
using POS.Application.Commands.Role.Create;
using POS.Application.Commands.Staff.Create;
using POS.Application.Commands.Staff.Delete;
using POS.Application.Commands.Staff.GeneratePassword;
using POS.Application.Commands.Staff.Restore;
using POS.Application.Commands.Store.Create;
using POS.Application.Commands.Tenant.Create;
using POS.Application.Commands.Tenant.Delete;
using POS.Application.Commands.Tenant.Restore;
using POS.Application.Commands.Tenant.SetStatus;
using POS.Application.Commands.TenantSubscription.Update;
using POS.Application.DTOs;
using POS.Application.Queries.TenantSubscription.GetByTenant;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.Agents.Tools;

public interface IPeopleAndOrgAiTools : IPosAiToolModule
{
    Task<AiCustomerListReportDto> ListCustomersAsync(string? searchQuery = null, CancellationToken cancellationToken = default);
    Task<AiCreateCustomerResultDto> InteractiveCreateCustomerAsync(AiCreateCustomerRequestDto request, CancellationToken cancellationToken = default);
    Task<AiSoftDeactivateResultDto> SoftDeactivateCustomerAsync(string customerQuery, bool commitNow = false, CancellationToken cancellationToken = default);
    Task<AiCustomerTransactionsReportDto> GetCustomerTransactionsAsync(string customerQuery, CancellationToken cancellationToken = default);

    Task<AiStaffListReportDto> ListStaffMembersAsync(string? searchQuery = null, CancellationToken cancellationToken = default);
    Task<AiCreateStaffResultDto> InteractiveCreateStaffAsync(AiCreateStaffRequestDto request, CancellationToken cancellationToken = default);
    Task<AiStaffLifecycleResultDto> ExecuteStaffLifecycleAsync(AiStaffLifecycleRequestDto request, CancellationToken cancellationToken = default);

    Task<AiRoleListReportDto> ListRolesAsync(CancellationToken cancellationToken = default);
    Task<AiCreateRoleResultDto> InteractiveCreateRoleAsync(AiCreateRoleRequestDto request, CancellationToken cancellationToken = default);

    Task<AiCreateStoreResultDto> InteractiveCreateStoreAsync(AiCreateStoreRequestDto request, CancellationToken cancellationToken = default);
    Task<AiSoftDeactivateResultDto> SoftDeactivateStoreAsync(string storeQuery, bool commitNow = false, CancellationToken cancellationToken = default);

    Task<AiCreateTenantResultDto> InteractiveCreateTenantAsync(AiCreateTenantRequestDto request, CancellationToken cancellationToken = default);
    Task<AiTenantLifecycleResultDto> ExecuteTenantLifecycleAsync(AiTenantLifecycleRequestDto request, CancellationToken cancellationToken = default);
    Task<AiManageSubscriptionResultDto> ManageTenantSubscriptionAsync(AiManageSubscriptionRequestDto request, CancellationToken cancellationToken = default);
}

public class PeopleAndOrgAiTools : IPeopleAndOrgAiTools
{
    private readonly IMediator _mediator;
    private readonly ICustomerRepository _customerRepository;
    private readonly IStaffRepository _staffRepository;
    private readonly IRoleRepository _roleRepository;
    private readonly IStoreRepository _storeRepository;
    private readonly ITenantRepository _tenantRepository;
    private readonly ITenantSubscriptionRepository _subscriptionRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;

    public string ModuleKey => "people-org";
    public string ModuleName => "Customers, Staff, Roles, Stores, Tenants & Subscriptions";

    public PeopleAndOrgAiTools(
        IMediator mediator,
        ICustomerRepository customerRepository,
        IStaffRepository staffRepository,
        IRoleRepository roleRepository,
        IStoreRepository storeRepository,
        ITenantRepository tenantRepository,
        ITenantSubscriptionRepository subscriptionRepository,
        ITransactionRepository transactionRepository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork)
    {
        _mediator = mediator;
        _customerRepository = customerRepository;
        _staffRepository = staffRepository;
        _roleRepository = roleRepository;
        _storeRepository = storeRepository;
        _tenantRepository = tenantRepository;
        _subscriptionRepository = subscriptionRepository;
        _transactionRepository = transactionRepository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetCapabilities() =>
    [
        new(ModuleKey, ModuleName, "ListCustomers", "Searches and lists registered customers, loyalty card numbers, tiers, and points.", "Customers", false),
        new(ModuleKey, ModuleName, "InteractiveCreateCustomer", "Slot-filling customer creation with automatic loyalty card number generation.", "Customers", true),
        new(ModuleKey, ModuleName, "SoftDeactivateCustomer", "Soft-deactivates a customer profile after explicit confirmation.", "Customers", true),
        new(ModuleKey, ModuleName, "GetCustomerTransactions", "Reads a customer's recent purchase transactions.", "Customers", false),
        new(ModuleKey, ModuleName, "ListStaffMembers", "Lists active staff members, roles, employee numbers, and assigned stores.", "Staff", false),
        new(ModuleKey, ModuleName, "InteractiveCreateStaff", "Slot-filling staff creation with role/store resolution and auto-generated temporary login password & 4-digit POS PIN.", "Staff", true),
        new(ModuleKey, ModuleName, "ExecuteStaffLifecycle", "Soft-deletes (to Staff Bin), restores, or resets temporary password/PIN for a staff member with confirmation.", "Staff", true),
        new(ModuleKey, ModuleName, "ListRoles", "Lists available custom & system staff roles.", "Roles", false),
        new(ModuleKey, ModuleName, "InteractiveCreateRole", "Creates a custom staff role mapped to a system permission tier.", "Roles", true),
        new(ModuleKey, ModuleName, "InteractiveCreateStore", "Creates a new store branch within subscription limits.", "Stores", true),
        new(ModuleKey, ModuleName, "SoftDeactivateStore", "Soft-deactivates a store branch after confirmation.", "Stores", true),
        new(ModuleKey, ModuleName, "InteractiveCreateTenant", "SuperAdmin-only tool to onboard a new Tenant/Company with subscription and owner admin credentials.", "Tenants (SuperAdmin)", true),
        new(ModuleKey, ModuleName, "ExecuteTenantLifecycle", "SuperAdmin-only tool to suspend, activate, soft-delete, or restore a tenant with confirmation.", "Tenants (SuperAdmin)", true),
        new(ModuleKey, ModuleName, "ManageTenantSubscription", "SuperAdmin-only tool to inspect or update a tenant's subscription plan, status, and quotas.", "Subscriptions (SuperAdmin)", true)
    ];

    public IReadOnlyList<AIFunction> GetAiFunctions() =>
    [
        AIFunctionFactory.Create(ListCustomersAsync, "ListCustomers", "Searches and lists registered customers with loyalty card numbers, tiers, and points."),
        AIFunctionFactory.Create(CreateCustomerToolAsync, "InteractiveCreateCustomer", "Creates a new customer (asks for FirstName and Phone/Email if missing; auto-generates loyalty card number)."),
        AIFunctionFactory.Create(DeactivateCustomerToolAsync, "SoftDeactivateCustomer", "Prepares a confirmation card to soft-deactivate a customer profile (never permanently purges)."),
        AIFunctionFactory.Create(GetCustomerTransactionsAsync, "GetCustomerTransactions", "Views a customer's read-only purchase history by customer name, phone, or email."),
        AIFunctionFactory.Create(ListStaffMembersAsync, "ListStaffMembers", "Lists staff members, employee numbers, roles, and store assignments."),
        AIFunctionFactory.Create(CreateStaffToolAsync, "InteractiveCreateStaff", "Creates a new staff member (resolves role like Store Manager and available store; asks for missing FirstName, LastName, Email; auto-generates temporary password & POS PIN)."),
        AIFunctionFactory.Create(StaffLifecycleToolAsync, "ExecuteStaffLifecycle", "Prepares a confirmation card to SoftDelete (move to Staff Bin), Restore, or ResetPassword for a staff member."),
        AIFunctionFactory.Create(ListRolesAsync, "ListRoles", "Lists available staff roles."),
        AIFunctionFactory.Create(CreateRoleToolAsync, "InteractiveCreateRole", "Creates a new custom role with a mapped SystemRole (Cashier, Supervisor, StoreManager, Manager)."),
        AIFunctionFactory.Create(CreateStoreToolAsync, "InteractiveCreateStore", "Creates a new store branch (asks for Store Name and City if missing)."),
        AIFunctionFactory.Create(DeactivateStoreToolAsync, "SoftDeactivateStore", "Prepares a confirmation card to soft-deactivate a store branch."),
        AIFunctionFactory.Create(CreateTenantToolAsync, "InteractiveCreateTenant", "SuperAdmin-only: Creates a new tenant/company with subscription plan and owner admin account (asks for missing BusinessName, ContactEmail, AdminFirstName, AdminLastName, AdminEmail)."),
        AIFunctionFactory.Create(TenantLifecycleToolAsync, "ExecuteTenantLifecycle", "SuperAdmin-only: Prepares confirmation to Suspend, Activate, SoftDelete, or Restore a tenant organization."),
        AIFunctionFactory.Create(ManageSubscriptionToolAsync, "ManageTenantSubscription", "SuperAdmin-only: Inspects or prepares a confirmed update to a tenant's subscription plan (Starter, Pro, Enterprise), status, or store/staff/terminal quotas.")
    ];

    // ── AI Tool Wrapper Methods ───────────────────────────────────────────

    [Description("Creates a new customer or asks for missing required fields.")]
    private Task<AiCreateCustomerResultDto> CreateCustomerToolAsync(
        [Description("Customer first name")] string? firstName = null,
        [Description("Customer last name")] string? lastName = null,
        [Description("Customer phone number")] string? phone = null,
        [Description("Customer email address")] string? email = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateCustomerAsync(new AiCreateCustomerRequestDto(firstName, lastName, phone, email, CommitNow: false), cancellationToken);

    [Description("Previews soft-deactivation of a customer.")]
    private Task<AiSoftDeactivateResultDto> DeactivateCustomerToolAsync(
        [Description("Customer name, phone, or email")] string customerQuery,
        CancellationToken cancellationToken = default)
        => SoftDeactivateCustomerAsync(customerQuery, commitNow: false, cancellationToken);

    [Description("Creates a new staff member or asks for missing required details (FirstName, LastName, Email). Auto-generates temporary login password and 4-digit POS PIN.")]
    private Task<AiCreateStaffResultDto> CreateStaffToolAsync(
        [Description("Staff first name")] string? firstName = null,
        [Description("Staff last name")] string? lastName = null,
        [Description("Staff email address")] string? email = null,
        [Description("Role name such as Store Manager, Cashier, Supervisor, Manager, or custom role")] string? roleName = null,
        [Description("Optional store branch name")] string? storeName = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateStaffAsync(new AiCreateStaffRequestDto(firstName, lastName, email, roleName, StoreName: storeName, CommitNow: false), cancellationToken);

    [Description("Prepares confirmation to soft-delete, restore, or reset password for a staff member.")]
    private Task<AiStaffLifecycleResultDto> StaffLifecycleToolAsync(
        [Description("Staff full name, email, or employee number")] string staffQuery,
        [Description("Action: SoftDelete, Restore, or ResetPassword")] string action = "SoftDelete",
        CancellationToken cancellationToken = default)
        => ExecuteStaffLifecycleAsync(new AiStaffLifecycleRequestDto(staffQuery, action, CommitNow: false), cancellationToken);

    [Description("Creates a custom staff role.")]
    private Task<AiCreateRoleResultDto> CreateRoleToolAsync(
        [Description("Role display name")] string? name = null,
        [Description("SystemRole tier: Cashier, Supervisor, StoreManager, or Manager")] string? systemRole = null,
        [Description("Optional description")] string? description = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateRoleAsync(new AiCreateRoleRequestDto(name, systemRole, description, CommitNow: false), cancellationToken);

    [Description("Creates a new store branch or asks for missing Name and City.")]
    private Task<AiCreateStoreResultDto> CreateStoreToolAsync(
        [Description("Store branch name")] string? name = null,
        [Description("City where the store is located")] string? city = null,
        [Description("Optional street address")] string? address = null,
        [Description("Optional store code like STR-02")] string? code = null,
        [Description("Optional phone number")] string? phone = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateStoreAsync(new AiCreateStoreRequestDto(name, code, city, address, phone, CommitNow: false), cancellationToken);

    [Description("Prepares confirmation to soft-deactivate a store branch.")]
    private Task<AiSoftDeactivateResultDto> DeactivateStoreToolAsync(
        [Description("Store name or code")] string storeQuery,
        CancellationToken cancellationToken = default)
        => SoftDeactivateStoreAsync(storeQuery, commitNow: false, cancellationToken);

    [Description("SuperAdmin-only: Creates a new tenant/company or asks for missing details.")]
    private Task<AiCreateTenantResultDto> CreateTenantToolAsync(
        [Description("Company or business name")] string? businessName = null,
        [Description("Company contact email")] string? contactEmail = null,
        [Description("Owner admin first name")] string? adminFirstName = null,
        [Description("Owner admin last name")] string? adminLastName = null,
        [Description("Owner admin login email")] string? adminEmail = null,
        [Description("Plan: Starter, Pro, or Enterprise")] string? plan = "Starter",
        [Description("Duration: 14_DAYS, 30_DAYS, 60_DAYS, 90_DAYS, 1_YEAR")] string? durationType = "30_DAYS",
        CancellationToken cancellationToken = default)
        => InteractiveCreateTenantAsync(new AiCreateTenantRequestDto(
            BusinessName: businessName,
            ContactEmail: contactEmail,
            AdminFirstName: adminFirstName,
            AdminLastName: adminLastName,
            AdminEmail: adminEmail,
            Plan: plan,
            DurationType: durationType,
            CommitNow: false), cancellationToken);

    [Description("SuperAdmin-only: Prepares confirmation to Suspend, Activate, SoftDelete, or Restore a tenant.")]
    private Task<AiTenantLifecycleResultDto> TenantLifecycleToolAsync(
        [Description("Tenant business name or slug")] string tenantQuery,
        [Description("Action: Suspend, Activate, SoftDelete, or Restore")] string action = "Suspend",
        CancellationToken cancellationToken = default)
        => ExecuteTenantLifecycleAsync(new AiTenantLifecycleRequestDto(tenantQuery, action, CommitNow: false), cancellationToken);

    [Description("SuperAdmin-only: Views or prepares an update to a tenant's subscription plan and limits.")]
    private Task<AiManageSubscriptionResultDto> ManageSubscriptionToolAsync(
        [Description("Tenant business name or slug")] string tenantQuery,
        [Description("Optional new plan: Starter, Pro, or Enterprise")] string? plan = null,
        [Description("Optional status: Trial, Active, PastDue, Suspended, Cancelled")] string? status = null,
        [Description("Optional max stores quota")] int? maxStores = null,
        [Description("Optional max staff quota")] int? maxStaff = null,
        [Description("Optional max terminals quota")] int? maxTerminals = null,
        CancellationToken cancellationToken = default)
        => ManageTenantSubscriptionAsync(new AiManageSubscriptionRequestDto(
            TenantQuery: tenantQuery,
            Plan: plan,
            Status: status,
            MaxStores: maxStores,
            MaxStaff: maxStaff,
            MaxTerminals: maxTerminals,
            CommitNow: false), cancellationToken);

    // ═════════════════════════════════════════════════════════════════════
    // 1. CUSTOMERS
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiCustomerListReportDto> ListCustomersAsync(
        string? searchQuery = null,
        CancellationToken cancellationToken = default)
    {
        var query = _customerRepository.GetQueryable();
        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var q = searchQuery.Trim().ToLowerInvariant();
            query = query.Where(c =>
                (c.FirstName != null && c.FirstName.ToLower().Contains(q)) ||
                (c.LastName != null && c.LastName.ToLower().Contains(q)) ||
                (c.Email != null && c.Email.ToLower().Contains(q)) ||
                (c.Phone != null && c.Phone.ToLower().Contains(q)) ||
                (c.LoyaltyCardNo != null && c.LoyaltyCardNo.ToLower().Contains(q)));
        }

        var list = await SafeToListAsync(query.OrderByDescending(c => c.CreatedAt).Take(50), cancellationToken);
        var items = list.Select(c => new AiCustomerItemDto(
            Id: c.Id,
            FullName: $"{c.FirstName} {c.LastName}".Trim(),
            Email: c.Email,
            Phone: c.Phone,
            LoyaltyCardNo: c.LoyaltyCardNo,
            Tier: c.Tier.ToString(),
            PointsBalance: c.PointsBalance,
            IsActive: c.IsActive
        )).ToList();

        var activeCount = items.Count(x => x.IsActive);
        var summary = items.Count == 0
            ? "No customers matched in your current scope."
            : $"Found {items.Count} customer(s) ({activeCount} active): {string.Join("; ", items.Take(8).Select(c => $"{c.FullName} [{c.LoyaltyCardNo ?? "No Card"}] ({c.Tier}, {c.PointsBalance} pts)"))}.";

        return new AiCustomerListReportDto(items.Count, activeCount, items, summary);
    }

    public async Task<AiCreateCustomerResultDto> InteractiveCreateCustomerAsync(
        AiCreateCustomerRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantOperationalWriteAllowed("create customers");

        var first = request.FirstName?.Trim();
        var last = request.LastName?.Trim();
        var phone = request.Phone?.Trim();
        var email = request.Email?.Trim();

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(first)) missing.Add("First Name");
        if (string.IsNullOrWhiteSpace(phone) && string.IsNullOrWhiteSpace(email))
            missing.Add("Phone Number or Email");

        if (missing.Count > 0)
        {
            var promptText =
                "To create a new customer profile, please provide:\n" +
                "1. First Name (and optional Last Name)\n" +
                "2. Phone Number or Email Address\n" +
                "You can reply in chat (e.g., \"Ada Okafor, phone 08031234567, email ada@mail.com\") or fill in the quick form below — I'll automatically generate their Loyalty Card Number.";

            return new AiCreateCustomerResultDto(
                IsComplete: false,
                WasCreated: false,
                MissingFields: missing,
                CustomerId: null,
                FirstName: first,
                LastName: last,
                Phone: phone,
                Email: email,
                LoyaltyCardNo: null,
                PromptQuestionOrSummary: promptText);
        }

        if (!request.CommitNow)
        {
            var previewName = $"{first} {last}".Trim();
            return new AiCreateCustomerResultDto(
                IsComplete: true,
                WasCreated: false,
                MissingFields: [],
                CustomerId: null,
                FirstName: first,
                LastName: last,
                Phone: phone,
                Email: email,
                LoyaltyCardNo: "(Auto-generated on save)",
                PromptQuestionOrSummary: $"Customer profile ready for {previewName} ({phone ?? email}). Click Confirm & Create Customer below to save and generate their Loyalty Card Number.");
        }

        var created = await _mediator.Send(new CreateCustomerCommand(new CreateCustomerDto
        {
            FirstName = first,
            LastName = last,
            Phone = phone,
            Email = email,
            RegisteredStoreId = request.StoreId ?? _tenantContext.StoreId,
            IsSelfRegistered = false
        }), cancellationToken);

        var fullName = $"{created.FirstName} {created.LastName}".Trim();
        return new AiCreateCustomerResultDto(
            IsComplete: true,
            WasCreated: true,
            MissingFields: [],
            CustomerId: created.Id,
            FirstName: created.FirstName,
            LastName: created.LastName,
            Phone: created.Phone,
            Email: created.Email,
            LoyaltyCardNo: created.LoyaltyCardNo,
            PromptQuestionOrSummary: $"Created customer '{fullName}' with Loyalty Card #{created.LoyaltyCardNo} ({created.Phone ?? created.Email}).");
    }

    public async Task<AiSoftDeactivateResultDto> SoftDeactivateCustomerAsync(
        string customerQuery,
        bool commitNow = false,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantOperationalWriteAllowed("deactivate customers");

        var q = (customerQuery ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(q))
        {
            return new AiSoftDeactivateResultDto("Customer", null, "(none)", false, "Please specify the customer name, phone, or email to deactivate.");
        }

        var list = await SafeToListAsync(_customerRepository.GetQueryable(), cancellationToken);
        var match = list.FirstOrDefault(c =>
            ($"{c.FirstName} {c.LastName}".Trim().ToLowerInvariant().Contains(q)) ||
            (c.Email != null && c.Email.ToLowerInvariant().Contains(q)) ||
            (c.Phone != null && c.Phone.ToLowerInvariant().Contains(q)) ||
            (c.LoyaltyCardNo != null && c.LoyaltyCardNo.ToLowerInvariant().Equals(q)));

        if (match == null)
        {
            return new AiSoftDeactivateResultDto("Customer", null, customerQuery, false, $"Could not find a customer matching '{customerQuery}'.");
        }

        var label = $"{match.FirstName} {match.LastName}".Trim();
        if (commitNow)
        {
            match.IsActive = false;
            _customerRepository.Update(match);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return new AiSoftDeactivateResultDto("Customer", match.Id, label, true, $"Soft-deactivated customer '{label}' ({match.LoyaltyCardNo ?? match.Phone ?? match.Email}). All historical transactions remain preserved.");
        }

        return new AiSoftDeactivateResultDto("Customer", match.Id, label, false, $"Ready to soft-deactivate customer '{label}' ({match.LoyaltyCardNo ?? match.Phone ?? match.Email}). Click Confirm Deactivate below.");
    }

    public async Task<AiCustomerTransactionsReportDto> GetCustomerTransactionsAsync(
        string customerQuery,
        CancellationToken cancellationToken = default)
    {
        var q = (customerQuery ?? string.Empty).Trim().ToLowerInvariant();
        var customers = await SafeToListAsync(_customerRepository.GetQueryable(), cancellationToken);
        var match = customers.FirstOrDefault(c =>
            ($"{c.FirstName} {c.LastName}".Trim().ToLowerInvariant().Contains(q)) ||
            (c.Email != null && c.Email.ToLowerInvariant().Contains(q)) ||
            (c.Phone != null && c.Phone.ToLowerInvariant().Contains(q)));

        if (match == null)
        {
            return new AiCustomerTransactionsReportDto(Guid.Empty, customerQuery, 0, 0m, [], $"No customer found matching '{customerQuery}'.");
        }

        var txs = await SafeToListAsync(
            _transactionRepository.GetQueryable()
                .Include(t => t.Store)
                .Include(t => t.Cashier)
                .Where(t => t.CustomerId == match.Id)
                .OrderByDescending(t => t.CreatedAt)
                .Take(20),
            cancellationToken);

        var items = txs.Select(t => new AiTransactionSummaryItemDto(
            t.Id, t.ReceiptNumber, t.Store?.Name ?? "Store", t.Cashier?.FullName ?? "Cashier",
            $"{match.FirstName} {match.LastName}".Trim(), t.Status.ToString(), t.GrandTotal, t.CreatedAt)).ToList();

        var totalSpent = items.Sum(x => x.GrandTotal);
        var custName = $"{match.FirstName} {match.LastName}".Trim();
        return new AiCustomerTransactionsReportDto(
            match.Id,
            custName,
            items.Count,
            totalSpent,
            items,
            $"{custName} has {items.Count} recent transaction(s) totaling ₦{totalSpent:N2} (Points balance: {match.PointsBalance}).");
    }

    // ═════════════════════════════════════════════════════════════════════
    // 2. STAFF & ROLES
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiStaffListReportDto> ListStaffMembersAsync(
        string? searchQuery = null,
        CancellationToken cancellationToken = default)
    {
        var query = _staffRepository.GetQueryable()
            .Include(s => s.Store)
            .Include(s => s.Role)
            .Where(s => !s.IsDeleted);

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var q = searchQuery.Trim().ToLowerInvariant();
            query = query.Where(s =>
                s.FirstName.ToLower().Contains(q) ||
                s.LastName.ToLower().Contains(q) ||
                s.Email.ToLower().Contains(q) ||
                s.EmployeeNo.ToLower().Contains(q));
        }

        var list = await SafeToListAsync(query.OrderBy(s => s.FirstName).Take(50), cancellationToken);
        var items = list.Select(s => new AiStaffItemDto(
            s.Id, s.EmployeeNo, s.FullName, s.Email, s.SystemRole.ToString(),
            s.Role?.Name, s.Store?.Name ?? "All Stores", s.IsActive, s.IsDeleted)).ToList();

        var activeCount = items.Count(x => x.IsActive);
        var summary = items.Count == 0
            ? "No staff members found in your current scope."
            : $"Found {items.Count} staff member(s) ({activeCount} active): {string.Join("; ", items.Take(8).Select(s => $"{s.FullName} [{s.EmployeeNo}] — {s.CustomRoleName ?? s.SystemRole} ({s.StoreName})"))}.";

        return new AiStaffListReportDto(items.Count, activeCount, items, summary);
    }

    public async Task<AiCreateStaffResultDto> InteractiveCreateStaffAsync(
        AiCreateStaffRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantOperationalWriteAllowed("create staff accounts");

        var stores = await SafeToListAsync(_storeRepository.GetQueryable().Where(s => s.IsActive).OrderBy(s => s.Name), cancellationToken);
        var roles = await SafeToListAsync(_roleRepository.GetQueryable().Where(r => r.IsActive).OrderBy(r => r.Name), cancellationToken);

        var availableStores = stores.Select(s => s.Name).ToList();
        var availableRoles = roles.Select(r => r.Name).Union(["StoreManager", "Manager", "Supervisor", "Cashier"], StringComparer.OrdinalIgnoreCase).ToList();

        // Smartly resolve Role (custom DB role or built-in SystemRole)
        var (resolvedSystemRole, resolvedRoleId, resolvedRoleName) = ResolveStaffRole(request.RoleName, roles);

        // Smartly resolve Store (explicit StoreId, matching StoreName, or auto-select if 1 store exists)
        Store? resolvedStore = null;
        if (request.StoreId.HasValue)
        {
            resolvedStore = stores.FirstOrDefault(s => s.Id == request.StoreId.Value);
        }
        if (resolvedStore == null && !string.IsNullOrWhiteSpace(request.StoreName))
        {
            var sn = request.StoreName.Trim().ToLowerInvariant();
            resolvedStore = stores.FirstOrDefault(s => s.Name.ToLowerInvariant().Contains(sn) || s.Code.ToLowerInvariant() == sn);
        }
        if (resolvedStore == null && stores.Count == 1)
        {
            resolvedStore = stores[0];
        }
        else if (resolvedStore == null && _tenantContext.StoreId.HasValue)
        {
            resolvedStore = stores.FirstOrDefault(s => s.Id == _tenantContext.StoreId.Value);
        }

        var first = request.FirstName?.Trim();
        var last = request.LastName?.Trim();
        var email = request.Email?.Trim().ToLowerInvariant();

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(first)) missing.Add("First Name");
        if (string.IsNullOrWhiteSpace(last)) missing.Add("Last Name");
        if (string.IsNullOrWhiteSpace(email)) missing.Add("Email Address");

        if (missing.Count > 0)
        {
            var storeInfo = resolvedStore != null ? $"Store: **{resolvedStore.Name}**" : (stores.Count > 0 ? $"Available stores: {string.Join(", ", availableStores)}" : "Store: All Stores");
            var promptText =
                $"I've pre-selected Role: **{resolvedRoleName}** and {storeInfo}. To create this staff account (with an auto-generated temporary login password & 4-digit POS PIN), please provide:\n" +
                string.Join("\n", missing.Select((m, idx) => $"{idx + 1}. {m}")) +
                "\nYou can reply in chat or complete the quick form below.";

            return new AiCreateStaffResultDto(
                IsComplete: false,
                WasCreated: false,
                MissingFields: missing,
                StaffId: null,
                FirstName: first,
                LastName: last,
                Email: email,
                ResolvedSystemRole: resolvedSystemRole.ToString(),
                ResolvedRoleId: resolvedRoleId,
                ResolvedRoleName: resolvedRoleName,
                ResolvedStoreId: resolvedStore?.Id,
                ResolvedStoreName: resolvedStore?.Name,
                EmployeeNo: null,
                GeneratedPassword: null,
                GeneratedPin: null,
                AvailableStores: availableStores,
                AvailableRoles: availableRoles,
                PromptQuestionOrSummary: promptText);
        }

        var empNo = string.IsNullOrWhiteSpace(request.EmployeeNo)
            ? $"EMP-{DateTime.UtcNow:yyMM}-{Random.Shared.Next(100, 999)}"
            : request.EmployeeNo.Trim().ToUpperInvariant();

        if (!request.CommitNow)
        {
            return new AiCreateStaffResultDto(
                IsComplete: true,
                WasCreated: false,
                MissingFields: [],
                StaffId: null,
                FirstName: first,
                LastName: last,
                Email: email,
                ResolvedSystemRole: resolvedSystemRole.ToString(),
                ResolvedRoleId: resolvedRoleId,
                ResolvedRoleName: resolvedRoleName,
                ResolvedStoreId: resolvedStore?.Id,
                ResolvedStoreName: resolvedStore?.Name ?? "All Stores",
                EmployeeNo: empNo,
                GeneratedPassword: null,
                GeneratedPin: null,
                AvailableStores: availableStores,
                AvailableRoles: availableRoles,
                PromptQuestionOrSummary: $"Ready to create staff **{first} {last}** ({email}) as **{resolvedRoleName}** assigned to **{resolvedStore?.Name ?? "All Stores"}** (Employee #: `{empNo}`). Click **Confirm & Create Staff** below to save and generate their one-time temporary password & 4-digit POS PIN.");
        }

        var created = await _mediator.Send(new CreateStaffCommand(new CreateStaffDto
        {
            FirstName = first!,
            LastName = last!,
            Email = email!,
            EmployeeNo = empNo,
            RoleId = resolvedRoleId,
            SystemRole = resolvedSystemRole,
            StoreId = resolvedStore?.Id,
            HiredAt = DateOnly.FromDateTime(DateTime.UtcNow),
            Password = null, // Auto-generated by CreateStaffCommandHandler
            Pin = null       // Auto-generated 4-digit PIN by CreateStaffCommandHandler
        }), cancellationToken);

        return new AiCreateStaffResultDto(
            IsComplete: true,
            WasCreated: true,
            MissingFields: [],
            StaffId: created.Id,
            FirstName: created.FirstName,
            LastName: created.LastName,
            Email: created.Email,
            ResolvedSystemRole: created.SystemRole.ToString(),
            ResolvedRoleId: created.RoleId,
            ResolvedRoleName: resolvedRoleName,
            ResolvedStoreId: created.StoreId,
            ResolvedStoreName: resolvedStore?.Name ?? "All Stores",
            EmployeeNo: created.EmployeeNo,
            GeneratedPassword: created.GeneratedPassword,
            GeneratedPin: created.GeneratedPin,
            AvailableStores: availableStores,
            AvailableRoles: availableRoles,
            PromptQuestionOrSummary: $"Staff account created for **{created.FirstName} {created.LastName}** (`{created.EmployeeNo}`) as **{resolvedRoleName}** at **{resolvedStore?.Name ?? "All Stores"}**. Share the one-time Temporary Password and POS PIN shown on the card below (they will be required to change their password on first login).");
    }

    public async Task<AiStaffLifecycleResultDto> ExecuteStaffLifecycleAsync(
        AiStaffLifecycleRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantOperationalWriteAllowed("manage staff accounts");

        var action = NormalizeStaffAction(request.Action);
        var q = (request.StaffQuery ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(q))
        {
            return new AiStaffLifecycleResultDto(null, "(none)", null, action, false, null, null, "Please specify the staff member's name, email, or employee number.");
        }

        var staffList = await SafeToListAsync(_staffRepository.GetQueryable(), cancellationToken);
        var match = staffList.FirstOrDefault(s =>
            s.FullName.ToLowerInvariant().Contains(q) ||
            s.Email.ToLowerInvariant().Contains(q) ||
            s.EmployeeNo.ToLowerInvariant().Equals(q));

        if (match == null)
        {
            return new AiStaffLifecycleResultDto(null, request.StaffQuery, null, action, false, null, null, $"Could not find a staff member matching '{request.StaffQuery}'.");
        }

        if (!request.CommitNow)
        {
            var desc = action switch
            {
                "Restore" => $"Ready to restore staff **{match.FullName}** ({match.Email}) from the Staff Bin.",
                "ResetPassword" => $"Ready to generate a new temporary login password (and POS PIN for cashiers) for **{match.FullName}** ({match.Email}).",
                _ => $"Ready to soft-delete staff **{match.FullName}** ({match.Email}) into the Staff Bin (recoverable — never permanently purged)."
            };
            return new AiStaffLifecycleResultDto(match.Id, match.FullName, match.Email, action, false, null, null, desc + " Click Confirm below.");
        }

        if (action == "Restore")
        {
            await _mediator.Send(new RestoreStaffCommand(match.Id), cancellationToken);
            return new AiStaffLifecycleResultDto(match.Id, match.FullName, match.Email, action, true, null, null, $"Restored staff member **{match.FullName}** ({match.Email}) back to active roster.");
        }

        if (action == "ResetPassword")
        {
            var creds = await _mediator.Send(new GenerateStaffPasswordCommand(match.Id), cancellationToken);
            return new AiStaffLifecycleResultDto(match.Id, match.FullName, match.Email, action, true, creds.GeneratedPassword, creds.GeneratedPin, $"Generated new temporary credentials for **{match.FullName}** ({match.Email}). Shown once on the card below.");
        }

        // SoftDelete -> moves to Staff Bin (no Purge!)
        await _mediator.Send(new DeleteStaffCommand(match.Id), cancellationToken);
        return new AiStaffLifecycleResultDto(match.Id, match.FullName, match.Email, "SoftDelete", true, null, null, $"Soft-deleted staff member **{match.FullName}** ({match.Email}) to the Staff Bin.");
    }

    public async Task<AiRoleListReportDto> ListRolesAsync(CancellationToken cancellationToken = default)
    {
        var list = await SafeToListAsync(_roleRepository.GetQueryable().OrderBy(r => r.Name), cancellationToken);
        var items = list.Select(r => new AiRoleItemDto(r.Id, r.Name, r.SystemRole.ToString(), r.Description, r.IsActive)).ToList();
        var summary = items.Count == 0
            ? "No custom roles found; standard built-in system roles (TenantAdmin, Manager, StoreManager, Supervisor, Cashier) are available."
            : $"Found {items.Count} custom role(s): {string.Join(", ", items.Select(r => $"{r.Name} ({r.SystemRole})"))}.";
        return new AiRoleListReportDto(items.Count, items, summary);
    }

    public async Task<AiCreateRoleResultDto> InteractiveCreateRoleAsync(
        AiCreateRoleRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantOperationalWriteAllowed("create roles");

        var name = request.Name?.Trim();
        var sysRole = ParseSystemRole(request.SystemRole ?? name);
        if (string.IsNullOrWhiteSpace(name))
        {
            return new AiCreateRoleResultDto(false, false, null, null, sysRole.ToString(), request.Description, "Please provide a name for the new role (e.g., 'Shift Lead' mapped to Supervisor).");
        }

        if (!request.CommitNow)
        {
            return new AiCreateRoleResultDto(true, false, null, name, sysRole.ToString(), request.Description, $"Ready to create role **{name}** mapped to system tier **{sysRole}**. Click Confirm Create Role below.");
        }

        var created = await _mediator.Send(new CreateRoleCommand(new CreateRoleDto
        {
            Name = name,
            SystemRole = sysRole,
            Description = request.Description ?? $"Created via RetailOS AI Agent ({sysRole})",
            Permissions = new Dictionary<string, bool>()
        }), cancellationToken);

        return new AiCreateRoleResultDto(true, true, created.Id, created.Name, created.SystemRole.ToString(), created.Description, $"Created custom role **{created.Name}** (System tier: {created.SystemRole}).");
    }

    // ═════════════════════════════════════════════════════════════════════
    // 3. STORES
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiCreateStoreResultDto> InteractiveCreateStoreAsync(
        AiCreateStoreRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantOperationalWriteAllowed("create store branches");

        var name = request.Name?.Trim();
        var city = request.City?.Trim();
        var address = string.IsNullOrWhiteSpace(request.Address) ? $"{city ?? "Main"} Retail Plaza" : request.Address.Trim();
        var code = string.IsNullOrWhiteSpace(request.Code)
            ? BuildStoreCode(name, city)
            : request.Code.Trim().ToUpperInvariant();

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(name)) missing.Add("Store Name");
        if (string.IsNullOrWhiteSpace(city)) missing.Add("City");

        if (missing.Count > 0)
        {
            return new AiCreateStoreResultDto(
                false, false, missing, null, name, code, city, request.Address, request.Phone,
                $"To create a new store branch, please provide: {string.Join(", ", missing)} (and optional Address & Phone).");
        }

        if (!request.CommitNow)
        {
            return new AiCreateStoreResultDto(
                true, false, [], null, name, code, city, address, request.Phone,
                $"Ready to create store branch **{name}** (`{code}`) in **{city}** ({address}). Click Confirm & Create Store below.");
        }

        var created = await _mediator.Send(new CreateStoreCommand(new CreateStoreDto
        {
            Name = name!,
            Code = code,
            City = city!,
            Address = address,
            Country = "Nigeria",
            Phone = request.Phone?.Trim(),
            Timezone = "Africa/Lagos"
        }), cancellationToken);

        return new AiCreateStoreResultDto(
            true, true, [], created.Id, created.Name, created.Code, created.City, created.Address, created.Phone,
            $"Created store branch **{created.Name}** (`{created.Code}`) in {created.City}.");
    }

    public async Task<AiSoftDeactivateResultDto> SoftDeactivateStoreAsync(
        string storeQuery,
        bool commitNow = false,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantOperationalWriteAllowed("deactivate store branches");

        var q = (storeQuery ?? string.Empty).Trim().ToLowerInvariant();
        var stores = await SafeToListAsync(_storeRepository.GetQueryable(), cancellationToken);
        var match = stores.FirstOrDefault(s => s.Name.ToLowerInvariant().Contains(q) || s.Code.ToLowerInvariant().Equals(q));

        if (match == null)
        {
            return new AiSoftDeactivateResultDto("Store", null, storeQuery, false, $"No store branch matched '{storeQuery}'.");
        }

        if (commitNow)
        {
            match.IsActive = false;
            _storeRepository.Update(match);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return new AiSoftDeactivateResultDto("Store", match.Id, match.Name, true, $"Soft-deactivated store branch **{match.Name}** (`{match.Code}`).");
        }

        return new AiSoftDeactivateResultDto("Store", match.Id, match.Name, false, $"Ready to soft-deactivate store branch **{match.Name}** (`{match.Code}`). Click Confirm Deactivate below.");
    }

    // ═════════════════════════════════════════════════════════════════════
    // 4. SUPERADMIN ONLY: TENANTS & SUBSCRIPTIONS
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiCreateTenantResultDto> InteractiveCreateTenantAsync(
        AiCreateTenantRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("Only System Super Admins can create tenant organizations.");

        var businessName = request.BusinessName?.Trim();
        var contactEmail = request.ContactEmail?.Trim().ToLowerInvariant();
        var adminEmail = (request.AdminEmail ?? contactEmail)?.Trim().ToLowerInvariant();
        var adminFirst = request.AdminFirstName?.Trim();
        var adminLast = request.AdminLastName?.Trim();
        var slug = string.IsNullOrWhiteSpace(request.Slug) && !string.IsNullOrWhiteSpace(businessName)
            ? BuildSlug(businessName)
            : request.Slug?.Trim().ToLowerInvariant();
        var plan = ParsePlan(request.Plan);

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(businessName)) missing.Add("Business Name");
        if (string.IsNullOrWhiteSpace(contactEmail)) missing.Add("Contact Email");
        if (string.IsNullOrWhiteSpace(adminFirst)) missing.Add("Owner Admin First Name");
        if (string.IsNullOrWhiteSpace(adminLast)) missing.Add("Owner Admin Last Name");

        if (missing.Count > 0)
        {
            return new AiCreateTenantResultDto(
                false, false, missing, null, businessName, slug, contactEmail, adminFirst, adminLast, adminEmail,
                plan.ToString(), null,
                $"To register a new Tenant organization, please provide: {string.Join(", ", missing)}. You can reply in chat or complete the quick form below.");
        }

        if (!request.CommitNow)
        {
            return new AiCreateTenantResultDto(
                true, false, [], null, businessName, slug, contactEmail, adminFirst, adminLast, adminEmail,
                plan.ToString(), null,
                $"Ready to onboard tenant **{businessName}** (`{slug}`) on **{plan}** plan with Owner Admin **{adminFirst} {adminLast}** ({adminEmail}). Click **Confirm & Create Tenant** below.");
        }

        var created = await _mediator.Send(new CreateTenantCommand(new CreateTenantDto
        {
            BusinessName = businessName!,
            Slug = slug ?? BuildSlug(businessName!),
            ContactEmail = contactEmail!,
            ContactPhone = request.ContactPhone,
            Country = "Nigeria",
            AdminFirstName = adminFirst!,
            AdminLastName = adminLast!,
            AdminEmail = adminEmail ?? contactEmail!,
            Plan = plan,
            DurationType = string.IsNullOrWhiteSpace(request.DurationType) ? "30_DAYS" : request.DurationType!,
            MaxStores = Math.Max(1, request.MaxStores),
            MaxStaff = Math.Max(1, request.MaxStaff),
            MaxTerminals = Math.Max(1, request.MaxTerminals),
            IsTrial = request.IsTrial
        }), cancellationToken);

        return new AiCreateTenantResultDto(
            true, true, [], created.Id, created.BusinessName, created.Slug, created.ContactEmail,
            adminFirst, adminLast, created.OwnerEmail ?? adminEmail, plan.ToString(),
            created.GeneratedPassword,
            $"Onboarded tenant **{created.BusinessName}** (`{created.Slug}`)! Owner Admin login: **{created.OwnerEmail ?? adminEmail}**. Share the one-time Temporary Password displayed on the card below.");
    }

    public async Task<AiTenantLifecycleResultDto> ExecuteTenantLifecycleAsync(
        AiTenantLifecycleRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("Only System Super Admins can suspend, activate, soft-delete, or restore tenant organizations.");

        var action = NormalizeTenantAction(request.Action);
        var q = (request.TenantQuery ?? string.Empty).Trim().ToLowerInvariant();
        var tenants = await SafeToListAsync(_tenantRepository.GetQueryable(), cancellationToken);
        var match = tenants.FirstOrDefault(t =>
            t.BusinessName.ToLowerInvariant().Contains(q) ||
            t.Slug.ToLowerInvariant().Equals(q) ||
            t.ContactEmail.ToLowerInvariant().Equals(q));

        if (match == null)
        {
            return new AiTenantLifecycleResultDto(null, request.TenantQuery, action, false, $"No tenant organization matched '{request.TenantQuery}'.");
        }

        if (match.Slug.Equals("system", StringComparison.OrdinalIgnoreCase))
        {
            return new AiTenantLifecycleResultDto(match.Id, match.BusinessName, action, false, "The core system tenant cannot be suspended or deleted.");
        }

        if (!request.CommitNow)
        {
            return new AiTenantLifecycleResultDto(match.Id, match.BusinessName, action, false, $"Ready to **{action}** tenant **{match.BusinessName}** (`{match.Slug}`). Click Confirm below to apply.");
        }

        switch (action)
        {
            case "Suspend":
                await _mediator.Send(new SetTenantStatusCommand(match.Id, false), cancellationToken);
                return new AiTenantLifecycleResultDto(match.Id, match.BusinessName, action, true, $"Suspended tenant **{match.BusinessName}** (`{match.Slug}`).");
            case "Activate":
                await _mediator.Send(new SetTenantStatusCommand(match.Id, true), cancellationToken);
                return new AiTenantLifecycleResultDto(match.Id, match.BusinessName, action, true, $"Activated tenant **{match.BusinessName}** (`{match.Slug}`).");
            case "SoftDelete":
                await _mediator.Send(new DeleteTenantCommand(match.Id), cancellationToken);
                return new AiTenantLifecycleResultDto(match.Id, match.BusinessName, action, true, $"Soft-deleted tenant **{match.BusinessName}** to Recycle Bin (recoverable, not purged).");
            case "Restore":
                await _mediator.Send(new RestoreTenantCommand(match.Id), cancellationToken);
                return new AiTenantLifecycleResultDto(match.Id, match.BusinessName, action, true, $"Restored tenant **{match.BusinessName}** from Recycle Bin.");
            default:
                return new AiTenantLifecycleResultDto(match.Id, match.BusinessName, action, false, $"Unsupported tenant action '{action}'.");
        }
    }

    public async Task<AiManageSubscriptionResultDto> ManageTenantSubscriptionAsync(
        AiManageSubscriptionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("Only System Super Admins can manage tenant subscriptions.");

        var q = (request.TenantQuery ?? string.Empty).Trim().ToLowerInvariant();
        var tenants = await SafeToListAsync(_tenantRepository.GetQueryable().Where(t => !t.IsDeleted), cancellationToken);
        var match = tenants.FirstOrDefault(t =>
            t.BusinessName.ToLowerInvariant().Contains(q) ||
            t.Slug.ToLowerInvariant().Equals(q));

        if (match == null)
        {
            return new AiManageSubscriptionResultDto(null, request.TenantQuery, "N/A", "N/A", 0, 0, 0, 0m, DateTimeOffset.UtcNow, false, false, $"No tenant found matching '{request.TenantQuery}'.");
        }

        var sub = await _mediator.Send(new GetSubscriptionByTenantQuery(match.Id), cancellationToken)
                  ?? await FallbackSubscriptionLookupAsync(match.Id);

        if (sub == null)
        {
            return new AiManageSubscriptionResultDto(match.Id, match.BusinessName, "None", "None", 0, 0, 0, 0m, DateTimeOffset.UtcNow, false, false, $"No active subscription record found for **{match.BusinessName}**.");
        }

        var hasChanges = !string.IsNullOrWhiteSpace(request.Plan) ||
                         !string.IsNullOrWhiteSpace(request.Status) ||
                         request.MaxStores.HasValue ||
                         request.MaxStaff.HasValue ||
                         request.MaxTerminals.HasValue ||
                         request.MonthlyPrice.HasValue ||
                         request.ExtendDays.HasValue;

        var newPlan = !string.IsNullOrWhiteSpace(request.Plan) ? ParsePlan(request.Plan) : sub.Plan;
        var newStatus = !string.IsNullOrWhiteSpace(request.Status) ? ParseSubStatus(request.Status, sub.Status) : sub.Status;
        var newMaxStores = request.MaxStores ?? sub.MaxStores;
        var newMaxStaff = request.MaxStaff ?? sub.MaxStaff;
        var newMaxTerminals = request.MaxTerminals ?? sub.MaxTerminals;
        var newPrice = request.MonthlyPrice ?? sub.MonthlyPrice;
        var newEnd = request.ExtendDays.HasValue
            ? sub.CurrentPeriodEnd.AddDays(request.ExtendDays.Value)
            : sub.CurrentPeriodEnd;

        if (!hasChanges)
        {
            return new AiManageSubscriptionResultDto(
                match.Id, match.BusinessName, sub.Plan.ToString(), sub.Status.ToString(),
                sub.MaxStores, sub.MaxStaff, sub.MaxTerminals, sub.MonthlyPrice, sub.CurrentPeriodEnd,
                Executed: false, HasProposedChanges: false,
                Summary: $"**{match.BusinessName}** is on the **{sub.Plan}** plan ({sub.Status}) — Quotas: {sub.MaxStores} store(s), {sub.MaxStaff} staff, {sub.MaxTerminals} terminal(s). Period ends {sub.CurrentPeriodEnd:yyyy-MM-dd}.");
        }

        if (!request.CommitNow)
        {
            return new AiManageSubscriptionResultDto(
                match.Id, match.BusinessName, newPlan.ToString(), newStatus.ToString(),
                newMaxStores, newMaxStaff, newMaxTerminals, newPrice, newEnd,
                Executed: false, HasProposedChanges: true,
                Summary: $"Ready to update **{match.BusinessName}** subscription → Plan: **{newPlan}** ({newStatus}), Quotas: {newMaxStores} stores / {newMaxStaff} staff / {newMaxTerminals} terminals. Click Confirm Update below.");
        }

        var updated = await _mediator.Send(new UpdateSubscriptionCommand(match.Id, new UpdateSubscriptionDto
        {
            Plan = newPlan,
            Status = newStatus,
            BillingCycle = sub.BillingCycle,
            MaxStores = newMaxStores,
            MaxStaff = newMaxStaff,
            MaxTerminals = newMaxTerminals,
            MonthlyPrice = newPrice,
            CurrentPeriodEnd = newEnd
        }), cancellationToken);

        return new AiManageSubscriptionResultDto(
            match.Id, match.BusinessName, updated.Plan.ToString(), updated.Status.ToString(),
            updated.MaxStores, updated.MaxStaff, updated.MaxTerminals, updated.MonthlyPrice, updated.CurrentPeriodEnd,
            Executed: true, HasProposedChanges: true,
            Summary: $"Updated **{match.BusinessName}** subscription to **{updated.Plan}** ({updated.Status}) — Quotas: {updated.MaxStores} stores, {updated.MaxStaff} staff, {updated.MaxTerminals} terminals.");
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private async Task<TenantSubscriptionDto?> FallbackSubscriptionLookupAsync(Guid tenantId)
    {
        var s = await _subscriptionRepository.GetByTenantAsync(tenantId);
        if (s == null) return null;
        return new TenantSubscriptionDto
        {
            Id = s.Id,
            TenantId = s.TenantId,
            Plan = s.Plan,
            Status = s.Status,
            MaxStores = s.MaxStores,
            MaxStaff = s.MaxStaff,
            MaxTerminals = s.MaxTerminals,
            BillingCycle = s.BillingCycle,
            MonthlyPrice = s.MonthlyPrice,
            CurrentPeriodStart = s.CurrentPeriodStart,
            CurrentPeriodEnd = s.CurrentPeriodEnd
        };
    }

    private void EnsureTenantOperationalWriteAllowed(string actionName)
    {
        if (_tenantContext.IsSuperAdmin)
        {
            throw new UnauthorizedAccessException(
                $"As a System Super Admin, you have read-only oversight over tenant operational records and cannot {actionName}. You CAN create/suspend/activate Tenants and manage Subscriptions.");
        }
    }

    private static (SystemRole SysRole, Guid? RoleId, string DisplayName) ResolveStaffRole(string? roleName, List<Role> customRoles)
    {
        if (!string.IsNullOrWhiteSpace(roleName))
        {
            var rn = roleName.Trim().ToLowerInvariant();
            var custom = customRoles.FirstOrDefault(r => r.Name.ToLowerInvariant().Contains(rn));
            if (custom != null)
            {
                return (custom.SystemRole, custom.Id, custom.Name);
            }

            var parsed = ParseSystemRole(roleName);
            return (parsed, null, parsed.ToString());
        }

        return (SystemRole.Cashier, null, "Cashier");
    }

    private static SystemRole ParseSystemRole(string? input)
    {
        var s = (input ?? string.Empty).Replace(" ", "").Replace("_", "").Replace("-", "").ToLowerInvariant();
        if (s.Contains("storemanager") || s.Contains("branchmanager")) return SystemRole.StoreManager;
        if (s.Contains("generalmanager") || s == "manager") return SystemRole.Manager;
        if (s.Contains("supervisor") || s.Contains("lead")) return SystemRole.Supervisor;
        if (s.Contains("tenantadmin") || s.Contains("admin")) return SystemRole.TenantAdmin;
        return SystemRole.Cashier;
    }

    private static string NormalizeStaffAction(string? action)
    {
        var s = (action ?? "SoftDelete").Trim().ToLowerInvariant();
        if (s.Contains("restore")) return "Restore";
        if (s.Contains("reset") || s.Contains("pass") || s.Contains("pin")) return "ResetPassword";
        return "SoftDelete";
    }

    private static string NormalizeTenantAction(string? action)
    {
        var s = (action ?? "Suspend").Trim().ToLowerInvariant();
        if (s.Contains("restore")) return "Restore";
        if (s.Contains("delete") || s.Contains("bin") || s.Contains("remove")) return "SoftDelete";
        if (s.Contains("activate") || s.Contains("enable") || s.Contains("resume")) return "Activate";
        return "Suspend";
    }

    private static SubscriptionPlan ParsePlan(string? input)
    {
        var s = (input ?? "Starter").Trim().ToLowerInvariant();
        if (s.Contains("enterprise") || s.Contains("ent")) return SubscriptionPlan.Enterprise;
        if (s.Contains("pro") || s.Contains("growth")) return SubscriptionPlan.Pro;
        return SubscriptionPlan.Starter;
    }

    private static SubscriptionStatus ParseSubStatus(string? input, SubscriptionStatus fallback)
    {
        return Enum.TryParse<SubscriptionStatus>(input?.Trim(), true, out var parsed) ? parsed : fallback;
    }

    private static string BuildStoreCode(string? name, string? city)
    {
        var src = !string.IsNullOrWhiteSpace(city) ? city : (name ?? "STR");
        var tag = new string(src.Where(char.IsLetter).Take(3).ToArray()).ToUpperInvariant();
        if (string.IsNullOrEmpty(tag)) tag = "STR";
        return $"{tag}-{Random.Shared.Next(10, 99)}";
    }

    private static string BuildSlug(string name)
    {
        var chars = name.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray();
        var clean = string.Join("-", new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(clean) ? $"tenant-{Random.Shared.Next(100, 999)}" : clean;
    }

    private static async Task<List<T>> SafeToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
    {
        return query is IAsyncEnumerable<T>
            ? await query.ToListAsync(cancellationToken)
            : query.ToList();
    }
}
