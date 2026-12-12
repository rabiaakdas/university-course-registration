# Gün 55 — Katalog cache anahtarı, expiration ve kapasite

## Kapsam ve kod

54. günün gerçek kodu esas alındı; başlangıç main ve temiz çalışma ağacıydı.
`Application/CatalogCache.cs` içindeki CatalogCacheKey değer eşitlikli record:
Version, Search, Credits, Page, PageSize. Tip anahtarı isim alanıyla ayırır.
Sıralama mevcut sabit Id ASC'dir; yeni sıralama/yanıt biçiminde sürüm/alanlar
uyarlanmalıdır. Ham URL ve ayraçla birleştirilmiş string kullanılmaz.
CourseCatalogQuery'nin Trim davranışı korunur. Boş/null arama aynı DB anlamına
sahip olduğundan anahtarda null olur. Türkçe karakterler, harf büyüklüğü ve SQL
collation'ı adına yeni dönüşüm yapılmaz. Filtreli sorgular şu an saklanmaz;
anahtar bu alanları yine temsil eder ve dar testlerle ayrımı doğrulanır.

`Application/CatalogCachePolicy.cs`: yalnız filtresiz ilk beş sayfa ve geçerli
10/20/50 boyutları kabul edilir. API'nin mevcut 1..100 sınırı genişletilmez;
örneğin 100 geçerli olup doğrudan DB'ye gider. `Endpoints/CourseCatalogEndpoint.cs`
validation → normalize query → kabul kararı → key → hit veya scoped reader
akışını kullanır. Reader sorgusu kopyalanmadı. Keyset, diğer okumalar, DTO JSON
sözleşmesi, cancellation ve exception davranışı korunur. Başarılı tamamlanmış
readonly koleksiyon/init-only record öğeleri saklanır; scoped nesne saklanmaz.

## Kapasite ve yaşam süresi

CatalogCache ayrı MemoryCache sahibidir; Program.cs singleton factory ile kurar
ve DI kapanışta dispose eder. Ortak AddMemoryCache kaydı sınırlandırılmaz.
Varsayılan SizeLimit=100, her Set Size=1: birim bir sonuçtur, byte değildir.
PageSize sınırı belleği etkiler; mevcut kabul alanı yalnız 5×3=15 farklı anahtar
üretir. Bütçe gelecekteki kapsam değişikliği için de üst sınırdır; GC'nin bu
bütçeyi otomatik yönettiği varsayılmaz. Cache kabul edilmezse başarılı reader
sonucu yine yanıt olur. Kesin LRU/evrilecek belirli anahtar garantisi yoktur.

Expiration zamana bağlı geçerlilik; eviction ise kapasite/çıkarma nedeniyle
saklamanın bitmesidir. TTL minimum saklama garantisi değildir. Üretim 30 saniye
absolute kullanır; hit başlangıcı değiştirmez. Sliding son erişimden itibaren
hareketsizlik sınırıdır; tek başına yoğun erişimde süresiz uzayabilir. Birleşik
politikada sliding absolute üst sınırını aşamaz. Bunlar DB yazmasını izlemez;
30 saniyelik eskime, çoklu instance farklılığı ve eşzamanlı miss'ler çözülmedi.

## Test düzeneği ve gerçek sonuçlar (2026-12-12)

`CachePolicyChecks.cs` MemoryCacheOptions.Clock'a doğrudan verilen ISystemClock
ile gerçek MemoryCache saatini kontrol eder. Kurulu .NET 10 referans API'sindeki
Clock/ISystemClock sözleşmesi incelendi. Üç kayıt yalnız bir kez Set edilir:
absolute 10s, sliding 4s, birleşik 10s+4s. t=3/6/9 okumaları hepsinde hit;
t=11 absolute/birleşik miss, sliding hit; sonraki 5s boşlukta sliding miss.
Yeni Set ile absolute başlangıcı değiştirilmez; uzun sleep gerekmez.

Anahtar testleri: null/boş/whitespace eşitliği, farklı sayfa/boyut/kredi,
ayraçlı metinler, Türkçe karakterler ve yanıt sürümü ayrımı geçti. Bir birimlik
ayrı CatalogCache'e iki anahtar ekleme sonunda en fazla birinin bulunması
kontrol edildi; hangisinin çıkarılacağı şart koşulmadı.

`MemoryCacheChecks.cs` 54. günün gerçek izole LocalDB + ayrı Kestrel süreç
kontrollerini genişletir; başarılı sonuç/hata/immutability kontrolleri kopyalanmaz.
Üretim endpoint/reader ve CatalogSqlCapture interceptor çalışır. 25 bilinen
kayıt, bağımsız Id/Code/Name/sıra/metadata assertion'larıyla karşılaştırılır.
Bu host public okuma dilimidir, tüm API middleware'lerinin yerini tutmaz;
full regresyon normal API ve kimlik test hostlarını ayrıca kullanır.

| Gerçek HTTP deneyi | SQL | Hit/miss |
|---|---:|---|
| İlk uygun sayfa | 2 | miss |
| Aynı normalize anahtar | 0 | hit |
| Sayfa 2, boyut 10/50, sayfa 5: ilk/tekrar | 2 / 0 | miss / hit |
| Sayfa 6, boyut 100, arama veya kredi filtresi | 2 | sayılmaz |
| Keyset / düz liste | 1 | sayılmaz |
| Geçersiz sayfa/bozuk sayı | 0 | sayılmaz |
| HTTP TTL sonrası / süreç restart | 2 | miss |
| Gerçek SQL hatası | 0 tamamlanan, 1 başarısız deneme | miss |
| DB toparlandıktan sonra | 2 | miss |
| Geçerli boş sonuç: ilk/tekrar | 2 / 0 | miss / hit |
| Sıfır bütçeli ayrı test sürecinde iki okuma | 2 / 2 | miss / miss |

Son satır her Size=1 kaydın reddini deterministik sınar; iki doğru HTTP200 ve
bağımsız fixture içeriği doğrulandı. Bu yalnız test hostu ayarıdır; üretim bütçesi
100 kalır. Birim kapasite deneyiyle birlikte kabul/ret sınırını gösterir;
bellek baskısı/OOM üretilmedi, üretimde 100 kayıt doldurma gereği yoktur.

HTTP expiration testi yalnız 3s TTL ve sınırlı 3200ms bekleme kullanır. Kontrollü
DB adı değişikliği değil, önce ders adının güncellenmesiyle TTL içi eski veri
ve sonrası yeni veri gözlenir. Ayrı hata testinde izole Courses tablosu geçici
adlandırılır; hata cache'lenmez. Readiness cache'e bakmaz (SELECT1 bağlantı
kontrolü, şema kontrolü değildir). Sonuç koleksiyonu yazılamaz, with-kopyası
paylaşılan veriyi değiştirmez; tracking yoktur.

Restore/build: 0 uyarı, 0 hata. Hedefli cache-policy: exit0. Isınma sonrası
ilk miss HTTP+gözlem 93,4ms, iki hit 7,5/1,0ms örnekleri; reader süresi veya
performans garantisi değildir. Eski fixture/cache karışmasını önlemek için yeni
izole DB ve yeni süreçler kullanıldı. Kendi satırları temizlendi, hostlar kapandı;
boş test DB mevcut runner politikasıyla bırakıldı. Model/snapshot uyumlu;
migration, paket veya index değişikliği yok. App/lab/Compose verisine dokunulmadı.

```powershell
pwsh -File scripts/verify-course-writes.ps1 -Mode cache-policy
pwsh -File scripts/verify-course-writes.ps1 -Mode full
```

Sıradaki gün 56. Anlık invalidation, stampede kontrolü ve dağıtık cache kapsam dışı.

Full regresyon tek koşuda exit0: katalog, rowversion, kontenjan/idempotency,
waitlist/yerleştirme, rapor/summary, transaction/Observer, hesap/cookie/JWT,
refresh/reset, rol/sahiplik ve auth-abuse kontrolleri geçti. API kapatıldı ve
sahip olunan test satırları temizlendi; full izole DB seed verisiyle bırakıldı.
Başarısız kontrol yok; OOM/bellek baskısı, kesin LRU ve stampede deneyi yapılmadı.
