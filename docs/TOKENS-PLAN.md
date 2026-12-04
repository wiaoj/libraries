# Wiaoj Tokens: karar, paket sınırı ve uygulama planı

**Durum:** İnceleme taslağı. Bu PR ürün kodu, NuGet yayını, kayıt şeması veya mevcut wire formatı değiştirmez. Kaynak anlık görüntüsü: [libraries/cf00d5d](https://github.com/wiaoj/libraries/tree/cf00d5d303609c0c1f8b201e024af723d21e74a4).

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

Bu örnek indirme izni olarak bearer değerini kabul eden bir **iş profiline** aittir; başka rotalar kullanıcı oturumunu, tenant üyeliğini ve güncel kaynak durumunu ayrıca denetler. Profilden önceden beklenen tenant/audience/amaç, doğrulanmamış payload’dan türetilmez. Codec yalnız izinli şemayı okur; genel amaçlı JSON deserialize, runtime Type bilgisi veya polymorphic model seçimi v1 kapsamında değildir. Ayrı profile ekleme kullanıcı politikasıdır, Cryptography algoritma menüsü değildir.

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
