# Ałek’ryŧhæ Core • Gizlilik odaklı release devri

**Durum: Kaynak kodu güvenlik güçlendirme adayı. Windows üzerinde yeniden derleme/çalıştırma doğrulaması gerektirir.**

## Kapsam ve yapılan değişiklikler

- Yüklenen özgün ZIP, `.git` (Git geçmişi, makineye özgü ref/log ve metadata) içeriyordu. Temiz kaynak ZIP'e `.git` **alınmadı**; orijinal ZIP değiştirilmedi.
- `.gitignore` içindeki `*.core` kuralı `Alekrythae.Core` adındaki kaynak dizinlerini tamamen görmezden geliyordu. `/*.core` yapıldı. Bunun ardından `Bridge/`, `Storage/`, `Transfer/`, `Diagnostics/` ve `WebView2Prerequisite.cs` yeniden Git tarafından görülebiliyor. **Mevcut GitHub deposunu düzeltmek için bu dosyaları ayrıca `git add` ve commit etmek şarttır.**
- `Release` derlemesinde JS konsolu/istisna DevTools dinleyicisi açılmıyor ve web günlükleri yazılmıyor. `DEBUG` derlemesi hata analizi için eski detayları koruyor.
- `Release` derlemesinde Core başlangıç/çökme dosya günlüğü oluşturma çağrıları kapatıldı. Hata pencereleri kullanıcıya gösterilmeye devam edebilir.
- Köprüde beklenmeyen istisnaların ham mesajları JS istemcisine taşınmıyor; sabit hata kodu dönüyor. `DEBUG` için ayrıntı korunuyor.
- Kaldırıcı, `-DiagnosticLog` seçeneği açıkça verilmezse dosya yolu ve kullanıcı profili içerebilecek günlük oluşturmuyor. Var olan geçmiş günlükleri bu kaynak güncellemesi silmez.
- Derleme öncesinde kaynak temizliği/sürüm kontrolü; derleme sonrasında hem geçici yayın klasörü hem de dağıtım klasörü için `Verify-ReleasePayload.ps1` kapıları eklendi. GitHub Windows CI'a paket kontrolü eklendi.
- Paket denetimi `.git`, kullanıcı verisi, SQLite, tarayıcı profili, günlük, anahtar, sertifika ve beklenmeyen dağıtım dosyalarını engelliyor. Regex incelemesi kısıtlıdır, imkânsız bir “sıfır açık” sertifikası değildir.

## Dikkat: Gizliliğin sınırları

1. **Kaynak ZIP, çalışan EXE değildir.** `.NET 10`/WPF Windows üzerinde başarıyla yayınlanıp test edilmeden ikili release diye sunulmamalıdır.
2. Mevcut `README.md` ve `LICENSE` içindeki herkese açık takma ad, proje bağlantısı ve resmî lisans iletişim adresi **özellikle korunmuştur**. Bunlar bilgisayarın gizli verisi değildir; ancak yayımlanmak istenmiyorsa lisans değişikliğinin hukukî sonuçları ayrıca değerlendirilmelidir.
3. Program **çalışırken** WebView2 profili (`KozmikData`), `.alek` yanındaki JSON kayıtları, SQLite macera verileri, Windows dosya ilişkilendirme kayıtları ve grafik tercihleri oluşturabilir. Bu, proje işlevinin parçasıdır. “Hiçbir iz bırakmayan yazılım” olarak sunulamaz.
4. `.alek` uygulamaları JavaScript çalıştırır; bazı yerel API'ler dosya seçme veya onay sonrası geliştirici shell erişimi sağlar. **Güvenilmeyen `.alek` uygulamaları açılmamalıdır.** Bütün sandbox/TOCTOU/izin saldırıları için nüfuz testi yapılmadı.
5. Orijinal ZIP'in `.git` içeriğinin yeni ZIP'e alınmaması, **eski GitHub commit geçmişindeki** muhtemel sırları silmez. Daha önce yayımlanan bir sır varsa derhal iptal/yenileme ve bağımsız geçmiş taraması gerekir.
6. Windows, NuGet, Microsoft WebView2, üçüncü taraf paketler ve kullanıcı bilgisayarının güvenliği ayrıca önemlidir. Authenticode kod imzası olmadan yayıncı kimliği doğrulanmaz.

## Windows x64 üzerinde doğrulama

Bir **yeni klasöre** açılan kaynak ZIP'den (aynı yerdeki kullanıcı dosyalarıyla karıştırmadan):

```powershell
.\BUILD_CORE.cmd
# Testler + derleme + payload taraması başarılıysa:
Get-ChildItem .\release\
Get-FileHash -Algorithm SHA256 .\release\*.zip
```

- `[OK]` ve testlerin bitiş mesajını kontrol et. Hata varsa ZIP'i yayımlama.
- Son ZIP içinde `.git/`, `.env`, `KozmikData/`, `*.db`, `*.sqlite`, `*.log`, `*.pdb` ve gerçek oyun verileri olmadığını yeniden kontrol et.
- Temiz Windows 10/11 x64'te **güvenilir, sentetik** `.alek` test dosyasıyla aç/kapat/yeniden aç/kaldır işlemlerini dene. Gerçek kullanıcı verisiyle deneme yapma.
- `Get-AuthenticodeSignature` ile imza durumuna bak. Burada üretilen kaynak paketi imzalı EXE içermez.

## Yeniden GitHub'a taşırken

```powershell
git status --short
git add .gitignore src/Alekrythae.Core tools/Build-Core.ps1 tools/Verify-SourceHygiene.ps1 tools/Verify-ReleasePayload.ps1 .github/workflows/security.yml docs/PRIVACY_RELEASE_REVIEW_2026-10-15_TR.md README.md SOURCE_SHA256SUMS.txt
git diff --cached --name-only
# Dosya listesinde yanlışlıkla kişisel veri olmadığını TEK TEK incele.
git commit -m "security: harden release privacy and restore ignored source files"
```

Kaynak paketinde `.git` yoktur; bu komutlar mevcut **kendi Git çalışma kopyanda** uygulanır. Yayımlanmadan önce bağımsız kod incelemesi ve Windows çalıştırma testi gerekir.
