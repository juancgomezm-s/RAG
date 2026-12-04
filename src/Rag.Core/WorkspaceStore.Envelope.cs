using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    // Keep one immutable UTF-8 snapshot, in small blocks, rather than a UTF-16
    // payload, an escaped envelope string and another complete envelope byte array.
    internal sealed class StatePayload(long maximumBytes = MaxStateBytes) : Stream
    {
        private const int BlockSize = 65536;
        private readonly List<byte[]> _blocks = [];
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _length, _read;
        private bool _sealed;
        internal string Digest { get; private set; } = "";
        public override bool CanRead => _sealed;
        public override bool CanWrite => !_sealed;
        public override bool CanSeek => false;
        public override long Length => _length;
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Wire.Require(!_sealed, "La instantánea de estado ya está sellada.");
            Wire.Require(maximumBytes is > 0 and <= MaxStateBytes && buffer.Length <= maximumBytes - _length,
                "El estado supera el tamaño soportado; no se guarda parcialmente.");
            _hash.AppendData(buffer);
            while (!buffer.IsEmpty)
            {
                var offset = (int)(_length % BlockSize);
                if (offset == 0) _blocks.Add(new byte[BlockSize]);
                var count = Math.Min(BlockSize - offset, buffer.Length);
                buffer[..count].CopyTo(_blocks[^1].AsSpan(offset));
                _length += count; buffer = buffer[count..];
            }
        }
        internal void Seal()
        {
            Wire.Require(!_sealed, "La instantánea de estado ya está sellada.");
            Digest = Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant(); _sealed = true;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            Wire.Require(_sealed, "La instantánea de estado todavía no está sellada.");
            var copied = 0;
            while (!buffer.IsEmpty && _read < _length)
            {
                var block = (int)(_read / BlockSize); var offset = (int)(_read % BlockSize);
                var count = (int)Math.Min(Math.Min(buffer.Length, BlockSize - offset), _length - _read);
                _blocks[block].AsSpan(offset, count).CopyTo(buffer);
                copied += count; _read += count; buffer = buffer[count..];
            }
            return copied;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { _hash.Dispose(); _blocks.Clear(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class EnvelopeOutput(Stream target, long maximumBytes = MaxStateBytes) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _length;
        public override bool CanRead => false;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() => target.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Wire.Require(maximumBytes is > 0 and <= MaxStateBytes && buffer.Length <= maximumBytes - _length,
                "El estado supera el tamaño soportado; no se guarda parcialmente.");
            target.Write(buffer); _hash.AppendData(buffer); _length += buffer.Length;
        }
        internal string Digest() => Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _hash.Dispose(); // The caller owns the file and flushes it to disk.
            base.Dispose(disposing);
        }
    }

    internal static string WriteEnvelope(StatePayload payload, Stream target)
    {
        // Obtain punctuation/indentation/encoding from the existing contract, on a tiny envelope.
        var empty = Wire.Encode(new Envelope(1, payload.Digest, ""));
        var split = empty.LastIndexOf("\"\"", StringComparison.Ordinal);
        Wire.Require(split >= 0, "No se pudo preparar la envoltura del estado.");
        using var output = new EnvelopeOutput(target);
        output.Write(Encoding.UTF8.GetBytes(empty[..(split + 1)]));
        using var reader = new StreamReader(payload, new UTF8Encoding(false, true),
            detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
        var chars = new char[8193]; var carry = 0;
        while (true)
        {
            var read = reader.Read(chars.AsSpan(carry, 8192));
            if (read == 0)
            {
                Wire.Require(carry == 0, "La instantánea contiene Unicode incompleto.");
                break;
            }
            var total = read + carry;
            carry = char.IsHighSurrogate(chars[total - 1]) ? 1 : 0;
            var count = total - carry;
            if (count > 0) output.Write(JsonEncodedText.Encode(chars.AsSpan(0, count), Wire.Json.Encoder).EncodedUtf8Bytes);
            if (carry != 0) chars[0] = chars[total - 1];
        }
        output.Write(Encoding.UTF8.GetBytes(empty[(split + 1)..]));
        return output.Digest();
    }
}
