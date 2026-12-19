using System.Text;

namespace SamLoader.Core.Odin;

/// <summary>A regular file entry inside a TAR archive.</summary>
public sealed record TarEntry(string Name, long DataOffset, long Size);

/// <summary>
/// Minimal TAR indexer (ustar, GNU long names, PAX) that records data offsets so entries can be
/// streamed directly from the archive without extracting them.
/// </summary>
public static class TarIndex
{
    private const int BlockSize = 512;

    public static List<TarEntry> Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BlockSize * 8);
        return Read(fs);
    }

    public static List<TarEntry> Read(Stream s)
    {
        var entries = new List<TarEntry>();
        var header = new byte[BlockSize];
        string? longName = null;
        string? paxPath = null;
        long? paxSize = null;
        long position = 0;
        var length = s.Length;

        while (position + BlockSize <= length)
        {
            s.Position = position;
            s.ReadExactly(header);
            position += BlockSize;

            if (header.All(b => b == 0))
                break;

            if (!VerifyChecksum(header))
                throw new InvalidDataException($"Corrupted TAR header at offset {position - BlockSize}");

            var type = (char)header[156];
            var size = paxSize ?? ParseNumber(header.AsSpan(124, 12));
            var dataOffset = position;
            var padded = (size + BlockSize - 1) / BlockSize * BlockSize;

            if (dataOffset + size > length)
                throw new InvalidDataException("Unexpected end of TAR archive");

            switch (type)
            {
                case 'L': // GNU long name for the next entry
                    longName = ReadString(s, dataOffset, size);
                    break;
                case 'x': // PAX extended header for the next entry
                    ParsePax(ReadString(s, dataOffset, size), ref paxPath, ref paxSize);
                    position += padded;
                    continue; // keep paxSize for the next header
                case 'g': // PAX global header
                case 'K': // GNU long link name
                    break;
                case '0':
                case '\0':
                case '7':
                    {
                        var name = paxPath ?? longName ?? HeaderName(header);
                        entries.Add(new TarEntry(name, dataOffset, size));
                        longName = null;
                        paxPath = null;
                        break;
                    }
                default:
                    longName = null;
                    paxPath = null;
                    break;
            }

            paxSize = null;
            position += padded;
        }

        return entries;
    }

    private static string HeaderName(byte[] header)
    {
        var name = CString(header.AsSpan(0, 100));
        var magic = Encoding.ASCII.GetString(header, 257, 5);
        if (magic == "ustar")
        {
            var prefix = CString(header.AsSpan(345, 155));
            if (prefix.Length > 0)
                name = prefix + "/" + name;
        }
        return name;
    }

    private static string CString(ReadOnlySpan<byte> data)
    {
        var nul = data.IndexOf((byte)0);
        return Encoding.UTF8.GetString(nul >= 0 ? data[..nul] : data);
    }

    private static string ReadString(Stream s, long offset, long size)
    {
        var buf = new byte[size];
        s.Position = offset;
        s.ReadExactly(buf);
        return CString(buf);
    }

    private static void ParsePax(string text, ref string? path, ref long? size)
    {
        // Records: "<len> <key>=<value>\n"
        var pos = 0;
        var bytes = Encoding.UTF8.GetBytes(text);
        while (pos < bytes.Length)
        {
            var space = Array.IndexOf(bytes, (byte)' ', pos);
            if (space < 0 || !int.TryParse(Encoding.ASCII.GetString(bytes, pos, space - pos), out var len) || len <= 0)
                break;
            var record = Encoding.UTF8.GetString(bytes, space + 1, Math.Max(pos + len - space - 2, 0));
            var eq = record.IndexOf('=');
            if (eq > 0)
            {
                var key = record[..eq];
                var value = record[(eq + 1)..];
                if (key == "path") path = value;
                else if (key == "size" && long.TryParse(value, out var sz)) size = sz;
            }
            pos += len;
        }
    }

    private static long ParseNumber(ReadOnlySpan<byte> field)
    {
        // GNU base-256 encoding for large files
        if ((field[0] & 0x80) != 0)
        {
            long v = field[0] & 0x7F;
            for (var i = 1; i < field.Length; i++)
                v = (v << 8) | field[i];
            return v;
        }

        long result = 0;
        foreach (var b in field)
        {
            if (b is 0 or (byte)' ')
            {
                if (result != 0) break;
                continue;
            }
            if (b is < (byte)'0' or > (byte)'7')
                throw new InvalidDataException("Invalid octal number in TAR header");
            result = result * 8 + (b - '0');
        }
        return result;
    }

    private static bool VerifyChecksum(byte[] header)
    {
        var stored = ParseNumber(header.AsSpan(148, 8));
        long unsigned = 0;
        long signed = 0;
        for (var i = 0; i < BlockSize; i++)
        {
            var b = i is >= 148 and < 156 ? (byte)' ' : header[i];
            unsigned += b;
            signed += (sbyte)b;
        }
        return stored == unsigned || stored == signed;
    }
}
