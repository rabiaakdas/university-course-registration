# Gün 53 — Container güvenliği ve yaşam döngüsü

## Seçim ve kod konumları

- Dockerfile: resmi ASP.NET10 image'in APP_UID kullanıcısı; exec ENTRYPOINT.
  Kaynak/SDK final image'de yok. Kod root sahipli, app için okunabilir; keys700.
- compose.yaml: readonly rootfs, UID1654/gid1654/mode1770 olan64MiB tmpfs,
  api-keys volume; ALL capability drop ve no-new-privileges. SQL Server'ın kendi
  kullanıcısı değişmedi. CPU1, bellek512MiB; json-file10m×3. Bunlar başlangıç
  bütçeleri; SQL Server'a kopyalanmadı, ölçülmüş kapasite garantisi değiller.
- Infrastructure/DatabaseReadiness.cs: kendi SqlConnection'ını açar/dispose eder,
  mevcut runtime bağlantısı üzerinden SELECT1. Connect timeout3s, command2s,
  linked cancellation3s; hata/iptal Unhealthy. Bağlantı kontrolüdür: tablo/şema/
  migration/iş kapasitesi kontrolü değildir; veri yazmaz. Provider exception'ı
  sağlık raporuna veya loga eklenmez.
- Program.cs: yerleşik AddHealthChecks/MapHealthChecks. live boş predicate ile
  DB'den bağımsız; ready yalnız database tag'i. Anonymous sağlık sonuçları
  200 Healthy veya503 Unhealthy/no-store; iş endpoint yetkisi değişmez.
  Sabit loopback8080 probe komutu host oluşturmadan HttpClient ile ready okur.
  Port değiştirilirse probe da açıkça uyarlanmalıdır; request/user URL alınmaz.
- Docker HEALTHCHECK:10s interval,5s timeout,3 retries,30s başlangıç toleransı.
  Probe için curl/shell kurulmaz. Başarısızlık unhealthy işaretidir; Docker'ın
  otomatik restart/autoheal yaptığı anlamına gelmez. Ek .NET süreç/SQL çağrı
  maliyeti vardır; şimdiki sıklık küçük yerel deney içindir.
- Host ShutdownTimeout20s ve Compose stop_grace_period30s: önce SIGTERM,
  normal ASP.NET request drain/StopAsync; dış süre dolarsa SIGKILL. İşlerin
  ApplicationStopping ile topluca iptali veya özel signal handler yok.
  Başlangıçta migration/seed yok; Setup ayrı kimlikle çalışır.

## Dosya/secret sınırı

DP keys named volume uygulama UID'siyle700; /tmp geçici. Normal Down volume'leri
silmez. Eski container layer'ındaki key'ler kendiliğinden bu volume'e taşınmaz;
mevcut cookie/token geçerliliği için güvenli taşıma gerekir. Linux anahtarlarının
at-rest şifrelemesi, disk/backup erişimi ve harici sertifika/JWT key bind mount
kurulumu ayrı sorumluluktur. Sertifikaya yalnız gerekli okuma izni verilmelidir.
Bu koşuda sertifika mount veya HTTPS Compose kimlik yazması denenmedi.

## Tek hedefli deney

```powershell
dotnet restore UniversityRegistration.csproj
dotnet build UniversityRegistration.csproj --no-restore
pwsh -File scripts/compose.ps1 -Action ContainerRuntime -AcceptSqlServerLicense
pwsh -File scripts/verify-course-writes.ps1 -Mode full
```

ContainerRuntime, mevcut Verify kurulum/izin/veri/volume kontrollerini yeniden
kullanır. scripts/container-runtime.ps1 UID/dosya izni, health/no-store,
inspect kaynak/log ayarları,20 tamamlanmış GET, DB kesintisi, gerçek API SIGTERM
ve yeniden başlangıçtaki fixture kalıcılığını denetler. Secret env/config/log
çıktısı rapora basılmaz. Sleep yalnız deadline'lı durum yoklamaları arasındadır;
isteğin başlaması veya kapanış sırası süre tahminine dayanmaz.

scripts/container-runtime/ShutdownFixture.csproj ayrı üretim dışı örnek hosttur.
/entered sinyali görüldükten sonra SIGTERM gönderilir. drain isteği doğrudan
ApplicationStopping sinyaliyle tamamlanır; hang isteği host60s bütçesine karşı
Docker2s dış bütçesini aşar. HTTP sonucu, stopping/completed/finally/stopped logları
ve OOMKilled/exit birlikte denetlenir. Test endpoint'leri production derleme/
publish ve Docker context dışında kalır. Bind mount yalnız fixture publish'ini
salt okunur taşır. Dış runner finally ile kendi container'larını temizler;
SIGKILL'de uygulama finally'sine güvenmez. Bu deney gerçek enrollment/idempotency
transaction'ının shutdown yarışı değildir. Commit edilmiş işin rollback olduğu
iddia edilmez; mevcut transaction testleri ayrı full regresyondadır.

## Resmi kaynaklar

- [Microsoft health checks](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/health-checks?view=aspnetcore-10.0)
- [Microsoft non-root image kullanıcısı](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-8/containers#non-root-user)
- [Compose servis kaynak/log/stop ayarları](https://docs.docker.com/reference/compose-file/services/)

OOM, gerçek trafik kapasitesi, merkezi logging, autoheal ve crash recovery bu
çalışmada yok. Sıradaki gün54.

## Gerçek ölçüm — 2026-11-30

Restore/build:0 uyarı/0 hata. ContainerRuntime exit0; yeni izole SQL Server2022
projesi ve iki named volume kullanıldı. İlk/ikinci migration uygulaması/model
uyumu, runtime DML/sequence/kilit izinleri ve DDL reddi geçti; yeni migration yok.

- Gerçek UID1654; DLL/wwwroot okunabilir, rootfs/wwwroot yazması reddedildi;
  volume700 ve geçici dizine yaz/oku-sil deneyi geçti. Kaynak/log ayarları inspect
  ile doğrulandı. Secret/Config.Env çıktısı yazdırılmadı.
- live/ready200, no-store; DB durunca live200/ready503, Docker unhealthy ve
  RestartCount0. DB geri gelince ready200/healthy. Container aynı volume ile
  yeniden oluşturuldu, fixture kimliği/ilişkileri ve migration geçmişi korundu.
- Isınma sonrası20 ardışık DB-backed GET,0 hata; ortalama7,8ms/maksimum11,1ms.
  Sonrasındaki tek stats örneği CPU6,67%,66,25MiB/512MiB. Bu örnek peak ölçümü,
  yük kapasitesi ya da başka makineye taşınabilir süre garantisi değildir.
- Gerçek API SIGTERM: stopping/stopped logları, exit0, OOMKilled=false ve0,7s
  kapanış. Yeniden start sonrası fixture okunabildi.
- Ayrı örnek host: devam eden HTTP istek SIGTERM'de tamamlandı;200/completed,
  request finally/stopped/exit0. Hang deneyinde2s dış süre ardından137,
  stopping var, completion/finally/stopped yok ve OOMKilled=false. Bu kanıt
  OOM deneyi değildir. Gerçek API üzerinde devam eden DB transaction'ına
  SIGTERM/SIGKILL enjeksiyonu yapılmadı.
- Test container/ağ/SQL+key volume/image/geçici env/publish dizini temizlendi;
  ayrı fixture container'ları da kaldırıldı. Kalıcı university-local/app/lab'a
  dokunulmadı. Sertifika bind mount/HTTPS Compose auth ve at-rest key encryption
  bu koşuda doğrulanmadı.

Full regresyon tek koşuda exit0: HTTP sözleşmeleri, rowversion, kontenjan ve
waitlist invariant'ları, idempotency/gerçek ara yazma rollback'i, commit sonrası
Observer, hesap/cookie/JWT/refresh/reset/rol/sahiplik/CSRF ve auth-abuse geçti.
Bu koşu ayrıca browser/OIDC paketlerinin çalıştığı anlamına gelmez. Runner kendi
satırlarını/anahtarlarını/mesajlarını temizleyip API süreçlerini kapattı; mevcut
runner politikası gereği benzersiz LocalDB test DB'sini seed ile bıraktı.
