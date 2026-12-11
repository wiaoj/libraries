using System.Diagnostics.CodeAnalysis;
using Wiaoj.Http;

namespace Wiaoj.Samples.Http.AspNetCore;

/// <summary>A process-local demonstration of an atomic revision check and write.</summary>
internal sealed class DemoDocumentStore {
    private readonly object _gate = new();
    private readonly Dictionary<string, DocumentSnapshot> _documents = new(StringComparer.Ordinal);
    private long _revision;

    public DocumentSnapshot? Read(string id) {
        lock(_gate) return _documents.GetValueOrDefault(id);
    }

    public bool TryWrite(string id, long? expectedRevision, byte[] content, [NotNullWhen(true)] out DocumentSnapshot? saved) {
        lock(_gate) {
            saved = null;
            if(_documents.GetValueOrDefault(id)?.Revision != expectedRevision) return false;
            // Copy caller-owned bytes. A snapshot is never changed after publication.
            saved = new(content.ToArray(), checked(++_revision));
            _documents[id] = saved;
            return true;
        }
    }
}

internal sealed class DocumentSnapshot(byte[] content, long revision) {
    public byte[] Content { get; } = content;
    public long Revision { get; } = revision;
    public EntityTag Tag { get; } = EntityTag.Strong("document-" + revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public HttpRepresentation Representation => HttpRepresentation.Existing(Tag);
}
