using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using UniversityRegistration.Application;
using UniversityRegistration.Contracts;
using UniversityRegistration.Data;
using UniversityRegistration.Endpoints;
using UniversityRegistration.Models;

static class StampedeChecks
{
    static void Check(bool value,string message) { if(!value)throw new BehaviorFailure("Stampede: "+message); }
    sealed class Trace : ILogger<CourseCatalogReader>
    {
        public int Loads,Second;
        public readonly System.Threading.Channels.Channel<bool> Waits=System.Threading.Channels.Channel.CreateUnbounded<bool>();
        public void Drain(){while(Waits.Reader.TryRead(out _)) {}}
        public async Task WaitFor(int count){for(int i=0;i<count;i++)await Waits.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));}
        public bool IsEnabled(LogLevel level)=>true;
        public IDisposable? BeginScope<T>(T state) where T:notnull=>null;
        public void Log<T>(LogLevel level,EventId id,T state,Exception? ex,Func<T,Exception?,string> format)
        {if(id.Id==5901)Waits.Writer.TryWrite(true);if(id.Id==5403)Interlocked.Increment(ref Loads);if(id.Id==5902)Interlocked.Increment(ref Second);}
    }
    sealed class Gate : DbCommandInterceptor
    {
        public int Sql;
        int armed=1;
        public readonly TaskCompletionSource Reached=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand cmd,CommandEventData data,InterceptionResult<DbDataReader> result,CancellationToken ct=default)
        {
            if(cmd.CommandText.Contains("[Courses]"))
            {
                Interlocked.Increment(ref Sql);
                if(Interlocked.Exchange(ref armed,0)==1) {Reached.TrySetResult();await Release.Task.WaitAsync(TimeSpan.FromSeconds(20),ct);}
            }
            return result;
        }
    }
    public static async Task Run(string root,Func<UniversityDbContext> factory,bool useRedis)
    {
        var policy=new CatalogCachePolicy(TimeSpan.FromSeconds(30));
        Check(policy.SelectLifetime(0)==TimeSpan.FromSeconds(25)&&policy.SelectLifetime(1)==policy.Lifetime,"jitter endpoints");
        foreach(var seconds in new[]{1,3,30,300})for(int i=0;i<=100;i++)
        {var p=new CatalogCachePolicy(TimeSpan.FromSeconds(seconds));var ttl=p.SelectLifetime(i/100d);Check(ttl>TimeSpan.Zero&&ttl<=p.Lifetime,"bounded positive jitter");}
        using(var gates=new CatalogLoadCoordinator())
        {
            var references=new HashSet<SemaphoreSlim>();
            for(int i=0;i<10000;i++) references.Add(gates.Gate(CatalogCacheKey.From(new(page:i+1),i)));
            Check(references.Count<=32&&CatalogLoadCoordinator.GateCount==32,"fixed coordination cardinality");
            var key=CatalogCacheKey.From(new());Check(ReferenceEquals(gates.Gate(key),gates.Gate(key with {})),"equal keys share gate");
        }
        string sql;await using(var db=factory())sql=db.Database.GetConnectionString()!;
        string prefix="university:test59:"+Guid.NewGuid().ToString("N");
        var redisAddress=useRedis?Environment.GetEnvironmentVariable("CatalogRedisTestConnection")??throw new InvalidOperationException("Use verify-distributed-cache.ps1 -Mode stampede."):"localhost:6379";
        using var redis=useRedis?new RedisCatalogCache(redisAddress,prefix,NullLogger<RedisCatalogCache>.Instance):null;
        using var connection=useRedis?await ConnectionMultiplexer.ConnectAsync(redisAddress):null;
        using var cache=redis is null?new CatalogCache():new CatalogCache(redis);
        var owned=new HashSet<RedisKey>();
        var trace=new Trace();var tasks=new List<Task>();var gatesToRelease=new List<Gate>();Exception? primary=null;
        async Task<CourseCatalogResponse> Read(Gate gate,CancellationToken ct=default,int page=1,int size=20)
        {
            var key=CatalogCacheKey.From(new(page:page,pageSize:size),await cache.GetGenerationAsync(ct));
            if(redis is not null)lock(owned)owned.Add(redis.PayloadKey(key));
            await using var db=new UniversityDbContext(new DbContextOptionsBuilder<UniversityDbContext>().UseSqlServer(sql).AddInterceptors(gate).Options);
            var r=await CourseCatalogEndpoint.GetAsync(new(db),cache,policy,trace,ct,page:page,pageSize:size);
            return (CourseCatalogResponse)((IValueHttpResult)r).Value!;
        }
        Gate NewGate(){var g=new Gate();gatesToRelease.Add(g);return g;}
        async Task Cancelled(Task task){try{await task;throw new BehaviorFailure("expected cancellation");}catch(OperationCanceledException){}}
        void Expected(CourseCatalogResponse r,int page=1,int size=20)
        {Check(r.TotalCount==25&&r.Page==page&&r.PageSize==size,"page metadata");Check(r.Items.Select(x=>x.Code).SequenceEqual(Enumerable.Range((page-1)*size+1,Math.Max(0,Math.Min(size,25-(page-1)*size))).Select(i=>$"ST59_{i:D2}")),"independent ordered fixture");}
        try
        {
            await CacheInvalidationChecks.Run(root,factory);
            await using(var db=factory())
            {await db.Database.MigrateAsync();Check(!await db.Courses.AnyAsync(),"fresh owned database");db.Courses.AddRange(Enumerable.Range(1,25).Select(i=>new Course{Code=$"ST59_{i:D2}",Name="Course "+i,Credits=2}));await db.SaveChangesAsync();}
            var gate=NewGate();var first=Read(gate);tasks.Add(first);await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
            trace.Drain();
            var followers=Enumerable.Range(0,7).Select(_=>Read(gate)).ToArray();tasks.AddRange(followers);
            await trace.WaitFor(7); // Every follower passed its miss lookup and reached the held gate.
            gate.Release.TrySetResult();foreach(var r in await Task.WhenAll(followers.Prepend(first)).WaitAsync(TimeSpan.FromSeconds(25)))Expected(r);
            Check(trace.Loads==1&&gate.Sql==2,"one completed catalog load, count/items two actual SQL commands");
            Check(trace.Second==7,"seven waiters second lookup avoids DB");
            Console.WriteLine($"PASS same-key: loads={trace.Loads}, SQL={gate.Sql}, second-check hits={trace.Second}");
            if(connection is not null)
            {
                var key=redis!.PayloadKey(CatalogCacheKey.From(new(),await cache.GetGenerationAsync(default)));
                var before=await connection.GetDatabase().KeyTimeToLiveAsync(key);await Read(gate);
                var after=await connection.GetDatabase().KeyTimeToLiveAsync(key);
                Check(before>TimeSpan.Zero&&before<=TimeSpan.FromSeconds(30)&&after<=before,"Redis TTL bounded and hit does not extend");
            }
            await cache.InvalidateAfterCommitAsync();
            gate=NewGate();first=Read(gate);tasks.Add(first);await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
            trace.Drain();
            using(var cancel=new CancellationTokenSource())
            {var waiter=Read(gate,cancel.Token);tasks.Add(waiter);await trace.WaitFor(1);cancel.Cancel();await Cancelled(waiter);Check(!first.IsCompleted,"waiter cancellation cannot release loader");}
            gate.Release.TrySetResult();Expected(await first);Check(gate.Sql==2,"waiter cancellation does not load");
            await cache.InvalidateAfterCommitAsync();
            gate=NewGate();
            using(var cancel=new CancellationTokenSource())
            {var loader=Read(gate,cancel.Token);tasks.Add(loader);await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20));cancel.Cancel();await Cancelled(loader);}
            gate.Release.TrySetResult();Expected(await Read(gate));Check(gate.Sql==3,"cancelled first command plus healthy count/items");
            Console.WriteLine("PASS waiter and loader cancellation separately; next healthy load progresses");
            await cache.InvalidateAfterCommitAsync();
            gate=NewGate();gate.Release.TrySetResult();
            await using(var db=factory())await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.Courses', N'ST59_Hidden';");
            try{await Read(gate);throw new BehaviorFailure("expected SQL error");}
            catch(Microsoft.Data.SqlClient.SqlException){}
            finally{await using var db=factory();await db.Database.ExecuteSqlRawAsync("EXEC sp_rename N'dbo.ST59_Hidden', N'Courses';");}
            Expected(await Read(gate));Check(gate.Sql==3,"DB error not cached and gate released");
            // Different full keys sharing a stripe must retain independent results.
            var candidates=Enumerable.Range(1,5).SelectMany(p=>new[]{10,20,50}.Select(s=>new CourseCatalogQuery(page:p,pageSize:s))).ToArray();
            CatalogCacheKey[] keys=[];IGrouping<int,CatalogCacheKey>? collision=null;
            for(int attempt=0;attempt<100&&collision is null;attempt++)
            {await cache.InvalidateAfterCommitAsync();var generation=await cache.GetGenerationAsync(default);keys=candidates.Select(q=>CatalogCacheKey.From(q,generation)).ToArray();collision=keys.GroupBy(cache.Loads.GateIndex).FirstOrDefault(g=>g.Count()>1);}
            Check(collision is not null,"found admitted stripe collision");
            var pair=collision!.Take(2).ToArray();gate=NewGate();
            first=Read(gate,page:pair[0].Page,size:pair[0].PageSize);tasks.Add(first);await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
            trace.Drain();
            var second=Read(gate,page:pair[1].Page,size:pair[1].PageSize);tasks.Add(second);await trace.WaitFor(1);Check(gate.Sql==1,"collision waiter cannot enter DB while first holds stripe");gate.Release.TrySetResult();
            Expected(await first,pair[0].Page,pair[0].PageSize);Expected(await second,pair[1].Page,pair[1].PageSize);Check(gate.Sql==4,"colliding keys each load own page");
            await cache.InvalidateAfterCommitAsync();
            var gen=await cache.GetGenerationAsync(default);keys=candidates.Select(q=>CatalogCacheKey.From(q,gen)).ToArray();
            pair=[keys[0],keys.First(k=>cache.Loads.GateIndex(k)!=cache.Loads.GateIndex(keys[0]))];
            var ga=NewGate();var gb=NewGate();
            first=Read(ga,page:pair[0].Page,size:pair[0].PageSize);second=Read(gb,page:pair[1].Page,size:pair[1].PageSize);tasks.Add(first);tasks.Add(second);
            await Task.WhenAll(ga.Reached.Task,gb.Reached.Task).WaitAsync(TimeSpan.FromSeconds(20));
            ga.Release.TrySetResult();gb.Release.TrySetResult();Expected(await first,pair[0].Page,pair[0].PageSize);Expected(await second,pair[1].Page,pair[1].PageSize);
            Console.WriteLine("PASS distinct stripes parallel; colliding stripes preserve independent pages; real DB error recovery; jitter boundary checks");
            // Two actual HTTPS processes, with independent singleton gates. Both materialize before either cache write.
            if(useRedis)
            {
                await cache.InvalidateAfterCommitAsync();
                var generation=await cache.GetGenerationAsync(default);
                owned.Add(redis!.PayloadKey(CatalogCacheKey.From(new(),generation)));
                await using var a=new DistributedCacheChecks.Instance(root,factory,sql,redisAddress,prefix);
                await using var b=new DistributedCacheChecks.Instance(root,factory,sql,redisAddress,prefix);
                Task<HttpResponseMessage>? ra=null,rb=null;
                try
                {
                    await a.Start();await b.Start();await a.Command("ARM");await b.Command("ARM");
                    ra=a.Client.GetAsync("/courses/catalog");rb=b.Client.GetAsync("/courses/catalog");
                    await Task.WhenAll(a.Command("REACHED"),b.Command("REACHED"));
                    Check((await a.Observe())[0]==2&&(await b.Observe())[0]==2,"two API processes each reach count/items before Set");
                    await a.Command("RELEASE");await b.Command("RELEASE");
                    using var ar=await ra;using var br=await rb;
                    ar.EnsureSuccessStatusCode();br.EnsureSuccessStatusCode();
                    foreach(var response in new[]{ar,br})
                    {
                        var body=System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
                        Check(body["totalCount"]!.GetValue<int>()==25&&body["items"]!.AsArray().Count==20&&body["items"]![0]!["code"]!.GetValue<string>()=="ST59_01","independent HTTPS response");
                    }
                    Console.WriteLine("PASS two real API processes: both materialize before Set, 2 loads/4 SQL; no distributed single-load guarantee");
                }
                finally
                {
                    try{await a.Command("RELEASE");}catch{ }
                    try{await b.Command("RELEASE");}catch{ }
                    if(ra is not null)try{(await ra.WaitAsync(TimeSpan.FromSeconds(25))).Dispose();}catch{ }
                    if(rb is not null)try{(await rb.WaitAsync(TimeSpan.FromSeconds(25))).Dispose();}catch{ }
                }
            }
            await using(var db=factory())Check(!db.Database.HasPendingModelChanges()&&await db.Courses.CountAsync()==25,"model aligned/read-only fixture preserved");
        }
        catch(Exception ex){primary=ex;throw;}
        finally
        {
            foreach(var g in gatesToRelease)g.Release.TrySetResult();
            foreach(var task in tasks)try{await task.WaitAsync(TimeSpan.FromSeconds(25));}catch{ /* checked above or primary failure retained */ }
            try
            {
                if(connection is not null){owned.Add(redis!.GenerationKey);foreach(var key in owned)await connection.GetDatabase().KeyDeleteAsync(key);}
                await using var db=factory();await db.Database.EnsureDeletedAsync();Console.WriteLine("PASS stampede owned DB/keys cleanup");
            }
            catch{if(primary is null)throw;Console.Error.WriteLine("Stampede cleanup failed; original failure retained.");}
        }
    }
}