using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using POS.AI.Configuration;
using POS.AI.Models;
using POS.Domain.Entities;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.Storage;

public interface IAiFileStorageProvider
{
    bool IsCloudinaryConfigured();
    Task<AiAttachmentSummaryDto?> SaveAttachmentAsync(
        string fileName,
        string contentType,
        byte[] fileBytes,
        string? extractedTextPreview,
        Guid? sessionId = null,
        Guid? messageId = null,
        CancellationToken cancellationToken = default);
    Task LinkAttachmentToMessageAsync(
        Guid attachmentId,
        Guid sessionId,
        Guid messageId,
        CancellationToken cancellationToken = default);
    Task<(byte[] Bytes, string ContentType, string FileName)?> DownloadAttachmentAsync(
        Guid attachmentId,
        CancellationToken cancellationToken = default);
    Task<Dictionary<Guid, AiAttachmentSummaryDto>> GetAttachmentsForSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default);
}

public class CloudinaryAiFileStorageProvider : IAiFileStorageProvider
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IAiChatAttachmentRepository _attachmentRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly AiSettings _settings;
    private readonly ILogger<CloudinaryAiFileStorageProvider> _logger;

    public CloudinaryAiFileStorageProvider(
        IHttpClientFactory httpClientFactory,
        IAiChatAttachmentRepository attachmentRepository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        IOptions<AiSettings> settings,
        ILogger<CloudinaryAiFileStorageProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _attachmentRepository = attachmentRepository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
        _settings = settings.Value;
        _logger = logger;
    }

    public (string? CloudName, string? ApiKey, string? ApiSecret, string BaseFolder) ResolveCloudinaryCredentials()
    {
        var cfg = _settings.Cloudinary ?? new CloudinaryStorageConfig();
        var cloudName = FirstNonEmpty(cfg.CloudName, Environment.GetEnvironmentVariable("CLOUDINARY_CLOUD_NAME"));
        var apiKey = FirstNonEmpty(cfg.ApiKey, Environment.GetEnvironmentVariable("CLOUDINARY_API_KEY"));
        var apiSecret = FirstNonEmpty(cfg.ApiSecret, Environment.GetEnvironmentVariable("CLOUDINARY_API_SECRET"));
        var baseFolder = FirstNonEmpty(Environment.GetEnvironmentVariable("CLOUDINARY_BASE_FOLDER"), cfg.BaseFolder, "retailos-ai")!;

        // Also support standard single-line CLOUDINARY_URL=cloudinary://<api_key>:<api_secret>@<cloud_name>
        var cloudUrl = Environment.GetEnvironmentVariable("CLOUDINARY_URL");
        if ((string.IsNullOrWhiteSpace(cloudName) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiSecret)) &&
            !string.IsNullOrWhiteSpace(cloudUrl) &&
            cloudUrl.StartsWith("cloudinary://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(cloudUrl.Trim(), UriKind.Absolute, out var uri))
            {
                var userInfoParts = uri.UserInfo.Split(':', 2);
                if (userInfoParts.Length == 2)
                {
                    apiKey ??= Uri.UnescapeDataString(userInfoParts[0]);
                    apiSecret ??= Uri.UnescapeDataString(userInfoParts[1]);
                    cloudName ??= uri.Host;
                }
            }
        }

        return (cloudName, apiKey, apiSecret, baseFolder.Trim('/'));
    }

    public bool IsCloudinaryConfigured()
    {
        var (cloud, key, secret, _) = ResolveCloudinaryCredentials();
        return !string.IsNullOrWhiteSpace(cloud) && !string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(secret);
    }

    public static string ResolveCloudinaryResourceType(string contentType, string fileName)
    {
        var mime = (contentType ?? string.Empty).ToLowerInvariant();
        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        if (mime.StartsWith("image/") || ext is ".jpg" or ".jpeg" or ".png" or ".webp")
            return "image";
        // Always use "raw" for PDF, CSV, DOCX, TXT so Cloudinary free accounts never block document delivery!
        return "raw";
    }

    public static string ComputeCloudinarySignature(IDictionary<string, string> parameters, string apiSecret)
    {
        var sorted = parameters
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key}={kv.Value}");

        var toSign = string.Join("&", sorted) + apiSecret;
        var hashBytes = SHA1.HashData(Encoding.UTF8.GetBytes(toSign));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    public async Task<AiAttachmentSummaryDto?> SaveAttachmentAsync(
        string fileName,
        string contentType,
        byte[] fileBytes,
        string? extractedTextPreview,
        Guid? sessionId = null,
        Guid? messageId = null,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue || fileBytes.Length == 0)
            return null;

        var userId = _tenantContext.UserId.Value;
        var safeFileName = SanitizeFileName(fileName);
        var resourceType = ResolveCloudinaryResourceType(contentType, safeFileName);
        var previewClip = string.IsNullOrWhiteSpace(extractedTextPreview)
            ? null
            : (extractedTextPreview.Length > 980 ? extractedTextPreview[..980] : extractedTextPreview);

        string providerUsed = "Postgres";
        string? publicId = null;
        string? storageUrl = null;
        byte[]? fallbackBytes = fileBytes;

        var (cloudName, apiKey, apiSecret, baseFolder) = ResolveCloudinaryCredentials();
        if (!string.IsNullOrWhiteSpace(cloudName) &&
            !string.IsNullOrWhiteSpace(apiKey) &&
            !string.IsNullOrWhiteSpace(apiSecret))
        {
            var tenantSeg = _tenantContext.TenantId?.ToString("N") ?? "global";
            var folder = $"{baseFolder}/{tenantSeg}/{userId:N}/{DateTimeOffset.UtcNow:yyyy-MM}";
            var stem = Path.GetFileNameWithoutExtension(safeFileName);
            var ext = Path.GetExtension(safeFileName);
            // For raw resources, Cloudinary preserves extension in public_id for clean downloads
            var desiredPublicId = resourceType == "raw"
                ? $"{Guid.NewGuid():N}_{stem}{ext}"
                : $"{Guid.NewGuid():N}_{stem}";

            var uploadRes = await UploadToCloudinaryAsync(
                cloudName!, apiKey!, apiSecret!, resourceType, folder, desiredPublicId, safeFileName, contentType, fileBytes, cancellationToken);

            if (uploadRes.Success)
            {
                providerUsed = "Cloudinary";
                publicId = uploadRes.PublicId;
                storageUrl = uploadRes.SecureUrl;
                fallbackBytes = null; // Keep Neon PostgreSQL lean!
            }
            else
            {
                _logger.LogWarning("Cloudinary upload failed ({Reason}); falling back to PostgreSQL attachment storage.", uploadRes.Error);
            }
        }

        var entity = new AiChatAttachment
        {
            TenantId = _tenantContext.TenantId,
            UserId = userId,
            SessionId = sessionId,
            MessageId = messageId,
            FileName = safeFileName,
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            FileSizeBytes = fileBytes.LongLength,
            StorageProvider = providerUsed,
            CloudinaryPublicId = publicId,
            CloudinaryResourceType = providerUsed == "Cloudinary" ? resourceType : null,
            StorageUrl = storageUrl,
            FallbackFileBytes = fallbackBytes,
            ExtractedTextPreview = previewClip,
            CreatedAt = DateTimeOffset.UtcNow
        };

        await _attachmentRepository.AddAsync(entity);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return ToSummaryDto(entity);
    }

    public async Task LinkAttachmentToMessageAsync(
        Guid attachmentId,
        Guid sessionId,
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue) return;
        var userId = _tenantContext.UserId.Value;

        var list = await SafeToListAsync(
            _attachmentRepository.GetQueryable().Where(a => a.Id == attachmentId && a.UserId == userId),
            cancellationToken);
        var att = list.FirstOrDefault();
        if (att == null) return;

        att.SessionId = sessionId;
        att.MessageId = messageId;
        _attachmentRepository.Update(att);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<(byte[] Bytes, string ContentType, string FileName)?> DownloadAttachmentAsync(
        Guid attachmentId,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue)
            return null;

        var userId = _tenantContext.UserId.Value;
        var matches = await SafeToListAsync(
            _attachmentRepository.GetQueryable().Where(a => a.Id == attachmentId && a.UserId == userId),
            cancellationToken);
        var att = matches.FirstOrDefault();
        if (att == null)
            return null;

        if (att.FallbackFileBytes is { Length: > 0 })
        {
            return (att.FallbackFileBytes, att.ContentType, att.FileName);
        }

        if (!string.IsNullOrWhiteSpace(att.StorageUrl))
        {
            try
            {
                var client = _httpClientFactory.CreateClient("PosAiLlmClient");
                using var resp = await client.GetAsync(att.StorageUrl, cancellationToken);
                if (resp.IsSuccessStatusCode)
                {
                    var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
                    return (bytes, att.ContentType, att.FileName);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to proxy attachment {AttachmentId} from Cloudinary.", attachmentId);
            }
        }

        return null;
    }

    public async Task<Dictionary<Guid, AiAttachmentSummaryDto>> GetAttachmentsForSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue)
            return [];

        var userId = _tenantContext.UserId.Value;
        var list = await SafeToListAsync(
            _attachmentRepository.GetQueryable()
                .Where(a => a.SessionId == sessionId && a.UserId == userId && a.MessageId != null),
            cancellationToken);

        var dict = new Dictionary<Guid, AiAttachmentSummaryDto>();
        foreach (var att in list)
        {
            if (att.MessageId.HasValue)
            {
                dict[att.MessageId.Value] = ToSummaryDto(att);
            }
        }
        return dict;
    }

    private async Task<(bool Success, string? PublicId, string? SecureUrl, string? Error)> UploadToCloudinaryAsync(
        string cloudName,
        string apiKey,
        string apiSecret,
        string resourceType,
        string folder,
        string publicId,
        string fileName,
        string contentType,
        byte[] fileBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var signParams = new Dictionary<string, string>
            {
                ["folder"] = folder,
                ["public_id"] = publicId,
                ["timestamp"] = timestamp
            };
            var signature = ComputeCloudinarySignature(signParams, apiSecret);

            var endpoint = $"https://api.cloudinary.com/v1_1/{Uri.EscapeDataString(cloudName)}/{resourceType}/upload";
            using var form = new MultipartFormDataContent();
            var fileContent = new ByteArrayContent(fileBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

            form.Add(fileContent, "file", fileName);
            form.Add(new StringContent(apiKey), "api_key");
            form.Add(new StringContent(timestamp), "timestamp");
            form.Add(new StringContent(folder), "folder");
            form.Add(new StringContent(publicId), "public_id");
            form.Add(new StringContent(signature), "signature");

            var client = _httpClientFactory.CreateClient("PosAiLlmClient");
            using var resp = await client.PostAsync(endpoint, form, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);

            if (!resp.IsSuccessStatusCode)
            {
                return (false, null, null, $"HTTP {(int)resp.StatusCode}: {body}");
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var returnedPublicId = root.TryGetProperty("public_id", out var pidEl) ? pidEl.GetString() : publicId;
            var secureUrl = root.TryGetProperty("secure_url", out var urlEl) ? urlEl.GetString() : null;

            return (!string.IsNullOrWhiteSpace(secureUrl), returnedPublicId, secureUrl, null);
        }
        catch (Exception ex)
        {
            return (false, null, null, ex.Message);
        }
    }

    private static AiAttachmentSummaryDto ToSummaryDto(AiChatAttachment att)
    {
        var isImage = att.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
        return new AiAttachmentSummaryDto(
            Id: att.Id,
            FileName: att.FileName,
            ContentType: att.ContentType,
            FileSizeBytes: att.FileSizeBytes,
            StorageProvider: att.StorageProvider,
            DownloadUrl: $"/api/ai/attachments/{att.Id}",
            PreviewUrl: isImage && att.StorageProvider == "Cloudinary" ? att.StorageUrl : null
        );
    }

    private static string SanitizeFileName(string raw)
    {
        var baseName = Path.GetFileName((raw ?? "document").Trim());
        var cleaned = Regex.Replace(baseName, @"[^A-Za-z0-9._\-]", "_");
        return string.IsNullOrWhiteSpace(cleaned) ? "document" : (cleaned.Length > 120 ? cleaned[^120..] : cleaned);
    }

    private static string? FirstNonEmpty(params string?[] candidates)
        => candidates.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s) && !s.Contains("${"))?.Trim();

    private static async Task<List<T>> SafeToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
        => query.Provider is IAsyncQueryProvider ? await query.ToListAsync(cancellationToken) : query.ToList();
}
