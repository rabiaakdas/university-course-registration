# ADR 0056 — Commit sonrası nesilli katalog anahtarı

- İhtiyaç: başarılı Course yazmasından sonra aynı süreçte bütün katalog sayfalarını
  yenilemek ve önceden başlamış eski yüklemenin yeni cache'i kirletmesini engellemek.
- TTL tek başına eskime süresini sınırlar. Remove tek başına geç biten eski Set'i
  engellemez. Genel cache temizliği ilgisiz tüketicileri etkiler.
- Seçim: mevcut singleton sahibinde Interlocked generation; lookup/DB öncesi sabit
  anahtar; kendi commit'i tamamlanan POST/PUT sonrası nesil artışı. Dış transaction
  doğrudan çağrısı reddedilir; HTTP yüzeyinin mevcut işlem sınırı korunur.
- Alternatif: yazma/okuma kilidi, version tablosu veya dağıtık invalidation daha
  geniş koordinasyon/maliyet getirir. Bu gün süreç içi nesilli anahtar yeterlidir.
- Maliyet: eski nesiller TTL/bütçe dolana kadar bellek tüketir, hit oranı düşebilir.
  Commit–invalidation aralığı, eski başlayan istek, dış süreç yazmaları ve
  concurrent miss'ler kalır; Outbox/global strong consistency iddiası yoktur.
