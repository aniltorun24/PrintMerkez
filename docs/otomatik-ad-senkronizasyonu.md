# Otomatik AD senkronizasyonu

Kullanıcılar ekranındaki **AD senkronizasyonu** düğmesi son denemeyi, son başarılı eşitlemeyi, sıradaki zamanı ve aktarım özetini açar. **Şimdi eşitle** isteği veritabanına kaydedilir; arka plan servisi yaklaşık 10 saniye içinde işler. Durum ekranı mevcut canlı güncelleme mekanizmasını kullanır. Sadece mevcut Admin girişiyle erişilir; AD oturum açma veya yeni uygulama rolleri eklenmez.

## Güncelleme kuralları

- Yeni kullanıcılar kalıcı AD objectGUID ile tanınır. SAM/DOMAIN\\SAM ve GUID çakışmaları otomatik birleştirilmez; özette gösterilir.
- AD tarafından yönetilen ad, geçerli e-posta, departman, lokasyon ve aktiflik güncellenir. Departman ve lokasyon için mevcut AD/OU/ofis eşleştirme kuralları kullanılır. Tanınmayan veya çelişen organizasyon verisiyle mevcut alan silinmez.
- Yeni kullanıcılar Çalışan bildirim rolüyle gelir. Yönetici atamaları ve bildirim rolleri değişmez. AD'de pasif hesap uygulamada pasif olur; bu durum baskıyı engellemez.
- Kullanıcı düzenleme ekranında ad, e-posta, departman veya lokasyon elle değiştirilirse ilgili alan korunur. **Alanları yeniden AD'den güncelle** bu dört alanın korumasını kaldırır; bir sonraki başarılı eşitlemede AD'de bulunan değerler uygulanır. Eksik/geçersiz kaynak bilgisiyle mevcut değer boşaltılmaz.
- Eski kayıtların alan sahipliği ilk eşitlemede denetim geçmişindeki son AD aktarımıyla karşılaştırılır. Önceden elle düzeltilmiş değerler korunur. Kaynağı kanıtlanamayan dolu alanlar korunur. Eski aktarımın zaten koruduğu manuel departman/lokasyon kaynak organizasyonla karşılaştırılarak korunmaya devam eder.
- Uygulamadan arşivlenen hesaplar yeniden açılmaz. Başarılı sorguda bulunmayan hesaplar otomatik silinmez veya topluca pasif yapılmaz. AD'de açıkça pasif olduğu okunan hesap güncellenir.
- Geçmiş baskıların kullanıcı, departman, lokasyon ve maliyet anlık görüntüleri değiştirilmez. Güncel organizasyon bilgisi yeni baskı kayıtlarında kullanılır.
- Değişmeyen kullanıcının son AD güncelleme tarihi ve kullanıcıya ait denetim satırları tekrar yazılmaz. Her çalışmanın özeti ayrıca denetim kaydına eklenir. İlk eşitlemede sahiplik alanlarının hazırlanması güncelleme sayısına dahil olabilir.

## Bağlantı ve çalışma

Yerel geliştirme yapılandırmasında otomatik eşitleme açıktır; varsayılan sıklık 60 dakikadır. Temel/sunucu yapılandırmasında kapalıdır. Sunucuya geçerken ilgili Windows hesabının AD okuma erişimi, uygulamanın sürekli çalışma ayarları ve aşağıdaki seçenekler ayrıca ayarlanmalıdır. IIS uygulaması durursa zamanlayıcı çalışmaz; tekrar açıldığında zamanı gelen eşitleme devam eder. Bu özellik baskı toplama servisini kurmaz veya başlatmaz.

```text
DirectorySync:Enabled = true
DirectorySync:Server = trnavm.com
DirectorySync:IntervalMinutes = 60
```

Sıklık 5–1440 dakika aralığına sınırlandırılır. Ayarlar ortam değişkenleriyle de verilebilir (`DirectorySync__Enabled` gibi). Parola gerektiren bir ayar yoktur: uygulamanın Windows/servis hesabıyla LDAP Negotiate, imzalama ve şifreleme kullanılır. RSAT/ActiveDirectory PowerShell modülü gerekmez. AD'ye hiçbir ekleme, değiştirme veya silme isteği gönderilmez. Teknik temel: [Microsoft LdapConnection](https://learn.microsoft.com/en-us/dotnet/api/system.directoryservices.protocols.ldapconnection) ve [LDAP şifreleme seçeneği](https://learn.microsoft.com/en-us/dotnet/api/system.directoryservices.protocols.ldapsessionoptions.sealing).

Okuma, doğrulanan `DC=trnavm,DC=com` kullanıcı alanıyla sınırlıdır. Diğer adlandırma bölümlerine yönlendirme kapalıdır; [Microsoft'un alanla sınırlı LDAP sayfalama açıklaması](https://learn.microsoft.com/en-us/troubleshoot/windows-server/active-directory/ldap-paged-queries-subordinate-referrals-not-chased) izlenir. Sonuçlar 500'lük sayfalarla ve 20.000 hesap üst sınırıyla okunur. Tamamlanmayan sayfalama, yinelenen kimlik, yanlış alan ve eski anlık görüntü uygulanmaz.

LDAP işlemleri için 20 saniyelik istek sınırı, okumada yaklaşık 2 dakikalık toplam sınır, eşitleme çalışmasında 3 dakikalık iptal süresi vardır. Değişiklikler tam sorgu ve doğrulama sonrasında tek veritabanı işlemiyle uygulanır. Hata halinde önceki başarılı bilgiler ve zaman korunur; 5 dakika sonra yeniden deneme planlanır. Veritabanında 5 dakikalık çalışma kilidi, aynı anda ikinci işlem başlatılmasını önler; kapanan bir işlemin kilidi süre sonunda geri alınabilir.

## Kurulum ve doğrulama

`AutomaticDirectorySync` migration; alan sahipliği işaretlerini ve kalıcı zamanlayıcı durum tablosunu ekler. Yerel başlangıç mevcut yükseltme mekanizmasıyla önce yedek alır. Sunucuda yeni sürüm yayınlanırken migration, mevcut kontrollü veritabanı hazırlık adımıyla uygulanmalıdır; dosyaları kopyalamak tek başına yeterli değildir.

Bağlantıyı veritabanına yazmadan denemek için uygulamanın mevcut başlatma ayarlarına `--Maintenance:ProbeDirectory true` eklenebilir. Bu mod yalnızca AD hesap sayısını ve aktif/pasif toplamlarını yazdırır; host, zamanlayıcılar ve baskı toplayıcıları başlamaz. Kişi adları/e-postaları konsola yazdırılmaz.

26.11.2026 tarihinde gerçek AD sorgusunda 615 hesap okundu. Mevcut verinin ayrı kopyasında 4 sistem hesabı atlandı, 2 yeni kullanıcı eklendi ve toplam 611 kullanıcı oluştu. İkinci eşitlemede 611 hesap değişmeden kaldı. Baskı geçmişi karşılaştırması aynı sonucu verdi. Gerçek arayüzde elle başlatma, canlı durum ve mobil görünüm doğrulandı. Otomatik testler yeni/değişen/pasif kullanıcıları, manuel düzeltmeleri ve korumayı kaldırmayı, eski kayıtların sahipliğini, arşivleri, değişmeyen kayıtları, eşzamanlı kilidi, yeniden başlama/iptali, bağlantı ve doğrulama hatalarını, erişim ve CSRF kontrollerini kapsar.
