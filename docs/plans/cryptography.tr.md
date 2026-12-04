# Wiaoj.Cryptography: paket sınırı, geçiş ve kabul planı

Durum: Tasarım önerisi, uygulama veya yayın kararı değil. [#265](https://github.com/wiaoj/libraries/issues/265). Kod envanteri: [main/cf00d5d3](https://github.com/wiaoj/libraries/tree/cf00d5d303609c0c1f8b201e024af723d21e74a4). Kamu belgelerinde platform desteği ayrıca belirtilmiştir; bunlar kendi CI doğrulamamız değildir.

Anahtarsız özetler, hızlı checksum'lar ve mevcut Primitives/HTTP kullanımları için ayrı [Hashing planına](hashing.tr.md) bakın. MAC, KDF, AEAD ve imza sınırları bu dokümanda kalır.

## 1. Önerilen karar

**İlk değişiklik ayrıştırma ve uyumluluk; yeni algoritma değil.** Değerleri ve mevcut küçük BCL hash girişlerini Primitives'te bırak, anahtarla işlem yapan mevcut sınıfları yeni Wiaoj.Cryptography'ye taşı. Wiaoj.Security aynı amaç, sürüm ve anahtar deposu davranışıyla yeni paketi kullanır. HMAC sonucun sabit boyutlu bir değer olması onu anahtarsız özet yapmaz; dokümantasyonda bu ayrım net olacak. Yeni tüketiciler sırf SHA-256 veya HMAC hesaplamak için ikinci paket kurmamalı.

Klasör önerisi: src/Extensions/Cryptography/Wiaoj.Cryptography ve aynı ailede README; tests/Cryptography/Wiaoj.Cryptography.Tests.Unit ve gerekirse ayrı Integration testleri; benchmark ancak ölçülecek hipotez varsa. NuGet ve assembly adı Wiaoj.Cryptography. Sodium doğrudan temel pakete bağlanmaz. Ayrı paket, adapter ve yeni public namespace kararları her fazın kabul sonuçlarına bağlı; boş Abstractions/DependencyInjection paketi üretmeyelim.

## 2. Kodda doğruladığımız durum

| Parça | Bugün ne var? | İlk geçişte ne olur? |
|---|---|---|
| Primitives | [Sabit boyutlu SHA-256/512, MD5 ve HMAC türleri](../../src/Extensions/Primitives/README.md), Secret, Ciphertext, PEM değerleri; [csproj](../../src/Extensions/Primitives/Wiaoj.Primitives/Wiaoj.Primitives.csproj) yalnız Preconditions proje referansı gösteriyor; AOT/trim işaretleri var. | Değer türleri, ikili/JSON metin biçimleri ve mevcut BCL hash çağrıları kalır. Primitives için yeni bağımlılık veya libsodium varmış gibi iddia yok. |
| Primitives kripto anahtarları | [AesGcmKey](../../src/Extensions/Primitives/Wiaoj.Primitives/Cryptography/Symmetric/AesGcmKey.cs) BCL AesGcm, [Ed25519KeyPair](../../src/Extensions/Primitives/Wiaoj.Primitives/Cryptography/Asymmetric/Ed25519/Ed25519KeyPair.cs) seed/PEM ve public-key türetme delegesi; RSA/ECDSA, JWK/JWKS, key import/export için PemCodec. Ed25519 anahtar taşıyıcısı tek başına bir imzalama motoru ispatı değil. | Anahtarla işlem, key import/export ve bu tiplere bağlı codec yeni assembly'de. PEM etiketi ve PEM metni değer olarak kalır. JSON converter ve metadata bağı gerçek derlemeyle çıkarılacak. |
| Wiaoj.Security | [Aile README](../../src/Extensions/Security/README.md): SecretProtector, KeyRing, MasterKey, provider'lar, sürüm ve rotasyon; EF Core persist, DI, health ve telemetri. Security.Abstractions zaten Primitives'e referans veriyor. [MasterKey](../../src/Extensions/Security/Wiaoj.Security/MasterKey.cs) nonce[12] + tag[16] + ciphertext düzeni ve Base64Url saklıyor. | Yalnız somut motoru taşıyan referanslar değişir. Key ring, subkey amaçları, kayıt/migration ve IL gereklilikleri kalır. Abstractions'ı otomatik olarak yeni motora bağlama. |
| Webhooks | [Asymmetric adapter](../../src/Webhooks/Wiaoj.Webhooks.Signing.Asymmetric/README.md) RSA (RS/PS), ECDSA ailesi ve Standard Webhooks Ed25519 kapsamını belgeliyor; [StandardWebhooksSignature](../../src/Webhooks/Wiaoj.Webhooks/StandardWebhooks/StandardWebhooksSignature.cs) için asıl sınır protokolün imzaladığı tam baytlar ve başlıklardır. | Kripto operasyonu uygun sağlayıcıya devredilebilir; özel signature header, key resolvers, gövde, id/zaman ve retry/replay davranışı paketinde kalır. Ed25519 provider ve RID desteği çağrı ağacı doğrulanmadan garanti edilmez. |
| Pagination | [KeysetCursorSigning](../../src/Pagination/Wiaoj.Pagination.Signing/README.md) amaç ayrımı, aktif/önceki anahtarlar ve Security subkey kullanımı; mevcut Querying v1 wire'ı. | Basit BCL HMAC API yeterliyse yeni paket referansı yok. Cursor bağlama ve geri alma uygulama sorumluluğu. İmza geçersizse imzasız yola düşme yok. |
| Identifiers / Serialization | [Identifiers.Security](../../src/Identifiers/Wiaoj.Identifiers.Security/README.md) key-ring ve rotation; [Serialization.Security](../../src/Serialization/Features/Wiaoj.Serialization.Security/README.md) enjekte edilen protector ve wire sınırları. | Deterministik ID codec'i genel AEAD ile değiştirme. Serializer protector üzerinden devam eder; JSON/binary v1/v2 ve veri sahipliği değişmez. |
| BloomFilter, ETag, sayaçlar | Primitives içinde ayrı Hashing/Internal XXH çekirdekleri, BloomFilter snapshot ve Pagination ETag kullanım örnekleri mevcut. | Hesap ve byte uyumu korunur. Hızlı hash kripto olarak yeniden adlandırılmaz; yalnız bu kullanıcılar yeni paketi almaz. |
| WellKnown / Tokens | WellKnown metadata JWKS URI taşıyabilir. URI ve uzaktan anahtar güveni, bir JWK yapısını parse etmekten farklıdır. | WellKnown discovery ve egress paketinde; Tokens ayrı plan. DNS/HTTP/DI/claims bağımlılığı kripto çekirdeğinde yok. |

[global.json](../../global.json) SDK 11.0.100, latestPatch, preview kapalı; [Directory.Build.props](../../Directory.Build.props) varsayılan net11.0. Paket TFM'i, işletim sistemi ve native provider yeteneği ayrı ayrı doğrulanmalı. Primitives'te native NuGet bağımlılığı görünmemesi BCL'in kendi işletim sistemi uygulamalarını kullanmadığı anlamına gelmez.

## 3. Aynı isimle anılmaması gereken sekiz iş

| İş | Kullanıcıya verdiğimiz garanti | Yer |
|---|---|---|
| Deterministik kripto özet | Aynı tanımlı giriş baytlarına aynı SHA özeti; anahtar veya kimlik kanıtı yok. | Mevcut değer + Compute BCL; özellikle metin için encoding ve normalization urunsal karar. |
| Non-crypto hash | Hızlı bölümleme, checksum veya lookup; saldırgana karşı sahteciliği engellemez. | Bugünkü Primitives.Hashing. Format başına seed, endian, algoritma ve golden vektör. |
| MAC | Paylaşılan anahtarın sahibinden gelen, kapsamı tanımlı mesajı doğrular; her doğrulayıcı üretebilir. Gizlilik ve replay önleme yok. | HMAC değerleri kalır; doğrulama eşit uzunlukta fixed-time; protokol kapsamı tüketicide. |
| Asimetrik imza | Özel anahtar üretir, public key doğrular; güvenilen anahtarın kaynağı ayrıca seçilir. | Cryptography motoru; protokol canonicalization, kimin imzasının kabul edileceği ve replay tüketicide. |
| KDF | Yeterli entropili malzemeden amaçla ayrılmış anahtar; parolayı otomatik olarak yüksek entropili yapmaz. | HKDF için mevcut BCL; tekrar eden güvenli profil bulunursa küçük wrapper. İnsan parolası için Argon2id ayrı konu. |
| AEAD | Belirli anahtar ve nonce altında gizlilik ve bütünlük; AAD autentike edilir ama saklanmaz. | Cryptography. Dışarıya plaintext ancak doğrulandıktan sonra. |
| Veri koruma / anahtar ömrü | Depo, sürüm, domain/tenant, rotation, saklama ve kurtarma politikası. | Security. App-cookie için uygun olduğunda ASP.NET Data Protection kalır, bu kütüphane onun alternatifi diye konmaz. |
| Token | Protokol ve politika: issuer, audience, expiry, clock skew, izin verilen suite, anahtar discovery, replay gerektiğinde, kullanım amacı. | Ayrı Tokens tasarımı. Signature valid sonucu token accepted demek değildir. |

Hash tablosu için runtime GetHashCode kalıcı format değildir. SHA-256 hassas veya düşük entropili içeriği anonim yapmaz. MD5 yalnız mevcut birlikte çalışabilirlikte, açık legacy etiketi; yeni bütünlük/kimlik kararı, parola veya dijital imza için değil. Non-crypto hash ile saldırganca değiştirilebilen manifesti veya ACL'i doğrulamayız. ETag cache validator'dır; kriptografik ispat veya erişim yetkisi değil.

## 4. Bağımlılık ve API taslağı

Ok tüketiciden bağımlılığa gider:

    Primitives ──> Preconditions
    Cryptography ──> Primitives
    Cryptography.Sodium (opsiyonel) ──> Cryptography ve seçilen native provider
    Security.Abstractions ──> Primitives (mevcut)
    Security ──> Security.Abstractions + Cryptography (somut motor)
    Security DI / EFCore / Testing ──> uygun mevcut Security katmanı
    Webhooks.Signing.Asymmetric ──> Cryptography, ihtiyaç varsa mevcut Security sözleşmesi
    Tokens ──> protokol için denetlenmiş sağlayıcı; gerekiyorsa dar Cryptography adaptörü
    WellKnown ──> metadata ve güvenli discovery; Cryptography'den geri bağımlılık yok

Bir uygulama doğrudan BCL çağırabiliyorsa yalnız isim değiştiren facade yazmayalım. Aşağıdaki blok .NET BCL kullanımıdır, önerilen paketin mevcut API'si değildir. Runtime kabiliyeti girişte, desteklenmeyen ortamda açık hata; sessiz algoritma değişikliği yok. Nonce yönetimini her çağırana dağıtmak yerine mevcut AesGcmKey paketleme sınırındaki güvenli kullanım korunmalı.

~~~csharp
using System.Security.Cryptography;

// BCL: özet, MAC ve KDF üç ayrı API'dir.
Span<byte> contentDigest = stackalloc byte[32];
SHA256.HashData(payload, contentDigest);

Span<byte> expected = stackalloc byte[32];
HMACSHA256.HashData(macKey, signedProtocolBytes, expected);
bool valid = suppliedTag.Length == expected.Length &&
    CryptographicOperations.FixedTimeEquals(suppliedTag, expected);

Span<byte> derived = stackalloc byte[32];
try {
    HKDF.DeriveKey(HashAlgorithmName.SHA256, strongInputKey, derived, salt,
        "wiaoj:catalog.cursor:v1"u8);
    UseDerivedKey(derived);
}
finally {
    CryptographicOperations.ZeroMemory(derived);
}
~~~

İlk geçiş PR'ı var olan key API’lerini taşır; yeni yüzey oluşturmaz. Somut kullanım kararları ve ileride ölçüm gerekirse genişletilecek tek API çizgisi bölüm 9’da.

## 5. Tehdit modeli ve anahtar yaşam döngüsü

- Karşı taraf paketi, header'ı, nonce'u, MAC'i, AAD'yi, kid'i, XML/JSON/PEM/JWK girdisini ve tekrar sırasını seçebilir. Girdileri sınırla; format/algoritma seçimini doğrulanmamış etikete bırakma. Üst katman byte canonicalization'ını tanımlar; eşdeğer JSON'u yeniden serialize ederek imza doğrulamayız.
- AES-GCM'de aynı anahtarla nonce tekrarının önlenmesi ve anahtar başına operasyon/ömür bütçesi şart. Mevcut nonce ve tag boyları wire sözleşmesi; yeni nonce profili, key rotation veya AAD ilavesi gerekiyorsa yeni açık format/suite, geriye dönük çözme ve yazıma geçiş kontrolü. Büyük dosyaları bu küçük mesaj API'sine zorlamayız; güvenli parçalı protokol ayrı çalışma, ham plaintext akıtma yok.
- Aynı anahtarı ortam, tenant, şifreleme, cursor, webhook ve token amaçları arasında tekrar kullanma. Purpose ve key id şifreli/kimlikli bağlamla eşleştirilmeli; eski wire'a sonradan AAD ekleyerek mevcut veriyi okunamaz kılma. Eski anahtar okuma izni süreli, yazıcı tek aktif anahtar; rotate/rollback sırasında tutarlılık ve yeniden şifrelemeyi dönük test et. Silmeden önce retention ve restore doğrula.
- PEM etiketi, public/private ayrımı, PKCS#8/SPKI ve önceki PKCS#1 kullanımları; gereksiz kopya yapma. Parola/private key/JWK gövdesi, hata veya logda, telemetry tag'inde, fixture'da ve DebuggerDisplay'de yok. Secret yerel sahipliği zeroize edebilir fakat swap/core dump, çağıranın string'i, BCL/provider kopyası veya process compromise karşısında garanti vermez. Concurrent expose/dispose sahipliği doğrulanmadan thread-safe demeyelim.
- JWK/JWKS JSON parser ağ isteği yapmaz, deterministic sıra gerekmediği sürece semantik eşitliği ayırır. Duplicate veya boş kid, tip/eğri/usage/alg uyumsuzluğu, yanlış düzeyde private parametre, fazla anahtar/girdi boyu ve uzun yapılar için negatif test. Callback Key Vault'tan ham anahtarı okuyor diye non-exportable uzak imza kanıtlanmaz.
- İstemciye tek doğrulama hatası, operatöre gizli olmayan sınıflandırma. Depo kesintisinde fail-open, boş key, legacy/plaintext kabulü veya geri dönüş yok. AEAD/auth geçse dahi replay, tenant authorization, clock ve idempotency üst katmandadır.

## 6. Algoritma/yürütücü seçimi

| Öğe | Bugün/karar | Açılma koşulu |
|---|---|---|
| SHA-2, HMAC, AES-GCM, ECDSA, RSA | Denetlenmiş platform/BCL önce. Taşıma aşamasında yeni suite, key format veya varsayılan değişmez. | Windows/Linux net11 ve kullanılan platformda operasyon kanıtı. RSA padding/size ve ECDSA curve + signature encoding protokolce sabit. |
| HKDF | [RFC 5869](https://www.rfc-editor.org/rfc/rfc5869) BCL'i kullan. Mevcut subkey derivation output'u değiştirme. | İkinci gerçek kullanıcı aynı domain separation profilini isterse ortak helper. |
| ChaCha20-Poly1305 | [BCL](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.chacha20poly1305) tabanlı ancak yeni ihtiyaca kadar yok. XChaCha aynı şey veya sadece nonce parametresi değil. | Wire gereksinimi, destek, KAT, boy/bütçe ve explicit opt-in. |
| Ed25519 ve opsiyonel Sodium | [RFC 8032](https://www.rfc-editor.org/rfc/rfc8032); mevcut API ve kendi provider'ı gerçekten envanterlenir. [libsodium XChaCha API](https://doc.libsodium.org/secret-key_cryptography/aead/chacha20-poly1305/xchacha20-poly1305_construction) ayrı provider seçeneği, varsayılan referans değil. | Gerekiyorsa Wiaoj.Cryptography.Sodium: seçili RID + libc/mimari, signed/reproducible native artifact, SBOM/lisans, pinned sürüm/yama sahibi, Dll resolver ve Native AOT test. Unsupported RID için açık hata, gizli BCL alternatifi yok. |
| Argon2id | Parola-verification modülü; [RFC 9106](https://www.rfc-editor.org/rfc/rfc9106) veya denetlenmiş provider, elle implementasyon yok. Salt, version, çalışma parametreleri ve doğrulama bütçesi ürüne göre, secret yönetimi ayrı. | Gerçek parola tüketicisi, bounded PHC parser ve eşzamanlı bellek bütçesi, kayıt/verify/rehash + capped input ve eski kayıt kanıtı. Genel HKDF ile bir API yapma. |
| BLAKE2b | [RFC 7693](https://www.rfc-editor.org/rfc/rfc7693) uyumluluk isteyen bir protokol bulunana kadar ekleme. | Gerekli varyant ve output/key parametreleri, denetlenmiş provider, vektör. |
| PQC | [NIST FIPS 203](https://csrc.nist.gov/pubs/fips/203/final) ML-KEM ortak anahtar kurar, veri şifreleme API'si değil; [FIPS 204](https://csrc.nist.gov/pubs/fips/204/final) ML-DSA ve [FIPS 205](https://csrc.nist.gov/pubs/fips/205/final) SLH-DSA imzadır. | Varsayılan veya zorunlu paket değil. Uzun ömürlü gizlilik ve imza/verifier ömrü ayrı envanter; açık, standart suite, dış sistem interop, risk ve operasyon onayı. FIPS algoritması kullanmak FIPS-validated modül/deployment değildir. |

[Resmî .NET platform tablosu](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography#post-quantum-cryptography) temel PQ API'lerinin .NET 10'dan itibaren bulunduğunu, native ML-KEM/ML-DSA Linux için OpenSSL 3.5+ ve Windows için tabloda belirtilen yeni OS desteğini, SLH-DSA'nın farklı matrisini gösterir. IsSupported kontrolüne ek olarak parametre seti ve gerçek operasyon hedef RID/provider üzerinde çalışmalı. [Microsoft .NET 11 notları](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/libraries#experimental-composite-ml-kem-and-hpke-apis) CompositeMLKem ve HPKE deneysel tanımlıyor; SYSLIB5006/5009'ı susturup temel public API yapmayız. Bir KEM sonucu ile kendi hibrit şemamızı tasarlamayız, kendi TLS'imiz yok. Standart ve hedef runtime üretim kanıtı gelince opt-in bağımsız deneme.

## 7. Geçiş, uyumluluk ve geri dönüş

1. **Tüketiciyi ve yayın durumunu dondur.** Son gerçekten yayımlanan paketlerden API/assembly ve transitive graph çıkar; repo ProjectReference yeterli kanıt değil. AssemblyQualifiedName/reflection, source-generated JSON, converter, PEM fixture, public key metotları, constraint ve internal erişim tablosu yap. DisposeState, Secret iç erişimi gibi ortak ayrıntıları yalnız derleme görünce çöz: yeni reverse dependency veya geniş InternalsVisibleTo yerine lokal sahiplik ya da mevcut dar public operasyon. Eksiği gizleyecek global package-validation bastırması yok.
2. **Hareket-only PR.** İlk sürümde C# namespace'ini korumak rebuild yapan kaynakta az değişiklik sağlar; assembly hâlâ değişir. Aynı tipin iki NuGet'te kalması CS0433 ve tür kimliği bölünmesi doğurur. Type forwarding eski assembly'den yeniye referans gerektirir; yeni paketin Primitives'e bağıyla döngü çıkarır. Seçim: açık binary breaking, koordineli paket sürümü + dokümante rebuild; veya sıfır binary breaking şartsa şimdilik yerinde bırak ve ayrı contract-package tasarımını değerlendir. İkisini aynı anda vaat etme. Tek kullanıcılı kapsam olsa da yayımlanmış paket etkisi kayıt altına alınır.
3. **Davranış kanıtı, çift yön.** Yayınlanan eski paketi bağımsız temiz NuGet tüketicisinde kur; aynı test anahtarıyla fixture yaz, aday okur. Aday aynı profile yazdığında eski okur. AEAD rastgele nonce nedeniyle yeni şifreli metnin byte-eşitliğini bekleme; sabit test nonce'lu dış fixtures ile wire layout ve doğrulama göster, production nonce girişini test kolaylığı için açma. RSA-PSS/ECDSA için verifikasyon, signature encoding ve talep elverirse standart vektör; rastlantısal imzaya byte eşitliği dayatma.
4. **Adaptörleri ayrı PR ve eşgüdümlü paketleme.** Security önce; Serialization ve Identifiers regresyonu; Webhooks asimetrik ayrı, Pagination/Wiaoj.Http için salt bağımlılık ekleme yok. Eski/yeni karışık paket topolojisi desteklenmiyorsa NuGet manifesti, README ve clean consumer bunu açıkça göstermeli.
5. **Sonra algoritma veya yeni format.** Yeni algoritma eski formatı yorumlayamaz. Önce hem eski hem yeni okuyucu, sonra opt-in yeni yazıcı, son olarak retention/backup sonrası eski okuma sonlandırılır. Migration fazında tek aynı yazım biçimi rollback'i kolaylaştırır; yeni veri yazılınca rollback yalnız destekleyen sürümlere. Merge, publish, issue closure ve nihai sürüm kararları ayrı.

## 8. Kabul matrisi

| Tüketici / kapsam | Zorunlu kanıt |
|---|---|
| Primitives-only DTO/ETag/EF | Yeni Wiaoj.Cryptography ve hiçbir Sodium runtime asset restore edilmez; mevcut JSON ve ikili değer fixture; SHA/HMAC/PemString davranışı; benchmark ve trim smoke. |
| Cryptography-only | Temiz NuGet referansı; PEM/JWK SPKI/PKCS#8 ve mevcut profiller; BCL dış doğrulama; yanlış key/nonce/AAD/tag, truncated/oversize, disposed, short destination, ownership ve fixed-time review. |
| Security + EF | MasterKey ve saklanmış eski kayıtları iki yönlü aç; matching olmayan domain ve sürüm reddi; aktif/önceki/revoked key, rotate, rollback, recovery, restart, concurrent read; gerçek DB fixture ve fail-closed provider arızası. |
| Webhooks | Eski ve yeni doğrulayıcı gerçek HTTP gövdesi/header ile aynı imzalı mesajı kabul; encoding/padding/algorithm key karışımı reddi; RFC/Standard Webhooks fixture; idempotency/retry header davranışı değişmez. |
| Serialization / Identifiers | [Serialization wire planı](../../docs/SERIALIZATION-BASELINE.md) ve v1/v2 fixture; ASCII/Binary kaynaklar, tam doğrulamadan önce parse/deserialize yok; aynı deterministic ID golden, domain/sürüm. |
| Pagination / HTTP / BloomFilter | Mevcut signed cursor EOF/tampered/endpoint mismatch, public ETag davranışı, BloomFilter snapshot checksum/bit lokasyonu ve hızlı hash vektörleri değişmez; yeni NuGet edge yok. |
| Tokens / WellKnown | JWKS byte parser ile doğrulanmış issuer/discovery değişikliklerini ayrı test; local kimlik doğrulamadan önce ağ/anahtar seçimi güven sınırı; tokens paketinin ayrı tasarımı. |
| Opsiyonel native provider/PQC | Her ilan edilen RID için gerçek invocation ve temiz nupkg restore; desteklenmeyen durumda deterministik açık hata. Test skip'leri yayın matrisi kanıtı sayılmaz. |

Test katmanları: (a) standart known-answer testleri [NIST CAVP](https://csrc.nist.gov/projects/cryptographic-algorithm-validation-program), RFC 4231/5869/8032, üçüncü taraf birlikte çalışabilirlik; (b) özel corpus sadece sentetik anahtar, malformed/fuzz + limitler, parse exception sınıfları ve hata sonrası temizleme; (c) released → aday ve aday → released fixture; (d) .NET 11 Windows x64, Linux glibc x64, hedefleniyorsa Linux musl x64/arm64, macOS arm64; provider sürümü ve destek probu loga, anahtar yok; (e) untrimmed + trimmed + Native AOT publish **ve gerçek binary çalıştırma**; STJ JsonTypeInfo, metadata converter ve import/export; başlangıç uyarılarını bastırma yok; (f) BenchmarkDotNet Release, aynı platform ve provider; hash küçük/stream, MAC, AEAD body boyları, PEM/JWK parse, cold/warm/key import ayrımı, B/op ve throughput dış kopya/zeroize maliyetini içerir. Okuma/yazma semantiği veya güvenlik ölçüm uğruna gevşetilmez.

## 9. Kullanım tarifleri: hangi paketi ne zaman kurarım?

**Örnek etiketleri:** **Bugün** = incelenen repo API'si veya açıkça belirtilen .NET BCL. Bunlar ayrı senaryolardır; tek bir C# dosyasına art arda yapıştırmayın. **Taslak** = yeni pakete geçildikten sonra hedeflenen API ve hata sözleşmesi; bu plan PR'ı type, namespace veya NuGet paketi oluşturmaz. Örneklerde geçen metinler sentetiktir; üretim anahtarı yoktur.

### 9.1 SHA-256: dosyanın baytları aynı mı?

**Bugün · Wiaoj.Primitives.** Bir manifestteki checksum'ı karşılaştırırken ya da güvenilen bir kaynakla içerik karşılaştırırken yalnız Primitives yeter. Örnek veri üç UTF-8/ASCII baytı: `61 62 63`. BOM, boşluk ve satır sonu yok. [NIST bir blokluk SHA-256 örneği](https://csrc.nist.gov/csrc/media/projects/cryptographic-standards-and-guidelines/documents/examples/sha256.pdf) bu girdiyi referanslar.

~~~csharp
using Wiaoj.Primitives.Cryptography.Hashing;

Sha256Hash digest = Sha256Hash.Compute("abc"u8);
string hex = digest.ToString();
// BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD

bool same = Sha256Hash.TryParse(hex, out Sha256Hash expected) && digest == expected; // true
bool malformed = Sha256Hash.TryParse("xyz", out _);                                  // false
~~~

Sonuç `Sha256Hash`: 32 ikili bayt, varsayılan metin 64 büyük harfli hex karakter. Başka bir protokol küçük harf isterse explicit format seçeriz. `"abc\n"u8` başka girdidir. SHA-256 dosyanın **kimden geldiğini** veya değiştirilmediğini tek başına kanıtlamaz; saldırgan hem dosyayı hem yanındaki özeti değiştirebilir. Salt cache lookup/partition için kripto şart değil; hızlı hash'yı imza veya güvenlik doğrulamasına yükseltmeyiz. Yalnız hash için Wiaoj.Cryptography/Security yok.

### 9.2 HMAC: bu baytları paylaşılan anahtarı bilen taraf mı üretti?

**Bugün · Wiaoj.Primitives + BCL.** [RFC 4231 test vektörü 1](https://www.rfc-editor.org/rfc/rfc4231) sadece örnek: 20 adet `0B` anahtar baytı; mesaj `48 69 20 54 68 65 72 65` (`Hi There`). Bu public anahtar **yalnız test içindir**.

~~~csharp
using System;
using System.Security.Cryptography;
using Wiaoj.Primitives.Cryptography.Hashing;

Span<byte> dummyKey = stackalloc byte[20];
dummyKey.Fill(0x0B);
HmacSha256Hash expected = HmacSha256Hash.Compute(dummyKey, "Hi There"u8);
byte[] supplied = Convert.FromHexString(
    "B0344C61D8DB38535CA8AFCEAF0BF12B881DC200C9833DA726E9376C2E32CFF7");

bool ok = supplied.Length == HmacSha256Hash.SizeInBytes &&
    CryptographicOperations.FixedTimeEquals(expected.AsSpan(), supplied); // true
~~~

Çıktı 32 baytlık tag; payload hâlâ okunabilir. Mesajın, anahtarın veya tag'in değişmesi doğrulamayı başarısız kılar. Dış başlıktan okunan malformed hex/base64 ve yanlış uzunluk format reddi; örnekte `Convert.FromHexString` yalnız sabit fixture okur. Protokolün beklediği encoding ve bayt sırası değişmez. `HMAC_SHA256(key, payload)` geçerli olsa bile çağrının taze veya yetkili olduğunu göstermez; timestamp/id yönetimi protokolde. HMAC için yeni paket yok; asimetrik trust modeli gerekiyorsa HMAC uygun değil.

### 9.3 AEAD: veriyi okuyabilen taraf aynı zamanda bütünlüğünü doğrulasın

**Bugün · Mevcut AesGcmKey.** Taban koddaki namespace aşağıdaki gibidir. **Taslak paket geçişinde** aynı public operasyon ve ilk sürümde aynı namespace, yeni assembly/NuGet referansı; çağrı şekli, packet ve hata davranışı ilk PR'da değişmez.

~~~csharp
using System;
using Wiaoj.Primitives.Cryptography.Symmetric;

using var key = AesGcmKey.Generate256();          // örneğe özel geçici anahtar
byte[] input = "test-secret"u8.ToArray();        // 11 örnek bayt, gerçek secret değil
byte[] aad = "catalog:fixture:v1"u8.ToArray();

byte[] packet = key.Encrypt(input, aad);
using var clear = key.Decrypt(packet, aad);
bool restored = clear.Expose(bytes => bytes.SequenceEqual("test-secret"u8)); // true
int encodedByteCount = packet.Length;                                   // 39
~~~

Paket `nonce[12] | tag[16] | ciphertext[11]`; üst katman gerekiyorsa mevcut encoding'i uygular. 39 yalnız ham byte uzunluğudur. **Nonce her çağrıda rastgele üretildiğinden** sabit ciphertext veya Base64 metni vaat edilmez. AAD packet'e eklenmez; decrypt aynı dış baytları almalıdır. Farklı key/AAD veya değiştirilmiş paket doğrulamadan plaintext döndürmez. Kırpılmış paket biçim/uzunluk hatası, doğrulama uyuşmazlığı auth hatası; düşük seviyedeki exception ayrıntısı HTTP istemcisine verilmez. Sahip olunan Secret dispose edilir; örnek olmayan gerçek plaintext string'e dönüştürülmez veya loglanmaz. İmzaya, parola saklamaya veya kullanıcıya şifreleme için nonce seçtirmeye gerekçe değil. Kalıcı kayıt ve rotasyonda aşağıdaki Security yolu tercih edilir.

### 9.4 Asimetrik imza, public PEM ve farklı uygulamayla doğrulama

**Bugün · BCL örneği, Wiaoj API taahhüdü değil.** Nesnenin sonradan yeniden serileştirilen hâlini değil, protokolün önceden seçtiği **tam baytları** imzala. Bu örnekte bir UTF-8 satır, P-256 + SHA-256 ve P1363 `r || s` sözleşmesi var. ECDSA ile [Microsoft signature-format belgeleri](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dsasignatureformat) DER ve P1363 kodlamalarını ayrı tanımlar.

~~~csharp
using System.Security.Cryptography;

using ECDsa sender = ECDsa.Create(ECCurve.NamedCurves.nistP256);
byte[] payload = "event=v1;id=demo-17"u8.ToArray();
var encoding = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;
byte[] signature = sender.SignData(payload, HashAlgorithmName.SHA256, encoding);
string publicPem = sender.ExportSubjectPublicKeyInfoPem(); // BEGIN PUBLIC KEY

using ECDsa verifier = ECDsa.Create();
verifier.ImportFromPem(publicPem);
bool valid = verifier.VerifyData(payload, signature, HashAlgorithmName.SHA256, encoding); // true
bool changed = verifier.VerifyData("event=v1;id=demo-18"u8, signature,
    HashAlgorithmName.SHA256, encoding);                                                   // false
~~~

P-256 P1363 imza 64 bayt; DER ayrı, değişken uzunluktadır ve doğrudan değiştirilemez. İmza metnine gerekirse protokol Base64/Base64Url uygular; örnekte işlenmemiş imza baytları var. Public PEM, SPKI'dir; private key dağıtılmaz. Consumer karşı taraftan güvenilmeyen key header'ını alıp onunla kendini doğrulamaz; kabul edilen anahtar ve algoritma önceden belirlenir. Başka bir kütüphane DER bekliyorsa aynı semantik imzanın kabulünü **açıkça seçilmiş, test edilen kodlamayla** iki yönde doğrularız. Diğer eğri, yanlış anahtar, kötü/truncated PEM, farklı payload ve key rotation sınırları kabul testidir. Salt HTTPS kullanmak için bu kütüphaneyi kurmayız, doğrulayıcısı zaten bütün işi yapan bir token/JWS profiline ikinci bir doğrulayıcı yazmayız.

### 9.5 Tüketiciler: neyi olduğu gibi bırakıyoruz?

| Nerede? | Kullanım ve gözlenebilir sonuç | Reddedilmesi / değişmemesi gereken |
|---|---|---|
| **Bugün · Wiaoj.Security** | Kayıt katmanı sentetik `"fixture"` baytlarını `ISecretProtector<IntegrationSecretContext>.Protect(...)` ile korur; `EncryptedSecret<IntegrationSecretContext>` döner. Depo mevcut `Blob` + `KeyVersion` sözleşmesini korur. `Unprotect(in encrypted)` caller-owned `Secret<byte>` döndürür; kullanıp dispose edin. Context uygulamada tanımlanır ve protector DI'dan gelir. | Yanlış domain/key sürümü veya bozuk kayıt kabul edilmez; store/provider arızası plaintext ile devam etmez. Tag/paket düzeni, eski sürümü okuma ve key-ring rotasyonu değişmez. Elle AES nonce, master-key scope veya tablo yazılmaz. |
| **Bugün · Pagination** | Mevcut `KeysetCursorSigning` policy, örneğin `catalog.assets.v1` amacıyla sayfa başında `BeginPage()` yakalar; `page.Sign(sortKeyBytes)` signed cursor üretir. `TryVerify(cursor, out verifiedPayload)` sonra endpoint, filtre, sıralama ve yetki uygulamanın işi. Örnek iş girdisi `LastId = 42`; bu bir cursor biçimi tarifi değil, mevcut serializer'ın domain değeri. | Cursor okunabilir olabilir, şifreleme varsayılmaz. İmza bozuk/format uyumsuzsa imzasız parse'a düşülmez. Baytlar, eski doğrulayıcının kabulü ve key rollover korunur; salt cursor için yeni bağımlılık yok. |
| **Bugün · Webhooks** | Mevcut Webhooks signer/receiver. Örneğin sentetik `{"id":42}` gövdesi göndericinin ürettiği **aynı UTF-8 baytlar**; Standard Webhooks gibi bir profil seçildiğinde mevcut id/timestamp, signature header ve bağlama aynen kullanılır. Asimetrik imza isteyen host mevcut `UseEcdsaSigning(EcdsaAlgorithm.ES256)` seçeneğini kullanabilir. | Receiver JSON'u yeniden serialize edip doğrulamaz. Raw gövde veya profil kapsamındaki id/timestamp değişirse reddeder; idempotency/replay/retry kuralları Webhooks'ta kalır. Profil yazdığı encoding, key ve header değişmez. |
| **Kullanmam · erişim token'ı, parola veya yüksek hacimli küçük lookup** | Token için ayrı validator ve issuer/audience/ömür politikası; parola için denetlenmiş Argon2id/parola hasher veya mevcut Identity; masum bir lookup için BCL/Primitives non-crypto hashing. | Genel `Crypto.Verify` ile user authentication, ham SHA/HMAC ile parola deposu, xxHash ile isteğin sahteciliğini önleme yok. |

Örneğin aşağıdaki **bugünkü API parçaları**, Secret sahibi ve cursor formatının kim olduğunu gösterir. Tip, servis kaydı ve kullanıcıya dönen sonuç uygulamanıza aittir:

~~~csharp
// Wiaoj.Security: IntegrationSecretContext, uygulamanın ISecretContext tipi.
static bool ProtectFixture(ISecretProtector<IntegrationSecretContext> protector)
{
    EncryptedSecret<IntegrationSecretContext> row = protector.Protect("fixture"u8);
    // Üretimde mevcut Blob + KeyVersion şemasını ve yaşam döngüsünü koruyun.
    using var plaintext = protector.Unprotect(in row);
    return plaintext.Expose(bytes => bytes.SequenceEqual("fixture"u8)); // true
}

// Wiaoj.Pagination.Signing: policy profil/DI'dan, encodedSortKey mevcut serializer'dan.
var page = policy.BeginPage();
var cursor = page.Sign(encodedSortKey);
if (policy.TryVerify(cursor, out var verifiedPayload))
{
    // Mevcut decoder + ilgili endpoint, filtre ve yetki kontrollerine devam edin.
}
~~~

Bu iki örnekte de yeni encryption/signing wire tasarlamıyoruz. Webhook için doğrulama, seçilen profile ait receiver API'sinde kalır; 9.2'deki ham HMAC vektörünü HTTP header protokolü diye kullanmayın.

### 9.6 Opsiyonel PQC: algoritma var mı, bu dağıtım onu gerçekten çalıştırıyor mu?

**Bugün · .NET yetenek modeli, paket örneği değil.** Microsoft [PQC platform matrisinde](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography#post-quantum-cryptography) built-in tiplerin `IsSupported` özelliğini ve OS/provider kısıtlarını listeler. Örneğin ML-KEM-768 istendiğinde kavramsal akış:

~~~text
Host explicit ML-KEM-768 profile selects it
  → check runtime/provider and exact parameter-set support
  → run approved interoperability probe on that target
  → if unsupported: startup configuration error, no key generation/network fallback
  → if supported: perform explicitly configured KEM operation
  → hand shared secret to the already standardized suite; do not log/export it
~~~

ML-KEM çıktısı veri imzası değil, encapsulation ciphertext ve ortak sırdır; AEAD operasyonundan ayrı. ML-DSA/SLH-DSA imza/verify'dır. Buna göre başarılı capability check dahi deployment interop garantisi vermez. **Bugünkü paket planında** herhangi bir PQC varsayılanı/registrasyonu yok. Legacy packet'i yeni sağlayıcıyla yorumlama, unsupported durumda görünmezce ECDSA/AES'e düşme ve elle hibrit şema yazma yok.

### 9.7 Uygulama PR'ına bırakılan tek API kararı

**Taslak · yeni API yok, mevcut operasyonlar taşınır.** Hedef kullanıcının zihinsel modeli: değeri isteyen `Sha256Hash`/HMAC için Primitives; anahtar işlemi gereken uygun tip (ör. `AesGcmKey` veya mevcut RSA/ECDSA taşıyıcısı) için Cryptography; kalıcı sır için `ISecretProtector<TContext>`; token için protokol doğrulayıcısı. İlk PR'da genel `ICryptoProvider`, ortak `Encrypt/Sign/Hash` enum'u ve ikinci paralel AEAD facade yok.

Sonraki daha düşük allocation isteği için **aynı key-tipi yüzeyini** genişletmek tek aday: sadece gerçek kullanım kanıtı varsa, çağıranın tamponuna yazan bir seal/open çifti; nonce içerde, AAD explicit, kapasite hatası ile paket hatası ayrıdır. **C# tasarım pseudocode'u, derlenebilir API değil:**

~~~csharp
// Mevcut AesGcmKey üzerinde ancak ayrı kabul kararıyla:
int GetPacketSize(int plaintextLength);
int Seal(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData, Span<byte> packet);
PacketOpenStatus TryOpen(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> associatedData,
                         Span<byte> destination, out int written);
~~~

Başarıda yazılan byte sayısı; yetersiz tampon ve kimliği doğrulanamayan pakette `written == 0`, plaintext çıkışı yok. Bu aday wire veya paket geçişi için ön koşul değil. Provider/IO arızası bu sonuçlara sessizce çevrilmez. HSM anahtarına lokal span API dayatılmaz. BCL ile çözülen yeni tekil kullanımda bu yüzey hiç eklenmeyebilir.

## 10. Çıkış kararı

İlk PR'ın kilidi: kesin bağımlılık grafiği, çıkarılan assembly tiplerinin listesi, eski/yeni paket smoke ve golden kanıt, tüketici migration örneği, gerçek platform sonuçları, bağımsız güvenlik incelemesi. Yeni algoritma sayısı ilk PR başarı metriği değil. Plan tek başına #265'i kapatmaz; yayın ve package compatibility politikasına ayrıca karar verilir.
