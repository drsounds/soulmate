using System.Text;

namespace Soulmate.Core;

/// <summary>The text of a file with its encoding, so that saving does not change more than the user did.</summary>
public sealed record TextFile(string Text, Encoding Encoding, bool HasByteOrderMark)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public string EncodingName => Encoding switch
    {
        UTF8Encoding => HasByteOrderMark ? "UTF-8 with BOM" : "UTF-8",
        UnicodeEncoding => Encoding.CodePage == 1201 ? "UTF-16 BE" : "UTF-16 LE",
        _ => "Western (ISO 8859-1)"
    };

    /// <exception cref="InvalidDataException">The file is not a text.</exception>
    public static TextFile Load(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Load(stream);
    }

    public static TextFile Load(Stream stream)
    {
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        ReadOnlySpan<byte> bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true) })
        {
            if (bytes.StartsWith(encoding.Preamble))
                return new TextFile(encoding.GetString(bytes[encoding.Preamble.Length..]), encoding, true);
        }
        if (bytes[..Math.Min(bytes.Length, 8000)].Contains((byte)0))
            throw new InvalidDataException("The file is binary, or has an encoding that is not supported.");
        try
        {
            return new TextFile(StrictUtf8.GetString(bytes), new UTF8Encoding(false), false);
        }
        catch (DecoderFallbackException)
        {
            // Every byte is a character in Latin-1, so nothing gets lost.
            return new TextFile(Encoding.Latin1.GetString(bytes), Encoding.Latin1, false);
        }
    }

    /// <summary>Encodes a text. It becomes UTF-8 if the encoding of the file does not have all of its characters.</summary>
    public (byte[] Bytes, TextFile File) Encode(string text)
    {
        Encoding encoding = Encoding;
        if (Encoding.CodePage == Encoding.Latin1.CodePage && text.Any(c => c > 0xFF))
            encoding = new UTF8Encoding(false);
        byte[] body = encoding.GetBytes(text);
        TextFile file = this with { Text = text, Encoding = encoding };
        return (HasByteOrderMark ? [.. encoding.Preamble, .. body] : body, file);
    }
}
