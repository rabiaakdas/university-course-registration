using UniversityRegistration.Application;
using System.Transactions;
using UniversityRegistration.Accounts;
using Microsoft.EntityFrameworkCore;
using UniversityRegistration.Contracts;
using UniversityRegistration.Data;
using UniversityRegistration.Models;

namespace UniversityRegistration.Endpoints;

public static class CourseEndpoints
{
    public static void MapCourseEndpoints(this WebApplication app)
    {
        app.MapGet("/courses", async (UniversityDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Courses.OrderBy(c => c.Id)
                .Select(c => new CourseListItemDto(c.Id, c.Code, c.Name)).ToListAsync(ct)));
        app.MapGet("/courses/catalog", CourseCatalogEndpoint.GetAsync);
        app.MapGet("/courses/catalog/keyset", CourseCatalogEndpoint.GetKeysetAsync);
        app.MapGet("/courses/{id:int}", GetAsync);
        app.MapPost("/courses", CreateAsync).RequireAuthorization(UniversityRoles.ManageCatalog).AddEndpointFilter<CatalogAntiforgeryFilter>();
        app.MapPut("/courses/{id:int}", UpdateAsync).RequireAuthorization(UniversityRoles.ManageCatalog).AddEndpointFilter<CatalogAntiforgeryFilter>();
    }

    public static async Task<IResult> GetAsync(int id, UniversityDbContext db, CatalogCache cache,
        ILogger<CatalogCache> logger, CancellationToken ct)
    {
        // Preserve the prior not-found response for nonpositive IDs, without cache/SQL work.
        if (id <= 0) return NotFound();
        ct.ThrowIfCancellationRequested();
        var key = new CourseDetailCacheKey(await cache.GetGenerationAsync(ct), id);
        var cached = await cache.GetDetailAsync(key, ct);
        if (cached is not null)
        {
            logger.LogInformation(new EventId(cached.Found ? 5801 : 5802), "Course detail cache {Outcome}", cached.Found ? "positive hit" : "negative hit");
            return cached.Found ? Results.Ok(cached.ToDto()) : NotFound();
        }
        logger.LogInformation(new EventId(5803, "CourseDetailCacheMiss"), "Course detail cache miss");
        var course = await db.Courses.Where(c => c.Id == id)
            .Select(c => new CourseDetailDto(c.Id, c.Code, c.Name, c.Credits, c.RowVersion)).SingleOrDefaultAsync(ct);
        // Only a successful, completed lookup may publish a negative entry; pin the original generation.
        await cache.SetDetailAsync(key, CourseDetailCachePayload.From(id, course), ct);
        return course is null ? NotFound() : Results.Ok(course);
    }
    public static async Task<IResult> CreateAsync(CreateCourseRequest request, UniversityDbContext db, CatalogCache cache, CancellationToken ct)
    {
        RequireOwnCommit(db);
        var input = CourseInput.Validate(request.Code, request.Name, request.Credits);
        if (input.Errors.Count > 0) return Results.ValidationProblem(input.Errors);
        if (await db.Courses.AnyAsync(c => c.Code == input.Code, ct)) return CodeConflict();

        var course = new Course { Code = input.Code, Name = input.Name, Credits = request.Credits };
        db.Courses.Add(course);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (CourseWriteErrors.IsDuplicateCode(ex)) { return CodeConflict(); }
        // SaveChanges owns and completed the DB transaction. No cancellation check after commit.
        if (!await cache.InvalidateAfterCommitAsync()) return InvalidationFailed();
        return Results.Created($"/courses/{course.Id}", new { course.Id, course.Code, course.Name, course.Credits });
    }

    public static async Task<IResult> UpdateAsync(int id, UpdateCourseRequest request, UniversityDbContext db, CatalogCache cache, CancellationToken ct)
    {
        var course = await db.Courses.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (course is null) return NotFound();
        RequireOwnCommit(db);
        var input = CourseInput.Validate(request.Code, request.Name, request.Credits);
        var version = new byte[8];
        if (request.RowVersion is null || request.RowVersion.Length != 12
            || !Convert.TryFromBase64String(request.RowVersion, version, out var written) || written != 8
            || Convert.ToBase64String(version) != request.RowVersion)
            input.Errors["rowVersion"] = ["rowVersion ge\u00e7erli 8 baytl\u0131k Base64 s\u00fcr\u00fcm\u00fc olmal\u0131d\u0131r."];
        if (input.Errors.Count > 0) return Results.ValidationProblem(input.Errors);
        if (await db.Courses.AnyAsync(c => c.Code == input.Code && c.Id != id, ct)) return CodeConflict();

        course.Code = input.Code;
        course.Name = input.Name;
        course.Credits = request.Credits;
        db.Entry(course).Property(c => c.RowVersion).OriginalValue = version;
        // Even an unchanged payload must issue a conditional UPDATE, never silently accept a stale version.
        db.Entry(course).Property(c => c.Name).IsModified = true;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: 409, title: "Ders ba\u015fka bir i\u015flem taraf\u0131ndan de\u011fi\u015ftirildi. G\u00fcncel s\u00fcr\u00fcm\u00fc yeniden okuyun.",
                extensions: new Dictionary<string, object?> { ["code"] = "course_version_conflict" });
        }
        catch (DbUpdateException ex) when (CourseWriteErrors.IsDuplicateCode(ex)) { return CodeConflict(); }
        if (!await cache.InvalidateAfterCommitAsync()) return InvalidationFailed();
        return Results.Ok(new CourseDetailDto(course.Id, course.Code, course.Name, course.Credits, course.RowVersion));
    }

    private static void RequireOwnCommit(UniversityDbContext db)
    {
        if (db.Database.CurrentTransaction is not null || db.Database.GetEnlistedTransaction() is not null
            || Transaction.Current is not null)
            throw new InvalidOperationException("Course writes require an independently committed SaveChanges.");
    }

    private static IResult InvalidationFailed() => Results.Problem(statusCode: 503,
        title: "Ders kaydedildi; katalog güncelliği doğrulanamadı. Yazmayı otomatik tekrarlamayın.",
        extensions: new Dictionary<string, object?> { ["code"] = "course_committed_cache_unavailable" });

    private static IResult NotFound() => Results.Problem(statusCode: 404, title: "Ders bulunamadı.");
    private static IResult CodeConflict() => Results.Problem(statusCode: 409, title: "Ders kodu zaten kullanılıyor.");
}
