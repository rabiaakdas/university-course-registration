using System.Collections.Concurrent;
using System.Collections;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversityRegistration.Application;
using UniversityRegistration.Contracts;
using UniversityRegistration.Data;
using UniversityRegistration.Endpoints;
using UniversityRegistration.Infrastructure;
using UniversityRegistration.Models;

static class MemoryCacheChecks
{
    static void Check(bool value,string message){if(!value)throw new BehaviorFailure("Memory cache: "+message);}
    // Separate process hosts the real public endpoint/reader with a test-only SQL interceptor/logger.
    // No production diagnostic endpoint, bypass header or test switch.
    public static async Task Host()
    {
        var b=WebApplication.CreateBuilder();
        b.Logging.ClearProviders();
        var capture=new Capture();
        var sql=new CatalogSqlCapture();
        b.Logging.AddProvider(capture);
        b.Services.AddDbContext<UniversityDbContext>(o=>o.UseSqlServer(b.Configuration.GetConnectionString("UniversityDatabase")).AddInterceptors(capture,sql));
        b.Services.AddScoped<CourseCatalogReader>();
        b.Services.AddMemoryCache();
        b.Services.AddSingleton(_ => new CatalogCache(b.Configuration.GetValue<int?>("CacheTestCapacity") ?? 100));
        b.Services.AddSingleton(CatalogCachePolicy.FromConfiguration(b.Configuration));
        b.Services.AddHealthChecks().AddCheck<DatabaseReadiness>("database");
        var app=b.Build();
        app.Use(async (context,next)=>{
            try {await next(context);}
            finally {Console.WriteLine($"OBS {capture.Attempts} {sql.Commands.Count} {capture.Hits} {capture.Misses}");}
        });
        app.Use(async (context,next)=>{
            try {await next(context);}
            catch {context.Response.StatusCode=500; await context.Response.WriteAsJsonAsync(new {code="unavailable"});}
        });
        MapPublic(app,"/courses/catalog",CourseCatalogEndpoint.GetAsync);
        MapPublic(app,"/courses/catalog/keyset",CourseCatalogEndpoint.GetKeysetAsync);
        app.MapGet("/courses",async (UniversityDbContext db)=>await db.Courses.OrderBy(c=>c.Id).Select(c=>new CourseListItemDto(c.Id,c.Code,c.Name)).ToListAsync());
        app.MapHealthChecks("/health/ready",new HealthCheckOptions());
        app.MapHealthChecks("/health/live",new HealthCheckOptions { Predicate=_=>false });
        await app.RunAsync();
    }
    // Avoid the SDK analyzer inspecting metadata-only handler declarations in another assembly.
    static void MapPublic(WebApplication app,string route,Delegate handler)=>app.MapGet(route,handler);
    sealed class Capture : DbCommandInterceptor, ILoggerProvider, ILogger
    {
        public int Attempts,Hits,Misses;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,CommandEventData data,InterceptionResult<DbDataReader> result,CancellationToken ct=default)
        {Interlocked.Increment(ref Attempts);return ValueTask.FromResult(result);}
        public ILogger CreateLogger(string name)=>this;
        public bool IsEnabled(LogLevel level)=>true;
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public void Dispose(){}
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? exception,Func<TState,Exception?,string> formatter)
        {if(id.Id==5401)Interlocked.Increment(ref Hits); if(id.Id==5402)Interlocked.Increment(ref Misses);}
    }
    public static async Task Run(string root,Func<UniversityDbContext> factory)
    {
        await using(var db=factory()){await db.Database.MigrateAsync(); Check(!await db.Courses.AnyAsync(),"new isolated DB required");}
        var courses=Enumerable.Range(1,25).Select(i=>new Course {Code=$"MC54_{i:00}",Name=$"Cache course {i:00}",Credits=i%2+1}).ToArray();
        Process? host=null; HttpClient? client=null; Channel<int[]> observations=Channel.CreateUnbounded<int[]>();
        int[] previous=[0,0,0,0]; bool renamed=false; Exception? failure=null;
        await using var template=factory();
        var connection=template.Database.GetConnectionString()!;
        async Task Stop()
        {
            client?.Dispose(); client=null;
            if(host is not null){if(!host.HasExited){host.Kill(true);await host.WaitForExitAsync();}host.Dispose();host=null;}
        }
        async Task Start(int capacity=100)
        {
            await Stop(); observations=Channel.CreateUnbounded<int[]>();previous=[0,0,0,0];
            var listener=new TcpListener(IPAddress.Loopback,0); listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
            var info=new ProcessStartInfo("dotnet"){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            info.ArgumentList.Add(typeof(MemoryCacheChecks).Assembly.Location);info.ArgumentList.Add(root);info.ArgumentList.Add("memory-cache-host");
            info.Environment["ConnectionStrings__UniversityDatabase"]=connection;
            info.Environment["CacheTestCapacity"]=capacity.ToString();
            info.Environment["CatalogCache__Seconds"]="3";info.Environment["ASPNETCORE_URLS"]=$"http://127.0.0.1:{port}";
            info.Environment["ASPNETCORE_ENVIRONMENT"]="Production";
            host=Process.Start(info)!;
            host.OutputDataReceived+=(_,e)=>{if(e.Data?.StartsWith("OBS ")==true)observations.Writer.TryWrite(e.Data[4..].Split(' ').Select(int.Parse).ToArray());};
            host.ErrorDataReceived+=(_,_)=>{};host.BeginOutputReadLine();host.BeginErrorReadLine();
            client=new HttpClient{BaseAddress=new Uri($"http://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(10)};
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while(true)
            {
                if(host.HasExited)throw new BehaviorFailure("Cache host exited");
                try {using var response=await client.GetAsync("/health/live",deadline.Token);if(response.IsSuccessStatusCode){previous=await observations.Reader.ReadAsync(deadline.Token);break;}}
                catch(HttpRequestException){}
                await Task.Delay(100,deadline.Token);
            }
        }
        async Task<JsonNode?> Get(string path,int status,int reads,int hits,int misses,int? attempts=null)
        {
            var watch=Stopwatch.StartNew();
            using var response=await client!.GetAsync(path);var body=await response.Content.ReadAsStringAsync();
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var now=await observations.Reader.ReadAsync(deadline.Token);
            Check((int)response.StatusCode==status,"HTTP status");
            Check(now[0]-previous[0]==(attempts??reads)&&now[1]-previous[1]==reads&&now[2]-previous[2]==hits&&now[3]-previous[3]==misses,
                $"observed SQL/hit/miss mismatch expected {reads}/{hits}/{misses}, actual {now[1]-previous[1]}/{now[2]-previous[2]}/{now[3]-previous[3]}");
            previous=now;
            Console.WriteLine($"PASS cache request status={status} completedSQL={reads} hit={hits} miss={misses}; HTTP+observation={watch.Elapsed.TotalMilliseconds:F1}ms (not reader duration)");
            return response.Content.Headers.ContentType?.MediaType=="application/json"?JsonNode.Parse(body):null;
        }
        void Expected(JsonNode? response,IEnumerable<Course> expected,int page,int size,int count)
        {
            Check(response is not null,"JSON");
            Check(response!["page"]!.GetValue<int>()==page&&response["pageSize"]!.GetValue<int>()==size&&response["totalCount"]!.GetValue<int>()==count,"page metadata");
            var actual=response["items"]!.AsArray();var rows=expected.ToArray();
            Check(actual.Count==rows.Length,"row count");
            for(int i=0;i<rows.Length;i++)Check(actual[i]!["id"]!.GetValue<int>()==rows[i].Id&&actual[i]!["code"]!.GetValue<string>()==rows[i].Code&&actual[i]!["name"]!.GetValue<string>()==rows[i].Name,"independent row/order");
        }
        try
        {
            foreach(var value in new[]{"","0","-1","abc","301"})
            {try{CatalogCachePolicy.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {["CatalogCache:Seconds"]=value}).Build());throw new BehaviorFailure("Invalid TTL accepted");}catch(InvalidOperationException){}}
            Check(CatalogCachePolicy.FromConfiguration(new ConfigurationBuilder().Build()).Lifetime==TimeSpan.FromSeconds(30),"default TTL");
            await using(var db=factory()){db.Courses.AddRange(courses);await db.SaveChangesAsync();}
            await Start();
            // Warm query compilation/connection without filling cache.
            Expected(await Get("/courses/catalog?pageSize=1",200,2,0,0),courses.Take(1),1,1,25);
            Expected(await Get("/courses/catalog",200,2,0,1),courses.Take(20),1,20,25);
            Expected(await Get("/courses/catalog?search=%20%20&page=1&pageSize=20",200,0,1,0),courses.Take(20),1,20,25);
            Expected(await Get("/courses/catalog",200,0,1,0),courses.Take(20),1,20,25);
            await using(var db=factory()){await db.Courses.Where(c=>c.Id==courses[0].Id).ExecuteUpdateAsync(s=>s.SetProperty(c=>c.Name,"Changed after fill"));}
            Expected(await Get("/courses/catalog",200,0,1,0),courses.Take(20),1,20,25);
            var uncached=await Get("/courses",200,1,0,0);Check(uncached![0]!["name"]!.GetValue<string>()=="Changed after fill","other route fresh");
            await Get("/courses/catalog?page=0",400,0,0,0);
            await Get("/courses/catalog?pageSize=abc",400,0,0,0);
            Expected(await Get("/courses/catalog?page=2",200,2,0,1),courses.Skip(20),2,20,25);
            Expected(await Get("/courses/catalog?credits=2",200,2,0,0),courses.Where(c=>c.Credits==2).Take(20).Select(c=>new Course {Id=c.Id,Code=c.Code,Name=c.Id==courses[0].Id?"Changed after fill":c.Name}),1,20,13);
            var keyset=await Get("/courses/catalog/keyset",200,1,0,0);Check(keyset!["items"]![0]!["name"]!.GetValue<string>()=="Changed after fill","keyset fresh");
            await Task.Delay(3200); // Explicit, bounded 3s test TTL; not production30s.
            courses[0].Name="Changed after fill";
            Expected(await Get("/courses/catalog",200,2,0,1),courses.Take(20),1,20,25);
            Expected(await Get("/courses/catalog?page=2",200,2,0,1),courses.Skip(20),2,20,25);
            Expected(await Get("/courses/catalog?page=2",200,0,1,0),courses.Skip(20),2,20,25);
            Expected(await Get("/courses/catalog?pageSize=10",200,2,0,1),courses.Take(10),1,10,25);
            Expected(await Get("/courses/catalog?pageSize=10",200,0,1,0),courses.Take(10),1,10,25);
            Expected(await Get("/courses/catalog?pageSize=50",200,2,0,1),courses,1,50,25);
            Expected(await Get("/courses/catalog?pageSize=50",200,0,1,0),courses,1,50,25);
            Expected(await Get("/courses/catalog?page=5",200,2,0,1),[],5,20,25);
            Expected(await Get("/courses/catalog?page=5",200,0,1,0),[],5,20,25);
            Expected(await Get("/courses/catalog?page=6",200,2,0,0),[],6,20,25);
            Expected(await Get("/courses/catalog?pageSize=100",200,2,0,0),courses,1,100,25);
            Expected(await Get("/courses/catalog?search=MC54_23",200,2,0,0),courses.Skip(22).Take(1),1,20,1);
            Expected(await Get("/courses/catalog?search=MC54_23",200,2,0,0),courses.Skip(22).Take(1),1,20,1);
            await Start(); // Real new child process/cache.
            Expected(await Get("/courses/catalog",200,2,0,1),courses.Take(20),1,20,25);
            await Start();
            await using(var db=factory()){await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.Courses', N'CoursesCache54';");renamed=true;}
            await Get("/courses/catalog",500,0,0,1,1);
            await Get("/health/ready",200,0,0,0); // Actual SELECT1, not catalog cache; connectivity != schema.
            await using(var db=factory()){await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.CoursesCache54', N'Courses';");renamed=false;}
            Expected(await Get("/courses/catalog",200,2,0,1),courses.Take(20),1,20,25);
            await using(var db=factory())
            {
                using var memory=new CatalogCache();
                var reader=new CourseCatalogReader(db);
                await CourseCatalogEndpoint.GetAsync(reader,memory,new(TimeSpan.FromSeconds(30)),Microsoft.Extensions.Logging.Abstractions.NullLogger<CourseCatalogReader>.Instance,default);
                Check(memory.TryGetValue(CatalogCacheKey.From(new()),out var cached),"cached result present");
                Check(cached!.Items is not List<CourseListItemDto> && cached.Items is IList<CourseListItemDto>,"read-only wrapper");
                try{((IList<CourseListItemDto>)cached.Items)[0]=new(0,"bad","bad");throw new BehaviorFailure("Mutable cache");}catch(NotSupportedException){}
                var copy=cached.Items[0] with {Name="not shared"};
                Check(cached.Items[0].Name==courses[0].Name&&copy.Name!="Changed after fill","record copy independent");
                Check(!db.ChangeTracker.Entries().Any(),"no tracking");
                Check(await db.Courses.CountAsync()==25,"reads did not insert/delete");
            }
            await Stop();
            // Zero-unit test budget rejects every Size=1 entry, independent of background eviction.
            await Start(0);
            Expected(await Get("/courses/catalog",200,2,0,1),courses.Take(20),1,20,25);
            Expected(await Get("/courses/catalog",200,2,0,1),courses.Take(20),1,20,25);
            Console.WriteLine("PASS capacity rejection: correct HTTP200 twice; both miss/two SQL");
            await Stop();
            await using(var db=factory()){await db.Courses.Where(c=>c.Code.StartsWith("MC54_")).ExecuteDeleteAsync();}
            await Start();
            Expected(await Get("/courses/catalog",200,2,0,1),[],1,20,0);
            Expected(await Get("/courses/catalog",200,0,1,0),[],1,20,0);
            Console.WriteLine("PASS memory-cache: real child-process HTTP/intercepted SQL; cold2/hit0/expiry2/restart2; scope/validation/stale/fault recovery/empty/immutable; no migration/model change");
        }
        catch(Exception ex){failure=ex;throw;}
        finally
        {
            await Stop();
            try
            {
                await using var db=factory();
                if(renamed)await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.CoursesCache54', N'Courses';");
                await db.Courses.Where(c=>c.Code.StartsWith("MC54_")).ExecuteDeleteAsync();
                Check(!db.Database.HasPendingModelChanges()&&!(await db.Database.GetPendingMigrationsAsync()).Any(),"model/migrations");
                Console.WriteLine("PASS cache host stopped; owned rows removed; model aligned");
            }
            catch {if(failure is null)throw;Console.Error.WriteLine("Cache cleanup failed; original failure preserved.");}
        }
    }
}
