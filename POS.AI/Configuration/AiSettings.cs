namespace POS.AI.Configuration;

public class AiSettings
{
    public const string SectionName = "AiSettings";

    /// <summary>
    /// Active LLM provider: "Gemini" | "Groq" | "GitHubModels" | "OpenAI" | "Ollama"
    /// Defaults to "Gemini" (Free Cloud Tier, 0 MB local RAM).
    /// </summary>
    public string Provider { get; set; } = "Gemini";

    /// <summary>
    /// API Key for the selected provider (or configured per-provider below).
    /// Can also be set via environment variables: GEMINI_API_KEY, GROQ_API_KEY, GITHUB_TOKEN, OPENAI_API_KEY.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Optional model override. If empty, uses the provider's recommended default model.
    /// </summary>
    public string? ModelId { get; set; }

    /// <summary>
    /// Optional custom endpoint override.
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// Directory where trained ML.NET .zip model artifacts are saved.
    /// </summary>
    public string ModelsDirectory { get; set; } = "TrainedModels";

    /// <summary>
    /// Ordered list of backup providers to fail over to automatically when the primary hits
    /// HTTP 429 (daily/per-minute quota limit), 5xx, or a network error.
    /// </summary>
    public List<string> FallbackProviders { get; set; } = ["Groq", "GitHubModels"];

    /// <summary>
    /// How many minutes to cool down a rate-limited provider before retrying it as primary.
    /// </summary>
    public int QuotaCooldownMinutes { get; set; } = 10;

    /// <summary>
    /// Automatically retrain the 3 custom ML.NET models on a background schedule as POS data grows.
    /// </summary>
    public bool EnableScheduledMlRetraining { get; set; } = true;

    /// <summary>
    /// Hours between scheduled ML.NET background retraining runs (default 24h).
    /// </summary>
    public int ScheduledMlRetrainIntervalHours { get; set; } = 24;

    public ProviderEndpointConfig Gemini { get; set; } = new()
    {
        Endpoint = "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
        ModelId = "gemini-3.5-flash-lite",
        EnvKeyName = "GEMINI_API_KEY",
        IsFreeTierAvailable = true,
        ZeroLocalRam = true
    };

    public ProviderEndpointConfig Groq { get; set; } = new()
    {
        Endpoint = "https://api.groq.com/openai/v1/chat/completions",
        ModelId = "openai/gpt-oss-120b",
        EnvKeyName = "GROQ_API_KEY",
        IsFreeTierAvailable = true,
        ZeroLocalRam = true
    };

    public ProviderEndpointConfig GitHubModels { get; set; } = new()
    {
        Endpoint = "https://models.inference.ai.azure.com/chat/completions",
        ModelId = "gpt-4o-mini",
        EnvKeyName = "GITHUB_TOKEN",
        IsFreeTierAvailable = true,
        ZeroLocalRam = true
    };

    public ProviderEndpointConfig OpenAI { get; set; } = new()
    {
        Endpoint = "https://api.openai.com/v1/chat/completions",
        ModelId = "gpt-4o-mini",
        EnvKeyName = "OPENAI_API_KEY",
        IsFreeTierAvailable = false,
        ZeroLocalRam = true
    };

    public ProviderEndpointConfig Ollama { get; set; } = new()
    {
        Endpoint = "http://localhost:11434/v1/chat/completions",
        ModelId = "llama3.2",
        EnvKeyName = "",
        IsFreeTierAvailable = true,
        ZeroLocalRam = false
    };

    public CloudinaryStorageConfig Cloudinary { get; set; } = new();
}

public class CloudinaryStorageConfig
{
    public string? CloudName { get; set; }
    public string? ApiKey { get; set; }
    public string? ApiSecret { get; set; }
    public string BaseFolder { get; set; } = "retailos-ai";
}

public class ProviderEndpointConfig
{
    public string Endpoint { get; set; } = string.Empty;
    public string ModelId { get; set; } = string.Empty;
    public string? ApiKey { get; set; }
    public string EnvKeyName { get; set; } = string.Empty;
    public bool IsFreeTierAvailable { get; set; }
    public bool ZeroLocalRam { get; set; }
}
