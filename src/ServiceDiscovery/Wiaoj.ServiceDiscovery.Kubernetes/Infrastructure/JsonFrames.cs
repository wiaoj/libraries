using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Wiaoj.ServiceDiscovery.Kubernetes;

internal sealed class JsonFrames(Stream stream, int maxBytes) : IDisposable {
    private readonly byte[] _chunk = ArrayPool<byte>.Shared.Rent(8192);
    private readonly ArrayBufferWriter<byte> _frame = new();
    private int _offset;
    private int _length;

    internal async ValueTask<ReadOnlyMemory<byte>?> ReadAsync(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        _frame.Clear();
        while (true) {
            if (_offset == _length) {
                _length = await stream.ReadAsync(_chunk, ct).ConfigureAwait(false);
                _offset = 0;
                if (_length == 0) {
                    if (_frame.WrittenCount == 0)
                        return null;
                    throw new InvalidDataException("Kubernetes watch returned an incomplete frame.");
                }
            }

            int newline = Array.IndexOf(_chunk, (byte)'\n', _offset, _length - _offset);
            int end = newline == -1 ? _length : newline;
            int count = end - _offset;
            if (_frame.WrittenCount + count > maxBytes)
                throw new InvalidDataException("Kubernetes watch frame exceeds its size limit.");
            _chunk.AsSpan(_offset, count).CopyTo(_frame.GetSpan(count));
            _frame.Advance(count);
            _offset = newline == -1 ? end : end + 1;
            if (newline != -1) {
                int length = _frame.WrittenCount;
                if (length != 0 && _frame.WrittenSpan[length - 1] == (byte)'\r')
                    length--;
                if (length != 0)
                    return _frame.WrittenMemory[..length];
                _frame.Clear();
            }
        }
    }

    public void Dispose() => ArrayPool<byte>.Shared.Return(_chunk);
}
