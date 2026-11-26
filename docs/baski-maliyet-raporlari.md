# Baskı ve maliyet raporları

Sol menüde **Baskı / maliyet raporları** ekranı bulunur. Varsayılan dönem Türkiye saatine göre içinde bulunulan ayın ilk gününden bugüne kadardır; kaynak Windows kayıtlarıdır. Başlangıç, bitiş, lokasyon ve kaynak seçilerek rapor daraltılır. Bitiş günü dahildir; tek rapor en fazla 366 günlük aralığı kapsar.

Departman ve yazıcı özetlerinde iş sayısı, bilinen toplam baskı yüzü, adedi doğrulanmamış iş sayısı, hesaplanan tutar ve maliyeti eksik iş sayısı gösterilir. Departman, işin kaydedildiği andaki departman bilgisidir. Sonradan değişen kullanıcı organizasyonu geçmişi değiştirmez. Eşleşmeyen departmanlar ayrı satırda kalır. Yazıcılar kimlikleriyle ayrılır; aynı adlı farklı cihazlar birleştirilmez.

İş sayısı tüm durumları kapsar. Kullanım adedi yalnızca kuyruğu tamamlanan işlerin bilinen baskı yüzlerini toplar; kopya sayısıyla tekrar çarpılmaz. İptal/hatalı işler kullanım adedine katılmaz. Eksik adetler ve maliyetler ayrıca gösterilir. Hiçbir maliyeti hesaplanmamış grubun tutarı boş/çizgi, ücretsiz tarifeli işin tutarı sıfırdır. Raporlar fiziksel çıktı veya fatura mutabakatı sayılmaz.

İki tablo aynı veritabanı anlık görüntüsünden hesaplanır. Mevcut SSE canlı güncelleme mekanizması, seçilen filtreleri koruyarak özetleri yeniler. Canlı güncelleme duraklatılabilir. Büyük sorgularda ham işler belleğe alınmaz; gruplama veritabanında yapılır.

## CSV ve XLSX indirme

Hem **Baskı geçmişi** hem **Baskı / maliyet raporları** ekranlarında **CSV / XLSX** açılır listesinden dosya türü seçilip **İndir** düğmesine basılır. İndirme, son uygulanmış filtreleri kullanır. Filtreleri değiştirdikten sonra önce Filtrele/Raporu göster kullanılmalıdır.

- Baskı geçmişi aynı filtrelerle ham iş satırlarını indirir; mevcut 5.000 kayıt sınırı korunur. Eski `handler=Export` bağlantıları CSV indirmeye devam eder.
- Özet XLSX dosyasında **Rapor bilgisi**, **Departmanlar** ve **Yazıcılar** sekmeleri vardır. Bilgi sekmesi tarih, lokasyon, kaynak ve kapsamı açıklar. Adet ve tutarlar sayısal hücrelerdir; tutarlar TL cinsindedir. Başlıklar sabitlenir, filtreler açılır.
- Özet CSV dosyası iki gruplamayı **Gruplama** sütunuyla ayırarak tek dosyada içerir; filtreler her veri satırına eklenir. En fazla 5.000 özet satırı dışa aktarılır.
- CSV UTF-8 BOM, noktalı virgül ve Türkçe ondalık virgül kullanır. Metin alanlarında formül enjeksiyonu engellenir. XLSX metinleri formül yerine açıkça metin hücrelerine yazılır. Bilinmeyen veriler tahmini sayıya çevrilmez.

XLSX üretimi Microsoft `DocumentFormat.OpenXml` 3.5.1 paketiyle yapılır; sunucuda Excel kurulumu gerekmez. Yapı için [Microsoft SpreadsheetML belgeleri](https://learn.microsoft.com/en-us/office/open-xml/spreadsheet/structure-of-a-spreadsheetml-document) esas alınır. Veritabanı şeması değişmez. Yeni ekranlar ve indirmeler mevcut Admin erişim kuralına tabidir.

Otomatik testler; Türkiye gün sınırlarını, kaynak/lokasyon filtrelerini, bilinmeyen ve ücretsiz maliyet ayrımını, iptal işlerini, kopya hesabını, CSV/XLSX içeriklerini, Open XML şema doğrulamasını, formül güvenliğini, canlı yeniden doğrulamayı, boş raporları, geçersiz filtreleri ve anonim erişimi kapsar.
