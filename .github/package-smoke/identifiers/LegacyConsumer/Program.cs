using System.Runtime;
using Wiaoj.Identifiers;
using Wiaoj.Primitives.Snowflake;

IdCodec codec = PlainIdCodec.Instance;
if(args is ["--old-dual"]) {
    CheckOldTypedCalls(codec, new OldDualId(new(61)), "old_dual_snow_z");
    Console.WriteLine("The original typed codec chose Snowflake for an old dual-backing identifier.");
    return;
}

if(args is ["--new-dual"]) {
    try {
        CheckOldTypedCalls(codec, new OldDualId(new(61)), "old_dual_snow_z");
    }
    catch(AmbiguousImplementationException) {
        Console.WriteLine("The unrecompiled dual-backing type needs an explicit typed codec implementation.");
        return;
    }

    throw new InvalidOperationException("An old dual-backing type unexpectedly inferred a typed codec.");
}

CheckOldTypedCalls(codec, OldGeneratedId.From(new(61)), "abc_z");
CheckOldTypedCalls(codec, new OldHandwrittenId(new(61)), "old_z");

Guid raw = new("01890abc-1234-4def-8fed-123456789abc");
OldGuidId guid = OldGuidId.FromGuid(raw);
string encodedGuid = codec.EncodeGuid(ReadGuidPrefix<OldGuidId>(), guid.ToGuid());
if(encodedGuid != "old_guid_01890abc12344def8fed123456789abc" ||
   !codec.TryDecodeGuid(ReadGuidPrefix<OldGuidId>(), encodedGuid, out Guid decoded) || decoded != raw)
    throw new InvalidOperationException("The old GUID call no longer works.");

Console.WriteLine("Existing compiled Identifier calls still work.");

static void CheckOldTypedCalls<TId>(IdCodec codec, TId id, string expected) where TId : struct, ISnowflakeIdentifier<TId> {
    if(codec.Encode(id) != expected || !codec.TryDecode(expected.AsSpan(), out TId decoded) ||
       !EqualityComparer<TId>.Default.Equals(id, decoded))
        throw new InvalidOperationException("The old compiled generic Snowflake calls no longer work.");
}

static string ReadGuidPrefix<TId>() where TId : struct, IGuidIdentifier<TId> => TId.Prefix;

[Identifier("abc")]
internal readonly partial record struct OldGeneratedId;

internal readonly record struct OldHandwrittenId(SnowflakeId Value) : ISnowflakeIdentifier<OldHandwrittenId> {
    static string ISnowflakeIdentifier<OldHandwrittenId>.Prefix => "old";

    public static OldHandwrittenId From(SnowflakeId value) => new(value);
}

internal readonly record struct OldGuidId(Guid Value) : IGuidIdentifier<OldGuidId> {
    static string IGuidIdentifier<OldGuidId>.Prefix => "old_guid";

    public static OldGuidId New() => new(Guid.CreateVersion7());

    public static OldGuidId FromGuid(Guid value) => new(value);

    public Guid ToGuid() => this.Value;
}

internal readonly record struct OldDualId(SnowflakeId Value) : ISnowflakeIdentifier<OldDualId>, IGuidIdentifier<OldDualId> {
    static string ISnowflakeIdentifier<OldDualId>.Prefix => "old_dual_snow";
    static string IGuidIdentifier<OldDualId>.Prefix => "old_dual_guid";

    public static OldDualId From(SnowflakeId value) => new(value);

    public static OldDualId New() => new(new(61));

    public static OldDualId FromGuid(Guid value) => new(new(61));

    public Guid ToGuid() => new("01890abc-1234-4def-8fed-123456789abc");
}
