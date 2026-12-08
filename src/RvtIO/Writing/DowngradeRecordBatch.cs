using System.Buffers.Binary;
using System.Runtime.InteropServices;
using RvtIO.Parsing;

namespace RvtIO.Writing;

internal static class DowngradeRecordBatch
{
    internal const int InputLimit = 2 << 20;
    internal const int OutputLimit = 4 << 20;
    internal const int EventLimit = 8192;

    internal enum Operation { Rewrite, Inspect, InspectWithReferences, SetDropped }

    internal interface IQueue
    {
        int Capacity { get; }
        bool Configure(byte[] source, byte[] target, byte[] latest, ulong[] dropped, int sourceWidth, int release);
        bool SetDropped(ulong[] dropped);
        int Submit(ReadOnlySpan<byte> input, Operation operation);
        int Collect(int ticket, Span<byte> output);
    }

    internal sealed class Converter
    {
        private readonly R22Transcoder _transcoder;
        private readonly Func<ReadOnlyMemory<byte>, byte[], byte[]?>? _tagFixer;

        internal Converter(byte[] source, byte[] target, byte[] latest, ulong[] dropped, int sourceWidth, int release)
        {
            var from = TfSchemaReader.Parse(source);
            var to = TfSchemaReader.Parse(target);
            var entities = latest.Length == 0 ? null : EntitySchemaReader.Read(latest, from);
            _transcoder = new(from, to, sourceWidth, entities, downgradeRelease: release);
            _transcoder.SetDroppedElementIds(dropped.ToHashSet());
            _tagFixer = TagCellRewriter.Create(from, to, entities, sourceWidth);
        }

        internal byte[] Rewrite(byte[] input)
        {
            if (input.Length > InputLimit) throw new InvalidDataException("Record batch exceeds the input limit.");
            using var output = new MemoryStream(input.Length);
            Span<byte> prefix = stackalloc byte[sizeof(int)];
            int position = 0;
            while (position < input.Length)
            {
                if (!ReadLength(input, ref position, out int length))
                    throw new InvalidDataException("Truncated record batch.");
                var body = RewritePayload(input.AsMemory(position, length), _transcoder, _tagFixer);
                if (output.Length + sizeof(int) + body.Length > OutputLimit) return [];
                BinaryPrimitives.WriteInt32LittleEndian(prefix, body.Length);
                output.Write(prefix);
                output.Write(body);
                position += length;
            }
            return output.ToArray();
        }

        internal void SetDropped(ulong[] dropped) => _transcoder.SetDroppedElementIds(dropped.ToHashSet());

        internal byte[] Inspect(byte[] input, bool includeReferences)
        {
            if (input.Length > InputLimit) throw new InvalidDataException("Record batch exceeds the input limit.");
            var references = includeReferences ? new R22Transcoder.DropReferenceLog(OutputLimit / sizeof(ulong)) : null;
            using var output = new MemoryStream();
            Span<byte> header = stackalloc byte[sizeof(int) + 1];
            int position = 0;
            while (position < input.Length)
            {
                if (!ReadLength(input, ref position, out int length))
                    throw new InvalidDataException("Truncated record batch.");
                var raw = input.AsMemory(position, length);
                R22Transcoder.DropReferenceLog.Range? proof = null;
                bool writable = references is null ? _transcoder.CanRewritePayload(raw)
                    : _transcoder.PayloadWithDropReferences(raw, references, out proof, materialize: false) is not null;
                var ids = proof is { } range ? MemoryMarshal.AsBytes(references!.Values(range)) : [];
                if (output.Length + header.Length + ids.Length > OutputLimit) return [];
                BinaryPrimitives.WriteInt32LittleEndian(header, 1 + ids.Length);
                header[^1] = writable ? proof is null ? (byte)1 : (byte)2 : (byte)0;
                output.Write(header);
                output.Write(ids);
                position += length;
            }
            return output.ToArray();
        }
    }

    internal static byte[] RewritePayload(ReadOnlyMemory<byte> raw, R22Transcoder transcoder,
        Func<ReadOnlyMemory<byte>, byte[], byte[]?>? tagFixer, byte[]? cached = null) =>
        FinishPayload(raw, cached ?? ConvertPayload(raw, transcoder), tagFixer);

    internal static byte[]? ConvertPayload(ReadOnlyMemory<byte> raw, R22Transcoder transcoder) =>
        raw.Length >= sizeof(ushort) ? transcoder.Payload(raw) : null;

    internal static byte[] FinishPayload(ReadOnlyMemory<byte> raw, byte[]? converted,
        Func<ReadOnlyMemory<byte>, byte[], byte[]?>? tagFixer)
    {
        if (converted != null) return tagFixer?.Invoke(raw, converted) ?? converted;

        // Keep opaque bytes behind the unknown class tag when the object cannot be translated.
        converted = new byte[Math.Max(sizeof(ushort), raw.Length)];
        if (raw.Length >= sizeof(ushort)) raw.Span[sizeof(ushort)..].CopyTo(converted.AsSpan(sizeof(ushort)));
        BinaryPrimitives.WriteUInt16LittleEndian(converted, R22Transcoder.UnknownTag);
        return converted;
    }

    internal static bool ReadLength(ReadOnlySpan<byte> bytes, ref int position, out int length)
    {
        length = 0;
        if (bytes.Length - position < sizeof(int)) return false;
        length = BinaryPrimitives.ReadInt32LittleEndian(bytes[position..]);
        position += sizeof(int);
        return length >= 0 && length <= bytes.Length - position;
    }
}
