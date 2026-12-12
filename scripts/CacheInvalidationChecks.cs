using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversityRegistration.Accounts;
using UniversityRegistration.Application;
using UniversityRegistration.Contracts;
using UniversityRegistration.Data;
using UniversityRegistration.Endpoints;
using UniversityRegistration.Models;

static class CacheInvalidationChecks
{
    static void Check(bool value,string message){if(!value)throw new BehaviorFailure("Cache invalidation: "+message);}
    internal sealed class Observation : DbCommandInterceptor, ILoggerProvider, ILogger
    {
        public int Sql,Hits,Misses,DetailHits,NegativeHits,DetailMisses;
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,CommandExecutedEventData data,DbDataReader result,CancellationToken ct=default)
        {if(command.CommandText.StartsWith("SELECT") && command.CommandText.Contains("[Courses]"))Interlocked.Increment(ref Sql);return ValueTask.FromResult(result);}
        public ILogger CreateLogger(string category)=>this;
        public bool IsEnabled(LogLevel level)=>true;
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public void Dispose(){}
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? error,Func<TState,Exception?,string> formatter)
        {if(id.Id==5401)Interlocked.Increment(ref Hits);if(id.Id==5402)Interlocked.Increment(ref Misses);if(id.Id==5801)Interlocked.Increment(ref DetailHits);if(id.Id==5802)Interlocked.Increment(ref NegativeHits);if(id.Id==5803)Interlocked.Increment(ref DetailMisses);}
    }
    // EF closes this reader only after ToListAsync has enumerated/materialized every DTO.
    // Pause disposal, before ReadAsync returns and the production endpoint calls cache.Set.
    internal sealed class MaterializedGate : DbCommandInterceptor
    {
        int armed;
        bool detail;
        public readonly TaskCompletionSource<int> Reached=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Arm()=>Interlocked.Exchange(ref armed,1);
        public void ArmDetail(){detail=true;Arm();}
        public override async ValueTask<InterceptionResult> DataReaderClosingAsync(DbCommand command,DataReaderClosingEventData data,InterceptionResult result)
        {
            if(command.CommandText.Contains("[Courses]") && (detail ? !command.CommandText.Contains("OFFSET") : command.CommandText.Contains("OFFSET")) && Interlocked.Exchange(ref armed,0)==1)
            {Reached.TrySetResult(data.ReadCount);await Release.Task.WaitAsync(TimeSpan.FromSeconds(20));}
            return result;
        }
    }
    sealed class CancelAfterSave(CancellationTokenSource source) : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data,int result,CancellationToken ct=default)
        {source.Cancel();return ValueTask.FromResult(result);}
    }
    public static async Task Run(string root,Func<UniversityDbContext> factory)
    {
        await using(var db=factory()){await db.Database.MigrateAsync();Check(!await db.Courses.AnyAsync(),"fresh isolated DB required");}
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        await using var identity=new CatalogTestIdentity(root,port,factory);
        var observation=new Observation();var gate=new MaterializedGate();
        var rows=Enumerable.Range(1,25).Select(i=>new Course{Code=$"INV56_{i:00}",Name=$"Course {i:00}",Credits=2}).ToList();
        WebApplication? app=null;Task<JsonNode?>? oldRead=null;Exception? primary=null;
        string connection;await using(var db=factory())connection=db.Database.GetConnectionString()!;
        var cache=new CatalogCache();
        try
        {
            await using(var db=factory()){db.Courses.AddRange(rows);await db.SaveChangesAsync();}
            var b=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});
            b.Configuration["Jwt:Enabled"]="false";b.Configuration["Jwt:DevTokenEnabled"]="false";
            b.Logging.ClearProviders();b.Logging.AddProvider(observation);
            identity.Configure(b);
            b.Services.AddDbContext<UniversityDbContext>(o=>o.UseSqlServer(connection).AddInterceptors(observation,gate));
            b.Services.AddSingleton(_=>cache);b.Services.AddSingleton(new CatalogCachePolicy(TimeSpan.FromSeconds(30)));
            b.Services.AddScoped<CourseCatalogReader>();
            app=b.Build();
            app.UseExceptionHandler(new ExceptionHandlerOptions {SuppressDiagnosticsCallback=_=>true,ExceptionHandler=async c=>await Results.Problem(statusCode:500,title:"Request failed").ExecuteAsync(c)});
            app.UseRouting();app.UseAuthentication();app.UseAuthenticationAbuse();app.UseAuthorization();
            app.MapAccountSessionEndpoints();app.MapCourseEndpoints();
            await app.StartAsync();await identity.LoginAsync();
            var client=identity.Client;
            async Task<JsonNode?> Read(string path)
            {using var r=await client.GetAsync(path);Check(r.IsSuccessStatusCode,"GET success");return JsonNode.Parse(await r.Content.ReadAsStringAsync());}
            void Expected(JsonNode? json,int page,int size,string? firstOverride=null)
            {
                var expected=rows.OrderBy(c=>c.Id).Skip((page-1)*size).Take(size).ToArray();
                Check(json!["totalCount"]!.GetValue<int>()==rows.Count&&json["page"]!.GetValue<int>()==page&&json["pageSize"]!.GetValue<int>()==size,"page totals");
                var items=json["items"]!.AsArray();Check(items.Count==expected.Length,"page size");
                for(int i=0;i<expected.Length;i++)Check(items[i]!["id"]!.GetValue<int>()==expected[i].Id&&items[i]!["code"]!.GetValue<string>()==expected[i].Code&&items[i]!["name"]!.GetValue<string>()==(i==0&&firstOverride is not null?firstOverride:expected[i].Name),"independent row/order/name");
            }
            async Task Page(int page,int size,bool hit)
            {
                int sql=observation.Sql,hits=observation.Hits,misses=observation.Misses;
                Expected(await Read($"/courses/catalog?page={page}&pageSize={size}"),page,size);
                Check(observation.Sql-sql==(hit?0:2)&&observation.Hits-hits==(hit?1:0)&&observation.Misses-misses==(hit?0:1),"actual SQL/hit/miss");
            }
            async Task<(int Status,JsonNode? Body)> Write(HttpMethod method,string path,object body)
            {using var request=new HttpRequestMessage(method,path){Content=JsonContent.Create(body)};using var r=await client.SendAsync(request);return ((int)r.StatusCode,JsonNode.Parse(await r.Content.ReadAsStringAsync()));}
            async Task<string> Version()=> (await Read("/courses/"+rows[0].Id))!["rowVersion"]!.GetValue<string>();
            foreach(var size in new[]{10,20,50})for(int page=1;page<=5;page++)await Page(page,size,false);
            await Page(1,20,true);long before=cache.Generation;
            var created=await Write(HttpMethod.Post,"/courses",new{code="INV56_26",name="Course 26",credits=2});
            Check(created.Status==201&&cache.Generation==before+1,"POST committed then invalidated");
            rows.Add(new Course{Id=created.Body!["id"]!.GetValue<int>(),Code="INV56_26",Name="Course 26",Credits=2});
            foreach(var size in new[]{10,20,50})for(int page=1;page<=5;page++)await Page(page,size,false);
            var version=await Version();before=cache.Generation;
            var updated=await Write(HttpMethod.Put,"/courses/"+rows[0].Id,new{code=rows[0].Code,name="Updated",credits=2,rowVersion=version});
            Check(updated.Status==200&&cache.Generation==before+1,"PUT committed then invalidated");rows[0].Name="Updated";
            await Page(1,20,false);await Page(1,20,true);
            before=cache.Generation;
            Check((await Write(HttpMethod.Post,"/courses",new{code="",name="Invalid",credits=-1})).Status==400,"validation400");
            Check((await Write(HttpMethod.Post,"/courses",new{code=rows[0].Code,name="Duplicate",credits=2})).Status==409,"unique409");
            Check((await Write(HttpMethod.Put,"/courses/"+rows[0].Id,new{code=rows[0].Code,name="Stale",credits=2,rowVersion=version})).Status==409,"rowversion409");
            Check((await Write(HttpMethod.Put,"/courses/2147483647",new{code="MISSING",name="Missing",credits=2,rowVersion=version})).Status==404,"missing404");
            await using(var db=factory())await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.Courses ADD CONSTRAINT CK_INV56_Fault CHECK(Name <> N'FAIL56');");
            Check((await Write(HttpMethod.Post,"/courses",new{code="INV56_FAIL",name="FAIL56",credits=2})).Status==500,"real INSERT failure500");
            Check((await Write(HttpMethod.Put,"/courses/"+rows[0].Id,new{code=rows[0].Code,name="FAIL56",credits=2,rowVersion=await Version()})).Status==500,"real UPDATE failure500");
            Check(cache.Generation==before,"failures never invalidate");await Page(1,20,true);
            await using(var db=factory()){Check(await db.Courses.CountAsync()==26&&(await db.Courses.FindAsync(rows[0].Id))!.Name=="Updated","failed writes preserve DB");await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.Courses DROP CONSTRAINT CK_INV56_Fault;");}
            Console.WriteLine("PASS invalidation HTTPS: POST invalidates all15 keys; PUT miss2/hit0; validation/unique/stale/missing/real SQL failures preserve generation/DB/cache");

            // Force a genuine new generation through successful HTTP PUT, not a test-only invalidator.
            var prep=await Write(HttpMethod.Put,"/courses/"+rows[0].Id,new{code=rows[0].Code,name="Race old",credits=2,rowVersion=await Version()});
            Check(prep.Status==200,"race preparation write");rows[0].Name="Race old";
            long oldGeneration=cache.Generation;gate.Arm();oldRead=Read("/courses/catalog");
            int reads=await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Check(reads>=20,"old page enumerated/materialized before gate");
            Check(cache.Generation==oldGeneration&&!cache.TryGetValue(CatalogCacheKey.From(new(),oldGeneration),out _),"A pinned old generation, not cached yet");
            var winner=await Write(HttpMethod.Put,"/courses/"+rows[0].Id,new{code=rows[0].Code,name="Race current",credits=2,rowVersion=await Version()});
            Check(winner.Status==200&&cache.Generation==oldGeneration+1,"B commit and real invalidation complete");rows[0].Name="Race current";
            // A and C may share a fixed stripe. Never wait for C while holding A at the test barrier.
            bool collision=cache.Loads.GateIndex(CatalogCacheKey.From(new(),oldGeneration))==cache.Loads.GateIndex(CatalogCacheKey.From(new(),cache.Generation));
            if(collision)gate.Release.TrySetResult();
            await Page(1,20,false); // C starts after B; separate request/context.
            gate.Release.TrySetResult();Expected(await oldRead.WaitAsync(TimeSpan.FromSeconds(20)),1,20,"Race old");oldRead=null;
            Check(cache.TryGetValue(CatalogCacheKey.From(new(),oldGeneration),out var old)&&old!.Items[0].Name=="Race old","A late fill only old key");
            await Page(1,20,true);
            Console.WriteLine($"PASS race: A materialized (ReadCount={reads}), B committed/invalidation, C current miss2, late A old response/key, next current hit0");

            // A known successful save must invalidate even if request cancellation is set immediately afterward.
            using var cancel=new CancellationTokenSource();before=cache.Generation;
            await using(var db=new UniversityDbContext(new DbContextOptionsBuilder<UniversityDbContext>().UseSqlServer(connection).AddInterceptors(new CancelAfterSave(cancel)).Options))
            {
                var r=await CourseEndpoints.UpdateAsync(rows[0].Id,new(rows[0].Code,"After cancellation",2,await Version()),db,cache,cancel.Token);
                Check(r is IStatusCodeHttpResult {StatusCode:200}&&cancel.IsCancellationRequested&&cache.Generation==before+1,"known commit invalidates despite later cancellation");
            }
            rows[0].Name="After cancellation";await Page(1,20,false);
            before=cache.Generation;
            await using(var db=factory())
            {
                await using var tx=await db.Database.BeginTransactionAsync();
                try{await CourseEndpoints.CreateAsync(new("INV56_OUTER","Outer",2),db,cache,default);throw new BehaviorFailure("outer transaction accepted");}catch(InvalidOperationException){}
                await tx.RollbackAsync();
            }
            Check(cache.Generation==before,"outer rollback no invalidation");
            // Old generations can exhaust the budget; returning correct DB data does not require admission.
            using(var tiny=new CatalogCache(1))
            {
                var oldKey=CatalogCacheKey.From(new());tiny.Set(oldKey,new(Array.AsReadOnly(new[]{new CourseListItemDto(-1,"old","old")}),1,20,1),TimeSpan.FromSeconds(30));
                Check(tiny.TryGetValue(oldKey,out _),"old generation occupies budget");tiny.AdvanceGeneration();
                await using var db=factory();var r=await CourseCatalogEndpoint.GetAsync(new(db),tiny,new(TimeSpan.FromSeconds(30)),Microsoft.Extensions.Logging.Abstractions.NullLogger<CourseCatalogReader>.Instance,default);
                var result=(CourseCatalogResponse)((IValueHttpResult)r).Value!;
                Check(result.TotalCount==26&&result.Items[0].Name==rows[0].Name,"old generation budget cannot corrupt DB response");
            }
            await using(var db=factory()){Check(!db.Database.HasPendingModelChanges()&&!(await db.Database.GetPendingMigrationsAsync()).Any(),"model/snapshot");Check((await db.Courses.FindAsync(rows[0].Id))!.Name==rows[0].Name,"postcommit cancellation persisted");}
            Console.WriteLine("PASS known-commit cancellation/outer transaction guard/old generation budget; model aligned");
        }
        catch(Exception ex){primary=ex;throw;}
        finally
        {
            gate.Release.TrySetResult();
            if(oldRead is not null)try{await oldRead.WaitAsync(TimeSpan.FromSeconds(25));}catch{if(primary is null)throw;}
            try
            {
                if(app is not null){await app.StopAsync();await app.DisposeAsync();}
                await using var db=factory();await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID(N'dbo.CK_INV56_Fault',N'C') IS NOT NULL ALTER TABLE dbo.Courses DROP CONSTRAINT CK_INV56_Fault;");
                await db.Courses.Where(c=>c.Code.StartsWith("INV56_")).ExecuteDeleteAsync();
                await identity.CleanupAsync();Console.WriteLine("PASS invalidation host/identity/course/gate cleanup");
            }
            catch{if(primary is null)throw;Console.Error.WriteLine("Invalidation cleanup failed; original error retained.");}
        }
    }
}
