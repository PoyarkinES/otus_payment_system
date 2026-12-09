using System.Collections.Concurrent;
using Otus.PaymentSystem.Payments.Application.Abstractions;

namespace Otus.PaymentSystem.Payments.Infrastructure.Caching;

public sealed class InMemoryUserEligibilityCache(TimeProvider timeProvider) : IUserEligibilityCache
{
    private readonly ConcurrentDictionary<Guid, (bool Eligible, DateTimeOffset ExpiresAt)> _entries = new();

    public Task<bool?> GetAsync(Guid userId, CancellationToken ct = default)
    {
        if (_entries.TryGetValue(userId, out var entry) && entry.ExpiresAt > timeProvider.GetUtcNow())
            return Task.FromResult<bool?>(entry.Eligible);

        _entries.TryRemove(userId, out _);
        return Task.FromResult<bool?>(null);
    }

    public Task SetAsync(Guid userId, bool eligible, CancellationToken ct = default)
    {
        _entries[userId] = (eligible, timeProvider.GetUtcNow().AddSeconds(eligible ? 60 : 10));
        return Task.CompletedTask;
    }
}
