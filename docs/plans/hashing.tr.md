# Wiaoj Hashing: bayt sözleşmesi, kullanım ve doğrulama planı

Durum: Tasarım ve kullanım dokümanı. Yeni API, proje, NuGet veya yayın kararı değil. [Cryptography planı](cryptography.tr.md) anahtarlı işlemleri, anahtar sahipliğini ve paket taşınmasını ayrı tutar.

## 1. Pakete dair öneri

**Şimdilik ayrı Wiaoj.Hashing NuGet paketi açmayalım.** Mevcut sabit boyutlu özet değerleri ve hızlı hash'ler Primitives'te, HTTP validator Wiaoj.Http/Pagination'da, veri biçimine ait checksum BloomFilter'da kalır. Tek ihtiyacı bir özeti hesaplamak olan .NET uygulaması doğrudan BCL kullanabilir. Tüketici kapsama oturmadığı hâlde dependency edge veya ikinci API eklemiyoruz. Ayrı bir paket ancak bağımsız iki somut tüketici, ölçülmüş bağımlılık/dağıtım yararı ve mevcut assembly ile dosya biçimi geçişi hakkında karar ortaya çıkarsa düşünülür.

| İhtiyaç | Kullan | Kullanma |
|---|---|---|
| Güvenilen referansa karşı bir dosyanın baytlarını karşılaştır | SHA-256 (veya var olan protokol ne emrediyorsa o), sabit boyutlu `Sha256Hash` veya BCL `SHA256` | Veri ve beklenen özet aynı güvenilmeyen kaynaktan geliyorsa ikisini karşılaştırmak kimlik doğrulaması değildir. |
| Hızlı checksum, bölümleme veya BloomFilter bit konumları | Protokolde zaten seçilmiş hızlı algoritma, ör. XXH3-64 | Çakışma mümkündür. Hash eşitliği veri eşitliğinin veya güvenlik kararının kanıtı değildir. |
| Paylaşılan anahtarla bir mesajı doğrula | HMAC; tam payload ve protokolün amaç bağlamı, sabit uzunluklu MAC ve fixed-time karşılaştırma | HMAC şifreleme, parola KDF, imza veya replay koruması değildir. [Örnek](cryptography.tr.md#92-hmac-bu-baytları-paylaşılan-anahtarı-bilen-taraf-mı-üretti). |
| İnsan parolası doğrula | Uygulamanın denetlenmiş parola hasher'ı; protokol uygunsa salt ve bütçeli Argon2id ([RFC 9106](https://www.rfc-editor.org/rfc/rfc9106)) | Ham SHA, xxHash, çıplak HMAC veya HKDF kullanma. MD5 yeni uygulama varsayılanı değil. |
| Uzun ömürlü anahtardan amaç bazlı alt anahtar türet | Uygun güçlü kaynak anahtardan BCL HKDF; amaç/profil tüketiciye ait | Düşük entropili parolaya bu yolu uygulama. Genel Hash API'sine karıştırma. |

Mevcut MD5 değer ve uyumluluk girdisi gerekiyorsa desteklenen legacy wire'ı okuyabilir; yeni seçim, sessiz fallback, imza ya da adversarial doğrulama olarak sunulmaz. .NET runtime `GetHashCode()` yalnız uygun in-memory koleksiyon sözleşmesidir, uygulama yeniden başlayınca sabit kalması beklenmez. Dictionary için çoğunlukla doğru comparer ve normal `Dictionary<TKey,TValue>` yeter; raw hash anahtar eşitliğinin yerini tutmaz.

## 2. Bugünkü API: bağımsız kısa tarifler

### SHA-256: aynı digest, iki temsil

`"abc"u8` tam olarak `61 62 63` baytları (son satır veya UTF-8 BOM yok). [NIST SHA-256 örneği](https://csrc.nist.gov/csrc/media/projects/cryptographic-standards-and-guidelines/documents/examples/sha256.pdf) beklenen digest'i verir. [Sha256Hash](../../src/Extensions/Primitives/Wiaoj.Primitives/Cryptography/Hashing/Sha256Hash.cs) bu 32 baytı typed şekilde taşır.

~~~csharp
using System;
using Wiaoj.Primitives.Cryptography.Hashing;

Sha256Hash digest = Sha256Hash.Compute("abc"u8);
string hex = digest.ToString();
// BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD
Span<byte> bytes = stackalloc byte[Sha256Hash.SizeInBytes];
digest.CopyTo(bytes);
string base64 = Convert.ToBase64String(bytes);
// ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0=
bool matches = Sha256Hash.TryParse(hex, out var parsed) && digest == parsed; // true
bool malformed = Sha256Hash.TryParse("not-a-32-byte-hex-digest", out _);   // false
~~~

Hex (64 karakter) ve padded standart Base64 (44 karakter) aynı baytları temsil eder; Base64Url'teki karakter seti ve padding farklı sözleşmedir. Bir formatın metnini yeniden hash'lemek veya Base64 metnini hex parser'a geçirmek eşdeğer değil. Sabit zamanda karşılaştırma gereken MAC senaryosunda ham 32 baytı doğrulayın; metin casing'i bir MAC doğrulama stratejisi değildir.

### XXH3-64: hızlı, anahtarsız ve aynı byte girişinde deterministik

[Primitives XXH3 testleri](../../tests/Primitives/Wiaoj.Primitives.Tests.Unit/Hashing/XxHash3Tests.cs) boş veriyi ve farklı boyları [System.IO.Hashing](https://learn.microsoft.com/en-us/dotnet/api/system.io.hashing.xxhash3.hashtouint64) ile karşılaştırır. Boş input ve varsayılan seed 0 için [upstream xxHash çıktısı](https://github.com/Cyan4973/xxHash/issues/1016) `2d06800538d394c2`.

~~~csharp
using System;
using Wiaoj.Primitives.Hashing;

XxHash3 fingerprint = XxHash3.Compute(ReadOnlySpan<byte>.Empty);
ulong baseline = System.IO.Hashing.XxHash3.HashToUInt64(ReadOnlySpan<byte>.Empty, seed: 0);
bool sameAsBaseline = fingerprint.Value == baseline; // true
string fixedWidth = fingerprint.Value.ToString("x16"); // 2d06800538d394c2
~~~

BCL karşılaştırması için `System.IO.Hashing` referansı gerekebilir; yalnız Primitives kullanırken sırf bu satırı çalıştırmak için zorunlu değil. `default(XxHash3)` sıfır değeridir, boş verinin gerçek hash'i değildir. Sayısal değeri telde veya dosyada bayta çevirirken endian ve alan genişliğini mevcut biçim sabitler; `BitConverter` makine endianness'ını kalıcı sözleşmeye çevirmesin. 64-bit özeti kimlik, parola veya imza yerine kullanmayın.

### Wiaoj'da gerçek tüketiciler

**HTTP/Pagination.** [ETagGenerator](../../src/Pagination/Wiaoj.Pagination.AspNetCore/Caching/ETagGenerator.cs) weak değer için XXH3-64 ve küçük harfli hex, strong değer için SHA-256 ve küçük harfli hex üretir. [RFC 9110 §8.8](https://www.rfc-editor.org/rfc/rfc9110.html#section-8.8) için strong/weak birer representation validator semantiğidir; algoritma tek başına strong olmayı garanti etmez. Representation seçimi (ör. Content-Encoding/varyant) doğru bağlanmalı. `If-None-Match` karşılaştırması hash algoritmasının değil HTTP katmanının işi.

~~~csharp
using System;
using Wiaoj.Pagination.AspNetCore.Caching;

string weak = ETagGenerator.GenerateWeakETag(ReadOnlySpan<byte>.Empty);
// W/"2d06800538d394c2"
string strong = ETagGenerator.GenerateStrongETag("abc"u8);
// "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
bool notModified = ETagGenerator.IsNotModified(weak, weak); // true
~~~

Buradaki veri yalnız format fixture'ı. HTTP body'nin byte sözleşmesi, ETag tırnakları ve weak prefixi aynen korunmalı. Bu örnek erişim yetkisi, gizlilik veya yeniden deneme sağlamaz.

**BloomFilter.** [InMemoryBloomFilter](../../src/BloomFilter/Wiaoj.BloomFilter/Engine/InMemoryBloomFilter.cs) üyelik için yapılandırılmış `HashSeed` ile iki taban hash kullanır. Save/Reload ise bitlerin saklanan checksum'ını kontrol eder; açık integrity kontrolünde uyuşmazlık `DataIntegrityException`. Bu iki amaç ayrı. Aynı bitler için eski formatın checksum ve fingerprint değerleri korunur, farklı seed/boyut/formatı sessizce kabul etmeyiz. Checksum bozuk kayıt bulur ama kaynağın kimliğini doğrulamaz; BloomFilter olumlu cevabı da kesin üyelik değildir.

## 3. Önce bayt ve hata sözleşmesini yaz

- UTF-8 seçmek Unicode normalization yapmak değildir. Ör. NFC `é` iki UTF-8 bayt (`C3 A9`), ayrık `e\u0301` üç bayt (`65 CC 81`). Yalnız protokol öngörüyorsa önce normalize et. Özgün HTTP gövdesi, dosya, cursor veya imzalı payload normalize edilmez; newline, BOM, locale ve JSON yeniden serileştirme sonuç değiştirir.
- Birleşik alanların sınırları protokole ait. `ab + c` ile `a + bc` aynı byte dizisi olur; versiyonlu şema/canonical length-prefixed format yoksa `Compute(first, second)` alan sınırı korumaz. Mevcut wire'ı değiştirirsen yeni formatı ayrı sürümle yayınla, sessizce yeniden hesaplama.
- Dış girdide digest şeması ve boyu doğrulansın: eksik veya geçersiz hex/base64 giriş hatası, yeterli biçimdeki farklı digest normal uyuşmazlık, stream/IO/caller cancellation ise ayrı sonuç. Boş veri geçerli input; hatayı boş digest'e çevirmeyiz. Geçersiz UTF-8'in ne zaman reddedileceği uygulamanın decode sınırında belirlenir.
- Büyük body'yi tek string/array kopyasına çevirmeden bounded stream okuyabilen BCL veya mevcut akış API'sini kullan. I/O, cancellation ve ham byte limitleri hash tipi tarafından otomatik uygulanmaz. Aynı büyüklüğe karşı limit, taşma, truncated stream ve başarısız byte sayısı kararları üst katmanda. Hash başlığı istemciden geldiyse kullanım amacı belirlenmeden güven kararı alınmaz.
- Her kalıcı format için boyut, algoritma/sürüm, seed, byte order, metin temsilinin padding/casing'i ve kullanılan exact body audit edilebilir şekilde kayıtlı. Başında gizli/random process seed olan runtime hash'i veya platform varsayımını sağlam veri biçimi sanma.

## 4. Test, benchmark ve değişiklik kapısı

| Paket/konu | Kanıt |
|---|---|
| SHA/HMAC/XXH | Known-answer byte vectors; SHA/HMAC resmî NIST/RFC, XXH/BCL differential; 0, 1, boundary SIMD/segment uzunlukları; UTF-8 normalizasyon farkı, hex/Base64 roundtrip ve yanlış uzunluk. |
| Wire | Eski paket ↔ aday; evrensel bir dönüşüm yerine ayrı JSON, binary, ETag, Bloom snapshot ve cursor fixture. Tam aynı parametreyle x64/arm64 scalar ve SIMD sonuçları; pack/trim/AOT yalnız aday değişirse gerçek executable'da doğrula. |
| Hata ve sınır | Invalid parser input, kısa destination, cancellation & I/O, karışık casing geçerli olduğu yerde, yanlış sürüm/seed, değiştirilmiş body; doğrulama hatasında sessiz algoritma düşüşü yok. |
| Performans | .NET 11 Release/BenchmarkDotNet: aynı bytes/default seed, BCL `SHA256.HashData` ve `System.IO.Hashing.XxHash3.HashToUInt64` karşılaştırması; küçük/uzun tek parça ve stream; compute-only ile format/parse dahil bütçeyi ayrı tablo; ns/op/GiB/s ve B/op, OS/ISA/runtime açık. |
| Kabul | Yalnız ölçülmüş gerçek darboğaz veya birden çok aynı ihtiyacın kanıtı. Girdi baytları, seed veya dahil edilen formatlama maliyeti farklıysa benchmark eşdeğer değil. Sonuç bildirirken throughput garanti veya BCL'ye karşı varsayılan üstünlük iddiası yok. |

**Gelecek önerisi, mevcut API değil:** Birden çok çağıran aynı text encoding ya da stream sınırı hatasını tekrarlıyorsa mevcut public tiplere dar ve ilgili helper eklemeyi düşün. Önce hazır BCL/Primitives yüzeyini kullanın. Yeni `HashAlgorithmKind` seçim menüsü, DI registry, custom hash algoritması, ortak `Hash(password | file | key)` ve yeni NuGet ailesi varsayılan plan değildir.
