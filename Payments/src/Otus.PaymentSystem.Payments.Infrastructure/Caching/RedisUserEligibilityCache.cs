using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Otus.PaymentSystem.Payments.Application.Abstractions;
using StackExchange.Redis;

namespace Otus.PaymentSystem.Payments.Infrastructure.Caching;

public sealed class RedisUserEligibilityCache(
    IConfiguration configuration,
    ILogger<RedisUserEligibilityCache> logger) : IUserEligibilityCache
{
    private readonly Lazy<ConnectionMultiplexer> _connection = new(() =>
    {
        var options = ConfigurationOptions.Parse(configuration["Redis:ConnectionString"] ?? "localhost:6379");
        options.AbortOnConnectFail = false;
        return ConnectionMultiplexer.Connect(options);
    });

    public async Task<bool?> GetAsync(Guid userId, CancellationToken ct = default)
    {
        try
        {
            var value = await _connection.Value.GetDatabase().StringGetAsync($"user:{userId}");
            return value.HasValue ? value == "1" : null;
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Redis read failed for recipient {RecipientUserId}; falling back to Identity", userId);
            return null;
        }
    }

    public async Task SetAsync(Guid userId, bool eligible, CancellationToken ct = default)
    {
        try
        {
            await _connection.Value.GetDatabase().StringSetAsync(
                $"user:{userId}",
                eligible ? "1" : "0",
                TimeSpan.FromSeconds(eligible ? 60 : 10));
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Redis write failed for recipient {RecipientUserId}", userId);
        }
    }
}
