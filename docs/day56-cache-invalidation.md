# Gün 56 — Commit sonrası invalidation ve eski yükleme yarışı

## Uygulama ve atomik sınır

54–55. günün cache temeli koddan doğrulandı. `Application/CatalogCache.cs`
singleton sahibinde Interlocked.Read/Increment ile thread-safe long generation
saklar. CatalogCacheKey'nin ayrı Generation alanı yanıt sürümünü ve normalize
Search/Credits/Page/PageSize alanlarını korur. Bütün uygun sayfalar bu aynı
sayacı kullanır. Sınırsız nesil sözlüğü veya global Clear yoktur.

`Endpoints/CourseCatalogEndpoint.cs` validation ve kabul kararından sonra,
lookup ve DB sorgusundan önce generation'ı bir kere anahtara alır. Await sonrası
tekrar generation okuyup eski sonucu yeni anahtara taşımaz. Sonuç sadece
başlangıç anahtarına Set edilir. Mevcut scoped reader, iki SQL projection'ı,
readonly DTO, hata/cancellation, 30s absolute TTL, ilk5 sayfa/10-20-50 kabulü ve
Size=1/100 sonuç birimi bütçesi korunur. Eski nesiller süresi dolana veya kapasite
nedeniyle çıkarılana kadar bütçeyi kullanabilir. Kabul edilmeyen sonuç yine döner.

`Endpoints/CourseEndpoints.cs` POST/PUT tek SaveChangesAsync ile yazar.
CurrentTransaction, enlisted veya ambient transaction varsa doğrudan yazma
çağrısını reddeder; mevcut HTTP akışında dış transaction yoktur. Böylece başarıyla
dönen SaveChanges bu çağrının kalıcı yazmasıdır; nesil artışı hemen ardından,
HTTP201/200 üretilmeden önce yapılır. Bu yerel adım CancellationToken almaz.
Başarılı commit'ten sonra iptal edilmiş token invalidation'ı atlatmaz.
Validation, missing, unique/rowversion çatışması ve DB hata yollarında artış yok.
Commit sonucunun bilinmediği bağlantı kesilmesi için kesin rollback/başarı
iddiası yoktur; böyle ağ kaybı enjekte edilmedi.

Course HTTP yazma yüzeyi POST/PUT'tur; yeni DELETE eklenmedi. Seed, doğrudan EF
fixture/SQL veya başka süreç yazmaları bu endpoint akışından geçmez. Enrollment
akışları katalog neslini değiştirmez. Readiness ayrı SELECT1 kontrolü olarak kalır.

## Yarış neden yalnız Remove ile çözülmez?

A eski veriyi okurken B yazıp cache'i silerse, A sonradan aynı anahtara eski
sonucu koyabilir. Nesilli anahtarda B commit sonrası g→g+1 geçer; A yalnız g'ye
Set eder. B invalidation'ı tamamlandıktan sonra başlayan C, g+1'i kullanır.
A'nın eski yanıtı kabul edilir; garanti yeni neslin eski yüklemeyle kirlenmemesidir.
Bu, commit öncesi/sonrası bütün isteklerin tek global snapshot'ı değildir.

## Gerçek test düzeneği

`scripts/CacheInvalidationChecks.cs` mevcut CatalogTestIdentity fixture'ını,
pinned sertifikalı Kestrel HTTPS'i, gerçek Identity StudentAffairs cookie/CSRF'i
ve üretim endpoint/reader/cache kodunu kullanır. Ayrı context'ler gerçek izole
LocalDB'ye bağlanır. Üretime test route/config veya sahte principal eklenmedi.
Dar interceptor tamamlanmış Course SELECT'lerini; logger mevcut5401/5402
hit/miss event'lerini sayar. SQL/secret/request gövdeleri loglanmaz.

25 bilinen dersle 15 uygun sayfa/boyut anahtarı ısıtılır; POST ile26 kayıt olur.
Tüm sayfaların bağımsız Id/Code/Name/sıra/toplam beklentileri yeniden kontrol edilir.
PUT sonrası ilk GET2 SQL/miss, sonraki0 SQL/hit beklenir. Validation/unique/stale/
missing ve geçici gerçek CHECK kısıtıyla INSERT/UPDATE500, generation/DB/cache
korumasıyla kontrol edilir. Mevcut full SaveRace gerçek save-stage unique testine
neslin değişmediği assertion'ı eklendi; aynı hata deneyi kopyalanmadı.

Kontrollü yarışta EF DataReaderClosingAsync interceptor'ı yalnız seçilen katalog
sayfasının ToListAsync enumerasyonu bittikten sonra disposal'ı bekletir. ReadCount
kontrolü ve A'nın dönen eski DTO'su gerçek eski verinin okunduğunu kanıtlar.
TaskCompletionSource asenkron continuation ve20s sınır kullanır; Sleep yoktur.
A kapıda beklerken B gerçek PUT'u commit eder ve invalidation tamamlanır; C yeni
nesli DB'den doldurur. A serbest kalınca eski nesle yazdığı doğrulanır; sonraki
GET yeni sonucu0 SQL ile alır. finally kapıyı açar, görevleri toplar ve hostu kapatır.

Ek dar test, SavedChanges interceptor'ında iptal ederek commit sonrası nesil
artışını ve yeni context'te kalıcı veriyi doğrular. Dış transaction guard/rollback
kontrolü artış olmadığını sınar. Bir birimlik cache'teki eski nesil doluyken yeni
nesil okumasının doğru DB sonucunu döndürmesi kontrol edilir; belirli anahtarın
kesin eviction'ı veya LRU şart koşulmaz.

## Sınırlar

- Önceden başlamış istek eski dönebilir; DB commit–invalidation aralığı vardır.
- Dış yazmalar/diğer API süreçleri otomatik haber vermez; TTL yalnız süreyi sınırlar.
- İki DB sorgusu tek snapshot değildir. Global strong consistency sağlanmaz.
- Eşzamanlı miss birden fazla SQL yüklemesi yapabilir; single-flight yoktur.
- Eski nesiller bellekte TTL/kapasiteyi kullanır; bütçe byte sınırı değildir.
- Belirsiz commit, ağ kaybı, crash recovery/dağıtık invalidation denenmedi.

```powershell
dotnet restore
dotnet build --no-restore
pwsh -File scripts/verify-course-writes.ps1 -Mode cache-invalidation
pwsh -File scripts/verify-course-writes.ps1 -Mode full
```

## Gerçek sonuçlar — 2026-12-12

Restore/build: 0 uyarı, 0 hata. İlk runner bağlantısı yalnız önceki cache-policy/
memory-cache kontrollerini çağırdı; exit0 olsa da yeni yarış kanıtı sayılmadı.
Yönlendirme düzeltildi; cache-invalidation ayrı çalıştırıldı ve exit0 verdi.
Önceki başarılı kontroller tekrar edilmedi.

- HTTPS POST:15 anahtar yeni nesilde doğru26 toplamıyla yeniden yüklendi.
- PUT: ilk GET2 SQL/miss, tekrar0 SQL/hit; bağımsız satır/sıra beklentileri geçti.
- Validation400, unique/stale409, missing404, gerçek CHECK INSERT/UPDATE500:
  nesil değişmedi, eski geçerli cache hit ve DB verisi korundu.
- Yarış: A ReadCount21; B commit+invalidation; C güncel miss2; geç A eski anahtara
  yazdı/eski yanıt verdi; sonraki güncel hit0. Timeout/iptal yarış başarısı sayılmadı.
- Bilinen commit sonrası cancellation, dış transaction reddi ve eski nesil
  bütçesine rağmen doğru DB yanıtı geçti. Model/snapshot uyumlu; migration yok.
- Test hostu, cookie hesabı/rolü, sertifika klasörü, gate ve course satırları
  temizlendi. İzole DB mevcut runner politikasıyla boş bırakıldı; app/lab/kalıcı
  Compose verisi kullanılmadı. Sıradaki gün57.

Full regresyon tek koşuda exit0: Course HTTP/Location/validation/rowversion ve
save-stage unique (nesil artmıyor), katalog, akademik transaction/invariant,
waitlist/yerleştirme, rapor/summary/Observer, hesap/cookie/JWT/refresh/reset,
rol/sahiplik ve auth-abuse kontrolleri geçti. API durduruldu, kendi test satırları
silindi; full izole DB seed verisiyle bırakıldı. Başarısız davranış kontrolü yok.
