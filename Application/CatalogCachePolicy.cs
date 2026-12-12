using System.Globalization;

namespace UniversityRegistration.Application;

public sealed record CatalogCachePolicy(TimeSpan Lifetime)
{
    public const string Key = "UniversityRegistration:Catalog:UnfilteredFirst20:v1";
    public static CatalogCachePolicy FromConfiguration(IConfiguration configuration)
    {
        var raw = configuration["CatalogCache:Seconds"];
        if (raw is null) return new(TimeSpan.FromSeconds(30));
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 300)
            throw new InvalidOperationException("CatalogCache:Seconds must be an integer from 1 to 300.");
        return new(TimeSpan.FromSeconds(seconds));
    }
}
