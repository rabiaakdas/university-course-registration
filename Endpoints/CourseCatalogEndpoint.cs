using Microsoft.Extensions.Caching.Memory;
using System.Diagnostics;
using UniversityRegistration.Contracts;
using UniversityRegistration.Application;

namespace UniversityRegistration.Endpoints;

public static class CourseCatalogEndpoint
{
    public static async Task<IResult> GetAsync(CourseCatalogReader reader, CatalogCache cache, CatalogCachePolicy policy, ILogger<CourseCatalogReader> logger, CancellationToken ct,
        string? search = null, int? credits = null, int page = 1, int pageSize = 20)
    {
        var errors = CourseCatalogQuery.Validate(credits, page, pageSize);
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        var query = new CourseCatalogQuery(search, credits, page, pageSize);
        ct.ThrowIfCancellationRequested();
        if (!CatalogCachePolicy.Accepts(query))
            return Results.Ok(await reader.ReadAsync(query, ct));
        // Pin before lookup/DB. A late load can populate only its original generation.
        var key = CatalogCacheKey.From(query, await cache.GetGenerationAsync(ct));
        var cached = await cache.GetAsync(key, ct);
        if (cached is not null)
        {
            logger.LogInformation(new EventId(5401, "CatalogCacheHit"), "Catalog cache hit");
            return Results.Ok(cached);
        }
        logger.LogInformation(new EventId(5402, "CatalogCacheMiss"), "Catalog cache miss");
        var gate = cache.Loads.Gate(key);
        logger.LogInformation(new EventId(5901, "CatalogLoadWait"), "Catalog load gate requested");
        await gate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            cached = await cache.GetAsync(key, ct);
            if (cached is not null)
            {
                logger.LogInformation(new EventId(5902, "CatalogSecondCheckHit"), "Catalog second check hit");
                return Results.Ok(cached);
            }
            var watch = Stopwatch.StartNew();
            var result = await reader.ReadAsync(query, ct);
            watch.Stop();
            ct.ThrowIfCancellationRequested();
            await cache.SetAsync(key, result, policy.NextLifetime(), ct);
            logger.LogInformation(new EventId(5403, "CatalogCacheLoaded"), "Catalog reader completed in {ElapsedMs} ms", watch.Elapsed.TotalMilliseconds);
            return Results.Ok(result);
        }
        finally { gate.Release(); }
    }
    public static async Task<IResult> GetKeysetAsync(CourseCatalogReader reader,HttpRequest http,CancellationToken ct,
        string? search=null,int? credits=null,int? afterId=null,int pageSize=20)
    {
        var errors=CourseCatalogQuery.Validate(credits,1,pageSize);
        if(afterId is <=0 || (http.Query.ContainsKey("afterId") && string.IsNullOrWhiteSpace(http.Query["afterId"])))errors["afterId"]=["Devam kimliği pozitif olmalıdır."];
        if(errors.Count>0)return Results.ValidationProblem(errors);
        return Results.Ok(await reader.ReadKeysetAsync(new(search,credits,afterId,pageSize),ct));
    }
}
