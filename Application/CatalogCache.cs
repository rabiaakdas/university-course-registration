using Microsoft.Extensions.Caching.Memory;
using UniversityRegistration.Contracts;

namespace UniversityRegistration.Application;

// Dedicated singleton owner. DI disposes it; no scoped reader/context is retained.
public sealed class CatalogCache : IDisposable
{
    readonly MemoryCache entries;
    public CatalogCache(int capacity = 100) => entries = new(new MemoryCacheOptions { SizeLimit = capacity });
    public bool TryGetValue(CatalogCacheKey key, out CourseCatalogResponse? result) => entries.TryGetValue(key, out result);
    public void Set(CatalogCacheKey key, CourseCatalogResponse result, TimeSpan lifetime) =>
        entries.Set(key, result, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = lifetime });
    public void Dispose() => entries.Dispose();
}

// The type namespaces the key. Sort is fixed Id ASC; change Version when the response/order changes.
public sealed record CatalogCacheKey(int Version, string? Search, int? Credits, int Page, int PageSize)
{
    public static CatalogCacheKey From(CourseCatalogQuery query) =>
        new(1, string.IsNullOrEmpty(query.Search) ? null : query.Search, query.Credits, query.Page, query.PageSize);
}
