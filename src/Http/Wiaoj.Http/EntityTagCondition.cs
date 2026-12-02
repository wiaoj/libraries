using System.Collections;
using Wiaoj.Http.Internal;

namespace Wiaoj.Http;

/// <summary>A wildcard or a nonempty, ordered ETag list. Duplicates and tag strength are retained.</summary>
public sealed class EntityTagCondition : IReadOnlyList<EntityTag> {
    private readonly EntityTag[] _tags;
    private readonly string _formatted;
    private EntityTagCondition(EntityTag[] tags, string formatted) { _tags = tags; _formatted = formatted; }
    public static EntityTagCondition Any { get; } = new([], HttpSyntax.Wildcard);
    public bool IsAny => ReferenceEquals(this, Any);
    public static EntityTagCondition Of(params ReadOnlySpan<EntityTag> tags) => Of(HttpInputLimits.Unlimited, tags);
    public static EntityTagCondition Of(HttpInputLimits limits, params ReadOnlySpan<EntityTag> tags) {
        ArgumentNullException.ThrowIfNull(limits);
        if(tags.IsEmpty) throw new ArgumentException("A condition requires at least one entity-tag.", nameof(tags));
        long length = (tags.Length - 1L) * HttpSyntax.ListDelimiter.Length;
        foreach(var tag in tags) {
            if(tag.IsEmpty) throw new ArgumentException("A default entity-tag cannot be used in a condition.", nameof(tags));
            length += tag.GetFormattedLength();
        }
        if(!limits.Allows(length, tags.Length) || length > int.MaxValue) throw new ArgumentException("HTTP output exceeds configured limits.", nameof(tags));
        var copy = tags.ToArray();
        string formatted = string.Create((int)length, copy, static (output, values) => {
            int offset = 0;
            foreach(var value in values) {
                if(offset > 0) { HttpSyntax.ListDelimiter.AsSpan().CopyTo(output[offset..]); offset += HttpSyntax.ListDelimiter.Length; }
                value.TryFormat(output[offset..], out int written); offset += written;
            }
        });
        return new(copy, formatted);
    }
    /// <summary>Any has zero listed tags, but is a present wildcard condition, not an empty list.</summary>
    public int Count => _tags.Length;
    public EntityTag this[int index] => _tags[index];
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
    public IEnumerator<EntityTag> GetEnumerator() => ((IEnumerable<EntityTag>)_tags).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
