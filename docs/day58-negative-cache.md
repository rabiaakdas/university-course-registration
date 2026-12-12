# Gün 58 — Güvenli detay anahtarı ve negatif cache

## İhtiyaç ve uygulama

Aynı bulunamayan public ders kimliğini tekrar sorgulamak her seferinde SQL okuması
yapıyordu. `CourseEndpoints.GetAsync` artık doğrulamadan sonra ortak generation'ı
bir kez alır, cache'e bakar, miss durumunda mevcut DTO projection'ını çalıştırır.
Girdi id<=0 ise önceki404 korunur fakat cache/SQL çalışmaz. Int olmayan route
endpoint'e ulaşmaz. Keyfi üst kimlik sınırı konmadı.

Üç durum birbirinden ayrıdır:

| Durum | Payload | HTTP/DB |
| --- | --- | --- |
| Miss | Girdi yok veya geçersiz envelope | DB lookup |
| Pozitif hit | Found=true ve bütün ders alanları |200, ders SQL'i yok |
| Negatif hit | Found=false ve Course=null | Önceki404, ders SQL'i yok |

`Application/CourseDetailCachePayload.cs` Version/Id/Found/Course alanlarını zorunlu
kılar. Pozitif veri doğru Id, code/name/credits ve canonical8bayt Base64 rowversion
ister; negatifte veri bulunamaz. Bozuk JSON, eksik alan, sürüm/kimlik uyuşmazlığı
ve tutarsız found/data miss olur. Boş/eksik payload geçerli404 sayılmaz. Byte-array
rowversion cache'e mutable referans olarak alınmaz; Base64 string saklanır ve her
HTTP DTO'su yeni byte[] alır. HTTP biçimi aynı Base64 rowVersion alanıdır.

`Application/CatalogCache.cs`: aynı backend ve pinned generation, Memory için
mevcut100 sonuç birimi bütçesi (detay ve katalog bunu paylaşır). Redis modunda
ikinci local payload katmanı yok. `RedisCatalogCache.cs`: mevcut Microsoft provider,
`prefix:course-detail:payload:v1:generation:id`, bağımsız detail alanı ama **aynı**
TTL'siz ortak nesil. Payload30s/5s absolute; dar yapılandırma
`CatalogCacheRegistration` içinde doğrulanır. Sliding eklenmedi.

`CourseEndpoints` POST/PUT sonrası mevcut commit→invalidation yolu değiştirilmedi.
400/404/409/rollback nesli ilerletmez. DB arama hatası, Redis hatası veya cancellation
bulunamadı sonucuna çevrilmez; yalnız tamamlanan başarılı arama cache'e yazılır.
Readiness, enrollment/kapasite ve tüm kişisel işlemler DB/yetki yolunda kalır.
5801/5802/5803 hit/negative/miss,5804 geçersiz Redis payload gözlemidir; kimlik,
parola/token, ham cache içeriği veya arama metni loglanmaz.

## Yarış, güvenlik ve maliyet

A boş SQL sonucunu okuyup beklerken B aynı kimlikte ders oluşturabilir. B commit ve
ortak invalidation'ı tamamlar; A eski nesle negatif yazsa bile sonraki okuma yeni
nesilden dersi bulur. A'nın başlamış isteği404 dönebilir. SQL–Redis atomik değildir;
commit–invalidation aralığı, commit sonrası açık503 ve Redis arızasında500 davranışı
57. günden korunur. Dış SQL/seed yazması nesli değiştirmez; cache'teki eski rowversion
PUT'a verilirse mevcut optimistic concurrency409 üretir. Eski veriyi sessiz merge
etme veya istemcinin sürümünü değiştirme yoktur.

Aynı bilinmeyen Id'yi tekrar denemek5s içinde SQL'i azaltır. Sürekli farklı Id ise
ayrı miss/key üretir (cache penetration sınırı). Kısa TTL kesin sayı/bellek sınırı
değildir. Redis64mb/volatile-lru ve container128m sınırları değişmedi; eviction ek
miss yaratabilir. Pozitif kayıtlar/negatifler bellek ve ağ maliyetini paylaşır.
Eşzamanlı miss'ler çoğalabilir; single-flight/stampede koruması yoktur.

Kullanıcı Id'sini bir cache anahtarına koymak **yetkilendirme değildir**: kaynak
sahipliği/rol/atama her uygun endpoint'te sunucuda kontrol edilmelidir. Burada
public ders verisi dışında hiçbir payload eklenmedi; kişisel no-store değişmedi.
Rate limiter farklı kimlik bombardımanını sınırlayabilir ama ortakIP/dağıtım ve
adil kullanım maliyeti taşır. Bloom filter bazı olmayan kimlikleri erken ayırabilir;
false positive, bellek, güncelleme ve veriyle senkronizasyon maliyeti vardır. Hiçbiri
bu derste eklenmedi; yetkilendirme veya hatasız DB sorgusunun yerine geçirilmedi.

## Test düzeni ve gerçek sonuçlar

`scripts/NegativeCacheChecks.cs` mevcut ayrı HTTPS child-process/Identity/CSRF
fixture'ını, SQL/event observer'ını ve materialized reader gate'ini yeniden kullanır.
`DistributedCacheChecks.Instance` ortak host; `CacheInvalidationChecks.MaterializedGate`
detay için de arm edilebilir. Üretim fault endpoint'i/config düğmesi yoktur. İzole
fixture `CourseIds` sequence'inin sıradaki değerini okur; üretim sequence davranışını
değiştirmez. TCS/timeout/finally ile eski boş sonuç Set'ten önce tutulur.

Gerçekten çalıştırılanlar:

- Restore/build: geçti; yeni paket yok. Mevcut NU1902 Identity10.0.14 ve NU1903
  Bcl.Cryptography10.0.2 uyarıları devam ediyor, ilgisiz upgrade yapılmadı.
- `negative-cache-memory`: exit0, gerçek LocalDB+HTTPS, Memory backend. Pozitif ilk
  okuma1SQL/hit0SQL; negatif ilk4041SQL/ikinci4040SQL. Farklı iki olmayan Id ayrı
  miss;1s test TTL sonrası yeniden1SQL (üretim5s). Geçersiz Id0SQL/0cache event.
- Gerçek tablo adı değişikliğiyle DB500, sonra tablo geri gelince200+1SQL: hata
  negatif cache olmadı. Buradaki500 için completed SQL sayısı0; bu sayı hatalı
  komutun hiç gönderilmediği anlamına gelmez.
- Tahmin edilen sonraki fixture Id'sinin negatif sonucu gerçek POST201/invalidation
  sonrasında200 oldu. Empty reader ReadCount1 gate'i → create commit → eski404
  devamı → yeni200/miss1 → hit0 geçti. Memory testinde yazan API A'dır; bunu B→A
  dağıtık invalidation kanıtı saymıyoruz.
- Doğrudan DB güncellemesi sonrasında cached eski rowversion ile PUT409 ve değişmeyen
  nesil; yeni DB sürümüyle açık PUT200 ve sonraki güncel detay doğrulandı.
- Üretim payload decoder'ı ile UTF8/Türkçe, required/version/id/flag-data hataları,
  rowversion kopya izolasyonu, TTL validation saf kontrolleri geçti.
- Model/snapshot farkı yok; migration oluşturulmadı/uygulanmadı.
- `verify-distributed-cache.ps1 -Mode negative-cache`: Docker Linux daemon yok;
  ön koşul exit2. Redis TTL, Redis'e bozuk payload yazıp HTTP miss gözlemi, A→B
  negatif hit ve B→A invalidation **çalıştırılmadı**. Test kodu hazırlanmış ve
  derlenmiştir; Memory/pure sonuçları bunların yerine başarı kanıtı değildir.

Redis testi5s timeout içinde gerçek key expiry'yi poll eder; Memory deneyi yalnız
kısa1s TTL için1200ms bekler. Yarış sırası sleep ile kurulmaz. Her koşu uniqueDB ve
Redis öneki kullanır; yalnız kendi anahtarları silinir, FLUSH yoktur. DB, kimlik,
sertifika ve süreçler finally ile temizlenir; hata üst runner'a nonzero yayılır.

```powershell
pwsh -File scripts/verify-distributed-cache.ps1 -Mode negative-cache
pwsh -File scripts/verify-course-writes.ps1 -Mode negative-cache-memory
pwsh -File scripts/verify-course-writes.ps1 -Mode full
dotnet ef migrations has-pending-model-changes --no-build
```

Full regresyon bir kez exit0 tamamlandı; course-version ve resource-access/IDOR/
401-403-404/CSRF kontrollerini içerdiği için ayrıca tekrarlanmadı. Akademik/Observer/
transaction/kimlik sözleşmeleri geçti. Hedefli test kendi DB'sini kaldırdı; full'ün
bıraktığı yalnız bu koşuya ait DB aktif bağlantı yokluğu kontrolüyle kaldırıldı.
Test süreçleri/sertifikaları temizlendi; app/lab ve mevcut Docker kaynaklarına
dokunulmadı. Redis container oluşturulamadı. Yeni test kaynakları runner ile derlendi.
