using System.Text;
namespace Rag.Core;

// Explicit opt-in codec. This policy deliberately rejects the five undefined bytes.
// No OS-dependent ANSI page, registration, detection, replacement or best-fit mapping.
internal sealed class StrictWindows1252Encoding : Encoding
{
    internal const string PolicyVersion = "windows-1252-strict/1";
    internal static readonly Encoding Instance = new StrictWindows1252Encoding();
    private const string C1 = "\u20ac\uffff\u201a\u0192\u201e\u2026\u2020\u2021\u02c6\u2030\u0160\u2039\u0152\uffff\u017d\uffff\uffff\u2018\u2019\u201c\u201d\u2022\u2013\u2014\u02dc\u2122\u0161\u203a\u0153\uffff\u017e\u0178";
    private StrictWindows1252Encoding() : base(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) { }
    public override string WebName => "windows-1252";
    public override string EncodingName => "Windows-1252 (strict undefined-byte policy v1)";
    public override bool IsSingleByte => true;
    private static char Decode(byte value)
    {
        char c=value is >=0x80 and <=0x9f?C1[value-0x80]:(char)value;
        if(c=='\uffff')throw new DecoderFallbackException("Undefined byte in explicit Windows-1252.");
        return c;
    }
    private static byte Encode(char value)
    {
        if(value<0x80||value is >= '\u00a0' and <= '\u00ff')return (byte)value;
        int i=value=='\uffff'?-1:C1.IndexOf(value);
        if(i<0)throw new EncoderFallbackException("Character not representable in explicit Windows-1252.");
        return (byte)(0x80+i);
    }
    public override int GetCharCount(ReadOnlySpan<byte> bytes){foreach(byte b in bytes)_=Decode(b);return bytes.Length;}
    public override int GetByteCount(ReadOnlySpan<char> chars){foreach(char c in chars)_=Encode(c);return chars.Length;}
    public override int GetChars(ReadOnlySpan<byte> bytes,Span<char> chars)
    {
        int count=GetCharCount(bytes);if(chars.Length<count)throw new ArgumentException("Destination too short.",nameof(chars));
        for(int i=0;i<count;i++)chars[i]=Decode(bytes[i]);return count;
    }
    public override int GetBytes(ReadOnlySpan<char> chars,Span<byte> bytes)
    {
        int count=GetByteCount(chars);if(bytes.Length<count)throw new ArgumentException("Destination too short.",nameof(bytes));
        for(int i=0;i<count;i++)bytes[i]=Encode(chars[i]);return count;
    }
    public override int GetCharCount(byte[] bytes,int index,int count){ArgumentNullException.ThrowIfNull(bytes);return GetCharCount(bytes.AsSpan(index,count));}
    public override int GetByteCount(char[] chars,int index,int count){ArgumentNullException.ThrowIfNull(chars);return GetByteCount(chars.AsSpan(index,count));}
    public override int GetChars(byte[] bytes,int byteIndex,int byteCount,char[] chars,int charIndex){ArgumentNullException.ThrowIfNull(bytes);ArgumentNullException.ThrowIfNull(chars);return GetChars(bytes.AsSpan(byteIndex,byteCount),chars.AsSpan(charIndex));}
    public override int GetBytes(char[] chars,int charIndex,int charCount,byte[] bytes,int byteIndex){ArgumentNullException.ThrowIfNull(chars);ArgumentNullException.ThrowIfNull(bytes);return GetBytes(chars.AsSpan(charIndex,charCount),bytes.AsSpan(byteIndex));}
    public override int GetMaxCharCount(int byteCount){ArgumentOutOfRangeException.ThrowIfNegative(byteCount);return byteCount;}
    public override int GetMaxByteCount(int charCount){ArgumentOutOfRangeException.ThrowIfNegative(charCount);return charCount;}
}
