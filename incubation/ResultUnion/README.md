# ResultUnion deneyi

.NET SDK 11.0.100 ve C# 15 ile bağımsız, paket bağımlılığı olmayan konsol örneği.
Mevcut `Wiaoj.Results` türlerini ve çözümü değiştirmez; paketlenmez.

## Çalıştır

Depo kökünden:

```bash
bash incubation/ResultUnion/smoke.sh
```

Beklenen çıktı:

```text
PASS ResultUnion: 17 checks.
PASS compiler: missing Failure rejected (CS8509); raw Error rejected (CS0029).
```

İlk bölüm konsol örneğini çalıştırır. İkinci bölüm, eksik `Failure` dalının ve
ham `Error` atamasının derleyici tarafından reddedilmesini doğrular. Normal
derleme, beklenen hataları içeren `NegativeCases.cs` dosyasını dışarıda tutar.

## Örnek

```csharp
Result<int> value = Result.Success(42);
Result<int> errors = Failure.From(
    new Error(ErrorKind.NotFound, "Limit.Missing", "No configured limit was found."),
    new Error(ErrorKind.Validation, "Limit.Invalid", "The limit must be positive."));
Result emptySuccess = Result.Success();

// Mevcut paketle aynı kural: null, Result.NullValue hatasıdır.
Result<string?> rejectedNull = Result.Success<string?>(null);
// Yalnızca bu deneyde, açıkça seçilebilen nullable başarı.
Result<string?> nullablePayload = Result.SuccessNullable<string?>(null);

static string Display<T>(Result<T> result) => result switch {
    Success<T> success => success.Value is null ? "successful null payload" : $"value: {success.Value}",
    Failure failure => string.Join(", ", failure.Errors.Select(error => error.Code)),
    null => throw new InvalidOperationException("Result is uninitialized."),
};
```

`Ok` yük taşımaz; `SuccessNullable<string?>(null)` başarılı bir null yük taşır.
`Result<Error>` için aynı nesne `Result.Success(error)` ile yük,
`Failure.From(error)` ile hatadır. Ham `Error` iki yoldan birini sessizce seçmez.
`Failure.From` en az bir hata alır, sırayı korur ve çağıranın dizisini kopyalar.

Union bir değer tipidir. `default` ve sıfırlanmış dizi öğelerinin henüz bir dalı
olmayabilir; ayrı `null` dalı bu durumu reddeder. `_` kullanmadığımız için yeni
bir dal eklenirse eksik `switch` derlemede yakalanır.
[C# union exhaustiveness](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/union#union-exhaustiveness)

## Sınırlar

Adı `Result` kalsın. Bu, mevcut paketi yerinde değiştirme önerisi değildir.
Referans tipli başarı kılıfı başarı başına yeni bir nesne oluşturur; hata listesi
de kopyalanır. JSON/HTTP sözleşmesi, Native AOT, genel API uyumu ve allocation
kıyaslaması bu deneyin ölçmediği ayrı kararlar. Paket yayını yapılmaz.
