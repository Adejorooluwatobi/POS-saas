using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using POS.AI.Models;
using POS.Domain.Entities;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.History;

public interface IAiChatHistoryService
{
    Task<List<AiChatSessionSummaryDto>> ListSessionsAsync(string? search = null, int limit = 30, CancellationToken cancellationToken = default);
    Task<AiChatSessionDetailDto?> GetSessionDetailAsync(Guid sessionId, CancellationToken cancellationToken = default);
    Task<Guid?> SaveTurnAsync(Guid? sessionId, Guid? storeId, string userPrompt, CopilotChatResponseDto assistantResponse, CancellationToken cancellationToken = default);
    Task<bool> AppendMessageAsync(Guid sessionId, AppendAiChatMessageRequestDto request, CancellationToken cancellationToken = default);
    Task<bool> ArchiveSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);
    Task<int> ArchiveAllSessionsAsync(CancellationToken cancellationToken = default);
}

public class AiChatHistoryService : IAiChatHistoryService
{
    private readonly IAiChatSessionRepository _sessionRepository;
    private readonly IAiChatMessageRepository _messageRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public AiChatHistoryService(
        IAiChatSessionRepository sessionRepository,
        IAiChatMessageRepository messageRepository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork)
    {
        _sessionRepository = sessionRepository;
        _messageRepository = messageRepository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
    }

    public async Task<List<AiChatSessionSummaryDto>> ListSessionsAsync(
        string? search = null,
        int limit = 30,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue)
            return [];

        var userId = _tenantContext.UserId.Value;
        var take = Math.Clamp(limit <= 0 ? 30 : limit, 1, 100);

        var query = _sessionRepository.GetQueryable()
            .Include(s => s.Messages)
            .Where(s => !s.IsArchived && s.UserId == userId);

        if (!_tenantContext.IsSuperAdmin && _tenantContext.TenantId.HasValue)
        {
            var tid = _tenantContext.TenantId.Value;
            query = query.Where(s => s.TenantId == tid);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim().ToLowerInvariant();
            query = query.Where(s =>
                s.Title.ToLower().Contains(q) ||
                s.Messages.Any(m => m.Content.ToLower().Contains(q)));
        }

        var sessions = await SafeToListAsync(
            query.OrderByDescending(s => s.UpdatedAt).Take(take),
            cancellationToken);

        return sessions.Select(s => new AiChatSessionSummaryDto(
            Id: s.Id,
            Title: s.Title,
            StoreId: s.StoreId,
            MessageCount: s.Messages.Count,
            CreatedAt: s.CreatedAt,
            UpdatedAt: s.UpdatedAt
        )).ToList();
    }

    public async Task<AiChatSessionDetailDto?> GetSessionDetailAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue)
            return null;

        var userId = _tenantContext.UserId.Value;
        var list = await SafeToListAsync(
            _sessionRepository.GetQueryable()
                .Include(s => s.Messages)
                .Where(s => s.Id == sessionId && !s.IsArchived && s.UserId == userId),
            cancellationToken);

        var session = list.FirstOrDefault();
        if (session == null)
            return null;

        var orderedMessages = session.Messages
            .OrderBy(m => m.CreatedAt)
            .Select(m => new AiChatMessageDto(
                Id: m.Id,
                Role: m.Role,
                Text: m.Content,
                Provider: m.ProviderUsed,
                Tools: DeserializeList<string>(m.ExecutedToolsJson),
                ActionCards: DeserializeList<object>(m.ActionCardsJson),
                CreatedAt: m.CreatedAt
            ))
            .ToList();

        return new AiChatSessionDetailDto(
            Id: session.Id,
            Title: session.Title,
            StoreId: session.StoreId,
            CreatedAt: session.CreatedAt,
            UpdatedAt: session.UpdatedAt,
            Messages: orderedMessages
        );
    }

    public async Task<Guid?> SaveTurnAsync(
        Guid? sessionId,
        Guid? storeId,
        string userPrompt,
        CopilotChatResponseDto assistantResponse,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue)
            return sessionId;

        var userId = _tenantContext.UserId.Value;
        var now = DateTimeOffset.UtcNow;

        AiChatSession? session = null;
        if (sessionId.HasValue && sessionId.Value != Guid.Empty)
        {
            var found = await SafeToListAsync(
                _sessionRepository.GetQueryable().Where(s => s.Id == sessionId.Value && !s.IsArchived && s.UserId == userId),
                cancellationToken);
            session = found.FirstOrDefault();
        }

        var isNew = session == null;
        if (session == null)
        {
            var cleanPrompt = (userPrompt ?? string.Empty).Trim();
            var title = cleanPrompt.Length > 60 ? cleanPrompt[..60] + "…" : (string.IsNullOrWhiteSpace(cleanPrompt) ? "RetailOS AI Chat" : cleanPrompt);

            session = new AiChatSession
            {
                TenantId = _tenantContext.TenantId,
                UserId = userId,
                StoreId = storeId ?? _tenantContext.StoreId,
                Title = title,
                IsArchived = false,
                CreatedAt = now,
                UpdatedAt = now
            };
            await _sessionRepository.AddAsync(session);
        }
        else
        {
            session.UpdatedAt = now.AddMilliseconds(5);
            _sessionRepository.Update(session);
        }

        var userMsg = new AiChatMessage
        {
            SessionId = session.Id,
            Role = "user",
            Content = userPrompt ?? string.Empty,
            CreatedAt = now
        };

        var assistantMsg = new AiChatMessage
        {
            SessionId = session.Id,
            Role = "assistant",
            Content = assistantResponse.Reply ?? string.Empty,
            ProviderUsed = assistantResponse.ProviderUsed,
            ExecutedToolsJson = assistantResponse.ExecutedTools.Count > 0
                ? JsonSerializer.Serialize(assistantResponse.ExecutedTools, JsonOptions)
                : null,
            ActionCardsJson = assistantResponse.ActionCards.Count > 0
                ? JsonSerializer.Serialize(assistantResponse.ActionCards, JsonOptions)
                : null,
            CreatedAt = now.AddMilliseconds(5)
        };

        await _messageRepository.AddAsync(userMsg);
        await _messageRepository.AddAsync(assistantMsg);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return session.Id;
    }

    public async Task<bool> AppendMessageAsync(
        Guid sessionId,
        AppendAiChatMessageRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue)
            return false;

        var userId = _tenantContext.UserId.Value;
        var found = await SafeToListAsync(
            _sessionRepository.GetQueryable().Where(s => s.Id == sessionId && !s.IsArchived && s.UserId == userId),
            cancellationToken);
        var session = found.FirstOrDefault();
        if (session == null)
            return false;

        var now = DateTimeOffset.UtcNow;
        var msg = new AiChatMessage
        {
            SessionId = session.Id,
            Role = string.IsNullOrWhiteSpace(request.Role) ? "assistant" : request.Role.Trim().ToLowerInvariant(),
            Content = request.Text ?? string.Empty,
            ProviderUsed = request.Provider,
            ExecutedToolsJson = request.Tools is { Count: > 0 } ? JsonSerializer.Serialize(request.Tools, JsonOptions) : null,
            ActionCardsJson = request.ActionCards is { Count: > 0 } ? JsonSerializer.Serialize(request.ActionCards, JsonOptions) : null,
            CreatedAt = now
        };

        session.UpdatedAt = now;
        _sessionRepository.Update(session);
        await _messageRepository.AddAsync(msg);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> ArchiveSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue)
            return false;

        var userId = _tenantContext.UserId.Value;
        var found = await SafeToListAsync(
            _sessionRepository.GetQueryable().Where(s => s.Id == sessionId && !s.IsArchived && s.UserId == userId),
            cancellationToken);
        var session = found.FirstOrDefault();
        if (session == null)
            return false;

        session.IsArchived = true;
        session.UpdatedAt = DateTimeOffset.UtcNow;
        _sessionRepository.Update(session);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> ArchiveAllSessionsAsync(CancellationToken cancellationToken = default)
    {
        if (!_tenantContext.UserId.HasValue)
            return 0;

        var userId = _tenantContext.UserId.Value;
        var query = _sessionRepository.GetQueryable()
            .Where(s => !s.IsArchived && s.UserId == userId);

        if (!_tenantContext.IsSuperAdmin && _tenantContext.TenantId.HasValue)
        {
            var tid = _tenantContext.TenantId.Value;
            query = query.Where(s => s.TenantId == tid);
        }

        var sessions = await SafeToListAsync(query, cancellationToken);
        if (sessions.Count == 0)
            return 0;

        var now = DateTimeOffset.UtcNow;
        foreach (var session in sessions)
        {
            session.IsArchived = true;
            session.UpdatedAt = now;
            _sessionRepository.Update(session);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return sessions.Count;
    }

    private static List<T> DeserializeList<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static async Task<List<T>> SafeToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
        => query is IAsyncEnumerable<T> ? await query.ToListAsync(cancellationToken) : query.ToList();
}
