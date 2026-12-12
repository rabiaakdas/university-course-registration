# Gün 59 — Hot key, stampede ve TTL jitter

Hot key sık okunan anahtardır; stampede aynı anahtarın yokluğunda/sona ermesinde
çok sayıda okuyucunun eşzamanlı DB yüklemesidir. Sık hit tek başına stampede değildir.

## Akış ve kod

Application/CatalogLoadCoordinator.cs: singleton CatalogCache'in sahibi olduğu
32 SemaphoreSlim. Tam anahtar generation dahil aynı süreçte aynı kapıya gider.
Hash yalnız yerel kapı seçer, Redis anahtarı değildir. HashCode karıştırması
sayfa/boyut alanlarının düşük bitlerine bağımlı kapı dağılımını azaltır.
Anahtar sayısıyla büyüyen sözlük yok; farklı anahtarlar aynı kapıda bekleyebilir.

Endpoints/CourseCatalogEndpoint.cs: doğrulama/kabul, nesli bir kez alma, lookup,
cancellation ile kapı bekleme, aynı anahtarda ikinci lookup, scoped reader ile
yükleme ve aynı başlangıç nesline Set. İkinci lookup olmazsa bekleyenler sırayla
aynı DB işini yeniden yapardı. Tam cache anahtarı sonuçların karışmasını önler.

Application/CatalogCache.cs kapıların sahibidir. Host istekleri sonlandırdıktan
sonra DI cache'i ve kapıları dispose eder; istekler kapıları dispose etmez.
Scoped DbContext singleton'da tutulmaz. WaitAsync try/finally öncesindedir:
bekleyen iptal olursa başkasının kapısını bırakmaz. Kapıyı alan okuyucu hata/iptalde
finally ile bırakır. Background yükleme, paylaşılan Task ve retry yok.

Application/CatalogCachePolicy.cs her payload Set işleminde bir örnek seçer.
TTL [üst sınırın5/6'sı, üst sınır]: varsayılan25–30s; test3s için2.5–3s.
Hit Set yapmaz/ömür uzatmaz; nesilde TTL yok. Detay pozitif30/negatif5s değişmedi.

scripts/StampedeChecks.cs gerçek üretim endpoint/reader yolunda ayrı context'ler,
sınırlı TCS koordinasyonu ve gerçek SQL kullanır. CacheInvalidationChecks'in
HTTPS/yazma yarışları ve DistributedCacheChecks.Instance süreçleri yeniden kullanılır.

## Gerçek doğrulama — 2026-12-12

Restore/build başarılı; mevcut NU1902/NU1903 uyarıları sürüyor.
stampede-memory izole gerçek LocalDB üzerinde exit0:

- 8 aynı anahtar: 1 tamamlanmış yükleme, count/items için 2 SQL ve
  7 ikinci kontrol hit'i. Bir yükleme tek SQL değildir.
- Bekleyen ve yükleyen iptali ayrı doğrulandı; sonraki sağlıklı istek ilerledi.
- Tablo adı geçici değiştirilerek gerçek SQL hatası üretildi; hata cache'lenmedi,
  tablo geri geldiğinde doğru sonuç alındı. Timeout/deadlock kanıtı değildir.
- Farklı kapılardaki iki okuyucu birlikte DB test kapılarına ulaştı; çakışan
  kapılarda ayrı sayfalar doğru döndü. 10.000 anahtar/nesilde en fazla32 kapı.
- Kontrollü jitter uçları ve pozitif alt/üst sınırlar geçti.
- Mevcut HTTPS invalidation testi: POST/PUT commit sonrası tüm sayfalar,
  başarısız yazmalar, gerçek DB hataları ve materialize eski A → B commit →
  C güncel → sonraki hit. A/C kapıları çakışırsa C beklenmeden A bırakılır;
  ulaşılamayan test bariyeri kurulmaz.
- Model/snapshot uyumlu, migration yok; hedefli DB/host/kimlikler temizlendi.

İlk taslakta15 kabul anahtarının çakışacağı varsayımı başarısızdı; dağılım ve
kontrollü anahtar araması düzeltildikten sonra takım geçti. İlk runner yönlendirme
hatası eski negative-cache-memory takımını çalıştırdı; o başarı stampede kanıtı değildir.

Redis wrapper Docker Linux daemon ön koşulunda durdu. Gerçek Redis TTL/hit ile
uzamama ve iki API'nin cache yazılmadan birlikte materialize olması kodlandı
ama çalıştırılmadı. Memory sonucu Redis kanıtı değildir. Koordinasyonsuz referans
yükleme deneyi yapılmadı. Redis yükleme sayısı SQL sayısından ayrı raporlanır.

## Sınırlar

Jitter farklı girdilerin aynı anda sona ermesini azaltabilir; tek hot key,
çoklu API stampede veya Redis kesintisini çözmez. Her TTL farklı olmak zorunda
değildir. Daha kısa ortalama ömür DB miss sayısını artırabilir. Genel hız/latency
garantisi ölçülmedi. Kapılar FIFO adalet veya süreçler arası tek yükleme sağlamaz.
Cache saklamayı reddederse/TTL biterse bekleyen yeniden yükleyebilir.

Eski başlayan istek eski yanıt dönebilir, yalnız başlangıç nesline yazar.
SQL commit–Redis invalidation aralığı ve dış DB yazmaları sınırı sürer.
Kişisel veri, readiness, keyset, kapsam dışı sorgular ve kontenjan değişmedi.

## Komutlar

    dotnet restore
    dotnet build --no-restore
    pwsh -File scripts/verify-course-writes.ps1 -Mode stampede-memory
    pwsh -File scripts/verify-distributed-cache.ps1 -Mode stampede
    pwsh -File scripts/verify-course-writes.ps1 -Mode full

Redis modu benzersiz container/prefix ve DB kullanır; FLUSHALL/FLUSHDB yok.
Memory modu Redis modunun yerine geçmez.
Full regresyon bu çalışmada bir kez exit0 tamamlandı (course-version, resource-access,
cookie/CSRF, mevcut kayıt/transaction kontrolleri dahil). Full'ün seed ile bıraktığı
bu koşuya ait DB, aktif bağlantı olmadığı doğrulanıp kaldırıldı. Başarılı full tekrar
edilmedi. Son test iyileştirmesi yalnız bekleyenlerin kapıya gerçekten ulaştığını
event5901 ile eşgüdümlediği için hedefli takım tekrar çalıştırıldı.
