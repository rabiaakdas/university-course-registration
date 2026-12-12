# ADR 0058 — Public detayda açık negatif payload

- İhtiyaç: aynı olmayan ders Id'sinin tekrarlı DB aramalarını azaltmak.
- Eksiklik: katalog cache'i detay lookup'ını kapsamıyor; null'ı miss ve404 için
  ortak kullanmak negatif hit'i ayırt ettirmez.
- Seçim: mevcut cache sahibinde ayrı course-detail namespace, Version/Id/Found/Course
  envelope, pozitif30s/negatif5s absolute TTL; aynı ortak generation/invalidation.
  Eski negatif yükleme sabit eski nesle yazar. Immutable sürüm saklama ve her yanıta
  kopya byte[] ile mevcut rowversion409 sözleşmesi korunur.
- Alternatif: her istekte DB daha tazedir ama tekrar maliyeti sürer. Rate limiting
  farklı kimlik akışını sınırlayabilir; Bloom filter bakım/senkronizasyon/false-positive
  maliyeti taşır. Bugün eklenmez. Kişisel cache yetki/ownership değerlendirmesi
  gerektirir; ihtiyaç public dersle sınırlı olduğu için eklenmez.
- Maliyet: negatiflerin bellek/ağ kullanımı ve kısa eskime. Çok sayıda farklı Id
  yine SQL'e gider; TTL entry sayısı garantisi değildir. SQL–Redis atomikliği,
  dış DB yazmaları, restore ve concurrent miss sınırları korunur. Gerçek Redis
  testinin ortam engeli [gün notunda](../day58-negative-cache.md) açıktır.
