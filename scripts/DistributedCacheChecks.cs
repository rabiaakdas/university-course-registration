using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using UniversityRegistration.Accounts;
using UniversityRegistration.Application;
using UniversityRegistration.Contracts;
using UniversityRegistration.Data;
using UniversityRegistration.Endpoints;
using UniversityRegistration.Models;

static class DistributedCacheChecks
{
    static void Check(bool condition,string message){if(!condition)throw new BehaviorFailure("Distributed cache: "+message);}
    // Test executable only: real HTTPS/Identity/endpoints, IPC over stdin (no fault HTTP route).
    public static async Task Host(string[] args)
    {
        var b=WebApplication.CreateBuilder(args);
        var observation=new CacheInvalidationChecks.Observation();
        var gate=new CacheInvalidationChecks.MaterializedGate();
        b.Logging.ClearProviders();b.Logging.AddProvider(observation);
        b.Services.AddDbContext<UniversityDbContext>(o=>o.UseSqlServer(b.Configuration.GetConnectionString("UniversityDatabase")).AddInterceptors(observation,gate));
        b.Services.AddAccountIdentity(b.Configuration,b.Environment);AuthAbuseTestSettings.Configure(b);
        b.Services.AddCatalogCache(b.Configuration);b.Services.AddScoped<CourseCatalogReader>();
        await using var app=b.Build();
        app.UseExceptionHandler(new ExceptionHandlerOptions{SuppressDiagnosticsCallback=_=>true,ExceptionHandler=async c=>await Results.Problem(statusCode:500,title:"Request failed").ExecuteAsync(c)});
        app.UseRouting();app.UseAuthentication();app.UseAuthenticationAbuse();app.UseAuthorization();
        app.MapAccountSessionEndpoints();app.MapCourseEndpoints();
        await app.StartAsync();Console.WriteLine("IPC READY");
        // Commands are issued sequentially; gate wait is separately coordinated by the parent.
        try
        {
            while(await Console.In.ReadLineAsync() is { } command)
            {
                if(command=="STOP")break;
                if(command=="OBS")Console.WriteLine($"IPC OBS {observation.Sql} {observation.Hits} {observation.Misses} {observation.DetailHits} {observation.NegativeHits} {observation.DetailMisses}");
                else if(command=="GEN")Console.WriteLine("IPC GEN "+await app.Services.GetRequiredService<CatalogCache>().GetGenerationAsync(default));
                else if(command=="ARMDETAIL"){gate.ArmDetail();Console.WriteLine("IPC ARMED");}
                else if(command=="ARM"){gate.Arm();Console.WriteLine("IPC ARMED");}
                else if(command=="REACHED"){var count=await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));Console.WriteLine($"IPC REACHED {count}");}
                else if(command=="RELEASE"){gate.Release.TrySetResult();Console.WriteLine("IPC RELEASED");}
            }
        }
        finally{gate.Release.TrySetResult();await app.StopAsync();}
    }
    internal sealed class Instance : IAsyncDisposable
    {
        readonly string root,sql,redis,prefix,backend;
        readonly int? negativeSeconds;
        readonly Channel<string> messages=Channel.CreateUnbounded<string>();
        Process? process;
        public CatalogTestIdentity Identity {get;}
        public HttpClient Client=>Identity.Client;
        public Instance(string root,Func<UniversityDbContext> factory,string sql,string redis,string prefix,string backend="Redis",int? negativeSeconds=null)
        {
            this.root=root;this.sql=sql;this.redis=redis;this.prefix=prefix;this.backend=backend;this.negativeSeconds=negativeSeconds;
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
            Identity=new(root,port,factory);
        }
        public async Task Start()
        {
            var info=new ProcessStartInfo("dotnet"){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            info.ArgumentList.Add(typeof(DistributedCacheChecks).Assembly.Location);info.ArgumentList.Add(root);info.ArgumentList.Add("distributed-cache-host");
            Identity.Configure(info);
            info.Environment["ConnectionStrings__UniversityDatabase"]=sql;
            info.Environment["ConnectionStrings__CatalogRedis"]=redis;
            info.Environment["CatalogCache__Backend"]=backend;info.Environment["CatalogCache__Prefix"]=prefix;
            info.Environment["CatalogCache__Seconds"]="30";
            if(negativeSeconds.HasValue)info.Environment["CourseDetailCache__NegativeSeconds"]=negativeSeconds.Value.ToString();
            info.Environment["ASPNETCORE_ENVIRONMENT"]="Development";
            info.Environment["ASPNETCORE_URLS"]=Client.BaseAddress!.ToString();
            process=Process.Start(info)!;
            process.OutputDataReceived+=(_,e)=>{if(e.Data?.StartsWith("IPC ")==true)messages.Writer.TryWrite(e.Data[4..]);};
            process.ErrorDataReceived+=(_,_)=>{};process.BeginOutputReadLine();process.BeginErrorReadLine();
            Check(await Receive()=="READY","child HTTPS host ready");
        }
        async Task<string> Receive(){using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(30));return await messages.Reader.ReadAsync(limit.Token);}
        public async Task<string> Command(string value){await process!.StandardInput.WriteLineAsync(value);await process.StandardInput.FlushAsync();return await Receive();}
        public async Task<int[]> Observe(){var line=await Command("OBS");Check(line.StartsWith("OBS "),"observation IPC");return line[4..].Split(' ').Select(int.Parse).ToArray();}
        public async Task Stop()
        {
            if(process is null)return;
            try
            {
                if(!process.HasExited){await process.StandardInput.WriteLineAsync("STOP");await process.StandardInput.FlushAsync();await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));}
                Check(process.ExitCode==0,"child completed cleanly");
            }
            finally{if(!process.HasExited){process.Kill(true);await process.WaitForExitAsync();}process.Dispose();process=null;}
        }
        public async ValueTask DisposeAsync(){try{await Stop();}finally{await Identity.DisposeAsync();}}
    }
    public static async Task Run(string root,Func<UniversityDbContext> factory)
    {
        var redis=Environment.GetEnvironmentVariable("CatalogRedisTestConnection") ?? throw new InvalidOperationException("Run scripts/verify-distributed-cache.ps1 to supply an isolated Redis.");
        var prefix="university:test57:"+Guid.NewGuid().ToString("N");
        using var connection=await ConnectionMultiplexer.ConnectAsync(redis);
        using var store=new RedisCatalogCache(redis,prefix,NullLogger<RedisCatalogCache>.Instance);
        using var other=new RedisCatalogCache(redis,prefix,NullLogger<RedisCatalogCache>.Instance);
        using var provider=new RedisCache(Options.Create(new RedisCacheOptions{Configuration=redis}));
        var metadata=connection.GetDatabase();
        var ownedKeys=new HashSet<RedisKey>{store.GenerationKey};
        string sql;await using(var db=factory())sql=db.Database.GetConnectionString()!;
        var rows=Enumerable.Range(1,25).Select(i=>new Course{Code=$"RED57_{i:00}",Name=$"İstanbul öğrenci Çığ ŞÖÜ {i:00}",Credits=2}).ToList();
        // Dispose B before A: A's fixture created the shared role.
        await using var a=new Instance(root,factory,sql,redis,prefix);
        await using var b=new Instance(root,factory,sql,redis,prefix);
        Task<JsonNode>? late=null;Exception? primary=null;
        async Task<string> Generation()=>await store.GetGenerationAsync(default);
        async Task TrackKeys()
        {
            var generation=await Generation();
            foreach(var size in new[]{10,20,50})for(int page=1;page<=5;page++)ownedKeys.Add(store.PayloadKey(CatalogCacheKey.From(new(null,null,page,size),generation)));
        }
        async Task<JsonNode> Read(Instance instance,string path,int reads,int hits,int misses)
        {
            await TrackKeys();var before=await instance.Observe();
            using var response=await instance.Client.GetAsync(path);Check(response.StatusCode==HttpStatusCode.OK,"catalog HTTP200");
            var result=JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            var after=await instance.Observe();
            Check(after[0]-before[0]==reads&&after[1]-before[1]==hits&&after[2]-before[2]==misses,$"SQL/hit/miss expected {reads}/{hits}/{misses}");
            Console.WriteLine($"PASS distributed catalog SQL={reads} hit={hits} miss={misses}");return result;
        }
        void Expected(JsonNode json,int page=1,int size=20,string? oldName=null)
        {
            Check(json["totalCount"]!.GetValue<int>()==rows.Count&&json["page"]!.GetValue<int>()==page&&json["pageSize"]!.GetValue<int>()==size,"page metadata");
            var expected=rows.OrderBy(x=>x.Id).Skip((page-1)*size).Take(size).ToArray();var actual=json["items"]!.AsArray();Check(actual.Count==expected.Length,"item count");
            for(int i=0;i<expected.Length;i++)Check(actual[i]!["id"]!.GetValue<int>()==expected[i].Id&&actual[i]!["code"]!.GetValue<string>()==expected[i].Code&&actual[i]!["name"]!.GetValue<string>()==(i==0&&oldName is not null?oldName:expected[i].Name),"independent Turkish fixture/order");
        }
        async Task<string> Version(){ownedKeys.Add(store.DetailKey(new(await Generation(),rows[0].Id)));using var r=await b.Client.GetAsync($"/courses/{rows[0].Id}");r.EnsureSuccessStatusCode();return JsonNode.Parse(await r.Content.ReadAsStringAsync())!["rowVersion"]!.GetValue<string>();}
        async Task Put(string name,int status,string? version=null)
        {
            var before=await Generation();using var r=await b.Client.PutAsJsonAsync($"/courses/{rows[0].Id}",new{code=rows[0].Code,name,credits=2,rowVersion=version??await Version()});
            Check((int)r.StatusCode==status,"PUT status");Check((await Generation()!=before)==(status==200),"commit/failure generation boundary");
            if(status==200)rows[0].Name=name;
        }
        try
        {
            await using(var db=factory()){await db.Database.MigrateAsync();Check(!await db.Courses.AnyAsync(),"fresh isolated DB");}
            // Both independent owners compete to initialize one Redis key with SET NX.
            var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<string> Init(RedisCatalogCache owner){await ready.Task;return await owner.GetGenerationAsync(default);}
            var first=Init(store);var second=Init(other);ready.SetResult();var winners=await Task.WhenAll(first,second);
            Check(winners[0]==winners[1],"SET NX common winner");Check(await metadata.KeyTimeToLiveAsync(store.GenerationKey) is null,"generation has no TTL");
            await using(var db=factory()){db.Courses.AddRange(rows);await db.SaveChangesAsync();}
            await a.Start();await b.Start();await a.Identity.LoginAsync();await b.Identity.LoginAsync();
            Expected(await Read(a,"/courses/catalog",2,0,1));Expected(await Read(b,"/courses/catalog",0,1,0));
            await b.Stop();await b.Start();Expected(await Read(b,"/courses/catalog",0,1,0));await b.Identity.LoginAsync();
            Expected(await Read(a,"/courses/catalog?page=2",2,0,1),2);Expected(await Read(b,"/courses/catalog?pageSize=10",2,0,1),1,10);
            Expected(await Read(a,"/courses/catalog?pageSize=10",0,1,0),1,10);
            Expected(await Read(b,"/courses/catalog?credits=2",2,0,0));
            using(var invalid=await a.Client.GetAsync("/courses/catalog?page=0"))Check((int)invalid.StatusCode==400,"invalid query");
            var key=CatalogCacheKey.From(new(),await Generation());ownedKeys.Add(store.PayloadKey(key));
            foreach(var malformed in new[]{"{", "{}", "{\"Version\":2,\"Page\":1,\"PageSize\":20,\"TotalCount\":0,\"Items\":[]}"})
            {
                await provider.SetAsync(store.PayloadKey(key),Encoding.UTF8.GetBytes(malformed),new DistributedCacheEntryOptions{AbsoluteExpirationRelativeToNow=TimeSpan.FromSeconds(30)});
                Expected(await Read(a,"/courses/catalog",2,0,1));
            }
            var value=await store.GetAsync(key,default);Check(value is not null,"valid roundtrip");
            try{((IList<CourseListItemDto>)value!.Items)[0]=new(0,"bad","bad");throw new BehaviorFailure("mutable distributed result");}catch(NotSupportedException){}
            var stale=await Version();await Put("Güncel öğretim",200);Expected(await Read(a,"/courses/catalog",2,0,1));Expected(await Read(b,"/courses/catalog",0,1,0));
            await Put("Stale",409,stale);await Put("",400);
            var before=await Generation();using(var absent=await b.Client.PutAsJsonAsync("/courses/2147483647",new{code="RED57_NO",name="Absent",credits=2,rowVersion=stale}))Check((int)absent.StatusCode==404,"missing course");Check(await Generation()==before,"404 no invalidation");
            using(var duplicate=await b.Client.PostAsJsonAsync("/courses",new{code=rows[0].Code,name="Duplicate",credits=2}))Check((int)duplicate.StatusCode==409,"unique rejection");Check(await Generation()==before,"409 no invalidation");
            await using(var db=factory())await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.Courses ADD CONSTRAINT CK_RED57_Fault CHECK (Name<>N'RED57_FAULT');");
            await Put("RED57_FAULT",500);Expected(await Read(a,"/courses/catalog",0,1,0));
            await using(var db=factory())await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.Courses DROP CONSTRAINT CK_RED57_Fault;");
            using(var anon=a.Identity.AnonymousClient())using(var r=await anon.PostAsJsonAsync("/courses",new{code="RED57_NO",name="Forbidden",credits=2}))Check((int)r.StatusCode==401,"anonymous denied");
            using(var student=await b.Identity.NewRoleClientAsync(UniversityRoles.Student))using(var r=await student.PostAsJsonAsync("/courses",new{code="RED57_NO",name="Forbidden",credits=2}))Check((int)r.StatusCode==403,"role denied");
            var csrf=b.Client.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();b.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            using(var r=await b.Client.PostAsJsonAsync("/courses",new{code="RED57_NO",name="Forbidden",credits=2}))Check((int)r.StatusCode==400,"CSRF denied");b.Client.DefaultRequestHeaders.Add("X-CSRF-TOKEN",csrf);
            Check(await Generation()==before,"access failures no invalidation");
            // New generation is cold, so A really reads/materializes old SQL before B's write.
            await Put("Yarış öncesi",200);var old=rows[0].Name;var pinned=await Generation();
            Check(await a.Command("ARM")=="ARMED","gate armed");
            await TrackKeys();var raceBefore=await a.Observe();
            async Task<JsonNode> OldRead(){using var r=await a.Client.GetAsync("/courses/catalog");Check(r.IsSuccessStatusCode,"late A HTTP200");return JsonNode.Parse(await r.Content.ReadAsStringAsync())!;}
            late=OldRead();
            Check(await a.Command("REACHED")=="REACHED 21","20 DTOs materialized before Set");
            Check(await Generation()==pinned,"A pinned old generation");await Put("Yarış sonrası",200);
            // C is B's next HTTP request, begun after B's successful write/invalidation.
            Expected(await Read(b,"/courses/catalog",2,0,1));Check(await a.Command("RELEASE")=="RELEASED","release A");
            Expected(await late,oldName:old);late=null;var raceAfter=await a.Observe();
            Check(raceAfter[0]-raceBefore[0]==2 && raceAfter[2]-raceBefore[2]==1,"A materialized real miss/two SQL");
            Expected(await Read(a,"/courses/catalog",0,1,0));
            var lost=await Generation();await metadata.KeyDeleteAsync(store.GenerationKey);
            Check(await Generation()!=lost,"lost metadata gets fresh namespace");Expected(await Read(b,"/courses/catalog",2,0,1));
            await using(var db=factory()){Check(await db.Courses.CountAsync()==25,"only intended fixture writes");Check((await db.Courses.FindAsync(rows[0].Id))!.Name==rows[0].Name,"committed row current");Check(!db.Database.HasPendingModelChanges(),"model aligned");}
            Console.WriteLine("PASS two separate API processes: shared cold/hit/restart, keys/roundtrip/corruption, write/access failures, committed invalidation, late old load, metadata loss/NX");
        }
        catch(Exception ex){primary=ex;throw;}
        finally
        {
            // Gate has its own 20s bound; drain requests before disposing processes/contexts.
            if(late is not null)try{await a.Command("RELEASE");await late.WaitAsync(TimeSpan.FromSeconds(25));}catch{if(primary is null)throw;}
            var cleanupFailed=false;
            async Task Clean(Func<Task> action)
            {
                try{await action();}
                catch(Exception ex){cleanupFailed=true;Console.Error.WriteLine("Distributed cleanup failure: "+ex.GetType().Name);}
            }
            await Clean(b.Stop);await Clean(a.Stop);
            await Clean(b.Identity.CleanupAsync);await Clean(a.Identity.CleanupAsync);
            await Clean(async()=>{await metadata.KeyDeleteAsync(ownedKeys.ToArray());});
            // The runner verified a new unique DB; dropping it also handles partial migration failure.
            await Clean(async()=>{await using var db=factory();await db.Database.EnsureDeletedAsync();});
            if(cleanupFailed && primary is null)throw new InvalidOperationException("Distributed cache cleanup failed.");
            if(!cleanupFailed)Console.WriteLine("PASS owned Redis keys/SQL database/HTTPS children cleaned; no FLUSH");
        }
    }
}
