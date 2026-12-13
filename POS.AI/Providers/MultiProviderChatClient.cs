using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using POS.AI.Configuration;
using POS.AI.MachineLearning.Categorization;
using POS.AI.MachineLearning.Forecasting;
using POS.AI.MachineLearning.Intent;
using POS.AI.Models;

namespace POS.AI.Providers;

public record ResolvedProviderCandidate(
    string ProviderName,
    string ModelId,
    string Endpoint,
    string? ApiKey,
    bool ZeroLocalRam,
    bool IsPrimary
);

public interface IAiProviderManager
{
    AiSystemStatusDto GetSystemStatus();
    (string ProviderName, string ModelId, string Endpoint, string? ApiKey, bool ZeroLocalRam) ResolveActiveProvider();
    bool HasAnyLiveProviderConfigured();
    void ResetFailoverCooldowns();
}

public class MultiProviderChatClient : IChatClient, IAiProviderManager
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AiSettings _settings;
    private readonly IProductCategorizerService _categorizerService;
    private readonly IInventoryForecasterService _forecasterService;
    private readonly IIntentClassifierService? _intentClassifierService;
    private readonly ILogger<MultiProviderChatClient> _logger;

    // Tracks providers that hit HTTP 429 / quota exhaustion so traffic seamlessly routes to backup (e.g., Groq)
    private static readonly ConcurrentDictionary<string, (DateTimeOffset CooldownUntil, string Reason)> ProviderCooldowns =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public MultiProviderChatClient(
        IHttpClientFactory httpClientFactory,
        IOptions<AiSettings> settings,
        IProductCategorizerService categorizerService,
        IInventoryForecasterService forecasterService,
        ILogger<MultiProviderChatClient> logger,
        IIntentClassifierService? intentClassifierService = null)
    {
        _httpClientFactory = httpClientFactory;
        _settings = settings.Value;
        _categorizerService = categorizerService;
        _forecasterService = forecasterService;
        _intentClassifierService = intentClassifierService;
        _logger = logger;
    }

    public void ResetFailoverCooldowns() => ProviderCooldowns.Clear();

    public (string ProviderName, string ModelId, string Endpoint, string? ApiKey, bool ZeroLocalRam) ResolveActiveProvider()
    {
        var primary = ResolveProviderConfig(_settings.Provider ?? "Gemini", isPrimary: true);
        return (primary.ProviderName, primary.ModelId, primary.Endpoint, primary.ApiKey, primary.ZeroLocalRam);
    }

    public bool HasAnyLiveProviderConfigured()
    {
        return BuildConfiguredProviderChain().Count > 0;
    }

    private ResolvedProviderCandidate ResolveProviderConfig(string providerName, bool isPrimary)
    {
        var normalized = (providerName ?? "Gemini").Trim();

        ProviderEndpointConfig cfg = normalized.ToLowerInvariant() switch
        {
            "groq" => _settings.Groq,
            "githubmodels" or "github" => _settings.GitHubModels,
            "openai" => _settings.OpenAI,
            "ollama" => _settings.Ollama,
            _ => _settings.Gemini
        };

        var canonicalName = normalized.ToLowerInvariant() switch
        {
            "groq" => "Groq",
            "githubmodels" or "github" => "GitHubModels",
            "openai" => "OpenAI",
            "ollama" => "Ollama",
            _ => "Gemini"
        };

        string? apiKey = null;
        if (isPrimary && !string.IsNullOrWhiteSpace(_settings.ApiKey) && !_settings.ApiKey.Contains("${"))
        {
            apiKey = _settings.ApiKey.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(cfg.ApiKey) && !cfg.ApiKey.Contains("${"))
        {
            apiKey = cfg.ApiKey.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(cfg.EnvKeyName))
        {
            var envVal = Environment.GetEnvironmentVariable(cfg.EnvKeyName);
            if (!string.IsNullOrWhiteSpace(envVal) && !envVal.Contains("${"))
                apiKey = envVal.Trim();
        }

        var modelId = isPrimary && !string.IsNullOrWhiteSpace(_settings.ModelId) ? _settings.ModelId! : cfg.ModelId;
        var endpoint = isPrimary && !string.IsNullOrWhiteSpace(_settings.Endpoint) ? _settings.Endpoint! : cfg.Endpoint;

        return new ResolvedProviderCandidate(canonicalName, modelId, endpoint, apiKey, cfg.ZeroLocalRam, isPrimary);
    }

    private List<ResolvedProviderCandidate> BuildConfiguredProviderChain(string? preferredProvider = null)
    {
        var pref = (preferredProvider ?? string.Empty).Trim();
        if (pref.Equals("Offline", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var orderedNames = new List<string>();
        if (!string.IsNullOrWhiteSpace(pref) && !pref.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            orderedNames.Add(pref);
        }

        var primaryName = _settings.Provider ?? "Gemini";
        if (!orderedNames.Contains(primaryName, StringComparer.OrdinalIgnoreCase))
        {
            orderedNames.Add(primaryName);
        }

        if (_settings.FallbackProviders != null)
        {
            foreach (var fb in _settings.FallbackProviders)
            {
                if (!string.IsNullOrWhiteSpace(fb) && !orderedNames.Contains(fb, StringComparer.OrdinalIgnoreCase))
                {
                    orderedNames.Add(fb);
                }
            }
        }

        var candidates = new List<ResolvedProviderCandidate>();
        for (var i = 0; i < orderedNames.Count; i++)
        {
            var isSettingsPrimary = orderedNames[i].Equals(primaryName, StringComparison.OrdinalIgnoreCase);
            var candidate = ResolveProviderConfig(orderedNames[i], isPrimary: isSettingsPrimary);
            var isOllama = candidate.ProviderName.Equals("Ollama", StringComparison.OrdinalIgnoreCase);
            if (isOllama || !string.IsNullOrWhiteSpace(candidate.ApiKey))
            {
                candidates.Add(candidate);
            }
        }

        // If user explicitly picked a provider (e.g. Groq), try it first even if we want to check it;
        // otherwise put non-cooled-down providers first and cooled-down providers last.
        var hasExplicitPref = !string.IsNullOrWhiteSpace(pref) && !pref.Equals("Auto", StringComparison.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow;
        var ready = new List<ResolvedProviderCandidate>();
        var cooledDown = new List<ResolvedProviderCandidate>();

        foreach (var c in candidates)
        {
            if (!hasExplicitPref && ProviderCooldowns.TryGetValue(c.ProviderName, out var cd) && cd.CooldownUntil > now)
            {
                cooledDown.Add(c);
            }
            else
            {
                ready.Add(c);
            }
        }

        ready.AddRange(cooledDown);
        return ready;
    }

    public AiSystemStatusDto GetSystemStatus()
    {
        var primary = ResolveProviderConfig(_settings.Provider ?? "Gemini", isPrimary: true);
        var chain = BuildConfiguredProviderChain();
        var effective = chain.FirstOrDefault() ?? primary;

        var hasAnyKey = chain.Count > 0;
        var isFailover = hasAnyKey && !effective.ProviderName.Equals(primary.ProviderName, StringComparison.OrdinalIgnoreCase);
        string? failoverReason = null;

        if (isFailover)
        {
            if (ProviderCooldowns.TryGetValue(primary.ProviderName, out var cd) && cd.CooldownUntil > DateTimeOffset.UtcNow)
            {
                failoverReason = $"{primary.ProviderName} cooldown active ({cd.Reason}); routing via {effective.ProviderName}.";
            }
            else if (string.IsNullOrWhiteSpace(primary.ApiKey))
            {
                failoverReason = $"{primary.ProviderName} key not set; using configured {effective.ProviderName} key.";
            }
        }

        var options = new List<AiProviderOptionDto>
        {
            BuildOption("Gemini", _settings.Gemini, effective.ProviderName, "Google AI Studio Free Tier (Primary • Gemini 3.5 Flash Lite • GEMINI_API_KEY)"),
            BuildOption("Groq", _settings.Groq, effective.ProviderName, "Groq Cloud Free Tier (Auto-Failover Backup • GPT-OSS 120B • GROQ_API_KEY)"),
            BuildOption("GitHubModels", _settings.GitHubModels, effective.ProviderName, "Free using your GitHub Personal Access Token (GITHUB_TOKEN)"),
            BuildOption("OpenAI", _settings.OpenAI, effective.ProviderName, "Paid production tier (gpt-4o-mini / gpt-4o • OPENAI_API_KEY)"),
            BuildOption("Ollama", _settings.Ollama, effective.ProviderName, "Offline local server (Requires ~5 GB RAM; not recommended on 8GB PC)")
        };

        var mlModels = new List<MlModelStatusDto>
        {
            _categorizerService.GetStatus(),
            _forecasterService.GetStatus()
        };

        if (_intentClassifierService != null)
        {
            mlModels.Add(_intentClassifierService.GetStatus());
        }

        var configuredCloud = options.Where(o => o.IsConfigured && !o.Name.Equals("Ollama", StringComparison.OrdinalIgnoreCase)).ToList();
        var allCloudExhausted = configuredCloud.Count > 0 && configuredCloud.All(o => o.IsQuotaExhausted);

        return new AiSystemStatusDto(
            ActiveProvider: primary.ProviderName,
            ActiveModel: effective.ModelId,
            HasApiKeyConfigured: hasAnyKey,
            ZeroLocalRamMode: effective.ZeroLocalRam,
            AvailableProviders: options,
            MlModels: mlModels,
            IsFailoverActive: isFailover,
            EffectiveProvider: effective.ProviderName,
            FailoverReason: failoverReason,
            FallbackChain: chain.Select(c => c.ProviderName).ToList(),
            AllCloudQuotasExhausted: allCloudExhausted
        );
    }

    private AiProviderOptionDto BuildOption(string name, ProviderEndpointConfig cfg, string effectiveName, string notes)
    {
        var resolved = ResolveProviderConfig(name, isPrimary: name.Equals(_settings.Provider ?? "Gemini", StringComparison.OrdinalIgnoreCase));
        var isConfigured = name.Equals("Ollama", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(resolved.ApiKey);
        var isActive = name.Equals(effectiveName, StringComparison.OrdinalIgnoreCase);

        var now = DateTimeOffset.UtcNow;
        var isQuotaExhausted = false;
        DateTimeOffset? cooldownUntil = null;
        string? quotaMsg = null;

        if (ProviderCooldowns.TryGetValue(name, out var cd) && cd.CooldownUntil > now)
        {
            isQuotaExhausted = true;
            cooldownUntil = cd.CooldownUntil;
            var minsLeft = Math.Max(1, (int)Math.Ceiling((cd.CooldownUntil - now).TotalMinutes));
            quotaMsg = $"Tokens/quota exhausted ({cd.Reason}) — retries in ~{minsLeft}m";
        }

        return new AiProviderOptionDto(
            Name: name,
            DefaultModel: cfg.ModelId,
            Endpoint: cfg.Endpoint,
            IsFreeTier: cfg.IsFreeTierAvailable,
            ZeroLocalRam: cfg.ZeroLocalRam,
            IsConfigured: isConfigured,
            IsActive: isActive,
            Notes: notes,
            IsQuotaExhausted: isQuotaExhausted,
            QuotaCooldownUntil: cooldownUntil,
            QuotaStatusMessage: quotaMsg
        );
    }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        string? preferredProvider = null;
        if (options?.AdditionalProperties != null &&
            options.AdditionalProperties.TryGetValue("PreferredProvider", out var prefObj) &&
            prefObj is string prefStr &&
            !string.IsNullOrWhiteSpace(prefStr))
        {
            preferredProvider = prefStr.Trim();
        }

        var chain = BuildConfiguredProviderChain(preferredProvider);
        var primaryName = (!string.IsNullOrWhiteSpace(preferredProvider) && !preferredProvider.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            ? ResolveProviderConfig(preferredProvider, isPrimary: false).ProviderName
            : ResolveProviderConfig(_settings.Provider ?? "Gemini", isPrimary: true).ProviderName;

        if (chain.Count == 0)
        {
            var fallbackText =
                $"[POS.AI Offline ML.NET Mode — No Cloud API Key Set Yet] " +
                $"Add free GEMINI_API_KEY and/or GROQ_API_KEY to POS/.env to activate live native tool-calling.";

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, fallbackText))
            {
                ModelId = "offline-mlnet",
                AdditionalProperties = new AdditionalPropertiesDictionary
                {
                    ["ProviderUsed"] = "Offline ML.NET",
                    ["IsFailover"] = false
                }
            };
        }

        var msgList = messages.ToList();
        var serializedMessages = SerializeMessages(msgList);
        var serializedTools = SerializeTools(options?.Tools);

        string? lastError = null;
        string? failoverReason = null;
        var hitAnyQuotaLimit = false;

        foreach (var candidate in chain)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("PosAiLlmClient");
                using var req = new HttpRequestMessage(HttpMethod.Post, candidate.Endpoint);

                if (!string.IsNullOrWhiteSpace(candidate.ApiKey))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", candidate.ApiKey);
                }

                var payload = new Dictionary<string, object?>
                {
                    ["model"] = candidate.IsPrimary && !string.IsNullOrWhiteSpace(options?.ModelId)
                        ? options!.ModelId
                        : candidate.ModelId,
                    ["messages"] = serializedMessages,
                    ["temperature"] = options?.Temperature ?? 0.2f
                };

                if (serializedTools.Count > 0)
                {
                    payload["tools"] = serializedTools;
                    payload["tool_choice"] = "auto";
                }

                req.Content = JsonContent.Create(payload, options: SerializerOptions);

                using var resp = await client.SendAsync(req, cancellationToken);
                var rawJson = await resp.Content.ReadAsStringAsync(cancellationToken);

                if (!resp.IsSuccessStatusCode)
                {
                    var statusCode = (int)resp.StatusCode;
                    var isQuotaOrRateLimit = resp.StatusCode == HttpStatusCode.TooManyRequests ||
                                             resp.StatusCode == HttpStatusCode.PaymentRequired ||
                                             rawJson.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                                             rawJson.Contains("rate_limit", StringComparison.OrdinalIgnoreCase) ||
                                             rawJson.Contains("tokens per", StringComparison.OrdinalIgnoreCase);

                    lastError = $"{candidate.ProviderName} HTTP {statusCode}";

                    if (isQuotaOrRateLimit)
                    {
                        hitAnyQuotaLimit = true;
                        var cooldownMins = Math.Max(1, _settings.QuotaCooldownMinutes);
                        ProviderCooldowns[candidate.ProviderName] = (
                            DateTimeOffset.UtcNow.AddMinutes(cooldownMins),
                            $"HTTP {statusCode} Token/Quota Limit"
                        );
                        failoverReason = $"{candidate.ProviderName} tokens exhausted (HTTP {statusCode}) — switched automatically to backup (retries in ~{cooldownMins}m)";
                        _logger.LogWarning(
                            "Provider {Provider} hit quota/rate limit (HTTP {Status}). Cooling down for {Mins}m and failing over...",
                            candidate.ProviderName, statusCode, cooldownMins);
                    }
                    else
                    {
                        failoverReason = $"{candidate.ProviderName} returned HTTP {statusCode}; auto-switched to backup";
                        _logger.LogWarning(
                            "Provider {Provider} failed with HTTP {Status}: {Body}. Attempting failover...",
                            candidate.ProviderName, statusCode, rawJson);
                    }

                    continue;
                }

                // Success! Clear any prior cooldown for this provider
                ProviderCooldowns.TryRemove(candidate.ProviderName, out _);

                var assistantMessage = ParseAssistantResponseMessage(rawJson);
                var usedFailover = !candidate.ProviderName.Equals(primaryName, StringComparison.OrdinalIgnoreCase);

                // If primary was already in cooldown before this call, still surface a clear quota banner!
                if (usedFailover && string.IsNullOrWhiteSpace(failoverReason) &&
                    ProviderCooldowns.TryGetValue(primaryName, out var prevCd) && prevCd.CooldownUntil > DateTimeOffset.UtcNow)
                {
                    hitAnyQuotaLimit = true;
                    var minsLeft = Math.Max(1, (int)Math.Ceiling((prevCd.CooldownUntil - DateTimeOffset.UtcNow).TotalMinutes));
                    failoverReason = $"{primaryName} tokens exhausted — running on {candidate.ProviderName} backup (retries in ~{minsLeft}m)";
                }

                return new ChatResponse(assistantMessage)
                {
                    ModelId = candidate.ModelId,
                    AdditionalProperties = new AdditionalPropertiesDictionary
                    {
                        ["ProviderUsed"] = candidate.ProviderName,
                        ["IsFailover"] = usedFailover,
                        ["FailoverReason"] = usedFailover ? failoverReason : null,
                        ["IsQuotaWarning"] = hitAnyQuotaLimit
                    }
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = $"{candidate.ProviderName}: {ex.Message}";
                failoverReason = $"{candidate.ProviderName} unreachable ({ex.Message}); auto-switched to backup";
                _logger.LogWarning(ex, "Provider {Provider} threw exception; attempting failover to next provider.", candidate.ProviderName);
            }
        }

        var exhaustedBanner = hitAnyQuotaLimit
            ? $"Token quota exhausted on configured cloud provider(s) ({lastError}). Running on Offline ML.NET Safety Net."
            : $"Cloud AI temporarily unavailable ({lastError}). Running on Offline ML.NET Safety Net.";

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, exhaustedBanner))
        {
            ModelId = "offline-mlnet-fallback",
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["ProviderUsed"] = "Offline ML.NET",
                ["IsFailover"] = true,
                ["FailoverReason"] = exhaustedBanner,
                ["IsQuotaWarning"] = hitAnyQuotaLimit,
                ["AllCloudProvidersFailed"] = true,
                ["AllCloudQuotasExhausted"] = hitAnyQuotaLimit
            }
        };
    }

    private static List<object> SerializeMessages(List<ChatMessage> messages)
    {
        var result = new List<object>();

        foreach (var msg in messages)
        {
            if (msg.Role == ChatRole.Tool)
            {
                var toolResults = msg.Contents.OfType<FunctionResultContent>().ToList();
                foreach (var tr in toolResults)
                {
                    var contentStr = tr.Result is string s
                        ? s
                        : JsonSerializer.Serialize(tr.Result ?? new { ok = true }, SerializerOptions);

                    result.Add(new
                    {
                        role = "tool",
                        tool_call_id = tr.CallId,
                        content = contentStr
                    });
                }
                continue;
            }

            if (msg.Role == ChatRole.Assistant)
            {
                var calls = msg.Contents.OfType<FunctionCallContent>().ToList();
                if (calls.Count > 0)
                {
                    result.Add(new
                    {
                        role = "assistant",
                        content = string.IsNullOrWhiteSpace(msg.Text) ? (string?)null : msg.Text,
                        tool_calls = calls.Select(c =>
                        {
                            var tcObj = new Dictionary<string, object?>
                            {
                                ["id"] = c.CallId,
                                ["type"] = "function",
                                ["function"] = new
                                {
                                    name = c.Name,
                                    arguments = JsonSerializer.Serialize(c.Arguments ?? new Dictionary<string, object?>(), SerializerOptions)
                                }
                            };

                            if (c.AdditionalProperties != null &&
                                c.AdditionalProperties.TryGetValue("extra_content", out var extraContent) &&
                                extraContent != null)
                            {
                                tcObj["extra_content"] = extraContent;
                            }

                            return tcObj;
                        }).ToList()
                    });
                    continue;
                }
            }

            var roleStr = msg.Role == ChatRole.System
                ? "system"
                : (msg.Role == ChatRole.Assistant ? "assistant" : "user");

            var imageParts = msg.Contents.OfType<DataContent>().ToList();
            if (roleStr == "user" && imageParts.Count > 0)
            {
                var contentParts = new List<object>();
                if (!string.IsNullOrWhiteSpace(msg.Text))
                {
                    contentParts.Add(new { type = "text", text = msg.Text });
                }
                foreach (var img in imageParts)
                {
                    var mime = string.IsNullOrWhiteSpace(img.MediaType) ? "image/jpeg" : img.MediaType;
                    var b64 = Convert.ToBase64String(img.Data.ToArray());
                    contentParts.Add(new
                    {
                        type = "image_url",
                        image_url = new { url = $"data:{mime};base64,{b64}" }
                    });
                }

                result.Add(new
                {
                    role = roleStr,
                    content = contentParts
                });
                continue;
            }

            result.Add(new
            {
                role = roleStr,
                content = msg.Text ?? string.Empty
            });
        }

        return result;
    }

    private static List<object> SerializeTools(IList<AITool>? tools)
    {
        var list = new List<object>();
        if (tools == null || tools.Count == 0)
            return list;

        foreach (var tool in tools.OfType<AIFunction>())
        {
            list.Add(new
            {
                type = "function",
                function = new
                {
                    name = tool.Name,
                    description = tool.Description ?? string.Empty,
                    parameters = SanitizeJsonSchemaForCloudProviders(tool.JsonSchema)
                }
            });
        }

        return list;
    }

    /// <summary>
    /// Normalizes .NET AIFunction JSON Schemas so Google Gemini, Groq, and OpenAI all accept them cleanly:
    /// converts nullable union types like ["string", "null"] -> "string" and strips unsupported format/default metadata.
    /// </summary>
    private static Dictionary<string, object?> SanitizeJsonSchemaForCloudProviders(JsonElement schema)
    {
        var result = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>()
        };

        if (schema.ValueKind != JsonValueKind.Object)
            return result;

        if (schema.TryGetProperty("properties", out var propsEl) && propsEl.ValueKind == JsonValueKind.Object)
        {
            var props = new Dictionary<string, object?>();
            foreach (var prop in propsEl.EnumerateObject())
            {
                props[prop.Name] = SanitizePropertySchema(prop.Value);
            }
            result["properties"] = props;
        }

        if (schema.TryGetProperty("required", out var reqEl) && reqEl.ValueKind == JsonValueKind.Array)
        {
            var reqList = reqEl.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .ToList();
            if (reqList.Count > 0)
            {
                result["required"] = reqList;
            }
        }

        return result;
    }

    private static Dictionary<string, object?> SanitizePropertySchema(JsonElement el)
    {
        var propObj = new Dictionary<string, object?>();
        if (el.ValueKind != JsonValueKind.Object)
        {
            propObj["type"] = "string";
            return propObj;
        }

        string resolvedType = "string";
        if (el.TryGetProperty("type", out var typeEl))
        {
            if (typeEl.ValueKind == JsonValueKind.String)
            {
                resolvedType = typeEl.GetString() ?? "string";
            }
            else if (typeEl.ValueKind == JsonValueKind.Array)
            {
                resolvedType = typeEl.EnumerateArray()
                    .Where(t => t.ValueKind == JsonValueKind.String)
                    .Select(t => t.GetString()!)
                    .FirstOrDefault(t => !t.Equals("null", StringComparison.OrdinalIgnoreCase)) ?? "string";
            }
        }

        propObj["type"] = resolvedType;

        if (el.TryGetProperty("description", out var descEl) && descEl.ValueKind == JsonValueKind.String)
        {
            var desc = descEl.GetString();
            if (!string.IsNullOrWhiteSpace(desc))
                propObj["description"] = desc;
        }

        if (el.TryGetProperty("enum", out var enumEl) && enumEl.ValueKind == JsonValueKind.Array)
        {
            var vals = enumEl.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList();
            if (vals.Count > 0) propObj["enum"] = vals;
        }

        if (resolvedType == "array")
        {
            propObj["items"] = el.TryGetProperty("items", out var itemsEl)
                ? SanitizePropertySchema(itemsEl)
                : new Dictionary<string, object?> { ["type"] = "string" };
        }

        return propObj;
    }

    private static ChatMessage ParseAssistantResponseMessage(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        var messageEl = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
        var contents = new List<AIContent>();

        if (messageEl.TryGetProperty("content", out var contentEl) &&
            contentEl.ValueKind == JsonValueKind.String)
        {
            var text = contentEl.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                contents.Add(new TextContent(text));
            }
        }

        if (messageEl.TryGetProperty("tool_calls", out var toolCallsEl) &&
            toolCallsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var tc in toolCallsEl.EnumerateArray())
            {
                var callId = tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                    ? idEl.GetString() ?? Guid.NewGuid().ToString("N")
                    : Guid.NewGuid().ToString("N");

                var fnEl = tc.GetProperty("function");
                var fnName = fnEl.GetProperty("name").GetString() ?? string.Empty;
                var argsDict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

                if (fnEl.TryGetProperty("arguments", out var argsEl))
                {
                    if (argsEl.ValueKind == JsonValueKind.String)
                    {
                        var argStr = argsEl.GetString();
                        if (!string.IsNullOrWhiteSpace(argStr))
                        {
                            try
                            {
                                using var argDoc = JsonDocument.Parse(argStr);
                                if (argDoc.RootElement.ValueKind == JsonValueKind.Object)
                                {
                                    foreach (var prop in argDoc.RootElement.EnumerateObject())
                                    {
                                        argsDict[prop.Name] = ExtractJsonValue(prop.Value);
                                    }
                                }
                            }
                            catch
                            {
                                // Ignore malformed argument strings safely
                            }
                        }
                    }
                    else if (argsEl.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in argsEl.EnumerateObject())
                        {
                            argsDict[prop.Name] = ExtractJsonValue(prop.Value);
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(fnName))
                {
                    var callContent = new FunctionCallContent(callId, fnName, argsDict);
                    if (tc.TryGetProperty("extra_content", out var extraEl))
                    {
                        callContent.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                        callContent.AdditionalProperties["extra_content"] = extraEl.Clone();
                    }
                    contents.Add(callContent);
                }
            }
        }

        if (contents.Count == 0)
        {
            contents.Add(new TextContent(string.Empty));
        }

        return new ChatMessage(ChatRole.Assistant, contents);
    }

    private static object? ExtractJsonValue(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => el.GetRawText()
    };

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceType.IsInstanceOfType(this))
            return this;
        return null;
    }

    public void Dispose()
    {
    }
}
