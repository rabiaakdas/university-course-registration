using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using UniversityRegistration.Application;
using UniversityRegistration.Contracts;

static class CachePolicyChecks
{
    static void Check(bool value,string message){if(!value)throw new BehaviorFailure("Cache policy: "+message);}
    sealed class Clock : ISystemClock
    {
        public DateTimeOffset UtcNow {get;private set;}=new(2026,1,1,0,0,0,TimeSpan.Zero);
        public void Advance(int seconds)=>UtcNow=UtcNow.AddSeconds(seconds);
    }
    public static void Run()
    {
        var empty=CatalogCacheKey.From(new());
        foreach(var text in new string?[]{null,"","  ","\t\r\n"})
            Check(empty==CatalogCacheKey.From(new(text)),"equivalent empty keys");
        var keys=new[]{empty,CatalogCacheKey.From(new(page:2)),CatalogCacheKey.From(new(pageSize:10)),
            CatalogCacheKey.From(new(credits:2)),CatalogCacheKey.From(new("a|b")),CatalogCacheKey.From(new("a",2)),
            CatalogCacheKey.From(new("İıŞş")),CatalogCacheKey.From(new("iışş")),empty with {Version=2}};
        Check(keys.Distinct().Count()==keys.Length,"distinct structured fields/version/Turkish strings");
        Check(CatalogCacheKey.From(new(" İıŞş "))==CatalogCacheKey.From(new("İıŞş")),"existing Trim only");
        for(int page=1;page<=6;page++) foreach(var size in new[]{1,10,20,50,100})
            Check(CatalogCachePolicy.Accepts(new(page:page,pageSize:size))==(page<=5 && size is 10 or 20 or 50),"admission boundary");
        Check(!CatalogCachePolicy.Accepts(new("x"))&&!CatalogCachePolicy.Accepts(new(credits:2)),"filters bypass");

        // MemoryCacheOptions.Clock is the actual cache expiration clock, not a disconnected test timer.
        var clock=new Clock();
        using(var cache=new MemoryCache(new MemoryCacheOptions {Clock=clock}))
        {
            cache.Set("absolute",1,new MemoryCacheEntryOptions {AbsoluteExpirationRelativeToNow=TimeSpan.FromSeconds(10)});
            cache.Set("sliding",1,new MemoryCacheEntryOptions {SlidingExpiration=TimeSpan.FromSeconds(4)});
            cache.Set("combined",1,new MemoryCacheEntryOptions {SlidingExpiration=TimeSpan.FromSeconds(4),AbsoluteExpirationRelativeToNow=TimeSpan.FromSeconds(10)});
            // Insert exactly once; reads never Set or move the absolute origin.
            for(int i=0;i<3;i++) {clock.Advance(3);foreach(var key in new[]{"absolute","sliding","combined"})Check(cache.TryGetValue(key,out _),"frequent reads before absolute deadline");}
            clock.Advance(2);
            Check(!cache.TryGetValue("absolute",out _)&&!cache.TryGetValue("combined",out _),"absolute cap despite reads");
            Check(cache.TryGetValue("sliding",out _),"sliding survives original deadline");
            clock.Advance(5);Check(!cache.TryGetValue("sliding",out _),"sliding idle expiry");
        }
        using(var cache=new CatalogCache(1))
        {
            var result=new CourseCatalogResponse(Array.AsReadOnly(new[]{new CourseListItemDto(1,"A","A")}),1,20,1);
            cache.Set(empty,result,TimeSpan.FromSeconds(30));
            Check(cache.TryGetValue(empty,out _),"first unit admitted");
            var second=empty with {Page=2};cache.Set(second,result,TimeSpan.FromSeconds(30));
            var present=(cache.TryGetValue(empty,out _)?1:0)+(cache.TryGetValue(second,out _)?1:0);
            Check(present<=1,"one-unit budget; no LRU/particular eviction promise");
        }
        Console.WriteLine("PASS cache-policy: structured keys/admission; actual MemoryCache clock absolute/sliding/combined; one-unit capacity bound");
    }
}
