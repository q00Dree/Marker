using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using Marker.Common.Protocol.Line;

namespace Marker.Common.Protocol.Pipelines;

public sealed class PipeMarkingCodeReader : IMarkingCodeReader
{
    private const byte Lf = (byte)LineMarkingCodeFormat.Delimiter;
    private const byte Cr = (byte)LineMarkingCodeFormat.OptionalCarriageReturn;

    private readonly PipeReader _reader;
    private readonly int _maxLineBytes;
    private readonly SemaphoreSlim _gate;

    public PipeMarkingCodeReader(Stream stream, int maxLineBytes = LineMarkingCodeFormat.DefaultMaxLineBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLineBytes);

        _reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        _maxLineBytes = maxLineBytes;
        _gate = new SemaphoreSlim(1, 1);
    }

    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            return await ReadLineAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            var result = await _reader.ReadAsync(ct);

            // CancelPendingRead is only called from DisposeAsync.
            ObjectDisposedException.ThrowIf(result.IsCanceled, this);

            var buffer = result.Buffer;

            // consumed: everything up to the end of the returned line (or the skipped empty lines);
            // examined: if there is no full line yet, the whole buffer, so the next ReadAsync waits for new data.
            var consumed = buffer.Start;
            var examined = buffer.End;

            try
            {
                var found = TryTakeLine(ref buffer, out var line);
                consumed = buffer.Start;

                if (found)
                {
                    examined = consumed;
                    return line;
                }

                if (buffer.Length > _maxLineBytes + 1) throw LineTooLong();

                if (result.IsCompleted)
                {
                    return buffer.IsEmpty
                        ? null
                        : throw new InvalidDataException(
                            $"Connection closed in the middle of a message ({buffer.Length} bytes without delimiter).");
                }
            }
            finally
            {
                _reader.AdvanceTo(consumed, examined);
            }
        }
    }

    /// <summary>Takes the first non-empty line and moves <paramref name="buffer"/> past it.</summary>
    private bool TryTakeLine(ref ReadOnlySequence<byte> buffer, out string? line)
    {
        while (true)
        {
            var delimiter = buffer.PositionOf(Lf);
            if (delimiter is null)
            {
                line = null;
                return false;
            }

            var content = TrimTrailingCr(buffer.Slice(0, delimiter.Value));
            if (content.Length > _maxLineBytes) throw LineTooLong();

            buffer = buffer.Slice(buffer.GetPosition(1, delimiter.Value));

            if (content.Length > 0)
            {
                line = LineMarkingCodeFormat.Encoding.GetString(content);
                return true;
            }
        }
    }

    private static ReadOnlySequence<byte> TrimTrailingCr(ReadOnlySequence<byte> line)
    {
        if (line.IsEmpty) return line;

        var last = line.Slice(line.Length - 1);
        return last.FirstSpan[0] == Cr ? line.Slice(0, line.Length - 1) : line;
    }

    private InvalidDataException LineTooLong() =>
        new($"Message exceeds the maximum length of {_maxLineBytes} bytes.");

    #region Disposable
    private int _disposed;
    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        // Wakes up a ReadAsync that is waiting for data, so the gate is released quickly.
        _reader.CancelPendingRead();

        await _gate.WaitAsync();
        try
        {
            await _reader.CompleteAsync();
        }
        finally
        {
            _gate.Release();
        }
    }
    #endregion
}
