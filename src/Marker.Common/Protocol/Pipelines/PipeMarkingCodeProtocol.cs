namespace Marker.Common.Protocol.Pipelines;

public sealed class PipeMarkingCodeProtocol : IMarkingCodeProtocol
{
    public IMarkingCodeReader CreateReader(Stream stream) => new PipeMarkingCodeReader(stream);
    public IMarkingCodeWriter CreateWriter(Stream stream) => new PipeMarkingCodeWriter(stream);
}
