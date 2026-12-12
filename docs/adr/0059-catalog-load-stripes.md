# ADR 0059 — Katalog yüklemesinde sabit yerel kapılar

İhtiyaç: Aynı cache anahtarında eşzamanlı miss tekrar eden count/items SQL'leri
çalıştırıyordu. TTL ve nesil tek başına yüklemeyi koordine etmez.

Seçim: Singleton cache sahibinde32 SemaphoreSlim, ilk lookup sonrası kapı ve
aynı anahtarda ikinci lookup. Scoped reader/request cancellation korunur.
Payload başına üst TTL'nin5/6–1 aralığında jitter.

Alternatif: Anahtar başına sözlük çakışmayı azaltır ama sınırsız büyüme ve kilit
temizleme yarışları getirir. Dağıtık kilit çoklu API'yi kapsayabilir fakat lease,
ownership ve hata karmaşıklığı kapsam dışıdır. Koordinasyonsuz DB daha basittir
ama eşzamanlı miss yükü sürer.

Kazanç/maliyet: Sabit32 nesne; sağlıklı aynı süreç deneyinde1 yükleme/2 SQL.
Farklı anahtarların beklemesi ve daha kısa ortalamaTTL maliyeti vardır.
İki süreçte tek yükleme, adalet veya genel hız garantisi yoktur.
Detay/negatif cache ve kişisel veri kapsam dışı; SQL–Redis atomik değildir.