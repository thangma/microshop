using System.Text.Json;
using Shop.Modules.Catalog.Contracts;
using StackExchange.Redis;

namespace Shop.Modules.Catalog.Caching;

/// <summary>Redis-backed product cache: key <c>catalog:product:{id}</c>, TTL 5 minutes.</summary>
internal sealed class RedisProductCache(IConnectionMultiplexer redis) : IProductCache
{
    private static readonly TimeSpan _ttl = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public async Task<ProductDto?> GetAsync(Guid productId, CancellationToken cancellationToken)
    {
        RedisValue value = await redis.GetDatabase().StringGetAsync(Key(productId)).ConfigureAwait(false);

        return value.IsNullOrEmpty
            ? null
            : JsonSerializer.Deserialize<ProductDto>(value.ToString(), _json);
    }

    /// <inheritdoc />
    public Task StoreAsync(ProductDto product, CancellationToken cancellationToken) =>
        redis.GetDatabase().StringSetAsync(Key(product.Id), JsonSerializer.Serialize(product, _json), _ttl);

    /// <inheritdoc />
    public Task EvictAsync(Guid productId, CancellationToken cancellationToken) =>
        redis.GetDatabase().KeyDeleteAsync(Key(productId));

    private static RedisKey Key(Guid productId) => $"catalog:product:{productId}";
}
