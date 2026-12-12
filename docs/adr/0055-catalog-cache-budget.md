# ADR 0055 — Kataloğa özel bütçeli MemoryCache

- İhtiyaç: birden fazla public katalog sayfasının tekrar okumasında doğru
  anahtar ayrımı ve açık saklama bütçesi.
- Mevcut sınır: tek sabit anahtar yalnız bir sayfa içindi; ortak IMemoryCache'e
  SizeLimit koymak diğer tüketicileri Size belirtmeye zorlar ve davranışlarını bozar.
- Alternatifler: doğrudan DB (eskime yok, her istekte sorgu), ortak cache'e global
  bütçe (istenmeyen çapraz bağımlılık), genel cache framework'ü (gereksiz kapsam).
- Seçim: küçük singleton/disposable CatalogCache, 100 sonuç birimi, Size=1;
  değer eşitlikli sürümlü anahtar; filtresiz ilk 5 sayfa/10-20-50 kabulü;
  30s absolute TTL. Scoped reader ayrı kalır, kabul edilmeyen sonuç da döner.
- Maliyet: instance başına bellek ve kısa eskime; byte bütçesi değil, öğe sayısı
  sınırıdır. PageSize/kabul alanı ve anahtar sürümü gelecekte birlikte gözden
  geçirilmelidir. Eşzamanlı miss ve DB yazmasında invalidation çözülmez.
