# Cihaz sağlığı

Yazıcı envanterinde **Düzenle** yanındaki **Cihaz sağlığı** düğmesi cihazın sayfasını açar. Durum, genel sayaç, toner/sarf malzemeleri, tepsi seviyeleri, cihaz bildirimleri ve son kontrol/son başarılı okuma zamanı gösterilir. **Şimdi kontrol et** arka plan kontrolünü öne alır; sayfa mevcut canlı güncelleme mekanizmasıyla yenilenir.

İlk etkin bağlantı envanter kimliği 24, IP `10.60.23.4` olan Olivetti pilotudur. Diğer yazıcıların sayfaları açılır; bağlantısı tanımlanmamışsa veri üretilmez. Mevcut uygulama giriş yetkisi sayfa, canlı veri ve kontrol isteğinde geçerlidir; kontrol isteği CSRF korumalı POST kullanır.

## Veri anlamı

- Yaklaşık dakikada bir salt okunur SNMP v2c GET/GETNEXT yapılır. Cihaza SET/yazma isteği veya fiziksel çıktı gönderilmez. Bu sürüm SNMPv3 okuyucusu içermez.
- Bilinmeyen toner seviyesi sıfır değildir. Geçerli kapasite ve seviye veya açık yüzde birimi varsa yüzde hesaplanır. Negatif özel değerler bilinmiyor/mevcut olarak gösterilir. Atık toner kutusunda gösterilen yüzde boş alandır.
- Tepsi değerleri cihazın bildirdiği seviyelerdir; kesin fiziksel kâğıt sayısı taahhüt edilmez. Sıfır seviye Boş olarak gösterilir.
- Genel cihaz sayacı, uygulamanın kullanıcı bazlı geçmiş toplamı değildir; kopyayla tekrar çarpılmaz. Sayaç birimi cihazdan okunur.
- Hata bayrakları okunur. Üretici metni olmayan bildirimler koduyla gösterilir; bildirim tablosunun geçmiş/geçici kayıtlar içerebileceği belirtilir. Bildirim bulunmaması her fiziksel arızanın yokluğunu kanıtlamaz.
- İki dakikadan eski başarılı okuma veya başarısız son kontrol güncel sayılmaz. Ağ hatasında cihazın kapalı olduğu varsayılmaz. Son başarılı veri silinmez, eski olduğu açıkça gösterilir. Envanter IP'si değiştiyse eski cihaz verisi gösterilmez ve önceki adrese yeni sorgu gönderilmez.

## Yerel yapılandırma

`appsettings.Local.json` Git dışında tutulur, yayın çıktısından çıkarılır. SNMP okuma bilgisi ayrı, erişimi sınırlandırılmış dosyada tutulur; sayfada veya loglarda gösterilmez. Yapılandırma değişikliği uygulama yeniden başlatıldığında alınır.

```json
{
  "DeviceHealth": {
    "Enabled": true,
    "Profiles": [
      { "PrinterId": 24, "Address": "10.60.23.4", "CommunityFile": "C:/PrintMerkez/Data/device-health-read.txt" }
    ]
  }
}
```

Örnekteki dosya yolu sunucuya aittir; geliştirme bilgisayarında mevcut App_Data altındaki korumalı dosya kullanılır. Sunucu kurulurken ayarlar ortak sunucu ayarlarına/ortam değişkenlerine taşınmalı ve çalışan hesabın okuma erişimi verilmelidir. Yerel gizli dosya yayın paketine taşınmaz. Yapılandırma olmadığı sürece izleme kapalıdır. Baskı toplama Windows servisini kurmaz.

`PrinterHealthMonitoring` migration kalıcı son durum, sonraki kontrol zamanı ve çalışma kilidini ekler. Her cihaz için veritabanı kilidi eşzamanlı sorguları önler. İstek başına iki saniye, kontrol başına yaklaşık 30 saniye ve tablo başına 64 satır sınırı vardır. Sağlık okumaları baskı geçmişine veya maliyetlere yazılmaz.

SNMP kodu `Lextm.SharpSnmpLib` 12.5.8 kullanır. [Kitaplık belgeleri](https://docs.lextudio.com/sharpsnmplib/) ve [Printer MIB standardı](https://www.rfc-editor.org/rfc/rfc3805.html) temel alınmıştır.
