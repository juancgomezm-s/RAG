using System.Security.Cryptography;
namespace Rag.Core;
/// <summary>Shared bounded PNG validation for PDF crops and walkthrough captures.</summary>
public static class VisualImageEvidence
{
    public static byte[] PngBytes(string encoded,string sha256)
    {
        Wire.Require(encoded is {Length:>0 and <=1400000}&&sha256 is {Length:64},"Imagen codificada fuera de presupuesto.");
        byte[] bytes;try{bytes=Convert.FromBase64String(encoded);}catch(FormatException ex){throw new InvalidOperationException("Codificación PNG inválida.",ex);}
        Wire.Require(bytes.Length is >=24 and <=1048576 && bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})
            && Convert.ToHexStringLower(SHA256.HashData(bytes))==sha256,"La figura no coincide con su huella PNG.");
        var width=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));
        var height=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));
        Wire.Require(width>0&&height>0&&(ulong)width*height<=4000000,"Figura fuera del presupuesto de píxeles.");return bytes;
    }
}
