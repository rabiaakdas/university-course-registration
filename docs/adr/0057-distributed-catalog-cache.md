# ADR 0057 — Ortak Redis katalog cache'i

- İhtiyaç: aynı katalog ve yazma akışını kullanan iki API'nin cache sonucu ve
  invalidation neslini paylaşması; yerel cache başka sürecin yazmasını öğrenemez.
- Alternatif: doğrudan DB basittir ama tekrar eden okumalar sürer; tek API'de
  mevcut MemoryCache yeterli olabilir. Yerel payload + Redis iki katmanının
  invalidation maliyeti bugün gereksizdir.
- Seçim: açık Redis backend, Microsoft provider ile yalnız DTO byte[]; tek
  uzun ömürlü bağlantı, biçim sürümünden bağımsız TTL'siz rastgele ortak nesil.
  SET NX ilk değer yarışını çözer; okuma başındaki sabit nesil geç eski yüklemeyi
  yeni nesilden ayırır. Payload alanları/sürümü doğrulanır ve TTL30s korunur.
- Maliyet: ağ gidişleri, serialization, Redis belleği/operasyonu ve availability
  bağımlılığı. Eski nesiller TTL/eviction'a kadar yer tutar. SQL–Redis atomik
  değildir; commit sonrası invalidation hatası açık503'tür, SQL geri alınmaz.
  Dağıtık lock, fallback/retry, Outbox ve restore tutarlılığı bu kararın dışında.
- Single API Memory seçimi korunur; Redis modunda yerel payload katmanı yoktur.
  Gerçek iki API/Redis deneyinin Docker daemon engeli nedeniyle çalışmadığı
  [57. gün notunda](../day57-distributed-cache.md) açıkça kayıtlıdır.
