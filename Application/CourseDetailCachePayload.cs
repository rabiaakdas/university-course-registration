using System.Globalization;
using System.Text.Json;
using UniversityRegistration.Contracts;

namespace UniversityRegistration.Application;

public sealed record CourseDetailCacheKey(string Generation, int Id);

// Null returned by Decode means miss; Found=false is an explicit, successful not-found lookup.
// Store the version as an immutable string; each HTTP DTO receives its own byte array.
public sealed record CourseDetailCachePayload
{
    public required int Version { get; init; }
    public required int Id { get; init; }
    public required bool Found { get; init; }
    public required CourseDetailCacheData? Course { get; init; }
    public static CourseDetailCachePayload From(int id, CourseDetailDto? course) => new()
    {
        Version = 1, Id = id, Found = course is not null,
        Course = course is null ? null : new() { Id = course.Id, Code = course.Code, Name = course.Name,
            Credits = course.Credits, RowVersion = Convert.ToBase64String(course.RowVersion) }
    };
    public CourseDetailDto? ToDto() => Course is null ? null : new(Course.Id, Course.Code, Course.Name,
        Course.Credits, Convert.FromBase64String(Course.RowVersion));
    public static CourseDetailCachePayload? Decode(byte[] bytes, int requestedId)
    {
        try
        {
            var value = JsonSerializer.Deserialize<CourseDetailCachePayload>(bytes);
            if (value is null || value.Version != 1 || requestedId <= 0 || value.Id != requestedId) return null;
            if (!value.Found) return value.Course is null ? value : null;
            var course = value.Course;
            if (course is null || course.Id != requestedId || string.IsNullOrWhiteSpace(course.Code)
                || string.IsNullOrWhiteSpace(course.Name) || course.Credits <= 0 || course.RowVersion is null
                || course.RowVersion.Length != 12) return null;
            Span<byte> version = stackalloc byte[8];
            return Convert.TryFromBase64String(course.RowVersion, version, out var length) && length == 8
                && Convert.ToBase64String(version) == course.RowVersion ? value : null;
        }
        catch (JsonException) { return null; }
    }
}
public sealed record CourseDetailCacheData
{
    public required int Id { get; init; }
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required int Credits { get; init; }
    public required string RowVersion { get; init; }
}
public sealed record CourseDetailCachePolicy(TimeSpan Positive, TimeSpan Negative)
{
    public static CourseDetailCachePolicy Default { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5));
    public static CourseDetailCachePolicy FromConfiguration(IConfiguration config)
    {
        static TimeSpan Read(IConfiguration config, string name, int fallback, int max)
        {
            var raw = config["CourseDetailCache:" + name];
            if (raw is null) return TimeSpan.FromSeconds(fallback);
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds < 1 || seconds > max)
                throw new InvalidOperationException($"CourseDetailCache:{name} must be an integer from 1 to {max}.");
            return TimeSpan.FromSeconds(seconds);
        }
        return new(Read(config, "PositiveSeconds", 30, 300), Read(config, "NegativeSeconds", 5, 30));
    }
}
