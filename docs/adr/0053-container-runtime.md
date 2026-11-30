# ADR 0053 — Sınırlı container runtime ve iki ayrı sağlık sinyali

- İhtiyaç: API sürecinin root yetkisine ve tüm uygulama dizinine yazmaya ihtiyacı
  yok; DB kesintisi ile sürecin yanıt vermemesi ayrı gözlemlenmeli.
- Önceki sınır/alternatif: root/writable layer kolay kurulum sağlar ama gereksiz
  yetki ve geçici anahtar depolaması oluşturur. curl eklemek probe için image
  bağımlılığını büyütür; yalnız TCP port kontrolü DB erişimini göstermez.
- Seçim: resmi image'in app kullanıcısı, readonly rootfs, dar tmpfs ve700 key
  volume. Yerleşik health middleware; live bağımsız, ready SELECT1. Aynı assembly
  içinde yalnız sabit loopback probe komutu. Migration ayrı kurulum kimliğiyle.
  Host20s < Compose30s; CPU1/512MiB ve sınırlı json-file loglar.
- Maliyet: volume/key erişimi ve yedeklerinin yönetimi, probe başına ek .NET
  süreç/DB bağlantısı, log rotasyonuyla eski kayıtların kaybı; sınırlar kapasite
  ölçümü değildir. Health şema garantisi/autoheal değildir. Kontrollü devam eden
  istek deneyi ayrı test hostudur; gerçek enrollment transaction'ında signal
  yarışı kanıtı değildir. Linux key encryption/TLS dağıtımı ayrıca ele alınmalı.
