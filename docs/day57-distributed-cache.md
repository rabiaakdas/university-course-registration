# Gün 57 — Redis katalog cache'i, serileştirme ve ortak nesil

## Kod ve davranış

- `Application/CatalogCacheRegistration.cs`: açık Memory/Redis seçimi. Tek API'nin
  Memory alternatifi korunur; Redis modunda yerel payload kopyası tutulmaz.
- `Application/RedisCatalogCache.cs`: Microsoft Redis distributed-cache sağlayıcısı,
  byte[] System.Text.Json DTO envelope, required alanlar/sürüm doğrulaması,
  ReadOnlyCollection + immutable kayıtlar. Bozuk JSON/alan/sürüm kontrollü miss;
  Redis iletişim hatası JSON hatası gibi yutulmaz. Geçerli boş sonuç saklanabilir.
- Anahtar: uygulama/ortam öneki + payload:v1 + rastgele nesil + normalize query
  alanlarının yapısal JSON'undan SHA-256. Bu hash şifreleme değildir. Sorgu
  normalizasyonu ve collation değişmedi. Anahtar arama metnini loglamaz.
- `:catalog:generation` biçim sürümünden bağımsız ve TTL'sizdir. Yoksa SET NX ile
  yeni GUID belirteci yarışır; kaybeden ortak kazananı okur. Her invalidation yeni
  GUID'i tek SET ile yayınlar. Süreçte nesil cache'i ve artan/sıfırlanan sayaç yoktur.
- Aynı uzun ömürlü ConnectionMultiplexer, RedisCache'in ConnectionMultiplexerFactory
  ve dar atomik metadata işlemlerinde paylaşılır. DI sahibi provider/bağlantıyı
  kapatır; scoped reader/DbContext singleton içinde tutulmaz.
- `CourseCatalogEndpoint`: doğrulama/kabul politikası önce, ortak nesil lookup ve
  SQL'den önce sabitlenir; geç yükleme yalnız o nesle yazar. TTL30s korunur.
- `CourseEndpoints`: kendi SaveChanges commit'inden sonra, request cancellation'dan
  bağımsız invalidation. Dış transaction reddi korunur. Validation/404/unique/
  rowversion/DB hata yollarında nesil değiştirilmez. Başka iş akışları invalidation
  yapmaz. 5401/5402 hit/miss ve güvenli5701 payload/5702 invalidation olayları;
  Redis exception mesajı, payload, bağlantı veya arama metni loglanmaz.

## Hata ve tutarlılık sınırı

SQL ve Redis aynı transaction değildir. Kesin SQL commit'inden sonra Redis hatası
503 `course_committed_cache_unavailable` üretir; açıklama SQL yazmasının kaldığını
belirtir. Otomatik yazma tekrarı, rollback iddiası veya başarılı güncellik yanıtı
verilmez. İletişim kesintisinde SET sunucuda gerçekleşmiş de olabilir. Okuma
Redis hatası güvenli500 olur; fallback/retry/circuit-breaker61. güne bırakıldı.

Önceden başlayan A eski sonucu döndürebilir. B commit/invalidation tamamlandıktan
sonra başlayan C yeni nesli okur; A geç yazsa da C'nin neslini kirletmez. Commit–
invalidation aralığı vardır; crash bu aralıkta eskime bırakabilir. Dış SQL/seed
ve Memory modundaki ayrı süreçler ortak invalidation yayınlamaz. Eşzamanlı miss
birden çok SQL yüklemesi yapabilir; single-flight yoktur.

Metadata silinirse yeni rastgele nesil eski payload'ı yeniden erişilebilir yapmaz.
Ancak Redis yedeğinin metadata ve payload ile birlikte geçmiş bir noktaya geri
alınması farklıdır: eski geçerli isimler yeniden gelebilir. Cache restore'u DB
ile atomik değildir; eski snapshot geri yüklemek desteklenen tutarlılık garantisi
olamaz. Bu Compose cache'i persistence kapalı çalışır; restart yeni namespace
oluşturur. Restore/flush/veri kaybı deneyleri çalıştırılmış gibi sunulmaz.

## Kaynaklar ve kullanım

`compose.yaml`: Redis7.4-alpine iç servis, host portu yok; maxmemory64mb,
volatile-lru yalnız TTL'li payload'ları çıkarır. TTL'siz metadata çıkarılmaz;
metadata/diğer veriler bütçeyi doldurursa yazmalar başarısız olabilir. Önceki
100 sonuç birimi Redis'in global entry sınırı değildir. Container128m ve CPU0.5
başlangıç sınırlarıdır; maxmemory process RSS veya ölçülmüş kapasite garantisi
vermez. Eski nesiller TTL/eviction süresince alan tüketir. Yeni paket yalnız
Microsoft.Extensions.Caching.StackExchangeRedis10.0.14; şema değişmedi.

`compose.two-api.yaml` aynı DB/Redis/önekle api2'yi loopback18081'e açar.
Mevcut setup/runtime DB kimliği, readonly/non-root, DP volume, health ve kaynak
ayarları miras alınır. Ready DB kontrolüdür, Redis sağlığı kontrolü değildir.
Redis'e güvenilen iç ağdan erişilir; geniş ağ/Production ACL/TLS kurulumu yapılmadı.

```powershell
dotnet restore
dotnet build --no-restore
pwsh -File scripts/verify-distributed-cache.ps1
pwsh -File scripts/verify-course-writes.ps1 -Mode cache-invalidation
pwsh -File scripts/verify-course-writes.ps1 -Mode full
dotnet ef migrations has-pending-model-changes --no-build
```

## Gerçek doğrulama ve açık noktalar

- Restore/build: başarılı. Yeni test kaynakları mevcut runner derlemesine dahil.
- `cache-invalidation`: gerçek LocalDB + HTTPS, Memory backend. POST bütün15anahtar,
  PUT miss2/hit0, validation/unique/stale/404/gerçek SQL hatası; A materialized
  ReadCount21 → B commit/invalidation → C güncel miss2 → geç A eski → güncel hit0.
  Commit sonrası cancellation/dış transaction/bütçe kontrolleri geçti.
- Full: bir kez, exit0; katalog, lifecycle/transaction/Observer, kimlik/rol/sahiplik
  ve diğer mevcut regresyonlar geçti. Bu sonuç Redis backend testi değildir.
- Model/snapshot: fark yok; migration üretilmedi/uygulanmadı.
- Redis hedefli komut: Docker Linux daemon erişilemediği için başarısız ön koşul,
  sıfır olmayan çıkış. Compose CLI5.5.1 mevcut; gerçek Redis/container/iki API
  sonuçları **ölçülmedi**. Docker Desktop başlatma denemesi daemon sağlamadı;
  OS/virtualization ayarı değiştirilmedi.
- Yeni `DistributedCacheChecks`: iki ayrı child process + pinned HTTPS, gerçek
  Identity cookie/CSRF, üretim reader/cache/endpoints; SQL/hit/miss IPC ölçümü.
  B restart hit, Türkçe round-trip, malformed/required/version miss, SET NX,
  metadata kaybı, failed writes, role/CSRF ve geç yükleme yarışı hazırlanmıştır.
  Gate mevcut DataReaderClosing interceptor'ını yeniden kullanır; stdin IPC,
  bounded timeout/finally vardır, production fault endpoint'i yoktur. Bunlar
  Redis ortamı sağlanana kadar çalıştırılmamış kabul edilir.
- Script yalnız benzersiz container etiketi, loopback test portu, unique Redis
  öneki ve mevcut fresh LocalDB guard'ını kullanır. FLUSHALL/FLUSHDB yoktur.
  Redis testi çalışınca kendi DB'sini/anahtarlarını/sertifika/süreçlerini temizler.
- NuGet restore mevcut bağımlılıklar için NU1902 Identity10.0.14 ve NU1903
  Microsoft.Bcl.Cryptography10.0.2 uyarıları verdi. İlgisiz paketler bu işte
  sessizce yükseltilmedi; ayrı takip gerekir.

Kaynaklar: [Microsoft distributed cache](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/distributed?view=aspnetcore-10.0),
[connection factory](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.caching.stackexchangeredis.rediscacheoptions.connectionmultiplexerfactory?view=net-10.0-pp),
[Redis SET/NX](https://redis.io/docs/latest/commands/set/),
[Redis eviction](https://redis.io/docs/latest/develop/reference/eviction/).

Ek gerçek kontroller: `cache-policy` exit0; typed keys/Memory saat deneyleri,
child-process HTTP cold2/hit0/expiry2/restart2, kapasite reddi/DB hata recovery/
immutable/empty geçti. Base+iki API Compose `config --quiet` sahte, kullanılmayan
parola değerleriyle geçti; çözümlenmiş secret yapılandırması yazdırılmadı.
Üç bu-oturuma-ait LocalDB test DB'si bağlantı yokluğu kontrol edilerek kaldırıldı;
API/test sertifika süreçleri temizlendi. Redis oluşturulmadı; başka container veya
volume'e dokunulmadı. Geçici build çıktıları Git dışında kaldı.
