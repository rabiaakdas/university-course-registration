namespace UniversityRegistration.Application;

public static class CatalogCacheRegistration
{
    public static IServiceCollection AddCatalogCache(this IServiceCollection services, IConfiguration configuration)
    {
        var detailPolicy = CourseDetailCachePolicy.FromConfiguration(configuration);
        var backend = configuration["CatalogCache:Backend"] ?? "Memory";
        if (backend == "Memory") services.AddSingleton(_ => new CatalogCache(detailPolicy: detailPolicy));
        else if (backend == "Redis")
        {
            var connection = configuration.GetConnectionString("CatalogRedis");
            var prefix = configuration["CatalogCache:Prefix"];
            if (string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(prefix) || prefix.Length > 100
                || prefix.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_')))
                throw new InvalidOperationException("Redis catalog requires a connection and an application/environment prefix (1..100 ASCII letters, digits, colon, dash or underscore).");
            services.AddSingleton(sp => new RedisCatalogCache(connection, prefix, sp.GetRequiredService<ILogger<RedisCatalogCache>>()));
            services.AddSingleton(sp => new CatalogCache(sp.GetRequiredService<RedisCatalogCache>(), detailPolicy));
        }
        else throw new InvalidOperationException("CatalogCache:Backend must be Memory or Redis.");
        services.AddSingleton(CatalogCachePolicy.FromConfiguration(configuration));
        return services;
    }
}
