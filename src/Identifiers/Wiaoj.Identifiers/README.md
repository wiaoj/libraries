# Wiaoj.Identifiers

Strongly typed, prefixed identifiers. Snowflake identifiers support **plain** and **AES-encrypted** text; GUID and GUID v7 support **plain** text.

```csharp
[Identifier("usr")]
public readonly partial record struct UserId;

UserId id = UserId.New();
string text = id.ToString();       // "usr_11bNq7n40PwSW4duiTdFuw6" (AES) or "usr_1bKz3eQ9pX" (plain)
UserId back = UserId.Parse(text);
```

A `UserId` can't be passed where an `OrgId` is expected, and neither can its text: `OrgId.TryParse(userText)` returns `false`.

## Installation

The family is split so a domain layer doesn't take on hosting dependencies:

| Package | Contains | Reference it from |
| --- | --- | --- |
| [`Wiaoj.Identifiers.Abstractions`](../Wiaoj.Identifiers.Abstractions/README.md) | `[Identifier]`, `ISnowflakeIdentifier<T>`, `IGuidIdentifier<T>`, `IdCodec`, `PlainIdCodec`, `AesIdCodec`, and the source generator. Depends only on `Wiaoj.Primitives`. | The domain project that declares identifiers |
| `Wiaoj.Identifiers` (this package) | `AddIdentifiers()`, `IdentifiersOptions`, and the startup codec installer. Adds `Microsoft.Extensions.DependencyInjection`, `Hosting` and `Options`. | The host / composition root |

```bash
dotnet add Domain package Wiaoj.Identifiers.Abstractions
dotnet add Api package Wiaoj.Identifiers
```

- **Namespace:** every type is in the `Wiaoj.Identifiers` namespace, including the codec choices (`UseAesCodec`, `UsePlainCodec`, `UseKeyRingCodec`). Only `AddIdentifiers` itself is in `Microsoft.Extensions.DependencyInjection`, like every `Add…` method.
- **Generator:** it comes with every package in the family. A single-project application can reference only `Wiaoj.Identifiers`.

## Setup

Choose a codec. It is installed as `IdCodec.Current` when the host starts:

```csharp
using Wiaoj.Identifiers;

// Encrypted: the text reveals nothing and forged identifiers are refused
builder.Services.AddIdentifiers().UseAesCodec();
builder.Services.Configure<IdentifiersOptions>(builder.Configuration.GetSection("Identifiers"));
```

```json
"Identifiers": { "AesKey": "<base64 of 32 random bytes, from a secret store>" }
```

```csharp
// Plain: short and readable, but reveals when each identifier was created
builder.Services.AddIdentifiers().UsePlainCodec();
```

**There is no default.** Starting without a codec, or with a missing, invalid or shorter than 16-byte key, fails at startup. To generate a key, use `Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))`.

## The two codecs

| | `PlainIdCodec` | `AesIdCodec` |
| --- | --- | --- |
| Text | `usr_` + base62 of the value (up to 11 characters) | `usr_` + key version + 22 base62 characters |
| Needs a key | No | Yes |
| Reveals creation time and volume | **Yes**: a Snowflake contains its timestamp | No |
| Refuses forged or altered text | No: any valid base62 is some identifier | Yes, except with probability 2⁻⁶⁴ |
| Refuses a `usr_` identifier re-prefixed as `org_` | Prefix is checked, but the value is still read | Yes |
| Spellings per identifier | Exactly one | Exactly one |

The plain codec is not an obfuscation. Use it where revealing creation time is acceptable, for example between internal services.

### How the AES codec works

The value is encrypted as a single AES-128 block laid out as `[first 8 bytes of HMAC-SHA256(tag key, prefix)][value, big-endian]`:

- **Keys:** the AES and HMAC keys are derived from the configured key with HKDF-SHA256, so the configured key itself is never used directly.
- **Decoding:** the codec decrypts the block and compares the tag in constant time. A made-up identifier, one written under another key, or one moved to another prefix fails this check and is refused.
- **Deterministic:** the same identifier always gives the same text.

**Changing the key changes every identifier's text.** The version character (`AesKeyVersion`, default `1`) marks which key wrote an identifier. To rotate the key without breaking issued identifiers, use [Wiaoj.Identifiers.Security](../Wiaoj.Identifiers.Security/README.md): it keys identifiers by a Wiaoj.Security key ring, writes with the current version and reads every version still in the ring.

## Where identifiers work without injecting anything

Generated identifiers use `IdCodec.Current`, so these all work without injection:

- `ToString()` and string interpolation.
- `Parse` / `TryParse` for strings, spans and UTF-8, through `IParsable<T>`, `ISpanParsable<T>` and `IUtf8SpanParsable<T>`. This means minimal API route and query binding work directly (`/users/{id}` with `UserId id`).
- `TryFormat` into `char` and UTF-8 buffers.
- System.Text.Json, as a value and as a dictionary key. The converter is reflection-free, so it works under Native AOT.
- `TypeConverter`, for configuration binding.
- Comparison by value (creation order) and `IsEmpty`.

**Rules for the codec:**
- **Install once:** the codec is installed once per process. Installing a different codec afterwards throws, because identifiers already written would no longer be readable. Installing an equivalent one (the same key and version) is allowed, so several hosts can start in one process, as in integration tests.
- **Before installation:** using an identifier before a codec is installed throws a clear `InvalidOperationException` instead of silently falling back to a default key.
- **Without a host:** call `serviceProvider.UseIdentifiers()`.
- **In tests:** override the codec for the current async flow. Parallel tests with different codecs don't affect each other:

  ```csharp
  using(IdCodec.Override(PlainIdCodec.Instance)) { ... }
  ```

- **Explicit use:** a codec can also be used directly, for tools that handle several keys: `codec.Encode(id)`, `codec.TryDecode<UserId>(text, out UserId id)`.

## ASP.NET Core and Native AOT

Minimal API route and query binding use generated `TryParse` methods, not JSON.
For JSON bodies and responses, register your application's `JsonSerializerContext`
through `ConfigureHttpJsonOptions`. Include the DTOs you send and receive in the
context (or include the ID type itself if it is the root). The generated ID
converter writes a JSON string and also handles IDs used as dictionary keys.

For Native AOT and request-delegate source generation, declare the generated IDs in
a referenced contracts project. The JSON and ASP.NET Core generators then see the
ID's compiled converter attribute and parsing APIs. Do not depend on one source
generator seeing another generator's newly emitted members in the same compilation.

```csharp
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default));

app.MapGet("/orders/{id}", (OrderId id) => id.ToString());
app.MapPost("/orders", (OrderDto dto) => dto);

// In the application; OrderId is declared in a referenced project.
[JsonSerializable(typeof(OrderDto))]
internal partial class AppJsonContext : JsonSerializerContext { }
```

For GUID/GUID v7 types declared with `Codec = IdentifierCodec.Plain`, use
`new Dictionary<OrderId, Order>(OrderId.OrdinalComparer)` to enable
`GetAlternateLookup<ReadOnlySpan<char>>()`. Text lookup accepts only the same
canonical spelling as normal parsing. The comparer never uses the host's current codec.

## Creating an identifier from a raw value

Use the generated `TryFromGuid(Guid, out TId)` to create a Guid or GuidV7
identifier without exceptions on invalid input. Both reject `Guid.Empty`;
GuidV7 also rejects GUIDs whose version is not 7. Use
`TryFromSnowflake(SnowflakeId, out TId)` for a nonzero raw Snowflake ID.
These factories assign `default` to their output on rejection. Snowflake's old
`From` and wire decoders still support the zero/empty sentinel for compatibility.
If a partial type already declares a conflicting factory, the generator leaves
that member alone; typed codec validation still follows the identifier kind.

## Passing a codec explicitly

Generated `Parse` and `ToString` follow the identifier's configured policy.
Use a codec instance directly when the caller needs to select the codec. Typed
overloads take the prefix from the ID type; a caller does not have to retype it.

```csharp
[Identifier("order", Kind = IdentifierKind.GuidV7)]
public readonly partial record struct OrderId;
```

```csharp
IdCodec codec = PlainIdCodec.Instance;
OrderId id = OrderId.New();
string text = codec.Encode(id);
bool parsed = codec.TryDecode(text.AsSpan(), out OrderId fromText);
bool parsedUtf8 = codec.TryDecode(Encoding.UTF8.GetBytes(text), out OrderId fromUtf8);
```

The same typed `Encode` and `TryDecode` methods work for Guid, GuidV7 and
Snowflake IDs through `ITypedIdentifier<TId>`. The typed decoder checks the
prefix and validates GuidV7 just like the generated parser. Explicit methods
never fall back to the ambient or plain codec when the passed codec does not
support GUIDs. The existing raw `EncodeGuid(prefix, Guid)` and
`TryDecodeGuid(prefix, text, out Guid)` APIs remain available. Identifier text
is canonical; it does not vary with culture or custom numeric format providers.

## IDE Quick Fix

On diagnostic `WIAOJID002`, a Roslyn IDE that loads package code fixes offers
**Use readonly partial record struct** for simple empty, top-level declarations.
The fix preserves the identifier attribute, the declared name, comments, and
accessibility. It does not rewrite classes, split declarations, members, primary
constructors, or other shapes that may require a design decision. The provider
ships in the Abstractions package as an IDE asset, not a runtime dependency.

## Upgrading generic Snowflake code

Replace `IIdentifier<TSelf>` with `ISnowflakeIdentifier<TSelf>` in generic constraints
and hand-written implementations. This is a breaking API rename, not a change to
`[Identifier]`, the default Snowflake kind, existing serialized text, or stored values.
The backing-kind contracts still expose different underlying values. Use
`ITypedIdentifier<TSelf>` for generic code that only calls the codec. Hand-written
implementations of exactly one of `ISnowflakeIdentifier<TSelf>` or
`IGuidIdentifier<TSelf>` do not need to add codec dispatch methods. A single
hand-written type implementing **both** contracts previously used the Snowflake
route for typed codec calls. It now needs to explicitly implement the three
`ITypedIdentifier<TSelf>` codec methods to select a backing, then be recompiled.
A plain `default` literal as the text argument is also ambiguous with both span
overloads; use a typed empty span when that input is intended.

## Declaring identifiers

```csharp
[Identifier("api_key")]
internal readonly partial record struct ApiKeyId;
```

The generator reports these as compile errors:

| Rule | Id |
| --- | --- |
| Prefix: 1–32 lowercase ASCII letters and digits, starting with a letter, with single underscores between parts | `WIAOJID001` |
| Declared as `readonly partial record struct` with no parameter list | `WIAOJID002` |
| Each prefix used by only one identifier | `WIAOJID003` |
| Not nested, not generic | `WIAOJID004` |
| Supported identifier kind | `WIAOJID005` |

For Snowflake identifiers the database stores the underlying numeric value, never the codec text. For Entity Framework Core, [Wiaoj.Identifiers.EntityFrameworkCore](../Wiaoj.Identifiers.EntityFrameworkCore/README.md) maps identifiers to `bigint` columns and generates keys.

## Replacing `OpaqueId`

`Wiaoj.Primitives.OpaqueId` and its obfuscators were removed: they looked like encryption but weren't. To migrate:

1. **Declare a type:** create an `[Identifier("…")]` type for each kind of identifier.
2. **Register a codec:** call `AddIdentifiers().UseAesCodec()` with a new random key.
3. **Plan for the text change:** existing public identifier strings change, because the construction and the key are different. Store and compare `Value`, never the text.

## GUID-backed identifiers

Snowflake remains the default. Opt in per identifier type:

```csharp
[Identifier("external", Kind = IdentifierKind.Guid)]
public readonly partial record struct ExternalId;

[Identifier("versioned", Kind = IdentifierKind.GuidV7)]
public readonly partial record struct VersionedId;
```

Both `New()` factories create version-7 values. `ExternalId.Value` is a
`System.Guid` and can store any nonempty external GUID, including v4.
`VersionedId.Value` uses `Wiaoj.Primitives.GuidV7`; both its text parser and
`FromGuid` reject non-v7 values. `FromGuid` and `ToGuid` are available on both
types for persistence and explicit integration with GUID-based APIs.

With `PlainIdCodec`, both types write `prefix_` followed by exactly 32
lowercase hexadecimal characters (GUID format `N`). Only that canonical
spelling is accepted in text, JSON, and route binding. Empty, unprefixed,
upper-case, hyphenated, and malformed values are rejected. A plain UUIDv7
reveals its creation timestamp; it is not an authorization token.

Set `Codec = IdentifierCodec.Plain` on an `[Identifier]` declaration when its public
text must always use the plain codec, regardless of the host's configured codec.
The default, `IdentifierCodec.Current`, continues to follow the host.
This is a per-type declaration, not a runtime override or an authentication setting.

The existing AES and key-ring codecs are Snowflake-only. With those codecs,
GUID formatting/parsing fails rather than silently emitting or accepting
plaintext. Use a host configured explicitly with `PlainIdCodec` for GUID-backed
identifiers until a GUID-capable protected codec is available. Existing
Snowflake text and database storage are unchanged.
