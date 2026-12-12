using System.Globalization;

namespace UniversityRegistration.Application;

public sealed record CatalogCachePolicy(TimeSpan Lifetime)
{
    public static bool Accepts(CourseCatalogQuery query) => query.Page <= 5 && query.PageSize is 10 or 20 or 50 && string.IsNullOrEmpty(query.Search) && !query.Credits.HasValue;
    public static CatalogCachePolicy FromConfiguration(IConfiguration configuration)
    {
        var raw = configuration["CatalogCache:Seconds"];
        if (raw is null) return new(TimeSpan.FromSeconds(30));
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 300)
            throw new InvalidOperationException("CatalogCache:Seconds must be an integer from 1 to 300.");
        return new(TimeSpan.FromSeconds(seconds));
    }
}
