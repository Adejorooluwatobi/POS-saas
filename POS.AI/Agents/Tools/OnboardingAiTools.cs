using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using POS.AI.MachineLearning.Categorization;
using POS.AI.Models;

namespace POS.AI.Agents.Tools;

public interface IOnboardingAiTools : IPosAiToolModule
{
    Task<OnboardingDraftResultDto> ExtractOnboardingDraftAsync(OnboardingExtractRequestDto request, CancellationToken cancellationToken = default);
}

public class OnboardingAiTools : IOnboardingAiTools
{
    private readonly IProductCategorizerService _categorizerService;

    public string ModuleKey => "onboarding";
    public string ModuleName => "Company & Store Onboarding Automation";

    public OnboardingAiTools(IProductCategorizerService categorizerService)
    {
        _categorizerService = categorizerService;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetCapabilities() =>
    [
        new(ModuleKey, ModuleName, "ExtractCompanyOnboardingDraft", "Extracts business profile, store branches, roles, categories, and ML.NET-categorized starter products from natural language or menu CSV.", "Onboarding", true)
    ];

    public IReadOnlyList<AIFunction> GetAiFunctions() =>
    [
        AIFunctionFactory.Create(ExtractFromPromptAsync, "ExtractCompanyOnboardingDraft", "Generates a structured company, store, category, and product onboarding draft from a natural language description.")
    ];

    [Description("Extracts a complete retailer onboarding draft from a business description.")]
    private Task<OnboardingDraftResultDto> ExtractFromPromptAsync(
        [Description("Natural language description of the company, branches, and products.")] string businessDescription,
        CancellationToken cancellationToken = default)
        => ExtractOnboardingDraftAsync(new OnboardingExtractRequestDto(businessDescription), cancellationToken);

    public async Task<OnboardingDraftResultDto> ExtractOnboardingDraftAsync(
        OnboardingExtractRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var text = (request.BusinessDescription ?? string.Empty).Trim();
        var businessName = ExtractBusinessName(text);
        var slug = BuildSlug(businessName);
        var city = ExtractCity(text);
        var stores = ExtractStores(text, businessName, city);
        var staffCount = ExtractStaffCount(text);

        var productCandidates = ExtractProductCandidates(text, request.RawProductListText);
        var productDrafts = new List<OnboardingProductDraftDto>();
        var discoveredCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var idx = 1;
        foreach (var (name, price, stock) in productCandidates)
        {
            var catPred = await _categorizerService.PredictCategoryAsync(
                new CategoryPredictionRequestDto(name),
                cancellationToken);

            discoveredCategories.Add(catPred.PredictedCategory);
            productDrafts.Add(new OnboardingProductDraftDto(
                Name: name,
                MasterSku: $"SKU-{slug.ToUpperInvariant()[..Math.Min(3, slug.Length)]}-{idx:D3}",
                PredictedCategory: catPred.PredictedCategory,
                CategoryConfidence: catPred.Confidence,
                SuggestedPrice: price,
                InitialStock: stock
            ));
            idx++;
        }

        if (discoveredCategories.Count == 0)
        {
            discoveredCategories.Add("Dairy & Beverages");
            discoveredCategories.Add("Groceries & Staples");
            discoveredCategories.Add("Bakery & Pastries");
        }

        var roles = new List<string> { "TenantAdmin", "StoreManager", "Supervisor", "Cashier" };

        return new OnboardingDraftResultDto(
            BusinessName: businessName,
            SuggestedSlug: slug,
            ContactEmail: $"admin@{slug}.com",
            Country: "Nigeria",
            Currency: "NGN",
            SuggestedStaffCount: staffCount,
            Stores: stores,
            Categories: discoveredCategories.ToList(),
            SuggestedRoles: roles,
            Products: productDrafts,
            Summary: $"Prepared onboarding draft for '{businessName}' with {stores.Count} store branch(es), {discoveredCategories.Count} categories, and {productDrafts.Count} ML.NET auto-classified starter products."
        );
    }

    private static string ExtractBusinessName(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "New Retail Partner";

        var matchCalled = Regex.Match(text, @"(?:called|named|company|store|for|we are|is)\s+([A-Z][A-Za-z0-9&\-\s]{2,30}?)(?:\s+in\s+|\s+with\s+|\s+at\s+|[.,;]|$)");
        if (matchCalled.Success)
            return matchCalled.Groups[1].Value.Trim();

        return "New Retail Partner";
    }

    private static string BuildSlug(string name)
    {
        var chars = name.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray();
        var clean = string.Join("-", new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(clean) ? "new-retail-partner" : clean;
    }

    private static string ExtractCity(string text)
    {
        string[] cities = ["Lagos", "Abuja", "Port Harcourt", "Ibadan", "Kano", "Enugu", "Lekki", "Ikeja", "Wuse", "Garki"];
        foreach (var c in cities)
        {
            if (text.Contains(c, StringComparison.OrdinalIgnoreCase))
                return c;
        }
        return "Lagos";
    }

    private static int ExtractStaffCount(string text)
    {
        var match = Regex.Match(text, @"(\d+)\s+(?:cashiers?|staff|employees|workers)", RegexOptions.IgnoreCase);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var count))
            return Math.Clamp(count, 1, 200);
        return 4;
    }

    private static List<OnboardingStoreDraftDto> ExtractStores(string text, string businessName, string defaultCity)
    {
        var stores = new List<OnboardingStoreDraftDto>();
        var parensMatch = Regex.Match(text, @"\(([^)]+)\)");

        if (parensMatch.Success)
        {
            var parts = parensMatch.Groups[1].Value
                .Split([',', '&'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Replace(" and ", ",", StringComparison.OrdinalIgnoreCase))
                .SelectMany(s => s.Split(',', StringSplitOptions.RemoveEmptyEntries))
                .Select(s => s.Trim())
                .Where(s => s.Length >= 2)
                .ToList();

            var idx = 1;
            foreach (var loc in parts)
            {
                stores.Add(new OnboardingStoreDraftDto(
                    Code: $"STR-{idx:D2}",
                    Name: $"{businessName} - {loc} Branch",
                    City: defaultCity,
                    Address: $"{loc} Commercial Avenue, {defaultCity}",
                    Country: "Nigeria",
                    Timezone: "Africa/Lagos"
                ));
                idx++;
            }
        }

        if (stores.Count == 0)
        {
            var countMatch = Regex.Match(text, @"(\d+)[\s\-]+(?:branch(?:es)?|stores?|outlets?|locations?)", RegexOptions.IgnoreCase);
            var branchCount = countMatch.Success && int.TryParse(countMatch.Groups[1].Value, out var n)
                ? Math.Clamp(n, 1, 10)
                : 1;

            for (var i = 1; i <= branchCount; i++)
            {
                var label = i == 1 ? "Main HQ" : $"Branch {i}";
                stores.Add(new OnboardingStoreDraftDto(
                    Code: $"STR-{i:D2}",
                    Name: $"{businessName} - {label}",
                    City: defaultCity,
                    Address: $"Plot {10 * i} Retail Plaza, {defaultCity}",
                    Country: "Nigeria",
                    Timezone: "Africa/Lagos"
                ));
            }
        }

        return stores;
    }

    private static List<(string Name, decimal Price, int Stock)> ExtractProductCandidates(string description, string? rawList)
    {
        var items = new List<(string Name, decimal Price, int Stock)>();

        if (!string.IsNullOrWhiteSpace(rawList))
        {
            var lines = rawList.Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var cols = line.Split([',', '\t', '|'], StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToArray();
                if (cols.Length == 0 || cols[0].Equals("Name", StringComparison.OrdinalIgnoreCase))
                    continue;

                var pName = cols[0];
                var price = cols.Length > 1 && decimal.TryParse(Regex.Replace(cols[1], @"[^\d.]", ""), out var pr) ? pr : 2500m;
                var stock = cols.Length > 2 && int.TryParse(Regex.Replace(cols[2], @"[^\d]", ""), out var st) ? st : 50;
                items.Add((pName, price, stock));
            }
        }

        if (items.Count == 0)
        {
            if (description.Contains("pharmacy", StringComparison.OrdinalIgnoreCase) || description.Contains("med", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(("Panadol Extra Paracetamol 500mg Pack", 1200m, 100));
                items.Add(("Vitamin C 1000mg Supplement Bottle", 3500m, 60));
                items.Add(("Dettol Antiseptic Disinfectant 500ml", 4200m, 45));
            }
            else if (description.Contains("bakery", StringComparison.OrdinalIgnoreCase) || description.Contains("cafe", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(("Sliced Family Loaf Wheat Bread", 1800m, 80));
                items.Add(("Butter Croissant Pastry Roll", 1500m, 50));
                items.Add(("Nescafe Classic Instant Coffee Tin", 3200m, 40));
            }
            else
            {
                items.Add(("Peak Full Cream Milk Powder 400g", 3800m, 75));
                items.Add(("Golden Penny Semovita 5kg", 6500m, 60));
                items.Add(("Coca-Cola Original 50cl Pet Pack", 400m, 120));
                items.Add(("Sliced Family Loaf Bread", 1600m, 50));
            }
        }

        return items;
    }
}
