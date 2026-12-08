namespace Wiaoj.Identifiers.Generators;

/// <summary>Writes the members of one identifier.</summary>
internal static class IdentifierEmitter {
    public static string Emit(IdentifierTarget target) {
        string name = target.Name;
        string access = target.Accessibility;
        string namespaceLine = target.Namespace.Length == 0 ? "" : $"namespace {target.Namespace};";

        const string guid = "global::System.Guid";
        const string guidV7 = "global::Wiaoj.Primitives.GuidV7";
        const string snowflake = "global::Wiaoj.Primitives.Snowflake.SnowflakeId";
        bool isGuid = target.Kind != IdentifierValueKind.Snowflake;
        bool isStrict = target.Kind == IdentifierValueKind.GuidV7;
        string valueType = isStrict ? guidV7 : isGuid ? guid : snowflake;
        string interfaceName = isGuid ? "IGuidIdentifier" : "ISnowflakeIdentifier";
        bool usePlain = target.Codec == IdentifierCodecKind.Plain;
        string codecExpression = usePlain
            ? "global::Wiaoj.Identifiers.PlainIdCodec.Instance"
            : "global::Wiaoj.Identifiers.IdCodec.Current";
        string codecDoc = usePlain ? "global::Wiaoj.Identifiers.PlainIdCodec" : "global::Wiaoj.Identifiers.IdCodec.Current";
        string codecSuffix = isGuid ? "Guid" : "";
        string codecMember = isStrict ? "Value.ToGuid()" : "Value";
        string codecValue = "this." + codecMember;
        string comparisonValue = isGuid ? "Value" : "Value.Value";
        string emptyCheck = isGuid ? $"{codecValue} == {guid}.Empty" : "this.Value.Value == 0";
        string newValue = isStrict ? $"{guidV7}.Create()" : isGuid ? $"{guidV7}.Create().ToGuid()" : $"{snowflake}.NewId()";
        string parsedType = isGuid ? guid : snowflake;
        string parsedValue = isStrict ? $"({guidV7})value" : "value";
        string validateParsed = isStrict ? " && value.Version == 7" : "";
        string description = isGuid ? "GUID" : "Snowflake";
        string debuggerValue = "{Prefix,nq}: {" + comparisonValue + "}";
        string emptyDescription = isGuid ? "empty" : "zero";
        string guidTryFromBody = $$"""
{
        if(value == {{guid}}.Empty{{(isStrict ? " || value.Version != 7" : "")}}) {
            identifier = default;
            return false;
        }

        identifier = new({{parsedValue}});
        return true;
    }
""";
        string rawTryFrom = target.HasRawTryFromCollision ? "" : isGuid ? $$"""

    /// <summary>Attempts to create an identifier from a non-empty raw GUID accepted by this identifier kind.</summary>
    public static bool TryFromGuid({{guid}} value, out {{name}} identifier) {{guidTryFromBody}}
""" : $$"""

    /// <summary>Attempts to create an identifier from a non-empty raw Snowflake value.</summary>
    public static bool TryFromSnowflake({{snowflake}} value, out {{name}} identifier) {
        if(value.Value == 0) {
            identifier = default;
            return false;
        }

        identifier = new(value);
        return true;
    }
""";
        // A consumer's pre-existing public method never controls explicit codec validation.
        string guidCodecTryFrom = target.HasRawTryFromCollision ? guidTryFromBody : "=> TryFromGuid(value, out identifier);";

        string valueMembers = isGuid ? $$"""

    /// <summary>Gets the underlying {{description}}.</summary>
    public {{valueType}} Value { get; } = ValidateValue(Value);

    /// <summary>Returns the raw GUID.</summary>
    public {{guid}} ToGuid() => {{codecValue}};

    /// <summary>Creates an identifier from its raw GUID, validating the identifier kind.</summary>
    public static {{name}} FromGuid({{guid}} value) => new({{parsedValue}});

    static bool global::Wiaoj.Identifiers.{{interfaceName}}<{{name}}>.TryFromGuid({{guid}} value, out {{name}} identifier) {{guidCodecTryFrom}}

    private static {{valueType}} ValidateValue({{valueType}} value) {
        if({{(isStrict ? "value.ToGuid()" : "value")}} == {{guid}}.Empty) {
            throw new global::System.ArgumentException("A GUID identifier cannot be empty.", nameof(value));
        }

        return value;
    }
""" : "";

        string alternateComparer = usePlain && isGuid ? $$"""

    /// <summary>Compares identifiers by value and supports lookup with canonical identifier text without creating a string.</summary>
    public static global::System.Collections.Generic.IEqualityComparer<{{name}}> OrdinalComparer { get; } = new OrdinalTextComparer();

    private sealed class OrdinalTextComparer :
        global::System.Collections.Generic.IEqualityComparer<{{name}}>,
        global::System.Collections.Generic.IAlternateEqualityComparer<global::System.ReadOnlySpan<char>, {{name}}> {
        public bool Equals({{name}} left, {{name}} right) => left == right;

        public int GetHashCode({{name}} value) => value.GetHashCode();

        public bool Equals(global::System.ReadOnlySpan<char> text, {{name}} value) =>
            TryParse(text, out {{name}} parsed) && parsed == value;

        public int GetHashCode(global::System.ReadOnlySpan<char> text) =>
            TryParse(text, out {{name}} parsed) ? parsed.GetHashCode() : 0;

        public {{name}} Create(global::System.ReadOnlySpan<char> text) => Parse(text);
    }
""" : "";

        return $$"""
// <auto-generated/>
#nullable enable

{{namespaceLine}}

[global::System.CodeDom.Compiler.GeneratedCode("Wiaoj.Identifiers.Generators", "1.0.0")]
[global::System.Diagnostics.DebuggerDisplay("{{debuggerValue}}")]
[global::System.Text.Json.Serialization.JsonConverter(typeof({{name}}.{{name}}JsonConverter))]
[global::System.ComponentModel.TypeConverter(typeof({{name}}.{{name}}TypeConverter))]
{{access}} readonly partial record struct {{name}}({{valueType}} Value) :
    global::Wiaoj.Identifiers.{{interfaceName}}<{{name}}>,
    global::System.IComparable<{{name}}>,
    global::System.IComparable,
    global::System.ISpanFormattable,
    global::System.IUtf8SpanFormattable,
    global::System.IParsable<{{name}}>,
    global::System.ISpanParsable<{{name}}>,
    global::System.IUtf8SpanParsable<{{name}}>,
    global::System.Numerics.IComparisonOperators<{{name}}, {{name}}, bool> {

    /// <summary>The prefix written before every <see cref="{{name}}"/>.</summary>
    public const string Prefix = "{{target.Prefix}}";

    static string global::Wiaoj.Identifiers.{{interfaceName}}<{{name}}>.Prefix => Prefix;

{{valueMembers}}
{{rawTryFrom}}
{{alternateComparer}}
    /// <summary>The identifier whose value is {{emptyDescription}}.</summary>
    public static readonly {{name}} Empty = default;

    /// <summary>Gets whether the value is {{emptyDescription}}.</summary>
    public bool IsEmpty => {{emptyCheck}};

    /// <summary>Creates a new identifier from a new {{description}} value.</summary>
    public static {{name}} New() => new({{newValue}});

    /// <summary>Creates an identifier from its underlying {{description}} value.</summary>
    public static {{name}} From({{valueType}} value) => new(value);

    /// <summary>Returns the identifier as text, written by <see cref="{{codecDoc}}"/>.</summary>
    public override string ToString() => {{codecExpression}}.Encode{{codecSuffix}}(Prefix, {{codecValue}});

    /// <inheritdoc cref="ToString()"/>
    public string ToString(string? format, global::System.IFormatProvider? formatProvider) => this.ToString();

    public bool TryFormat(global::System.Span<char> destination, out int charsWritten, global::System.ReadOnlySpan<char> format, global::System.IFormatProvider? provider) =>
        {{codecExpression}}.TryEncode{{codecSuffix}}(Prefix, {{codecValue}}, destination, out charsWritten);

    public bool TryFormat(global::System.Span<byte> utf8Destination, out int bytesWritten, global::System.ReadOnlySpan<char> format, global::System.IFormatProvider? provider) {
        global::Wiaoj.Identifiers.IdCodec codec = {{codecExpression}};
        global::System.Span<char> chars = stackalloc char[codec.GetMaxEncoded{{codecSuffix}}Length(Prefix)];

        // Identifiers are ASCII, so each character is one UTF-8 byte.
        if(!codec.TryEncode{{codecSuffix}}(Prefix, {{codecValue}}, chars, out int written) || utf8Destination.Length < written) {
            bytesWritten = 0;
            return false;
        }

        for(int i = 0; i < written; i++) {
            utf8Destination[i] = (byte)chars[i];
        }

        bytesWritten = written;
        return true;
    }

    /// <summary>Reads an identifier written by <see cref="{{codecDoc}}"/>.</summary>
    /// <exception cref="global::System.FormatException">The text is not a valid <see cref="{{name}}"/>.</exception>
    public static {{name}} Parse(string s) {
        global::System.ArgumentNullException.ThrowIfNull(s);
        return Parse(global::System.MemoryExtensions.AsSpan(s));
    }

    /// <inheritdoc cref="Parse(string)"/>
    public static {{name}} Parse(global::System.ReadOnlySpan<char> s) =>
        TryParse(s, out {{name}} result) ? result : throw new global::System.FormatException("The text is not a valid {{name}}.");

    /// <inheritdoc cref="Parse(string)"/>
    public static {{name}} Parse(global::System.ReadOnlySpan<byte> utf8Text) =>
        TryParse(utf8Text, out {{name}} result) ? result : throw new global::System.FormatException("The text is not a valid {{name}}.");

    /// <summary>Reads an identifier written by <see cref="{{codecDoc}}"/>, without throwing.</summary>
    public static bool TryParse([global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, out {{name}} result) {
        if(s is null) {
            result = default;
            return false;
        }

        return TryParse(global::System.MemoryExtensions.AsSpan(s), out result);
    }

    /// <inheritdoc cref="TryParse(string, out {{name}})"/>
    public static bool TryParse(global::System.ReadOnlySpan<char> s, out {{name}} result) {
        bool parsed = {{codecExpression}}.TryDecode{{codecSuffix}}(Prefix, s, out {{parsedType}} value){{validateParsed}};
        result = parsed ? new({{parsedValue}}) : default;
        return parsed;
    }

    /// <inheritdoc cref="TryParse(string, out {{name}})"/>
    public static bool TryParse(global::System.ReadOnlySpan<byte> utf8Text, out {{name}} result) {
        bool parsed = {{codecExpression}}.TryDecode{{codecSuffix}}(Prefix, utf8Text, out {{parsedType}} value){{validateParsed}};
        result = parsed ? new({{parsedValue}}) : default;
        return parsed;
    }

    static {{name}} global::System.IParsable<{{name}}>.Parse(string s, global::System.IFormatProvider? provider) => Parse(s);

    static bool global::System.IParsable<{{name}}>.TryParse([global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? s, global::System.IFormatProvider? provider, out {{name}} result) => TryParse(s, out result);

    static {{name}} global::System.ISpanParsable<{{name}}>.Parse(global::System.ReadOnlySpan<char> s, global::System.IFormatProvider? provider) => Parse(s);

    static bool global::System.ISpanParsable<{{name}}>.TryParse(global::System.ReadOnlySpan<char> s, global::System.IFormatProvider? provider, out {{name}} result) => TryParse(s, out result);

    static {{name}} global::System.IUtf8SpanParsable<{{name}}>.Parse(global::System.ReadOnlySpan<byte> utf8Text, global::System.IFormatProvider? provider) => Parse(utf8Text);

    static bool global::System.IUtf8SpanParsable<{{name}}>.TryParse(global::System.ReadOnlySpan<byte> utf8Text, global::System.IFormatProvider? provider, out {{name}} result) => TryParse(utf8Text, out result);

    /// <summary>Compares by the underlying {{description}} value.</summary>
    public int CompareTo({{name}} other) => this.{{comparisonValue}}.CompareTo(other.{{comparisonValue}});

    public int CompareTo(object? obj) => obj switch {
        null => 1,
        {{name}} other => this.CompareTo(other),
        _ => throw new global::System.ArgumentException("The object is not a {{name}}.", nameof(obj))
    };

    public static bool operator <({{name}} left, {{name}} right) => left.CompareTo(right) < 0;

    public static bool operator <=({{name}} left, {{name}} right) => left.CompareTo(right) <= 0;

    public static bool operator >({{name}} left, {{name}} right) => left.CompareTo(right) > 0;

    public static bool operator >=({{name}} left, {{name}} right) => left.CompareTo(right) >= 0;

    /// <summary>Writes <see cref="{{name}}"/> as a JSON string, also as a dictionary key. Reflection-free, for Native AOT.</summary>
    {{access}} sealed class {{name}}JsonConverter : global::System.Text.Json.Serialization.JsonConverter<{{name}}> {
        public override {{name}} Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type typeToConvert, global::System.Text.Json.JsonSerializerOptions options) {
            if(reader.TokenType != global::System.Text.Json.JsonTokenType.String) {
                throw new global::System.Text.Json.JsonException("A {{name}} must be a JSON string.");
            }

            return ReadText(ref reader);
        }

        public override void Write(global::System.Text.Json.Utf8JsonWriter writer, {{name}} value, global::System.Text.Json.JsonSerializerOptions options) {
            WriteText(writer, value, asPropertyName: false);
        }

        public override {{name}} ReadAsPropertyName(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type typeToConvert, global::System.Text.Json.JsonSerializerOptions options) {
            return ReadText(ref reader);
        }

        public override void WriteAsPropertyName(global::System.Text.Json.Utf8JsonWriter writer, {{name}} value, global::System.Text.Json.JsonSerializerOptions options) {
            WriteText(writer, value, asPropertyName: true);
        }

        private const int StackBufferLimit = 128;

        private static void WriteText(global::System.Text.Json.Utf8JsonWriter writer, {{name}} value, bool asPropertyName) {
            global::Wiaoj.Identifiers.IdCodec codec = {{codecExpression}};
            int length = codec.GetMaxEncoded{{codecSuffix}}Length(Prefix);

            if(length is > 0 and <= StackBufferLimit) {
                global::System.Span<char> text = stackalloc char[length];
                if(codec.TryEncode{{codecSuffix}}(Prefix, value.{{codecMember}}, text, out int written)) {
                    WriteEncodedText(writer, text[..written], asPropertyName);
                    return;
                }
            }

            // Preserve the configured codec's existing behavior for unsupported, malformed or large values.
            WriteEncodedText(writer, global::System.MemoryExtensions.AsSpan(codec.Encode{{codecSuffix}}(Prefix, value.{{codecMember}})), asPropertyName);
        }

        private static void WriteEncodedText(
            global::System.Text.Json.Utf8JsonWriter writer, global::System.ReadOnlySpan<char> text, bool asPropertyName) {
            if(asPropertyName) {
                writer.WritePropertyName(text);
            } else {
                writer.WriteStringValue(text);
            }
        }

        private static {{name}} ReadText(ref global::System.Text.Json.Utf8JsonReader reader) {
            bool parsed = reader.HasValueSequence || reader.ValueIsEscaped
                ? TryParse(reader.GetString(), out {{name}} result)
                : TryParse(reader.ValueSpan, out result);

            return parsed ? result : throw new global::System.Text.Json.JsonException("The value is not a valid {{name}}.");
        }
    }

    /// <summary>Converts <see cref="{{name}}"/> to and from its text, for configuration binding and model binding.</summary>
    {{access}} sealed class {{name}}TypeConverter : global::System.ComponentModel.TypeConverter {
        public override bool CanConvertFrom(global::System.ComponentModel.ITypeDescriptorContext? context, global::System.Type sourceType) =>
            sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

        public override bool CanConvertTo(global::System.ComponentModel.ITypeDescriptorContext? context, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] global::System.Type? destinationType) =>
            destinationType == typeof(string) || base.CanConvertTo(context, destinationType);

        public override object? ConvertFrom(global::System.ComponentModel.ITypeDescriptorContext? context, global::System.Globalization.CultureInfo? culture, object value) =>
            value is string text ? Parse(text) : base.ConvertFrom(context, culture, value);

        public override object? ConvertTo(global::System.ComponentModel.ITypeDescriptorContext? context, global::System.Globalization.CultureInfo? culture, object? value, global::System.Type destinationType) =>
            value is {{name}} id && destinationType == typeof(string) ? id.ToString() : base.ConvertTo(context, culture, value, destinationType);
    }
}
""";
    }
}
