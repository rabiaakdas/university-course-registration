# ADR 0054 — Tek katalog sayfasında cache-aside

- İhtiyaç: aynı public varsayılan katalog sayfası her okumada COUNT ve sayfa
  sorgusunu tekrar çalıştırıyor. Kısa güncellik gecikmesi bu okuma için kabul edilir.
- Alternatif: her seferinde DB en güncel okuma sağlar; DB maliyeti her istekte
  sürer. Çok anahtarlı/genel cache bellek ve invalidation karmaşıklığı ekler.
- Seçim: yalnız normalize edilmiş filtresiz page1/pageSize20; tek isim alanlı
  anahtar, IMemoryCache,30s absolute TTL. Mevcut scoped reader ve SQL aynen
  kullanılır. Cache yalnız başarılı, tamamlanmış, değiştirilemeyen DTO koleksiyonu
  içerir. Doğrulama cache'ten önce; hata cache'lenmez.
- Maliyet/sınır: kısa eski veri, process başına bellek, instance'lar arasında
  farklı içerik; concurrent miss birden fazla DB yüklemesi yapabilir. Bu public
  sayfanın cache'i kapasite/uygunluk/kişisel veri/yetkilendirmeye genellenmez.
  Invalidation, Redis, HybridCache veya yeni interface gerekmiyor.
