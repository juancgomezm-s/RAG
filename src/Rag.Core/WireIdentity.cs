using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rag.Core;

/// <summary>
/// Identity of a value that can be large (the manifest of a library) without building its text.
/// <see cref="Wire.Id"/> over an encoded value writes the JSON, escapes it again inside another JSON and copies it twice:
/// for 15,000 documents that is over 100 MiB of shared buffers, which .NET keeps until a later full collection.
/// </summary>
internal static class WireIdentity
{
    /// <summary>Exactly <c>Wire.Id([.. leading, Wire.Encode(value)])</c>. Stored identifiers depend on these bytes.</summary>
    internal static string Of<T>(T value, params string[] leading)
    {
        var envelope = Wire.Encode<string[]>([.. leading, ""]);
        var gap = envelope.LastIndexOf("\"\"", StringComparison.Ordinal) + 1;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(envelope[..gap]));
        using (var escaped = new EscapedHash(hash)) JsonSerializer.Serialize(escaped, value, Wire.Json);
        hash.AppendData(Encoding.UTF8.GetBytes(envelope[gap..]));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Hashes JSON as it would be written inside a JSON string. Wire's encoder only emits ASCII.</summary>
    private sealed class EscapedHash(IncrementalHash hash) : Stream
    {
        private const int LongestEscape = 6; // \u0022
        private static readonly byte[][] Escapes = Enumerable.Range(0, 128)
            .Select(value => JsonEncodedText.Encode(((char)value).ToString()).EncodedUtf8Bytes.ToArray()).ToArray();
        private readonly byte[] _buffer = new byte[16 * 1024];
        private int _used;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            foreach (var value in buffer)
            {
                Wire.Require(value < Escapes.Length, "El JSON canónico de una identidad debe ser ASCII.");
                if (_used > _buffer.Length - LongestEscape) Drain();
                var escape = Escapes[value];
                if (escape.Length == 1) _buffer[_used++] = escape[0];
                else { escape.CopyTo(_buffer, _used); _used += escape.Length; }
            }
        }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        private void Drain() { hash.AppendData(_buffer, 0, _used); _used = 0; }
        protected override void Dispose(bool disposing) { if (disposing) Drain(); base.Dispose(disposing); }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
