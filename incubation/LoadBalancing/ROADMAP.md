# Wiaoj.LoadBalancing: dayanıklılık ve topoloji yol haritası

## Karar

**Bugün dokuz özellikten hiçbirini varsayılan olarak eklemeyelim.** Önce gerçek bir tüketicide mevcut davranışı ölçelim. İlk çekirdek adayı, soğuk bir backend'in gerçekten trafik yığılması yaşadığı görülürse **C: yavaş başlatma**. İlk taşıma katmanı adayı, uygulama zaten yeniden deneme yapıyorsa **B: retry bütçesi**. Çok bölgeli ilk tüketici gelirse **G: locality** bunlardan önce de anlamlı olabilir.

Mevcut paket zaten seçim ve lease, ağırlıklı politikalar, Peak EWMA, statik `MaxInFlight`, drain, pasif cooldown, opt-in aktif readiness ve opt-in aynı iş birleştirme sağlıyor. Başlangıç noktası bu. Aşağıdaki öneriler yeni entegrasyon veya kod değişikliği onayı değildir.

## İlk pilot: aktif readiness ve kontrollü toparlanma

Yeni bir arka plan motoru yazmadan önce mevcut `EndpointReadinessMonitor` ve `HttpEndpointReadinessProbe` ile bir gerçek tüketicide, tercihen iki backend'li bir worker veya HTTP havuzunda pilot yap. Bu bir uygulama planı; yeni üretim davranışının devreye alındığı anlamına gelmez.

1. Bir backend geçici olarak hazır değilken yeni iş diğer uygun backend'e gitsin. Operatörün belirlediği yan etkisiz bir readiness yolunu, kullanıcı trafiği olmasa da isteğe bağlı izle. Probe aralığı, timeout ve elveriyorsa toparlanma eşiği pilot parametreleri olsun. Bir 2xx yalnız readiness kanıtıdır; passive cooldown'u, drain'i, yönetimsel disable'ı veya operasyonun circuit'ini otomatik geçersiz kılmaz.
2. Kontrol trafiğini kullanıcı trafiğinden ayrı ölç ve sınırla: küçük zaman kotası ve aynı anda çalışabilecek probe sayısına tavan, başlatmalarda jitter, kontrollü iptal. RateLimiting gerekiyorsa host adaptörü eklesin; probe kotası kullanıcı kotasından düşmesin. İlk pilot süreç içi. Birden fazla replikada yerel sınırın filo genelinde tek probe sağlamadığını belgeleyip ortak koordinasyonu ölçümle değerlendir.
3. Yeniden uygun hale gelen backend'e trafik vermeden önce mevcut slow-start politikasını, yalnız onu destekleyen ağırlıklı seçimde dene. Sert kapasite ve drain kuralları korunmalı. Normal çalışma, unready, pasif cooldown, başarılı probe, gerçek çağrı başarısızlığı, shutdown/iptal ve hızlı state değişiminde yanlış erken açılmama senaryolarını doğrula.
4. Başarı ölçüsü: toparlanma süresi, probe sayısı/eşzamanlılığı, yanlış hazır sayılan backend sayısı, p95/p99 ve tamamlanan iş. Sonuç iyileşmiyorsa yeni politika ekleme. Operasyon circuit'ine aktif toparlanma sinyali ancak aynı operasyonu güvenle temsil eden bir probe ile, ayrıca opt-in olarak gündeme gelir.

### Paket sınırları: retry, hedging ve coalescing

| Mekanizma | Sahiplik |
| --- | --- |
| Backend seçimi, readiness, drain, slow start | LoadBalancing. Bir fiziksel deneme için uygun backend seçilir ve gerçek deneme bitene kadar ayrı lease tutulur. |
| Retry ve gecikmeli hedging | Resilience veya uygulamanın RPC/HTTP yürütücüsü. Retry ilk deneme bittikten sonra yenisini başlatır; hedging yavaş deneme sürerken sınırlı bir yedeği başlatabilir. Toplam deadline ve ek deneme bütçesi ortak olmalı. LoadBalancing hangi backend'in seçileceğini bilir, bir denemenin güvenle tekrarlanıp tekrarlanamayacağını bilmez. |
| Coalescing (aynı işi paylaşma) | Çağrıları eşdeğer sayma kararını bilen uygulama. LoadBalancing mevcut isteğe bağlı executor'ı sağlayabilir. İhtiyaç tekrar ederse yalnız süreç içi tekilleştirme çekirdeği paylaşılır; cache veya zorunlu Resilience bağımlılığı yaratılmaz. |
| Probe kotası ve eşzamanlılık | Uygulama/RateLimiting. Probe zamanlaması veya circuit'in ne zaman toparlandığı hakkında karar vermez. |

Beraber kullanıldığında sıra: **mantıksal işleri birleştir → ortak iş için retry/hedging politikasını bir kez çalıştır → her gerçek denemeye ayrı backend lease'i al**. Bir bekleyenin iptali ortak işi otomatik iptal etmez; bir hedge'i iptal etmek de fiziksel iş durmadan lease'i bırakmak demek değildir.

### Wiaoj.Resilience iş listesi (LoadBalancing çekirdeği dışında)

- **Retry bütçesi (B):** İlk öncelik. Yerel ya da açıkça seçilen dağıtık bütçe, yalnız ek denemeleri sınırlar. Bir backend seçimi veya yeni LoadBalancing algoritması değildir.
- **Uçtan uca timeout ve isteğe bağlı fallback:** Toplam süreyi denemeler, bekleme ve fallback arasında Resilience/uygulama yürütücüsü yönetir. Alternatif işlemi (örneğin cache/DB okuması) uygulama seçer. İptal edilen çağrı yeni deneme veya fallback başlatmaz. LoadBalancing lease'i, alttaki deneme gerçekten bitmeden iade edilmez.
- **Gecikmeli hedging (A):** Ölçümle gerekçelendirilirse, bütçe ve timeout üzerine opt-in Resilience/transport özelliği. LoadBalancing'in görevi ikinci fiziksel deneme için uygun farklı backend ve ayrı lease sağlamaktır.
- **Operasyona özel circuit recovery:** Pilot sonrası gerekirse ayrı bir Resilience entegrasyonu. Readiness monitorü ve pasif endpoint sağlığı LoadBalancing'de kalır; bir readiness cevabı operasyon circuit'ini otomatik kapatmaz.

**Resilience işi değil:** Coalescing çekirdeği, readiness/slow start, backend seçimi ve probe kotası. Bunlar yukarıdaki paket sınırlarına göre ele alınır; Resilience çalışma listesine sırf aynı akışta kullanılıyor diye eklenmez.

## Karar tablosu

| Fikir | Karar | Yeri |
| --- | --- | --- |
| A. Hedging | Kanıtlanmış p99 sorunu ve boş kapasite varsa pilot; varsayılan hayır | Wiaoj.Resilience / RPC-HTTP yürütücüsü |
| B. Retry bütçesi | Retry kullanan ilk gerçek tüketicide, retry eklemekten önce | Wiaoj.Resilience; servis başına |
| C. Yavaş başlatma | Uygun ilk çekirdek adayı; gerçek cold-start kanıtı şart | İsteğe bağlı havuz/politika davranışı |
| D. Outlier / max ejection / panic | İlk ikisini ölçümle değerlendir; sağlık filtresini yok sayan panic varsayılanını ekleme | Pasif sağlık politikasının kontrollü uzantısı |
| E. Adaptif eşzamanlılık | Şimdilik ertele; statik kapla ve yeterli ölçümle başla | Bağımsız admission denetleyicisi, açık sert üst sınır |
| F. Bekleme / shedding | Fail-fast varsayılan; önce kısa, bounded, deadline-aware sıra gerekirse | Uygulama/transport giriş katmanı |
| G. Locality | Gerçek çok bölgeli kullanım geldiğinde | Tüketici politikası; sonra ortak, opt-in uzantı |
| H. Deterministik alt küme | Bağlantı/probe ölçeği ölçülene kadar ertele | Servis keşfi / topoloji katmanı |
| I. Shadow traffic | Kütüphaneye ekleme; gerekirse ayrı edge/deney altyapısı | Aktif trafiğin dışında, açık onaylı ve yalıtılmış deney |

## A ve B: Ek denemeler

**Hedging, coalescing'in tersi yönde çalışır.** Coalescing eşdeğer çağrıları azaltır; hedging tek işlemin fiziksel deneme sayısını artırır. Birlikte kullanılırsa, eşdeğer çağrılar önce birleştirilir; varsa hedge/retry kararı ortak işlemin içinde bir kere verilir. Sonuç olarak 100 bekleyen, 100 ayrı hedge zinciri üretmez.

- A için ilk pilotta en fazla bir yedek deneme; yalnız açıkça tekrar edilebilir, replay edilebilir ve yan etkisi güvenli işlemler. HTTP metodunun adı tek başına yeterli değil. Yedek, farklı bir **uygun** endpoint için ayrı lease alır; ortak deadline, aynı toplam deneme bütçesi ve olağan kapasite sınırları geçerlidir. İlk gelen herhangi bir cevap değil, politikaya göre ilk **kabul edilebilir** sonuç kazanır. Kaybedene iptal gönderilmesi işin gerçekten durduğu anlamına gelmez; lease fiziksel işlem bitmeden serbest bırakılmamalı.
- `PeakEwma` p95 değildir. Mevcut HTTP adaptöründeki latency gözlemi yanıt **başlığına** kadardır; bitmiş gövde, kuyruk ve uçtan uca deadline için ayrı ölçüm gerekebilir. 50 ms, %5–10 veya %20 varsayılanı önermiyorum; bunlar örnek rakamlar.
- B için tek bir katman retry sahibi olsun. Ek deneme bütçesi servis/iş sınıfı bazında sınırlansın; varsa hedge de aynı amplifikasyon bütçesinden harcasın. Deneme sayısına sert tavan, ortak deadline, iptal ve jitter/backoff ayrı kurallardır. Bütçenin **neyin oranı** olduğu açık olmalı: zaman penceresindeki ilk denemeler mi, eşzamanlı aktif istekler mi? Bunlar aynı model değil. Uygulama birden fazla yerde retry yapıyorsa önce bu katmanları sadeleştir. Bütçe dolunca yeni deneme yok; ilk deneme kendi normal admission kurallarıyla değerlendirilir.

Kaynaklar: [gRPC request hedging](https://grpc.io/docs/guides/request-hedging/), [Envoy retry budget yapılandırması](https://www.envoyproxy.io/docs/envoy/latest/api-v3/config/cluster/v3/circuit_breaker.proto.html), [Google SRE: cascading failures](https://sre.google/sre-book/addressing-cascading-failures/).

## C, D, E, F: Stabilite

**C. Yavaş başlatma.** Önce ağırlığı zaten kullanan bir politikada test edilebilir bir zaman çizelgesi. Kapalı, drain olan, unready veya cooling endpoint'e yeni trafik açmak için kullanılmaz; sadece **yeniden uygun olduktan sonra** yük kademeli artar. `MaxInFlight` sert üst sınırı aynen kalır. Saf Round Robin veya ağırlık kullanmayan bir politikaya tek bir ağırlık alanı eklemek kendiliğinden ramp-up sağlamaz. Sahte saatle geçişleri ve eski lease'in yeni registration'ı etkilememesini test et. [Envoy slow start](https://www.envoyproxy.io/docs/envoy/latest/intro/arch_overview/upstream/load_balancing/slow_start.html)

**D. Outlier detection.** Bugünkü pasif cooldown'u kaldırıp ikinci bir çelişen sağlık sistemi kurmayalım. Yeterli örnek, karşılaştırılabilir uçlar ve doğru hata sınıflandırması (iş kuralı hatası, kota, kullanıcı iptali ve ağ arızası aynı şey değil) varsa önce yalnız gözlem modunda dene. Max ejection, yalnız bu yeni istatistiksel otomatik çıkarma kararını sınırlayabilir; yönetimsel disable/drain, aktif readiness ve sabit kapasiteyi gevşetmemeli. Sağlıklı uygun uç kalmadıysa yeni istek reddedilir; «herkese gönder» güvenli varsayılan değil. [Envoy outlier detection](https://www.envoyproxy.io/docs/envoy/latest/intro/arch_overview/upstream/outlier.html), [Envoy panic threshold ve iki mod](https://www.envoyproxy.io/docs/envoy/latest/intro/arch_overview/upstream/load_balancing/panic_threshold.html)

**E. Adaptif eşzamanlılık.** Önce mevcut statik kapla ölç. Gecikme tek başına yük göstergesi değil: farklı iş türü, ağ veya bağımlılık yavaşlığı da aynı işareti verir. Gerçek fayda görülürse bağımsız, yavaş güncellenen bir denetleyici; sert min/max, az örnekte sabit limite dönüş, gözlem modu ve geri alma anahtarı. Peak EWMA **hangi endpoint** sorusuna yardımcı olur; adaptif limit **kaç iş** sorusunu çözer. Aynı sinyalle iki kontrol döngüsü kalibre edilmeden açılmamalı. [Envoy adaptive concurrency](https://www.envoyproxy.io/docs/envoy/latest/configuration/http/http_filters/adaptive_concurrency_filter.html)

**F. Kuyruk ve shedding.** `TryAcquire` fail-fast kalsın. Beklemek gerçekten değer katıyorsa girişte küçük FIFO, toplam deadline, azami derinlik ve süresi dolmuş işin kaldırılmasıyla başla. Kuyrukta bekleyen için lease tutma. Öncelikleri ve ayrılmış kapasiteyi uygulama belirlesin; varsayılan LIFO düşük trafiği aç bırakabilir. CoDel veya daha karmaşık öncelik ancak kuyruk gecikmesi ölçülürse. [Google SRE: overload, queue ve shedding](https://sre.google/sre-book/addressing-cascading-failures/)

## G, H, I: Topoloji ve deney

**G. Locality.** Etiketli endpoint'ler ve sıralı zone tercihi: aynı zone'dan gerçekten lease alınabiliyorsa yerel kal; yalnız izin verilen sonraki zone'a tanımlı koşulda taş. `EndpointFilter<T>` katı eşleşme yapabilir; tek başına kontrollü fallback değildir. İlk testler: yerel sağlıklı, yerel dolu, yerel cooling, uzakta kapasite yok ve uzak bölgeye çıkış yasak. Veri yerleşimi/izin sınırları gecikme optimizasyonuyla değişmez. [Envoy locality-aware load balancing](https://www.envoyproxy.io/docs/envoy/latest/intro/arch_overview/upstream/load_balancing/load_aware_locality.html)

**H. Alt kümeleme.** İstemci başına bağlantı, probe trafiği veya bellek gerçekten problemse ele al. Stabil istemci/backend kimliği, üyelik değişiminde yeniden eşleme oranı, yük dağılımı ve boş alt küme davranışı ölçülmeli. Alt kümedeki her backend başarısızken başka kümeye yayılmayı da bütçele; aksi halde arıza anında amaçlanan tasarruf kaybolur. [Google SRE: deterministic subsetting](https://sre.google/sre-book/load-balancing-datacenter/)

**I. Gölge trafik.** Seçim çekirdeğinin işi değil. Asenkron olmak yan etkisiz olmak değildir. Gerekirse önce sentetik replay; gerçek trafik için ayrı onay, açık örnekleme ve yük bütçesi, izinli/sadeleştirilmiş veriler ve mutasyonları gerçekten engelleyen izole hedef. Shadow yanıtı, birincil kullanıcı yanıtını ya da birincil sağlık sinyalini etkilememeli. [Envoy request mirroring](https://www.envoyproxy.io/docs/envoy/latest/api-v3/config/route/v3/route_components.proto#config-route-v3-routeaction-requestmirrorpolicy)

## Uygulama sırası ve kabul

1. **Taban çizgisi:** İlk gerçek tüketicide aynı teklif edilen yükle p50/p95/p99, deadline içinde başarılı iş, fiziksel deneme / mantıksal çağrı oranı, kapasite reddi, endpoint başına in-flight, cold-start toparlanması ve varsa zone maliyeti.
2. **Tek değişkenli pilot:** Ölçüme göre B, C veya G'den yalnız biri. Normal, yavaş uç, yeni uç ve ortak arıza senaryoları. Başarı oranı ve tamamlanan iş düşerken yalnız p99'un iyileşmesi başarı sayılmaz.
3. **Kabul kapıları:** İptal/timeout sırasında sızan lease yok; disable, drain, readiness ve sert limit aşılamıyor; giriş yükü aynıyken ölçülen net fayda var. Varsayılan kapalı ve geri alınabilir; sayısal sınırlar ölçülmeden kütüphaneye sabitlenmez.
4. **Ancak gerekirse:** B ve sağlam admission tabanı olmadan A yok. D/E/F'nin ileri sürümleri gerçek arıza örüntüsüne bağlı. H ölçek kanıtına bağlı. I ayrı altyapı olarak kalır.

