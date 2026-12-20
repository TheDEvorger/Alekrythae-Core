# Uygulamaya göre WebView2 veya Unity açılışı

Core normal, runtime bildirimsiz `.alek` dosyalarını ve açık `alek.runtime = webview2`
bildirimini mevcut WebView2 hostunda açar. `alek.runtime = unity` bildirimi ise
pakete göreli Unity Player'ı seçer. Core içinde JOA dosya adına bağlı bir seçim yoktur.

## Kaynak sahipliği

Bakımlı üretim kodu `src/Alekrythae.Core/Runtime/` altındadır:
`AlekRuntimeDirective`, `UnityLaunchPlan`, `UnityRuntimeEntry`, `UnityPlayerSession`.
Program ilk açılışta bu yönlendirmeyi tarayıcı mutex sahipliği/pipe/tepsi kurulumundan
önce çağırır. Mevcut hosttan gelen dosya açılışları da aynı yönlendirmeyi kullanır.
Unity için ayrı koordinatör, son WebView penceresi kapandıktan sonra yaşamaya devam eder.

JOA'nın `tools/core-unity` araçları bu kaynakları kullanır; ayrı bir runtime kodu
kopyası tutmaz. `Apply-CoreUnity.ps1 -RuntimeSource <Core/Runtime>` eski Core
kopyalarına uyarlama içindir. Normal Core derlemesi bu betiğe ihtiyaç duymaz.

## Paket bildirimi

```javascript
// alek.runtime = unity
// alek.unity.player = Runtime/Unity/Alekrythae.Atlas.exe
// alek.unity.arguments = ["-screen-fullscreen","1"]
```

Başlık sınırlı okunur; JavaScript çalıştırılarak runtime seçilmez. Hedef paket içinde
kalmalı ve Player bundle'ı bulunmalıdır. Hatalı Unity bildirimi veya eksik Player
açık hata verir. Unity yolu WebView2 kurulumunu/hostunu başlatmaz.

## Doğrulama

Core kökünden, .NET 10 SDK ile:

```powershell
dotnet run --project tests/Core.RuntimeTests/Core.RuntimeTests.csproj -c Release
dotnet run --project tests/Core.Compatibility/Core.Compatibility.csproj -c Release
dotnet build tests/Core.RuntimeIntegrationTests/Core.RuntimeIntegrationTests.csproj -c Release -m:1 --disable-build-servers
./tests/Core.RuntimeIntegrationTests/bin/Release/net10.0-windows/Core.RuntimeIntegrationTests.exe --run "<published Core.exe>" "<JOA repository>"
```

Politika testine isteğe bağlı gerçek `.alek` yolu verilirse manifest/başlık/Player
uyumu da kontrol edilir. `Build-Core.ps1` politika ve mevcut uyumluluk testlerini
standart derlemenin parçası olarak çalıştırır.

Uçtan uca test, gerçek üretim EXE'sini ayrı Windows masaüstünde ve kapanınca alt
süreçleri temizleyen bir job içinde çalıştırır. Açık bir Core oturumu varsa başlamaz;
giriş masaüstünü değiştirmez. Bildirimsiz/açık WebView2 SQLite-köprü kontrolleri, her
iki açılış sırası, host pipe'ından Unity açma, bağımsız kapanış, tekrar açılış, farklı
paket kökleri, hata/yeniden açma ve geçersiz paket reddini kapsar.

Süreç yaşam döngüsü testindeki küçük Player taklidi Unity motoru değildir. Ayrı gerçek
JOA Player testi GPU kamera çıktısı, paket kimliği, pan/zoom ve oturum değişimini
doğrular. Kullanıcı kayıtları yerine yalnız test kopyaları kullanılır.

Kullanılamayan sabit WebView2 runtime yolu testi, bu makinede WebView2 kaldırılarak
yapılmış bir temiz makine testi değildir. Özel masaüstü kabulü de gerçek OS tıklaması,
tepsi menüsü tıklaması, odak görsel kabulü veya tam JOA özellik eşliği sayılmaz.
Sandbox tarayıcı alt süreçlerini engellerse aynı testin Windows'ta izinli süreç
ortamında çalışması gerekir; izolasyon kapatılarak görünür masaüstüne geri dönülmez.

İlerleme ve kalan JOA işleri kardeş JOA projesinin `TASKS.md` dosyasında izlenir.
