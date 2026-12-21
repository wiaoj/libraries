# Wiaoj Tokens: karar, paket sınırı ve uygulama planı

**Durum:** İnceleme taslağı. Bu PR ürün kodu, NuGet yayını, kayıt şeması veya mevcut wire formatı değiştirmez. Kaynak anlık görüntüsü: [libraries/cf00d5d](https://github.com/wiaoj/libraries/tree/cf00d5d303609c0c1f8b201e024af723d21e74a4).

**Doğrudan örnekler:** [Token URL’de nasıl görünür, kullanıcı ne görür?](#token-url-de-nasil-gorunur) · [Tipli C# kaydı, üretim ve doğrulama](#31-somut-senaryolar-çağıran-kod-ne-görür)

## 1. Önerim ve üç ayrı iş

**İlk ürün bir OAuth sunucusu değil:** uygulama içi, kısa ömürlü ve belirli amaç için verilmiş doğrulanabilir handle. Örnek: bir raporun tek kayıt yetkisine bağlı indirme bağlantısı ya da kendi servislerimizin bir işleme devam etmesini sağlayan handle. Tercihim **Wiaoj.Tokens** adı ve yalnızca bu modeli somutlaştıran ilk paket; iki gerçek, ayrı iş sahibi akış aynı kurala ihtiyaç duymadan genel amaçlı motor çıkarmayalım. İlk adaylar bir indirme erişim handle’ı ile aynı güven sınırındaki bir devam etme akışı; var olanın yeniden yazılması şart değil.

| Takip | Gerçekte ne istiyor? | Karar |
| --- | --- | --- |
| [#260](https://github.com/wiaoj/libraries/issues/260) | Querying’in serbest metin sonucunu sıralayan match-rank ve olası normalizasyon. Almanac ilk tüketici. | Token özelliği değil. Planlanmadı olarak kapatıldı. İkinci gerçek tüketici aynı ihtiyacı gösterirse yeniden değerlendirilebilir. |
| [#252](https://github.com/wiaoj/libraries/issues/252) | Aynı HTTP rotasında GET/HEAD’i kota dışında bırakmak, QUERY’yi saymak. | Token özelliği değil. Planlanmadı olarak kapatıldı; Tokens çalışma kuyruğuna dahil değil. İkinci gerçek tüketici veya mevcut workaround bakım yükü gösterirse yeniden değerlendirilebilir. |
| Tokens | İhraç eden/verifier arasındaki uygulama içi geçici handle sözleşmesi. | Ayrı plan/paket. #260/#252 Tokens’ın önkoşulu değildir. |

[#265](https://github.com/wiaoj/libraries/issues/265) kriptografik anahtar ve işlem tiplerinin hangi pakette yaşayacağına ait, token politikasına değil. Kripto ayrımı gerçekleşirse Tokens bundan doğru katmandan yararlanır; mevcut kodu kopyalamaz. Plan #265’e aday bir **tüketici** kazandırır, kriptografi geçişinin sırasını dayatmaz.

### Adlandırma

- **Wiaoj.Tokens**: önerim; birden çok uygulama içi taşıyıcı profiliyle anlamlı. README ve API’de “application handles, not OAuth tokens” ifadesi olmalı.
- **Wiaoj.SignedHandles**: kapsam daima MAC veya imza doğrulamalı taşıyıcılarla sınırlanacaksa daha keskin. Referans ve şifreli profilleri işin içine katınca dar kalır.
- **Wiaoj.Security.Tokens**: ortak isim gibi görünse de Security’nin bütün anahtar deposuna veya OAuth/JWT’ye bağımlılık beklentisine yol açar. Katman yönü önemli olduğundan önermiyorum.
- **Wiaoj.Tokens.AspNetCore**, **Wiaoj.Tokens.Security**: ancak somut tüketici ve ayırma kazancı belgelenirse sonraki aşama; boş paket ya da paralel builder üretmeyelim.

## 2. Dört ayrı temsil, dört ayrı garanti

| Temsil | Ne sağlar? | Ne sağlamaz? / seçim kuralı |
| --- | --- | --- |
| Salt referans ID | Kriptografik güçlü rastgele değer yalnızca uygulama kayıtlarını bulur; sunucu kaydı scope, expiry ve durum bilir. | DB/cache bağımlılığı var. Derhal iptal, tek kullanım veya hassas içerik gerekirse **ilk tercih**. Her veritabanı kimliği bu amaçla güvenli referans değildir. |
| İmzalı/MAC’li handle | İçeriğin özgünlüğü ile bütünlüğü, doğru profil ve anahtara bağlanır. İmzalı tek başına şifreleme değildir. | Base64url geri açılır; ID/PII/sır saklamaz. Stateless doğrulama saniyesinde iptal veya tek kullanım vermez. Aynı simetrik MAC anahtarına sahip her doğrulayıcı ihraç da edebilir. |
| Şifreli + doğrulamalı handle | Uygun standart AEAD ile içerik gizliliği ve bütünlük. | URL veya log sızıntısına karşı bearer değeri korumaz. Nonce ve anahtar yaşam döngüsü yeni maliyet. Gizlilik gereksinimi kanıtlanmazsa v1’e girmez. DB referansı önce tartılır. |
| OAuth/JWT | OAuth iş akışları, issuer/audience ve yetki sözleşmeleri için mevcut standart ekosistem. JWT imzalı/şifreli bir kapsayıcı olabilir; OAuth erişim token’ı JWT olmak zorunda değildir. | Wiaoj biçimi bu sözleşmenin yerine geçmez. Standart birlikte çalışabilirlik gerekiyorsa mevcut JwtBearer/OAuth bileşenleri veya [introspection (RFC 7662)](https://www.rfc-editor.org/rfc/rfc7662) kullanılır. |

“Opak” burada **istemcinin sözleşmesi**: ayrıştırma, formatına güvenme, küçültme/birleştirme yok. İmzalı değerin baytlarının okunamadığı iddiası değil. .NET Data Protection ürettiği metin görünüşünü, amaç zincirini veya formatını public sözleşme haline getirmeyelim. Daha okunur bir ürün prefix’i aday olabilir, fakat güvenlik mekanizması değildir; doğrudan UUID/GUID gibi görünmesi veya Data Protection’dan kısa olacağı vaat edilmez.

## 3. API ve paket yönü

- İlk bağımsız çekirdek: token metni/validasyon sınırı, tipi ve profil kuralı; Web/EF/Redis, JwtBearer, genel Serialization ve Reflection temelli runtime türü keşfi gerektirmez.
- Uygulama DI’ı şu yönü kurar: **host → Tokens**, gerekiyorsa **host → Security** ve bağdaştırıcı. Security/Primitives, Tokens’a geri referans vermez. [ISubkeyDeriver&lt;TContext&gt;](https://github.com/wiaoj/libraries/blob/cf00d5d303609c0c1f8b201e024af723d21e74a4/src/Extensions/Security/Wiaoj.Security.Abstractions/ISubkeyDeriver.cs) aday seam: sürümlü anahtar ve sabit amaç etiketinden alt anahtar üretir, ham kök anahtarı dışa vermez. Gerçek key-ring/deriver kullanılıyorsa lifecycle’ı opsiyonel Security entegrasyonu sahiplenir; yalnızca istemci DTO’su doğrulayıcı anahtarı taşımaz.
- Bir host, hem ihraç hem doğrulama isteyebilir; doğrulama-only ayrı arayüzdür. Simetrik MAC kullanılıyorsa bu arayüz doğrulayıcı için **kriptografik kısıt** değildir. Güvenilmeyen üçüncü taraf doğrulayıcıya MAC anahtarı açılmaz; gerekirse daha sonra standart asimetrik doğrulama profili veya sunucudan doğrulama.
- Compile-time profil ve uygulama veri tipi ayrıdır; profil aynı modeldeki iki amacı karıştırmayı zorlaştırır. Tamamı public ve mutable “token options” taşıma modeli yerine açık builder ve startup doğrulaması. Config yalnızca TTL/boyut amaç metni ve sağlayıcı seçimini tanımlar; anahtar env/KMS/secret store üzerinden, config örneklerine ham anahtar yazılmaz.
- Paket-only tüketici projeleri ile bağımlılık kanıtı: Tokens-only uygulaması EF/ASP.NET/Redis/JWT yüklememeli; Security kullanan tüketici sadece açık profil kaydı ile ilişki kurmalı. Yalnız doğrulayıcı tüketiciye issuer veya EF tablosu dayatılmamalı.

**Aşağıdaki C# örnekleri önerilen API taslağıdır; repository’deki derlenmiş imzalar değildir.** Uygulama iş profili ile mevcut Security anahtar bağlamını ayrı anlatır:

~~~csharp
services.AddWiaojTokens(tokens => tokens
    .AddProfile<ReportDownloadProfile, ReportDownloadClaims>(profile => profile
        .UseVersionedKeys<ReportTokenKeyContext>()
        .WithPurpose("reports.download.v1")
        .WithMaximumLifetime(TimeSpan.FromMinutes(5))
        .WithAudience("reports-api")
        .WithPayloadCodec(ReportDownloadClaimsCodec.Instance)));
~~~

~~~csharp
// Önce uygulamanın tenant/kaynak yetkisini denetle.
var token = issuer.Issue(new ReportDownloadClaims(tenantId, reportRevision),
                         TokenLifetime.FromMinutes(2));

// Denetleyen servis beklentiyi route veya authenticated principal'dan oluşturur.
var result = verifier.Validate(token, ReportDownloadScope.For(tenantId, reportRevision));
if (!result.IsValid)
{
    return Results.NotFound();   // Bu rota için seçilen tek dış hata davranışı.
}
return await SendAuthorizedReportAsync(result.Claims, cancellationToken);
~~~

Bu kısa kesit yalnız taşıyıcı kontrolünü gösterir; HTTP authorization ve güncel kaynak denetimi atlanmaz. V1'de aşağıdaki oturumlu akış kullanılır; oturumsuz bearer linki bu kapsama girmez. Profilden önceden beklenen tenant/audience/amaç, doğrulanmamış payload’dan türetilmez. Codec yalnız izinli şemayı okur; genel amaçlı JSON deserialize, runtime Type bilgisi veya polymorphic model seçimi v1 kapsamında değildir. Ayrı profile ekleme kullanıcı politikasıdır, Cryptography algoritma menüsü değildir.

### 3.1. Somut senaryolar: çağıran kod ne görür?

Aşağıdaki **öneri kodunda** `ITokenIssuer<TProfile, TClaims>`, `ITokenVerifier<TProfile, TClaims>`, `AddWiaojTokens` ve sonuç tipleri henüz mevcut değildir. `reports`, `access` ve `currentTenant` uygulamanın kendi servisleridir. `TimeProvider`, ASP.NET Core `Results` ve yukarıda bağlantısı verilen `ISubkeyDeriver<TContext>` mevcut yüzeylerdir. Amaç, aynı profilin kaydını, üretimini ve tüketimini tek örnekte incelemek; wire formatını burada sabitlemek değil.

#### A. İlk dilim: oturum gerektiren rapor dışa aktarma bağlantısı (MAC)

Uygulama rapor hazır olduğunda iki dakikalık, belirli tenant ve rapor sürümüne bağlı bir bağlantı verir. Link **oturumun yerine geçmez**; başka bir kullanıcıya iletilmesi yetki kazandırmaz. Claim'ler örnek, gizli olmayan tanımlayıcılardır; rapor içeriği veya kişisel veri taşıyıcıya konmaz.

~~~csharp
// Host, kendi Security yapılandırmasından
// ISubkeyDeriver<ReportTokenKeyContext> kaydını ayrıca sağlar.
builder.Services.AddWiaojTokens(tokens => tokens
    .AddProfile<ReportDownloadProfile, ReportDownloadClaims>(profile => profile
        .UseVersionedKeys<ReportTokenKeyContext>()
        .WithPurpose("reports.download.v1")
        .WithAudience("reports-api")
        .WithMaximumLifetime(TimeSpan.FromMinutes(5))
        .WithPayloadCodec(ReportDownloadClaimsCodec.Instance)));

internal sealed class ReportDownloadProfile { }
internal sealed class ReportTokenKeyContext { }

internal sealed record ReportDownloadClaims(
    string TenantId, string ReportId, int Revision);
~~~

~~~csharp
// Yetkili link üretim endpoint'inde; route tenant'ı değil,
// oturumdan ve üyelik kaydından çözülmüş tenant kullanılır.
var report = await reports.FindReadyAsync(currentTenant.Id, reportId, ct);
if (report is null || !await access.CanDownloadAsync(user, report, ct))
    return Results.NotFound();

var token = issuer.Issue(
    new ReportDownloadClaims(currentTenant.Id, report.Id, report.Revision),
    TokenLifetime.FromMinutes(2));
var href = linkGenerator.GetPathByName("report-download",
    new { reportId = report.Id, handle = token.Value })
    ?? throw new InvalidOperationException("The report-download route is not mapped.");
return Results.Ok(new { href });
~~~

~~~csharp
// "report-download" adlı, RequireAuthorization() ile eşlenmiş endpoint.
// issuer/verifier constructor veya endpoint parametresinden, tipli DI ile gelir:
// ITokenIssuer<ReportDownloadProfile, ReportDownloadClaims>
// ITokenVerifier<ReportDownloadProfile, ReportDownloadClaims>
var report = await reports.FindReadyAsync(currentTenant.Id, reportId, ct);
if (report is null || !await access.CanDownloadAsync(user, report, ct))
    return Results.NotFound();

var verification = verifier.Validate(handle,
    ReportDownloadScope.For(currentTenant.Id, report.Id, report.Revision));
if (verification.Status == TokenValidationStatus.KeyServiceUnavailable)
    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
if (!verification.IsValid)
    return Results.NotFound();

http.Response.Headers.CacheControl = "private, no-store";
return await reports.OpenDownloadResultAsync(report, ct);
~~~

Örnek girdi: `tenant-demo`, `rpt-42`, sürüm `7`, örnek saat `2030-01-01T12:00:00Z`. İhraç yanıtı yaklaşık `{"href":"/reports/rpt-42/download?handle=ILLUSTRATIVE_NOT_A_TOKEN"}`; bu metin gerçek token veya sabit vektör değildir. Aynı tenant ve yetkiyle, sürüm hâlâ 7 ise saat 12:02'den önce indirme başarılıdır; bu örneğin sıfır saat toleransında 12:02'de geçersizdir. Uygulama link üretimi ve indirme yanıtlarında `no-store` uygular, token'lı URL'leri erişim loglarında redakte eder ve linkten dış referer çıkmasını engelleyen `Referrer-Policy: no-referrer` politikasını ayarlar. Hassas bir ortamda token'ı URL'de taşımamak ayrıca değerlendirilir.

<a id="token-url-de-nasil-gorunur"></a>

#### Token URL’de nasıl görünür?

**Sadece gösterim:** aşağıdaki route, metin görünüşü ve header’lar örnek; `DEMO_NOT_VALID` içeren dizi bir anahtarla üretilmedi ve doğrulamadan geçmez. Prefix, ayraç, bölüm sayısı ve gerçek çıktı uzunluğu henüz wire taahhüdü değildir. İstemci yalnız `href` değerini izler; `handle` içinden alan okumaz.

~~~http
POST /reports/rpt-42/download-link HTTP/1.1
Host: reports.example.test

HTTP/1.1 200 OK
Content-Type: application/json
Cache-Control: private, no-store
Referrer-Policy: no-referrer

{"href":"/reports/rpt-42/download?handle=wt1.ZGVtby1ycHQtNDI.DEMO_NOT_VALID"}
~~~

Örnek girdinin kavramsal claim’leri: `tenant-demo`, `rpt-42`, revizyon `7`, amaç `reports.download.v1`, audience `reports-api`, süre iki dakika. Bu liste örnek dizinin çözümlenmiş hali değildir. İmzalı/MAC’li gerçek profilde içerik gizli sayılmaz.

Kullanıcının gördüğü şey **“Raporu indir”** düğmesidir; oturumuyla bağlantıyı açtığında tarayıcı aşağıdaki isteği yapar. Başarı yanıtı, yalnız **gerçekten ihraç edilmiş geçerli bir handle** ile beklenen şekli gösterir; üstteki örnek diziyle değil.

~~~http
GET /reports/rpt-42/download?handle=<sunucunun-gercekte-verdigi-handle> HTTP/1.1
Host: reports.example.test

HTTP/1.1 200 OK
Content-Type: application/pdf
Content-Disposition: attachment; filename="report-42.pdf"
Cache-Control: private, no-store
Referrer-Policy: no-referrer
~~~

Süresi dolmuş, yanlış tenant’a ait veya örnekteki gibi geçersiz bir değerde kullanıcı dosya yerine 404 görür; oturum açık değilse normal giriş akışı, anahtar servisi çalışmıyorsa 503 devreye girer. V1 yalnız bu oturumlu indirme akışıdır.

| Deneme | Uygulamada gözlemlenebilir sonuç |
| --- | --- |
| Doğru profil, tenant, kaynak ve oturum | 200 ve istenen rapor sürümü; hâlen yetkili kullanıcının yeniden indirmesi TTL içinde serbest. |
| Süresi dolmuş veya bozuk taşıyıcı; yanlış tenant, rapor/sürüm veya profil; üyelik geri alınmış | Yetkili oturum için aynı dış 404, dosya akışı başlamaz. Oturum yoksa normal authentication challenge, token bir login yöntemi değildir. |
| Anahtar servisi hazır değil | Geçici 503 ve operatör sinyali; token veya ham claim loglanmaz, unsigned fallback yok. |
| Tek kullanım istendi | MAC profili bu garantiyi vermez; aşağıdaki referans tasarımı gerekir. |

#### B. Sonraki aday: doğrulamalı şifreli iş devam ettirme

Gizli bir işlem adımını taşımak gerçekten zorunlu ve sunucu referansı yeterli değilse, aynı `ITokenIssuer` / `ITokenVerifier` şekli farklı bir tipli profile bağlanabilir. **Öneri, v1 kaydı değildir**:

~~~csharp
tokens.AddProfile<JobResumeProfile, JobResumeClaims>(profile => profile
    .UseAuthenticatedEncryption<JobResumeKeyContext>()
    .WithPurpose("jobs.resume.v1")
    .WithAudience("jobs-api")
    .WithMaximumLifetime(TimeSpan.FromMinutes(3))
    .WithPayloadCodec(JobResumeClaimsCodec.Instance));

var token = resumeIssuer.Issue(
    new JobResumeClaims("tenant-demo", "job-12", "review"),
    TokenLifetime.FromMinutes(1));
var verified = resumeVerifier.Validate(token.Value,
    JobResumeScope.For(currentTenant.Id, jobId));
~~~

Dış taşıyıcı örneği `ILLUSTRATIVE_ENCRYPTED_HANDLE`; aynı girişin aynı metni üreteceği, boyutu veya prefix'i garanti edilmez. `review` yalnız örnek bir claim'dir. Kontrol geçse de host güncel iş durumunu, kullanıcı rolünü ve geçişin yetkili olduğunu doğrulamadan işi ilerletmez; süresi geçmiş veya başka tenant'a ait taşıyıcı işi değiştirmez. Şifreleme URL sızıntısını ya da replay'i çözmez. V1'de AEAD profili, nonce/format API'si veya genel kripto seçicisi yok.

#### C. Tek kullanım gerekiyorsa: sunucu referansı, iki ayrı işlem

Örneğin bir davetin **bir kez** kabul edilmesi gerekiyorsa sunucu yüksek entropili rastgele bir referans üretir, amaç/tenant/son tarih ve tüketim durumunu kendi deposunda tutar. GET kullanıcıya onay gösterir ve tüketmez; yetkili POST iş kaydını koşullu olarak tüketir. Bu **uygulama seviyesi öneri**; yeni Tokens store arayüzü veya Redis bağımlılığı kararı değildir:

~~~csharp
// İhraç: token içeriği yerine sunucu kaydına işaret eden bir değer.
var handle = await inviteGrants.IssueAsync(
    new InviteGrant("tenant-demo", "invite-8", lifetime), ct);

// Tüketim: host authorization sonrası POST; kayıt tüketimi ve
// davet etkisi aynı transaction'da, gerekirse outbox ile işlenir.
var outcome = await inviteGrants.ConsumeAndAcceptAsync(
    handle, currentTenant.Id, currentUser.Id, ct);
return outcome == InviteOutcome.Accepted ? Results.NoContent() : Results.NotFound();
~~~

`ILLUSTRATIVE_REFERENCE` istemci için opaktır. Uygun ilk POST 204; aynı handle ile eşzamanlı ikinci POST yeni bir kabul etkisi üretmez. Süresi bitmiş, iptal edilmiş, yanlış tenant veya daha önce tüketilmiş kayıt dışarıya aynı reddi verir; store arızası geçersiz kayıt diye yutulmaz. Bu garanti ancak gerçek depoda iki ayrı süreç ve transaction testi ile kanıtlanır.

#### Birlikte kullanım, ama yerlerine geçmez

- **Security:** host mevcut `ISubkeyDeriver<ReportTokenKeyContext>` kaydını bir adapter ile sağlar; yeni sürüm üretir, tutulan eski sürüm doğrular. Ham master key host ayarına veya DTO'ya girmez. Rapor MAC amaç etiketi ile iş AEAD ve cursor amaçları ayrıdır.
- **Pagination:** kullanıcı raporlar listesinin mevcut `next` cursor'ını normal şekilde izler; listedeki rapor için indirme linkini ayrı yetkili endpoint'ten alır. Signed cursor yalnız sayfalama kontratıdır, indirme yetkisi değildir. Cursor'un mevcut wire/ETag kararlılığı ve yeni token'ın TTL'i birbirinden bağımsızdır.
- **Webhooks:** `ReportReady` ile rapor ID’si taşınabilir; alıcı kendi yetkisiyle link ister. Mevcut teslimat imzası, retry ve idempotency devam eder. Özellikle teslimat gecikebiliyorken iki dakikalık download handle'ını webhook payload'ına koymak ilk tasarım değildir.

**V1 kararı:** Önce tek uygulamada **oturumlu rapor indirme + tek MAC profili** ile kullanım ve operasyon maliyetini ölç. Stateless link bu akışa anlamlı katkı vermiyorsa sunucu referansını host içinde tut ve genel paket çıkarma. Şifreli profil, tek kullanımlı store, anonim paylaşım/davet, üçüncü taraf doğrulama/OAuth, mevcut cursor veya Webhooks değişikliği ve NuGet yayını v1 dışında; ikinci somut tüketici, genel paketi sabitleme kapısıdır. #252/#260 ayrı kalır ve bu çalışmayla yeniden açılmaz.

### Wire kararı ve uyumluluk

1. Başlangıçta tek sürüm, tek sınırlı profil ailesi, tek denetlenmiş kripto yaklaşımı. Simetrik kapalı güven sınırı için standart HMAC aile seçeneği tartışılabilir; elle kripto, yeni nonce şeması, runtime algoritma seçimi ve esnek “alg” alanı yok. Birden çok ihraç eden/doğrulayıcı güven ilişkisi istenirse tasarım tekrar gözden geçirilir.
2. Base64url gibi standart taşıma kodu değerlendirilebilir ([RFC 4648](https://www.rfc-editor.org/rfc/rfc4648)); kesin metin ve ikili düzen, kabul red şartları ve boyut bütçesi ayrı ADR ve golden vektör ile kilitlenmeden public format taahhüdü verilmez. Metin bütçesi URL/proxy/header gerçek sınırları ve üstteki iş akışlarına göre ölçülür; taşıyıcıyı büyüterek sınır atlatılmaz.
3. Sürüm/profil/anahtar kimliği, süre, audience, varsa tenant/kaynak bağlamı gibi doğrulamayı etkileyen alanlar doğrulanan bütünün parçasıdır. Opaque metadata sır değildir. Derleme profili, sürüm ve doğrulayıcı beklentisi örtüşmezse reddet. Parser önce boyut/sürüm ve çerçeve sınırını uygular; claim’leri doğrulamadan kullanmaz; bilinmeyen sürüm veya anahtarda başka formata düşmez.
4. Birden çok key id’den yalnız belirtilen ve policy’de tanınan anahtar denenir; her başarısız doğrulamada tüm emekli anahtarları denemek yok. Bilinmeyen değerle uzaktan sınırsız KMS/DB refresh tetiklenmez. Yeni profil başlangıçta eski sistemlerle otomatik uyumlu olmaz. Migrasyon gerekiyorsa açık route/profil ayrımı (veya ayırt edilebilir üst format), önce iki sürümü tanıyan okuyucular, sonra tek yeni yazıcı, son olarak ölçülen TTL + skew sonunda eski okuyucuyu kaldırma. Hatalı yeni formatı eski parser ile “kurtarmak” yasak.

## 4. Anahtar, süre ve operatör davranışı

- **Ayrıştırma:** ortam, uygulama/issuer, amaç, profil ve kriptografik kullanım için ayrılmış anahtar bağlamı. Token MAC anahtarı, e-posta daveti, Pagination, Webhooks, Identifiers ve veri AEAD anahtarlarıyla aynısı değildir. Kök aynı yönetim sisteminde olabilir; sabit, değişmez domain label’ları ve testlenen alt anahtar ayrımı zorunlu. Token amaç etiketi kullanıcı girdisi değildir.
- **Süre:** UTC ve injectable TimeProvider. Oluşturma ve son kullanma tek doğrulanan zaman sözleşmesinde. Max TTL profil tarafından gerçekten uygulanır; verifier en uzun izinli süreyi denetler. Sınır eşitliği ve sınırlı saat farkı toleransı belgelenir. Monotonik zaman sadece yerel cache/elapsed ölçümü için; farklı makinelerdeki UTC süresini monotonik sayaçtan çıkarma.
- **Rotasyon:** önce doğrulayıcıların yeni anahtarı güvenli şekilde yüklediğini kanıtla; sonra issuer yeni sürüme geçer, eski sürüm yalnız verify. Varsayılan normal overlap eski beklenen en son issuance + max TTL + skew ve varsa cache propagation bütçesine göre hesaplanır; anahtar sızıntısında normal grace beklenmez. A/B rotasyon, rolling deployment ve anahtar deposu kesintisinde fail-closed kanıtlanır.
- **Replay / revoke:** stateless kısa TTL tekrarı fiziksel olarak durdurmaz. Bütün kopyaları anında geçersizleştirmek için sunucuda durum veya anahtar/profil iptali gerekir. Tek-kullanım sahibinin transaction’ında atomik tüketim ve idempotency; iki süreçten eşzamanlı istek test edilmezse garanti sözü verilmez. Revocation store kesintisinde yüksek riskli akış fail-closed; default devre açık kalma yok. Bu ihtiyaç için ilk seçim rastgele referans + store, her token’a Redis eklemek değil.
- **Log / hata:** token ve doğrulanmamış/başarısız girdinin payload’ı URL/log/trace/tag örneklerine alınmaz. Hata dışarıya endpoint sahibinin tek güvenli sözleşmesiyle döner; operatör sayaçları sınırlı reason enum, profil etiketi ve başarı/başarısızlık sınıfı ile, hassas veya saldırgan kontrollü yüksek cardinality taşımadan. Header/response cache ve Referer etkileri, token taşıyan link için TTL kadar kritik. Doğrulayıcı “girdi geçersiz” ile “key store hazır değil”i içte ayırır; aksi halde 404/401 kisvesi altında operasyonel kesinti görünmez. Ölçüm ve alarm test edilir.

## 5. Hangi paket kimin neyi tüketir?

| Mevcut bileşen | Hâlihazırda ne yapıyor? | Tokens ile doğru yön |
| --- | --- | --- |
| [Security](../src/Extensions/Security/README.md) ve [#265](https://github.com/wiaoj/libraries/issues/265) | Domain-typed, AES-GCM envelope, KMS/master key/rotation; sürümlü alt anahtar seam’i. | Tokens/host ihtiyaç halinde bu seam’i tüketir. Security, Tokens/HTTP kurallarını tüketmez; mevcut stored ciphertext değişmez. |
| [Primitives cryptography](../src/Extensions/Primitives/Wiaoj.Primitives/Cryptography) | Shared değer tipleri, hashing ve mevcut algoritma işlemleri. | Var olan saf taşıma kodu/secret buffer gerçekten uygunsa Tokens kullanır; ters referans yok. Kripto split’inde API sahipliği #265’te. |
| [Pagination.Signing](../src/Pagination/Wiaoj.Pagination.Signing/README.md) ve Querying EF | Bugünkü auth-only Querying v1 cursor; query ve sort binding endpoint/EF’ye ait. Deterministik ve kendi sabit wire’ı; built-in expiry yok. | İlk kullanıcı/migrasyon değil. Kendi formatı ve DI kodu kalır; format ve sorgu geçiş semantiği kanıtı olmadan backend’i değiştirmeyiz. Yeni iş token’ı asla mevcut cursor diye okunmaz. |
| [Identifiers.Security](../src/Identifiers/Wiaoj.Identifiers.Security) | Kimlik codec’i, Security Abstractions bağımlılığı; kimliğin temsili. | Kimlik tek başına yetki/expiry değildir. Identifier gerekirse doğrulanmış bir claim olabilir; her identifier token yapılmaz ve key usage ayrıdır. |
| [Wiaoj.Http](../src/Http/README.md) | Header, query, link ve cache semantiği. | Uygulama safe HTTP URI/link hazırlarken Http kullanabilir; Http token üretmez, decrypt etmez, DI ile bağlı olmaz. Cache-control/ETag token yerine geçmez. |
| [RateLimiting.AspNetCore](../src/RateLimiting/Wiaoj.RateLimiting.AspNetCore/README.md) | Politika seçer, kimlik/istemci IP’siyle bölümleme ve quota, Retry-After ve 429. | Tokens allow/deny veya masraf kararı vermez. Uygulama doğrulanmış stabil subject’ı principal/selector’a map edebilir; taşıyıcı token metni partition key değildir, rotasyonda kotalar sıfırlanmaz. Bilinmeyen kullanıcı için ayrı kaynak sınırı; arbitrary header değeri doğrulanmış kimlik sayılamaz. |
| [WellKnown.JwtBearer](../src/WellKnown/Wiaoj.WellKnown.JwtBearer) | OAuth resource metadata ve ASP.NET JwtBearer. | Değişmez; Tokens özel formatı Authorization: Bearer ile kendiliğinden etkin olmaz, JWT/JWS/JWE/JWK uyumluluğu iddia edilmez. |
| Webhooks | HTTP mesajı imzalar; iş ID’si, idempotency ve delivery store ayrı. | Gönderim imzası işlem handle’ı değildir. Geçici yönetim linki gerçek ihtiyaçsa host üretir; mevcut webhook imzası veya Idempotency store değiştirilmez. |
| Rapor/dosya, davet, job resume host’ları | İş nesnesi, authorization, audit ve revocation’a sahip. | Gerçek aday üretici ve tüketici bunlar. Tenant/iş durumu host’ta; token kitaplığı DB’yi bilmez. Davet tek kullanımlıysa önce sunucu referansı. |
| Serialization, DDD/Outbox, Resilience, Polling/Tyto | Format motoru, event/outbox, dayanıklılık, job zamanlama. | İş token’ı üretmeye veya taşımaya zorlanmaz. Gereksinimi olmayan paketlerin transitif bağımlılığı artırılmaz. |

## 6. #252: kapatılan HTTP seçeneği (bağlam)

[Mevcut middleware](https://github.com/wiaoj/libraries/blob/cf00d5d303609c0c1f8b201e024af723d21e74a4/src/RateLimiting/Wiaoj.RateLimiting.AspNetCore/Middleware/RateLimitingMiddleware.cs) önce endpoint-wide devre dışı durumunu, sonra cost’u çözüyor; dinamik/default değer en az 1. Konu gelecekte bağımsız biçimde tekrar açılırsa tercihim **isteğin değerlendirileceği açık bir predicate/metot seçimi**, cost=0’ın anlamını genişletmek değil. Öneri endpoint opt-in; global sürüm ancak bir hizmette gerçekten tüm rotalara aynı politikanın uygulanacağı kanıtlanırsa açık opt-in ve belgelenmiş override ile. Global kural açıksa route’un tekrar korumaya alınabilmesi ya da sabit öncelik tasarlanmalı; sessiz muafiyet yok. Mevcut endpoint-wide Disable davranışı korunur; exemption seçildiğinde cost resolver, key selector ve limiter/counter çağrılmadan pipeline’a geçilir. Var olan harici IP/auth kontrolü veya servis çapında DoS koruması devre dışı kalmaz.

~~~csharp
// Önerilen ASP.NET adapter API'si; mevcut AddWiaojRateLimiting kaydı aynen kullanılır.
app.MapMethods("/catalog", [HttpMethods.Get, HttpMethods.Head, HttpMethods.Query], HandleCatalog)
    .WithRateLimitEvaluation(static request => HttpMethods.IsQuery(request.Method));
~~~

[Böyle bir QUERY rota yöntemi](https://www.rfc-editor.org/rfc/rfc10008.html) state değiştiren bir işlem diye varsayılmaz; kotanın gerekçesi body parse/projection maliyeti. GET/HEAD genel olarak pahalı olabilir, o yüzden tüm servisler adına muaf değil. Örnek cache avantajı bir ürün kararıdır. 429 hâlâ Retry-After + mevcut problem formatı; muaf istek bu middleware’den RateLimit başlığı almaz. Test: aynı gerçek route GET/HEAD M kez, sonra tam Q başarılı QUERY, Q+1 429, diğer policy değişmemiş, counter ve resolver spy hiçbir muaf çağrıyı görmemiş; no-predicate response/header byte davranışı korunmuş. Bu geçtiğinde Almanac eski endpoint filter’ı karşılıklı test sonrası kaldırabilir; iki limiter ile aynı istek iki kez sayılmaz. PR, project reference/serializer/token şeması veya repo-genel headers overhaul içermez.

## 7. #260: kapatılan Querying seçeneği (bağlam)

[Issue #260](https://github.com/wiaoj/libraries/issues/260) Boolean SearchIn ile “hangi eşleşme daha iyi?” sorusunu ayırır. Bugünkü davranış “q sadece filtreler; sıra sıralama parametresi/ürün politikasındadır”. Çalışma tekrar açılırsa ilk, en küçük seçenek bunu README’de netleştirmek. Almanac’ta Exact > Prefix > WordStart > Contains ve kısa identity aramasını DB/ürün sözleşmesinde bırak; ikinci tüketici geldiyse yalnızca değişmeyen ladder’ı, normalize edilmiş anahtarları alan yüzey olarak çek. Türkçe İ/ı, Unicode/diacritics ve kısa sorgu policy’si v1’de katı global default olmasın. Veritabanında provider/collation farkı ölçülmeden LINQ SQL çevirisi vaat edilmesin.

~~~csharp
// İkinci tüketici doğrulanırsa düşünülen (bugün olmayan) küçük in-memory yüzey:
MatchRank rank = search.MatchRank(normalizedDisplayName, normalizedCode);
~~~

Testler: rank opt-in değilken SearchIn ve filter/cursor çıktısı aynı; eşit rank için stabil tie-breaker; sıralama SQL’e taşınırsa gerçek SQLite ve PostgreSQL + locale/collation doğrulaması ayrı. Kelime parse/arama ile güvenlik token’ı kavramlarını ortak isim dışında birleştirmeyelim; JwtBearer, kriptografi ve rate-limit paketi bu özelliğin bağımlılığı olamaz.

## 8. Tehdit modeli ve kabul matrisi

| Sınır / senaryo | Kabul kanıtı |
| --- | --- |
| Yanlış context/issuer/audience/tenant, farklı amaç/route, dış URL kopyası | Authenticated alan veya uygulama binding mismatch her zaman reddedilir. Farklı profil kabulü yok. Gerçek iki route ve iki tenant testleri. |
| Yanlış anahtar, format bit değişimi, string boyut/encoding, bilinmeyen versiyon | Doğru biçimde genel red, kısıtlı tahsis, lookup sayısı bounded, format downgrade yok. Yalnız sentetik test vektörleri ve savunma odaklı fuzz; gerçek sır yok. |
| Oversized request ve bagajlı URL | Parser boundary limitleri + gerçek Kestrel/proxy konfigürasyonu; HTTP host ingress limitini bağımsız uygular. Bütçe aşımında claim deserialize/DB yok. |
| Replay, byte-exact duplicated requests, token log’a/yere sızmış | Stateless expiry/replay politikasının sınırı demonstrably açık; stateful profilde iki süreçten tek başarılı consume, timeout/retry idempotency ve audit. |
| Saat farkı ve rotation | Fake time ile expiry eksi/sıfır/artı ve future issuance; iki issuer/verifier deployment sıralaması; emekli anahtarın overlap bitiminde gerçek reddi. |
| Anahtar deposu eksik/sorunlu, yarım konfigürasyon | Doğru uygulama readiness/startup red; geçersiz token ile operational failure içte ayrışır; refresh bounded/yük testi. |
| Bağımlılıklar | Paket-only restore; core bağımsız; örnek DI başlatır; tipli issuer/verifier; varsa NativeAOT yayın + çalıştırma gerçek uygulama ve platformda. |
| Wire uyumu | Public v1 öncesi sabit sentetik golden vector, iki bağımsız host ile üretim/doğrulama; format kilitlenirse yeni sürüm golden fixture’ı ve explicit geçiş. Boyut ve log davranışını golden testler de görür. |
| Performance iddiası | Boyut ve fail/valid/rotate ölçümleri gerçek sıcak/soğuk yollar ayrık; ayrı benchmark ve basınç testi. Sayı yoksa zero-allocation veya “daha hızlı” iddiası yok. |

## 9. Post-kuantum: uygulanabilirlik ve sıra

- Simetrik MAC/AEAD ile asimetrik imza/anahtar anlaşmasını ayrı risk modeliyle ele al. Kapalı kısa-ömürlü simetrik token için hemen PQ KEM veya PQ imza eklemek anlamlı değildir. Anahtar ömrü, tehdit modeline uygun güvenlik marjı ve uzun ömürlü gizlilik ayrı değerlendirilir; temel şifreleme algoritmasını değiştirerek bearer sızıntısı, replay veya leaked key sorunu çözülmez. “PQ-safe” ürün etiketi veya FIPS modül sertifikası taahhüdü yok.
- Asimetrik üretici/doğrulayıcı profili gerçekten gerekirse, **ML-DSA (imza) [FIPS 204](https://csrc.nist.gov/pubs/fips/204/final)** ve **SLH-DSA (imza) [FIPS 205](https://csrc.nist.gov/pubs/fips/205/final)** ayrı adaylar. **ML-KEM [FIPS 203](https://csrc.nist.gov/pubs/fips/203/final)** paylaşılan sır kurar; imzalama/claim doğrulama algoritması değildir. KEM ancak tanımlı anahtar taşıma/gizlilik protokolünde, ayrı review ile; standart protokol olmadan hibrit concat veya kendi KEM+AEAD biçimimizi yazmayalım.
- [.NET platform kriptografi tablosu](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography) ML-KEM/ML-DSA erişiminin işletim sistemi ve OpenSSL sürümü gibi platform koşullarına bağlı olduğunu gösterir; net11.0 target tek başına destek değildir. Target OS/.NET/OpenSSL provider, runtime support probe, gerçek iki-host interop, anahtar yükleme/formatı, paket grafiği ve ölçülen token boyutu incelenmeden varsayılan değildir. Sahip olunmayan platformda fail-closed/başlangıç red; mevcut imzalı formatla sessiz downgrade yok.
- Yol: önce algoritmadan bağımsız policy/anahtar sınırı ve tek denetlenmiş v1; sonra ayrı asimetrik ihtiyaç/format; ancak üçüncü aşamada PQ pilotu. Kamuya açık internetle birlikte çalışabilirlik gerekiyorsa mevcut güncel standart profil ve güvenilen kütüphane seçilir. Özel Wiaoj token’ı, post-kuantum JOSE/OAuth standardı yerine konmaz.

## 10. Uygulama sırası ve durma koşulları

1. **Kapsamı sabitle.** #252 ve #260 planlanmadı olarak kapatıldı. İkisi de bu uygulama sırasının parçası veya Tokens bağımlılığı değil.
2. **Tokens ADR kapısı.** İki gerçek akış, gizlilik ve revocation gereksinimleri, issuer/verifier güven tablosu, host key store, max TTL ve gerçek boyut bütçesini adlandır. Hesap verilebilir DB referansı tek akışı daha iyi karşılıyorsa, yeni genel paket çıkarmadan onu seç.
3. **İlk dikey dilim.** Bir v1 profil, açık builder, source-owned key, gerçek test host'u ve bitmiş negatif test matrisi; wire ve minimal paket grafiği gözden geçirilir. İkinci mevcut consumer eklendiği koşulda ortak soyutlamanın maliyetini ve paket isimlerini doğrula.
4. **Göç ve opsiyonlar.** Approval olmadan Pagination, Webhooks, Identifiers, WellKnown ve önceden yayımlanmış paketleri değiştirme. Yeni çözüm gerçek ikinci ihtiyaçtan sonra sürüm/pack/upgrade, varsa opsiyonel Security/adaptor dilimini ölçerek alır. Anahtar migrasyonu geçişte çift okuyucu/tek yazıcı ve kayıt metrikleri ister.
5. **Yayın kapısı.** bağımsız güvenlik ve API review, paket-only ve iki platform testleri, test edilen platformların açık raporu, KMS/rotation/revoke işletim runbook’u ve kullanıcının ayrı onayı. Bu plan yayın veya merge yetkisi vermez.
