using Microsoft.Extensions.Caching.Memory;
using UniversityRegistration.Contracts;

namespace UniversityRegistration.Application;

// One backend per process, never a local payload tier in front of Redis.
public sealed class CatalogCache : IDisposable
{
    public CatalogLoadCoordinator Loads { get; } = new();
    readonly MemoryCache? entries;
    readonly RedisCatalogCache? redis;
    long generation;
    readonly CourseDetailCachePolicy detailPolicy;
    public long Generation => Interlocked.Read(ref generation);
    public void AdvanceGeneration() => Interlocked.Increment(ref generation);
    public CatalogCache(int capacity = 100, CourseDetailCachePolicy? detailPolicy = null)
    {
        entries = new(new MemoryCacheOptions { SizeLimit = capacity });
        this.detailPolicy = detailPolicy ?? CourseDetailCachePolicy.Default;
    }
    public CatalogCache(RedisCatalogCache redis, CourseDetailCachePolicy? detailPolicy = null)
    {
        this.redis = redis;
        this.detailPolicy = detailPolicy ?? CourseDetailCachePolicy.Default;
    }
    public bool TryGetValue(CatalogCacheKey key, out CourseCatalogResponse? result) => entries!.TryGetValue(key, out result);
    public void Set(CatalogCacheKey key, CourseCatalogResponse result, TimeSpan lifetime) =>
        entries!.Set(key, result, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = lifetime });
    public async Task<string> GetGenerationAsync(CancellationToken ct) => redis is null
        ? Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) : await redis.GetGenerationAsync(ct);
    public async Task<CourseCatalogResponse?> GetAsync(CatalogCacheKey key, CancellationToken ct)
    {
        if (redis is not null) return await redis.GetAsync(key, ct);
        return TryGetValue(key, out var result) ? result : null;
    }
    public Task SetAsync(CatalogCacheKey key, CourseCatalogResponse result, TimeSpan lifetime, CancellationToken ct)
    {
        if (redis is not null) return redis.SetAsync(key, result, lifetime, ct);
        Set(key, result, lifetime);
        return Task.CompletedTask;
    }
    public async Task<CourseDetailCachePayload?> GetDetailAsync(CourseDetailCacheKey key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (redis is not null) return await redis.GetDetailAsync(key, ct);
        return entries!.TryGetValue(key, out CourseDetailCachePayload? value) ? value : null;
    }
    public Task SetDetailAsync(CourseDetailCacheKey key, CourseDetailCachePayload value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lifetime = value.Found ? detailPolicy.Positive : detailPolicy.Negative;
        if (redis is not null) return redis.SetDetailAsync(key, value, lifetime, ct);
        entries!.Set(key, value, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = lifetime });
        return Task.CompletedTask;
    }
    // Deliberately not cancellable by the HTTP request after a known SQL commit.
    public async Task<bool> InvalidateAfterCommitAsync()
    {
        if (redis is not null) return await redis.InvalidateAfterCommitAsync();
        AdvanceGeneration();
        return true;
    }
    public void Dispose() { entries?.Dispose(); Loads.Dispose(); } // Redis owner is separately disposed by DI.
}

public sealed record CatalogCacheKey(string Generation, int Version, string? Search, int? Credits, int Page, int PageSize)
{
    public static CatalogCacheKey From(CourseCatalogQuery query, long generation = 0) =>
        From(query, generation.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public static CatalogCacheKey From(CourseCatalogQuery query, string generation) =>
        new(generation, 1, string.IsNullOrEmpty(query.Search) ? null : query.Search, query.Credits, query.Page, query.PageSize);
}
