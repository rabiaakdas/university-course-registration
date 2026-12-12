# Gün 54 — IMemoryCache ve cache-aside

## Kapsam ve akış

Endpoints/CourseCatalogEndpoint.cs önce sayfa/kredi doğrulamasını ve query
normalizasyonunu yapar. Yalnız page1/pageSize20, boş normalize Search ve
Credits=null, tek UniversityRegistration:Catalog:UnfilteredFirst20:v1 anahtarını
kullanır. Get varsa hit; yoksa scoped CourseCatalogReader.ReadAsync ile mevcut
COUNT ve DTO sayfa sorgusu tamamlanır, sonra sonuç cache'e konur. Hata/iptal
boş başarıya dönüştürülmez; yalnız tamamlanmış sonuç saklanır. Keyset, farklı
sayfa/boyut/filtre, /courses ve detayın DB davranışı değişmez.

Program.cs AddMemoryCache ve değişmez CatalogCachePolicy kaydını yapar; reader
scoped kalır. Singleton'da DbContext tutulmaz. Application/CatalogCachePolicy.cs
varsayılan30s absolute TTL ve yalnız1..300 saniye kabul eden dar ayarı içerir.
Hit expiration'ı uzatmaz. Yazma invalidation'ı yok: isim/toplam30s kadar eski
kalabilir. Bellek tahliyesi veya restart daha erken miss üretebilir; TTL minimum
saklama garantisi değildir. Tek anahtar en fazla20 public DTO tutar; genel
filtre anahtarıyla sınırsız büyüme yok.

Reader'ın List'i AsReadOnly ile dışarı verilir; öğeler init-only record DTO'dur.
Liste indeksine yazma reddedilir, record with ifadesi yeni öğe üretir. DbContext,
entity, IQueryable, HttpContext veya CancellationToken cache'e girmez. JSON alanları
items/page/pageSize/totalCount ve id/code/name olarak kalır. İki DB sorgusu tek
anlık snapshot garantisi vermez; cache bu farklı anları birleştiren okuma sınırını
çözmez. Yetki, kontenjan ve kayıt uygunluğu hiçbir zaman bu cache'e dayanmaz.

## Gözlem ve gerçek test düzeneği

Event5401 hit,5402 miss; geçersiz/kapsam dışı istek bu sayımlara girmez. Event5403
yalnız başarılı reader çağrısının süresini tutar; cache set/HTTP süre ölçümü değildir.
Loglarda arama, bağlantı, kullanıcı veya token yok. Süre eşiği assertion'ı yok.

scripts/MemoryCacheChecks.cs mevcut runner/LocalDB fixture'ını kullanır. Ayrı
çocuk süreçte gerçek Kestrel, üretim endpoint delegate'leri/reader/DI cache ve
DatabaseReadiness çalışır. Teste özel logger ve mevcut CatalogSqlCapture
interceptor tamamlanmış SQL sayısını gözlemler; ek dar interceptor yalnız SQL
hata denemesini sayar. OBS satırları yalnız sayıları taşır. Public tanılama
endpoint'i veya üretim test düğmesi yok. Bu host katalog okuma dilimidir; tüm
Program.cs kimlik/middleware düzeninin yerini tutmaz. Mevcut full regresyon
normal API süreciyle ayrıca çalışır.

Fixture25 sıralı ders ve iki kredi grubudur; beklentiler bağımsız Id/Code/Name
ve metadata assertion'larıyla karşılaştırılır. Filtresiz ilk20, ikinci sayfa5,
credits2 grubunda13 kayıt; keyset ve anlık /courses ayrı doğrulanır. Salt okunur
koleksiyona yazma ret, with-kopya bağımsızlığı, boş tracker ve satır sayısı kontrolü
vardır. Gerçek hata izole DB'deki Courses tablosunu geçici yeniden adlandırarak
oluşturulur; finally eski isim geri alınır. DB hatası500, sonra toparlanmada yeni
miss gerekir. SELECT1 readiness tablo/şema doğrulamadığı için bu deneyde200'dür;
katalog cache'ini okumaz.

Test TTL3s;3200ms sınırlı bekleme expiration içindir, işlem yarışı sıralaması
kurmaz. Isınma pageSize1 (kapsam dışı) ile yapılır; sonra cold/hit ayrılır. Yeni
süreç başlangıcındaki JIT/bağlantı maliyeti ısınmış çağrıyla karıştırılmaz.
HTTP+OBS ölçümü test gözleminin bekleme maliyetini de içerir; reader süresi değildir.

```powershell
dotnet restore
dotnet build --no-restore
pwsh -File scripts/verify-course-writes.ps1 -Mode memory-cache
pwsh -File scripts/verify-course-writes.ps1 -Mode full
```

## Sınırlar

Eşzamanlı miss'ler kilitlenmez: birden fazla DB yüklemesi ve son tamamlanan
sonucun saklanması mümkündür. Bu günün kanıtı sıralı tamamlanmış isteklerdir;
stampede koruması iddia edilmez. Cache process/instance başınadır; restart boşaltır,
instance'lar farklı veriyi taşıyabilir. Redis/HybridCache/output-cache/background
refresh/retry yok. TTL boyunca eskime kabul edilir; kişisel/yetkili sonuçlara
bu politika genellenmez. Model değişmedi, migration yok. Sıradaki gün55.

## Gerçek sonuçlar — 2026-12-12

Restore ve üretim build0 uyarı/0 hata. Test hostundaki iki AD0001 route analyzer
uyarısı, başka assembly'deki handler'ı test tarafında Delegate alan küçük eşleme
ile kaydederek giderildi; analyzer kapatılmadı. Son memory-cache koşusu exit0.
Mevcut CatalogSqlCapture yeniden kullanıldı; SQL/parametre içeriği loglanmadı.

| İstek/deney | Tamamlanmış katalog SQL | Hit | Miss |
|---|---:|---:|---:|
| Isınma: pageSize1 | 2 | 0 | 0 |
| İlk uygun istek | 2 | 0 | 1 |
| Aynı kapsam, sıralı tekrar | 0 | 1 | 0 |
| Ders adı değişti, TTL içi eski sonuç | 0 | 1 | 0 |
| page2 / credits filtresi | 2 | 0 | 0 |
| keyset / düz courses listesi | 1 | 0 | 0 |
| Geçersiz sayfa / bozuk sayı | 0 | 0 | 0 |
| Expiration sonrası | 2 | 0 | 1 |
| Yeni API test süreci | 2 | 0 | 1 |
| Gerçek SQL hatası | 0 (1 başarısız deneme) | 0 | 1 |
| DB düzeldikten sonraki istek | 2 | 0 | 1 |
| Geçerli boş sonuç, sonra tekrar | 2, sonra0 | 0, sonra1 | 1, sonra0 |

Ayrı hata deneyinde yalnız izole Courses tablo adı geçici
değişir. TTL içinde eski ders adı, /courses'ta anlık yeni ad, expiration sonrası
cache'te yeni ad bağımsız beklentilerle doğrulandı. İmmutability/tracking/model
kontrolleri geçti; cache test satırları silindi, çocuk süreçler/bağlantılar kapandı.
İzole boş test DB'leri mevcut runner yaklaşımına uygun bırakıldı; app/lab yok.

Son koşu HTTP+OBS örnekleri: kapsam dışı ısınma3175,1ms, ısınma sonrası ilk
uygun miss139,6ms; sonraki hit11,0/1,4ms; expiration sonrası10,1ms. Restart
sonrası3036,0ms tekrar cold süreçtir. Bunlar tek ortam örnekleri; reader süresi,
benchmark istatistiği veya genel hızlanma garantisi değildir.

İlk full denemesi cookie test hostunda yeni CatalogCachePolicy DI kaydı eksik
olduğundan startup'ta durdu. Aynı AddMemoryCache/policy kayıtları bu ayrı test
hostuna eklendi; assertion/güvenlik gevşetilmedi. Bu hata nedeniyle full tekrar
çalıştırıldı; başarılı hedefli kontroller yalnız analyzer/interceptor düzenlemesi
sonrasında tekrarlandı.

Düzeltmeden sonraki full regresyon exit0 ile tamamlandı: katalog/rowversion,
kontenjan/idempotency/waitlist/rapor, transaction/Observer, hesap/cookie/JWT,
refresh/reset, rol/sahiplik ve auth-abuse kontrolleri geçti. API kapatıldı,
testin sahip olduğu satırlar temizlendi; mevcut runner politikası gereği full
izole DB seed verisiyle bırakıldı. App/lab DB'leri kullanılmadı.
