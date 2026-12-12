using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using UniversityRegistration.Application;
using UniversityRegistration.Contracts;
using UniversityRegistration.Data;
using UniversityRegistration.Models;

static class NegativeCacheChecks
{
    static void Check(bool value,string message){if(!value)throw new BehaviorFailure("Negative cache: "+message);}
    public static void Unit()
    {
        var dto=new CourseDetailDto(7,"TR58","İğdır öğretim",3,[1,2,3,4,5,6,7,8]);
        var positive=CourseDetailCachePayload.From(7,dto);
        var roundtrip=CourseDetailCachePayload.Decode(JsonSerializer.SerializeToUtf8Bytes(positive),7)!;
        Check(roundtrip.Found&&roundtrip.ToDto()!.Name==dto.Name&&roundtrip.ToDto()!.RowVersion.SequenceEqual(dto.RowVersion),"all DTO fields roundtrip");
        dto.RowVersion[0]=99;var copy=roundtrip.ToDto()!;copy.RowVersion[0]=98;
        Check(roundtrip.ToDto()!.RowVersion[0]==1,"cached version immutable, DTO arrays detached");
        var negative=CourseDetailCachePayload.From(7,null);
        Check(!CourseDetailCachePayload.Decode(JsonSerializer.SerializeToUtf8Bytes(negative),7)!.Found,"explicit negative distinct from miss");
        var bad=new[]{"{","{}","null",JsonSerializer.Serialize(positive with {Version=2}),JsonSerializer.Serialize(positive with {Id=8}),
            JsonSerializer.Serialize(positive with {Found=false}),JsonSerializer.Serialize(negative with {Found=true}),
            JsonSerializer.Serialize(positive with {Course=positive.Course! with {Id=8}}),
            JsonSerializer.Serialize(positive with {Course=positive.Course! with {RowVersion="bad"}}),
            "{\"Version\":1,\"Id\":7,\"Found\":false}"};
        foreach(var json in bad)Check(CourseDetailCachePayload.Decode(Encoding.UTF8.GetBytes(json),7) is null,"corruption/inconsistency is miss");
        foreach(var key in new[]{"PositiveSeconds","NegativeSeconds"})foreach(var badSetting in new[]{"","0","-1","abc","301"})
        {
            try{CourseDetailCachePolicy.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"CourseDetailCache:"+key,badSetting}}).Build());throw new BehaviorFailure("invalid TTL accepted");}
            catch(InvalidOperationException){}
        }
        var policy=CourseDetailCachePolicy.FromConfiguration(new ConfigurationBuilder().Build());
        Check(policy.Positive.TotalSeconds==30&&policy.Negative.TotalSeconds==5,"default absolute lifetimes");
        Console.WriteLine("PASS detail payload positive/negative/miss; required/version/id/found/data validation; rowversion copies; TTL guards");
    }
    public static async Task Run(string root,Func<UniversityDbContext> factory,bool useRedis)
    {
        Unit();
        var redis=useRedis ? Environment.GetEnvironmentVariable("CatalogRedisTestConnection")??throw new InvalidOperationException("Use verify-distributed-cache.ps1 -Mode negative-cache.") : "localhost:6379";
        var prefix="university:test58:"+Guid.NewGuid().ToString("N");
        using var keys=new RedisCatalogCache(redis,prefix,NullLogger<RedisCatalogCache>.Instance);
        using var connection=useRedis?await ConnectionMultiplexer.ConnectAsync(redis):null;
        using var provider=useRedis?new RedisCache(Options.Create(new RedisCacheOptions{Configuration=redis})):null;
        var owned=new HashSet<RedisKey>();
        string sql;await using(var db=factory())sql=db.Database.GetConnectionString()!;
        await using var a=new DistributedCacheChecks.Instance(root,factory,sql,redis,prefix,useRedis?"Redis":"Memory",1);
        await using var b=new DistributedCacheChecks.Instance(root,factory,sql,redis,prefix,useRedis?"Redis":"Memory",1);
        var writer=useRedis?b:a;var row=new Course{Code="NEG58_FIRST",Name="Öğretim Çığ",Credits=3};
        Task<(int Status,JsonNode Body)>? late=null;Exception? primary=null;
        async Task<string> Generation(DistributedCacheChecks.Instance host)=>(await host.Command("GEN"))[4..];
        async Task<string> Key(DistributedCacheChecks.Instance host,int id)
        {var key=keys.DetailKey(new(await Generation(host),id));owned.Add(key);owned.Add(keys.GenerationKey);return key;}
        async Task<(int Status,JsonNode Body)> Raw(DistributedCacheChecks.Instance host,int id)
        {using var r=await host.Client.GetAsync("/courses/"+id);return ((int)r.StatusCode,JsonNode.Parse(await r.Content.ReadAsStringAsync())!);}
        async Task<JsonNode> Get(DistributedCacheChecks.Instance host,int id,int status,int sqlCount,int positive,int negative,int miss)
        {
            if(id>0)await Key(host,id);var before=await host.Observe();var response=await Raw(host,id);var after=await host.Observe();
            Check(response.Status==status,"HTTP status");
            Check(after[0]-before[0]==sqlCount&&after[3]-before[3]==positive&&after[4]-before[4]==negative&&after[5]-before[5]==miss,"completed SQL/detail positive/negative/miss counts");
            if(status==404)Check(response.Body["title"]!.GetValue<string>()=="Ders bulunamadı.","unchanged404");
            Console.WriteLine($"PASS detail {status} SQL={sqlCount} positive={positive} negative={negative} miss={miss}; backend={(useRedis?"Redis":"Memory")}");return response.Body;
        }
        void Expected(JsonNode json,Course expected)
        {Check(json.AsObject().Select(p=>p.Key).Order().SequenceEqual(new[]{"code","credits","id","name","rowVersion"}),"detail fields");Check(json["id"]!.GetValue<int>()==expected.Id&&json["code"]!.GetValue<string>()==expected.Code&&json["name"]!.GetValue<string>()==expected.Name&&json["credits"]!.GetValue<int>()==expected.Credits&&json["rowVersion"]!.GetValue<string>()==Convert.ToBase64String(expected.RowVersion),"independent DB fixture/rowversion");}
        async Task<int> NextId(){await using var db=factory();return await db.Database.SqlQueryRaw<int>("SELECT CONVERT(int,current_value)+1 AS [Value] FROM sys.sequences WHERE name=N'CourseIds' AND schema_id=SCHEMA_ID(N'dbo')").SingleAsync();}
        async Task<Course> Create(string code,int expectedId)
        {
            using var r=await writer.Client.PostAsJsonAsync("/courses",new{code,name="Yeni ders",credits=2});Check((int)r.StatusCode==201,"real authenticated create201");
            Check(JsonNode.Parse(await r.Content.ReadAsStringAsync())!["id"]!.GetValue<int>()==expectedId,"fixture-predicted next sequence ID");
            await using var db=factory();return await db.Courses.SingleAsync(c=>c.Id==expectedId);
        }
        try
        {
            await using(var db=factory()){await db.Database.MigrateAsync();Check(!await db.Courses.AnyAsync(),"new isolated DB");db.Add(row);await db.SaveChangesAsync();}
            await a.Start();await b.Start();await a.Identity.LoginAsync();await b.Identity.LoginAsync();
            Expected(await Get(a,row.Id,200,1,0,0,1),row);Expected(await Get(a,row.Id,200,0,1,0,0),row);
            var missing=row.Id+10000;
            await Get(a,missing,404,1,0,0,1);await Get(a,missing,404,0,0,1,0);
            if(useRedis)await Get(b,missing,404,0,0,1,0); // Cross-process proof only in Redis mode.
            foreach(var id in new[]{missing+1,missing+2})await Get(a,id,404,1,0,0,1);
            var missingKey=await Key(a,missing);
            if(useRedis)
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while(await connection!.GetDatabase().KeyExistsAsync(missingKey)){await Task.Delay(50,timeout.Token);}
            }
            else await Task.Delay(1200); // Only the explicit 1s Memory test TTL, not race ordering.
            await Get(a,missing,404,1,0,0,1);
            if(useRedis)await connection!.GetDatabase().StringSetAsync(keys.GenerationKey,"invalid-test-metadata");
            await Get(a,0,404,0,0,0,0);await Get(a,-1,404,0,0,0,0);
            if(useRedis)await connection!.GetDatabase().KeyDeleteAsync(keys.GenerationKey);
            using(var invalid=await a.Client.GetAsync("/courses/not-an-int"))Check((int)invalid.StatusCode==404,"route constraint");
            var next=await NextId();await Get(a,next,404,1,0,0,1);
            if(useRedis)await Get(b,next,404,0,0,1,0);
            var created=await Create("NEG58_CREATED",next);Expected(await Get(a,next,200,1,0,0,1),created);
            // Real SQL failure on a cold detail key; a 500 must never turn into negative cache.
            await using(var db=factory()){await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.Courses',N'CoursesNeg58';");}
            await Get(a,row.Id,500,0,0,0,1);
            await using(var db=factory()){await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.CoursesNeg58',N'Courses';");}
            Expected(await Get(a,row.Id,200,1,0,0,1),row);
            var oldVersion=Convert.ToBase64String(row.RowVersion);
            await using(var db=factory())await db.Courses.Where(c=>c.Id==row.Id).ExecuteUpdateAsync(s=>s.SetProperty(c=>c.Name,"External change"));
            Expected(await Get(a,row.Id,200,0,1,0,0),row); // External write intentionally does not invalidate.
            var generation=await Generation(writer);
            using(var r=await writer.Client.PutAsJsonAsync("/courses/"+row.Id,new{code=row.Code,name="Stale",credits=3,rowVersion=oldVersion}))
            {Check((int)r.StatusCode==409,"cached stale rowversion409");Check(JsonNode.Parse(await r.Content.ReadAsStringAsync())!["code"]!.GetValue<string>()=="course_version_conflict","specific conflict");}
            Check(await Generation(writer)==generation,"conflict no invalidation");
            await using(var db=factory())row=await db.Courses.SingleAsync(c=>c.Id==row.Id);
            using(var r=await writer.Client.PutAsJsonAsync("/courses/"+row.Id,new{code=row.Code,name="Updated",credits=3,rowVersion=Convert.ToBase64String(row.RowVersion)}))Check((int)r.StatusCode==200,"fresh reviewed write");
            await using(var db=factory())row=await db.Courses.SingleAsync(c=>c.Id==row.Id);
            Expected(await Get(a,row.Id,200,1,0,0,1),row);
            if(useRedis)
            {
                var key=await Key(a,row.Id);var valid=CourseDetailCachePayload.From(row.Id,new(row.Id,row.Code,row.Name,row.Credits,row.RowVersion));
                foreach(var malformed in new[]{"{","{}",JsonSerializer.Serialize(valid with {Version=99}),JsonSerializer.Serialize(valid with {Found=false}),JsonSerializer.Serialize(valid with {Course=null}),JsonSerializer.Serialize(valid with {Id=missing})})
                {await provider!.SetAsync(key,Encoding.UTF8.GetBytes(malformed),new DistributedCacheEntryOptions{AbsoluteExpirationRelativeToNow=TimeSpan.FromSeconds(30)});Expected(await Get(a,row.Id,200,1,0,0,1),row);}
            }
            // Real empty SQL result is materialized/closed before A can publish it.
            var future=await NextId();var oldKey=await Key(a,future);var before=await a.Observe();
            Check(await a.Command("ARMDETAIL")=="ARMED","detail gate armed");late=Raw(a,future);
            Check(await a.Command("REACHED")=="REACHED 1","empty result really read once");
            var admitted=await Create("NEG58_RACE",future);
            Check(await a.Command("RELEASE")=="RELEASED","release old negative");Check((await late).Status==404,"already-started read may return404");late=null;
            var after=await a.Observe();Check(after[5]-before[5]==1,"A actual miss reached");
            Expected(await Get(a,future,200,1,0,0,1),admitted);Expected(await Get(a,future,200,0,1,0,0),admitted);
            await using(var db=factory()){Check(await db.Courses.CountAsync()==3,"only intended creates");Check(!db.Database.HasPendingModelChanges(),"model/snapshot unchanged");}
            Console.WriteLine(useRedis?"PASS Redis two-process positive/negative/shared invalidation/late negative/TTL/corruption":"PASS Memory/HTTPS detail behavior; shared Redis and Redis expiration/corruption NOT exercised");
        }
        catch(Exception ex){primary=ex;throw;}
        finally
        {
            if(late is not null)try{await a.Command("RELEASE");await late.WaitAsync(TimeSpan.FromSeconds(25));}catch{if(primary is null)throw;}
            bool cleanupFailed=false;
            async Task Clean(Func<Task> action){try{await action();}catch(Exception ex){cleanupFailed=true;Console.Error.WriteLine("Negative cleanup: "+ex.GetType().Name);}}
            await Clean(b.Stop);await Clean(a.Stop);
            await Clean(b.Identity.CleanupAsync);await Clean(a.Identity.CleanupAsync);
            if(useRedis)await Clean(async()=>{await connection!.GetDatabase().KeyDeleteAsync(owned.ToArray());});
            await Clean(async()=>{await using var db=factory();await db.Database.EnsureDeletedAsync();});
            if(cleanupFailed&&primary is null)throw new InvalidOperationException("Negative-cache cleanup failed.");
            if(!cleanupFailed)Console.WriteLine("PASS owned database/keys/HTTPS processes removed");
        }
    }
}
