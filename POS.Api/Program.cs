using POS.Infrastructure;
using POS.Infrastructure.Data;
using POS.Infrastructure.Data.Interceptors;
using POS.Infrastructure.Tenancy;
using POS.Domain.Interfaces;
using POS.Application;
using POS.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using POS.Api.Extensions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Scalar.AspNetCore;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi;
using Serilog;

namespace POS.Api;

public class Program
{
    public static void Main(string[] args)
    {
        DotNetEnv.Env.TraversePath().Load();

        var configuration = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
            .AddJsonFile($"appsettings.{Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production"}.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        Log.Logger = new LoggerConfiguration()
            .ReadFrom.Configuration(configuration)
            .Enrich.FromLogContext()
            .CreateLogger();

        try
        {
            Log.Information("RetailOS POS Backend API initializing...");

            var builder = WebApplication.CreateBuilder(args);
            builder.Host.UseSerilog();

            // ── Configuration & Environment ────────────────────────────────────
            var config = builder.Configuration;
            var rawConnectionString = Environment.GetEnvironmentVariable("DATABASE_URL") 
                ?? config.GetConnectionString("DefaultConnection");

            // Handle case where environment variable is not set and fallback is the literal placeholder
            if (string.IsNullOrEmpty(rawConnectionString) || rawConnectionString.Contains("${DATABASE_URL}"))
            {
                rawConnectionString = null;
            }

            var databaseUrl = ParseDatabaseUrl(rawConnectionString);
            var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET") 
                ?? config["Jwt:Secret"];

            if (string.IsNullOrEmpty(jwtSecret) || jwtSecret.Contains("${JWT_SECRET}"))
            {
                jwtSecret = null;
            }

            // Override the configuration values for the rest of the application
            if (!string.IsNullOrEmpty(databaseUrl))
            {
                builder.Configuration["ConnectionStrings:DefaultConnection"] = databaseUrl;
                Log.Information("Database connection string resolved successfully.");
            }
            else
            {
                builder.Configuration["ConnectionStrings:DefaultConnection"] = "";
                Log.Warning("Database connection string is missing or invalid.");
            }
            
            if (!string.IsNullOrEmpty(jwtSecret))
            {
                builder.Configuration["Jwt:Secret"] = jwtSecret;
            }

            var adminEmail = Environment.GetEnvironmentVariable("SUPERADMIN_EMAIL") 
                ?? config["SuperAdmin:Email"];
            var adminPassword = Environment.GetEnvironmentVariable("SUPERADMIN_PASSWORD") 
                ?? config["SuperAdmin:Password"];

            if (string.IsNullOrEmpty(adminEmail) || adminEmail.Contains("${SUPERADMIN_EMAIL}"))
            {
                adminEmail = null;
            }

            if (string.IsNullOrEmpty(adminPassword) || adminPassword.Contains("${SUPERADMIN_PASSWORD}"))
            {
                adminPassword = null;
            }

            if (!string.IsNullOrEmpty(adminEmail))
            {
                builder.Configuration["SuperAdmin:Email"] = adminEmail;
            }

            if (!string.IsNullOrEmpty(adminPassword))
            {
                builder.Configuration["SuperAdmin:Password"] = adminPassword;
            }

            // ── Core Services ──────────────────────────────────────────────────
            builder.Services.AddControllers()
                .AddJsonOptions(options =>
                {
                    options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
                    options.JsonSerializerOptions.Converters.Add(new POS.Api.Serialization.UtcDateTimeOffsetJsonConverter());
                    options.JsonSerializerOptions.Converters.Add(new POS.Api.Serialization.NullableUtcDateTimeOffsetJsonConverter());
                });

            builder.Services.AddHttpClient();
            builder.Services.AddMemoryCache();

            builder.Services.AddOpenApi(options =>
            {
                options.AddDocumentTransformer((document, context, cancellationToken) =>
                {
                    var scheme = new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.Http,
                        Scheme = "bearer",
                        BearerFormat = "JWT",
                        In = ParameterLocation.Header,
                        Description = "Please enter token"
                    };

                    document.Components ??= new OpenApiComponents();
                    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                    
                    if (!document.Components.SecuritySchemes.ContainsKey("Bearer"))
                    {
                        document.Components.SecuritySchemes.Add("Bearer", scheme);
                    }

                    document.Security ??= new List<OpenApiSecurityRequirement>();
                    var requirement = new OpenApiSecurityRequirement();
                    requirement.Add(new OpenApiSecuritySchemeReference("Bearer", document), new List<string>());
                    document.Security.Add(requirement);

                    return Task.CompletedTask;
                });
            });
            
            builder.Services.AddCors(options =>
            {
                options.AddPolicy("AllowAll", policy =>
                {
                    policy.AllowAnyOrigin()
                          .AllowAnyHeader()
                          .AllowAnyMethod();
                });
            });
            
            // ── Authentication & Authorization ─────────────────────────────────
            var secret = builder.Configuration["Jwt:Secret"] ?? "RetailOS_SuperSecretKey_BecauseThisIsDev_LengthMustBeAtLeast32Chars!";
            var key = Encoding.UTF8.GetBytes(secret);

            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        ValidIssuer = builder.Configuration["Jwt:Issuer"],
                        ValidAudience = builder.Configuration["Jwt:Audience"],
                        IssuerSigningKey = new SymmetricSecurityKey(key)
                    };
                });
            builder.Services.AddAuthorization(options =>
            {
                options.AddPolicy("SuperAdminOnly", policy => policy.RequireClaim("system_role", "SuperAdmin"));
                options.AddPolicy("AdminOnly", policy => policy.RequireClaim("system_role", "SuperAdmin", "TenantAdmin", "Manager", "StoreManager", "Supervisor"));
                options.AddPolicy("StaffOnly", policy => policy.RequireClaim("system_role", "SuperAdmin", "TenantAdmin", "Manager", "StoreManager", "Supervisor", "Cashier"));
                options.AddPolicy("TenantAdminOnly", policy => policy.RequireClaim("system_role", "TenantAdmin", "Manager", "StoreManager", "Supervisor"));
                options.AddPolicy("TenantStaffOnly", policy => policy.RequireClaim("system_role", "TenantAdmin", "Manager", "StoreManager", "Supervisor", "Cashier"));
                options.AddPolicy("ConsumerOnly", policy => policy.RequireClaim("system_role", "Consumer"));
            });

            // ── Repositories & AI ──────────────────────────────────────────────
            builder.Services.AddRepositories();
            builder.Services.AddApplicationServices();
            builder.Services.AddPosAi(builder.Configuration);

            // ── Tenancy & Auditing ─────────────────────────────────────────────
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
            builder.Services.AddScoped<AuditInterceptor>();

            // ── Database Context ───────────────────────────────────────────────
            var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
            
            builder.Services.AddDbContext<RetailOsDbContext>((sp, options) =>
            {
                options.UseNpgsql(connectionString)
                       .AddInterceptors(sp.GetRequiredService<AuditInterceptor>())
                       .ConfigureWarnings(w =>
                           // This warning is expected: global query filters use a runtime tenant ID
                           // which EF Core flags as a non-deterministic model change. Intentional.
                           w.Ignore(RelationalEventId.PendingModelChangesWarning));
            });

            // ── Forwarded Headers (Reverse Proxies) ───────────────────────────
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            });

            var app = builder.Build();

            app.UseMiddleware<POS.Api.Middleware.ExceptionMiddleware>();
            app.UseForwardedHeaders();

            // ── Pipeline ───────────────────────────────────────────────────────
            app.ApplyMigrations();
            app.SeedSuperAdmin();
            app.SyncCustomerCardPoints();

            app.MapOpenApi();
            app.MapScalarApiReference(options =>
            {
                options.Title = "RetailOS POS API";
                options.Theme = ScalarTheme.DeepSpace;
                options.DefaultHttpClient = new(ScalarTarget.CSharp, ScalarClient.HttpClient);
                options.Authentication = new ScalarAuthenticationOptions
                {
                    PreferredSecuritySchemes = ["Bearer"]
                };
            });

            app.UseHttpsRedirection();
            app.UseCors("AllowAll");
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseMiddleware<POS.Api.Middleware.TenantSubscriptionMiddleware>();

            app.UseSerilogRequestLogging(options =>
            {
                options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
                options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
                {
                    diagnosticContext.Set("CorrelationId", httpContext.TraceIdentifier);
                    diagnosticContext.Set("RequestPath", httpContext.Request.Path);
                    diagnosticContext.Set("RequestMethod", httpContext.Request.Method);

                    var userId = httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                        ?? httpContext.User.FindFirst("sub")?.Value;

                    if (!string.IsNullOrEmpty(userId))
                    {
                        diagnosticContext.Set("UserId", userId);
                    }
                };
            });

            app.MapControllers().RequireAuthorization();

            Log.Information("RetailOS POS Backend API started successfully in {Environment} mode.", app.Environment.EnvironmentName);
            app.Run();
        }
        catch (Exception ex) when (ex.GetType().Name != "HostAbortedException")
        {
            Log.Fatal(ex, "RetailOS POS Backend API terminated unexpectedly.");
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static string? ParseDatabaseUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;

        // If it's already a standard connection string, return as is
        bool isUri = url.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) || 
                     url.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase);

        if (!isUri)
            return url;

        try
        {
            var uri = new Uri(url);
            var userInfo = uri.UserInfo.Split(':');
            var username = userInfo[0];
            var password = userInfo.Length > 1 ? userInfo[1] : "";
            var host = uri.Host;
            var port = uri.Port > 0 ? uri.Port : 5432;
            var database = uri.AbsolutePath.TrimStart('/');

            return $"Host={host};Port={port};Username={username};Password={password};Database={database};SSL Mode=Require;Trust Server Certificate=true";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error parsing DATABASE_URL: {Message}", ex.Message);
            return url; // Fallback to original if parsing fails
        }
    }
}
