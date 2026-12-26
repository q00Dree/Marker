using System.IO.Pipelines;
using Marker.Common.Protocol.Line;

namespace Marker.Common.Protocol.Pipelines;

public sealed class PipeMarkingCodeWriter : IMarkingCodeWriter
{
    private const byte Lf = (byte)LineMarkingCodeFormat.Delimiter;

    private readonly PipeWriter _writer;
    private readonly SemaphoreSlim _gate;

    public PipeMarkingCodeWriter(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        _writer = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        _gate = new SemaphoreSlim(1, 1);
    }

    public async Task WriteAsync(string code, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

            var encoding = LineMarkingCodeFormat.Encoding;

            // Encode straight into the pipe's buffer: no intermediate byte[] or StreamWriter char buffer.
            var span = _writer.GetSpan(encoding.GetByteCount(code) + 1);
            var written = encoding.GetBytes(code, span);
            span[written] = Lf;
            _writer.Advance(written + 1);

            await _writer.FlushAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    #region Disposable
    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        await _gate.WaitAsync();
        try
        {
            await _writer.CompleteAsync();
        }
        finally
        {
            _gate.Release();
        }
    }
    #endregion
}
