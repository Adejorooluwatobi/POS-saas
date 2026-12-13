using Microsoft.Extensions.DependencyInjection;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using POS.Infrastructure.Data;
using POS.Infrastructure.Repositories;
using POS.Infrastructure.Services;
using POS.Infrastructure.Data.Interceptors;
using POS.Infrastructure.Communication;

namespace POS.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddRepositories(this IServiceCollection services)
    {
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<AuditInterceptor>();
        services.AddSingleton<IPasswordService, PasswordService>();
        services.AddSingleton<IEncryptionService, AesEncryptionService>();
        services.AddScoped<ITokenService, JwtTokenGenerator>();
        services.AddSingleton<IReceiptNumberService, ReceiptNumberService>();
        services.AddScoped<IEmailService, EmailService>();
        services.AddScoped<IGiftCardNumberGenerator, GiftCardNumberGenerator>();
        services.AddScoped<ILoyaltyCardNumberGenerator, LoyaltyCardNumberGenerator>();

        services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));

        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<IStoreRepository, StoreRepository>();
        services.AddScoped<IStaffRepository, StaffRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IProductVariantRepository, ProductVariantRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<ITransactionRepository, TransactionRepository>();
        services.AddScoped<IPromotionRepository, PromotionRepository>();
        services.AddScoped<ITillSessionRepository, TillSessionRepository>();
        services.AddScoped<IInventoryRepository, InventoryRepository>();
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<ITerminalRepository, TerminalRepository>();
        services.AddScoped<ICouponRepository, CouponRepository>();
        services.AddScoped<IGiftCardRepository, GiftCardRepository>();
        services.AddScoped<IGiftCardTransactionRepository, GiftCardTransactionRepository>();
        services.AddScoped<ITenantSubscriptionRepository, TenantSubscriptionRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IStoreProductOverrideRepository, StoreProductOverrideRepository>();
        services.AddScoped<IProductBarcodeRepository, ProductBarcodeRepository>();
        services.AddScoped<IInventoryOrderRepository, InventoryOrderRepository>();
        services.AddScoped<IStockRequisitionRepository, StockRequisitionRepository>();
        services.AddScoped<IStockMovementRepository, StockMovementRepository>();
        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<ILoyaltyLedgerRepository, LoyaltyLedgerRepository>();
        services.AddScoped<IAiChatSessionRepository, AiChatSessionRepository>();
        services.AddScoped<IAiChatMessageRepository, AiChatMessageRepository>();
        services.AddScoped<IAiChatAttachmentRepository, AiChatAttachmentRepository>();

        return services;
    }
}
