using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace POS.Api.Middleware;

public class ExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;

    public ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (UnauthorizedAccessException ex)
        {
            await HandleExceptionAsync(context, ex, HttpStatusCode.Forbidden, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            await HandleExceptionAsync(context, ex, HttpStatusCode.Conflict, ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            await HandleExceptionAsync(context, ex, HttpStatusCode.NotFound, ex.Message);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            var message = GetUserFriendlyUniqueConstraintMessage(ex);
            await HandleExceptionAsync(context, ex, HttpStatusCode.Conflict, message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An unhandled exception occurred.");
            await HandleExceptionAsync(context, ex, HttpStatusCode.InternalServerError, ex.Message);
        }
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        // PostgreSQL error code 23505 = unique_violation
        return ex.InnerException?.Message.Contains("23505") == true ||
               ex.InnerException?.Message.Contains("unique constraint") == true ||
               ex.InnerException?.Message.Contains("duplicate key") == true;
    }

    private static string GetUserFriendlyUniqueConstraintMessage(DbUpdateException ex)
    {
        var inner = ex.InnerException?.Message ?? string.Empty;

        // Staff-specific constraints
        if (inner.Contains("IX_Staff_TenantId_EmployeeNo") || inner.Contains("IX_Staff_EmployeeNo"))
            return "A staff member with this Employee Number already exists. Please use a different Employee Number.";

        if (inner.Contains("IX_Staff_TenantId_Email") || inner.Contains("IX_Staff_Email"))
            return "A staff member with this email address already exists.";

        // Customer-specific constraints
        if (inner.Contains("IX_Customers_TenantId_Email") || inner.Contains("IX_Customers_Email") || inner.Contains("Customers") && inner.Contains("Email"))
            return "A customer with this email address is already registered.";

        if (inner.Contains("IX_Customers_TenantId_LoyaltyCardNo") || inner.Contains("IX_Customers_LoyaltyCardNo"))
            return "A customer with this loyalty card number already exists.";

        // Role constraints
        if (inner.Contains("IX_Roles_TenantId_Name") || inner.Contains("IX_Roles_Name"))
            return "A role with this name already exists in your organization. Please choose a different role name.";

        // Terminal constraints
        if (inner.Contains("IX_Terminals") || inner.Contains("TerminalCode"))
            return "A terminal with this code already exists.";

        // Product constraints
        if (inner.Contains("IX_Products_TenantId_Sku"))
            return "A product with this SKU already exists.";

        if (inner.Contains("IX_Products_TenantId_Barcode"))
            return "A product with this barcode already exists.";

        // Column fallback checks (only if table name not present)
        if (inner.Contains("EmployeeNo", StringComparison.OrdinalIgnoreCase))
            return "A staff member with this Employee Number already exists.";

        if (inner.Contains("LoyaltyCardNo", StringComparison.OrdinalIgnoreCase))
            return "A customer with this loyalty card number already exists.";

        return "A record with these details already exists. Please check for duplicates.";
    }

    private static Task HandleExceptionAsync(HttpContext context, Exception exception, HttpStatusCode statusCode, string message)
    {
        context.Response.ContentType = "application/json";
        context.Response.StatusCode = (int)statusCode;

        var response = new
        {
            status = context.Response.StatusCode,
            message,
            detail = exception.InnerException?.Message
        };

        return context.Response.WriteAsync(JsonSerializer.Serialize(response));
    }
}
