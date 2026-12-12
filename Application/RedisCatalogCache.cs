using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using UniversityRegistration.Contracts;

namespace UniversityRegistration.Application;

// Narrow catalog owner: provider payload operations and atomic metadata share one connection.
public sealed class RedisCatalogCache : IDisposable
{
    readonly Lazy<Task<IConnectionMultiplexer>> connection;
    readonly RedisCache payloads;
    readonly ILogger<RedisCatalogCache> logger;
    readonly string prefix;
    public string GenerationKey => prefix + ":catalog:generation"; // No payload version and no TTL.

    public RedisCatalogCache(string configuration, string prefix, ILogger<RedisCatalogCache> logger)
    {
        this.prefix = prefix;
        this.logger = logger;
        ConfigurationOptions options;
        try { options = ConfigurationOptions.Parse(configuration); }
        catch (ArgumentException) { throw new InvalidOperationException("Catalog Redis connection configuration is invalid."); }
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 3000;
        options.AsyncTimeout = 3000;
        options.ConnectRetry = 0;
        connection = new(() => Connect(options));
        payloads = new(Options.Create(new RedisCacheOptions { ConnectionMultiplexerFactory = () => connection.Value }));
    }
    static async Task<IConnectionMultiplexer> Connect(ConfigurationOptions options) => await ConnectionMultiplexer.ConnectAsync(options);

    public async Task<string> GetGenerationAsync(CancellationToken ct)
    {
        var db = (await connection.Value.WaitAsync(ct)).GetDatabase();
        // Concurrent deletion may defeat initialization; bounded attempts, never reuse an old token.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var existing = await db.StringGetAsync(GenerationKey).WaitAsync(ct);
            if (existing.HasValue)
            {
                if (!Guid.TryParseExact(existing.ToString(), "N", out _))
                    throw new InvalidOperationException("Catalog generation metadata is invalid.");
                return existing.ToString();
            }
            var candidate = Guid.NewGuid().ToString("N");
            if (await db.StringSetAsync(GenerationKey, candidate, when: When.NotExists).WaitAsync(ct)) return candidate;
        }
        throw new InvalidOperationException("Catalog generation initialization did not stabilize.");
    }

    public string PayloadKey(CatalogCacheKey key)
    {
        // Structured serialization avoids ambiguous separators; SHA-256 only bounds key length.
        var query = JsonSerializer.SerializeToUtf8Bytes(new { key.Search, key.Credits, key.Page, key.PageSize });
        return $"{prefix}:catalog:payload:v{key.Version}:{key.Generation}:{Convert.ToHexString(SHA256.HashData(query))}";
    }
    public async Task<CourseCatalogResponse?> GetAsync(CatalogCacheKey key, CancellationToken ct)
    {
        var bytes = await payloads.GetAsync(PayloadKey(key), ct);
        if (bytes is null) return null;
        try
        {
            var value = JsonSerializer.Deserialize<Payload>(bytes);
            if (value is null || value.Version != key.Version || value.Version != 1 || value.Page != key.Page
                || value.PageSize != key.PageSize || value.TotalCount < 0 || value.Items is null
                || value.Items.Length > key.PageSize || value.TotalCount < value.Items.Length) return InvalidPayload();
            var previous = 0;
            foreach (var item in value.Items)
            {
                if (item is null || item.Id <= previous || item.Code is null || item.Name is null) return InvalidPayload();
                previous = item.Id;
            }
            return new(Array.AsReadOnly(value.Items.Select(i => new CourseListItemDto(i.Id, i.Code, i.Name)).ToArray()),
                value.Page, value.PageSize, value.TotalCount);
        }
        catch (JsonException) { return InvalidPayload(); } // Network failures deliberately propagate.
    }
    CourseCatalogResponse? InvalidPayload()
    {
        logger.LogWarning(new EventId(5701, "CatalogPayloadRejected"), "Catalog payload rejected; reloading from DB");
        return null;
    }
    public Task SetAsync(CatalogCacheKey key, CourseCatalogResponse result, TimeSpan lifetime, CancellationToken ct) =>
        payloads.SetAsync(PayloadKey(key), JsonSerializer.SerializeToUtf8Bytes(new Payload
        {
            Version = key.Version, Page = result.Page, PageSize = result.PageSize, TotalCount = result.TotalCount,
            Items = result.Items.Select(i => new Item { Id = i.Id, Code = i.Code, Name = i.Name }).ToArray()
        }), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime }, ct);

    public string DetailKey(CourseDetailCacheKey key) =>
        $"{prefix}:course-detail:payload:v1:{key.Generation}:{key.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    public async Task<CourseDetailCachePayload?> GetDetailAsync(CourseDetailCacheKey key, CancellationToken ct)
    {
        var bytes = await payloads.GetAsync(DetailKey(key), ct);
        if (bytes is null) return null;
        var value = CourseDetailCachePayload.Decode(bytes, key.Id);
        if (value is null) logger.LogWarning(new EventId(5804, "CourseDetailPayloadRejected"), "Course detail payload rejected; reloading from DB");
        return value;
    }
    public Task SetDetailAsync(CourseDetailCacheKey key, CourseDetailCachePayload value, TimeSpan lifetime, CancellationToken ct) =>
        payloads.SetAsync(DetailKey(key), JsonSerializer.SerializeToUtf8Bytes(value),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime }, ct);

    public async Task<bool> InvalidateAfterCommitAsync()
    {
        try
        {
            var db = (await connection.Value).GetDatabase();
            await db.StringSetAsync(GenerationKey, Guid.NewGuid().ToString("N")); // Atomic SET, no TTL.
            return true;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogError(new EventId(5702, "CatalogInvalidationFailed"),
                "Course SQL commit completed; catalog invalidation failed ({ExceptionType})", ex.GetType().Name);
            return false;
        }
    }
    public void Dispose()
    {
        payloads.Dispose();
        // Provider may not have acquired the connection if only metadata was accessed.
        if (connection.IsValueCreated)
            _ = connection.Value.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose(); }, TaskScheduler.Default);
    }
    sealed class Payload
    {
        public required int Version { get; init; }
        public required int Page { get; init; }
        public required int PageSize { get; init; }
        public required int TotalCount { get; init; }
        public required Item[] Items { get; init; }
    }
    sealed class Item
    {
        public required int Id { get; init; }
        public required string Code { get; init; }
        public required string Name { get; init; }
    }
}
