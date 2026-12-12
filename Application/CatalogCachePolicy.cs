using System.Globalization;

namespace UniversityRegistration.Application;

public sealed record CatalogCachePolicy(TimeSpan Lifetime)
{
    // Controlled sample for boundary tests; choose once per payload write.
    public TimeSpan SelectLifetime(double sample)
    {
        if (!double.IsFinite(sample) || sample < 0 || sample > 1 || Lifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(sample));
        long lower = Lifetime.Ticks - Lifetime.Ticks / 6;
        return TimeSpan.FromTicks(lower + (long)((Lifetime.Ticks - lower) * sample));
    }
    public TimeSpan NextLifetime() => SelectLifetime(Random.Shared.NextDouble());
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
