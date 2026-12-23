using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;

namespace Vela.Backend;

/// <summary>Draws the icon of an application that has none: a sail over the main color.</summary>
internal static class VelaAppIcon
{
    // The points are fractions of the side. They stay inside the circle that every platform keeps when it cuts an icon.
    private static readonly (double X, double Y)[] MainSail = [(0.53, 0.22), (0.53, 0.65), (0.77, 0.65)];
    private static readonly (double X, double Y)[] FrontSail = [(0.47, 0.32), (0.47, 0.65), (0.27, 0.65)];
    private static readonly (double X, double Y)[] Hull = [(0.24, 0.69), (0.79, 0.69), (0.70, 0.79), (0.33, 0.79)];

    /// <summary>The background of a page with light colors, as in <c>app.css</c>.</summary>
    internal const string LightPage = "#f5f6f8";

    /// <summary>The background of a page with dark colors, as in <c>app.css</c>.</summary>
    internal const string DarkPage = "#101318";

    /// <summary>The background of a card with dark colors, as in <c>app.css</c>.</summary>
    internal const string DarkSurface = "#191e26";

    /// <summary>Whether black or white reads better over <paramref name="color"/>, by the contrast formula of WCAG.</summary>
    internal static string TextColor(string color) => Contrast(color, "#ffffff") >= Contrast(color, "#000000") ? "#ffffff" : "#000000";

    /// <summary>The closest color to <paramref name="color"/> that can be read over <paramref name="background"/>.</summary>
    internal static string Readable(string color, string background)
    {
        var ink = TextColor(background) == "#ffffff" ? 255 : 0;
        var (red, green, blue) = Channels(color);
        for (var step = 0; ; step++)
        {
            var cover = step / 32.0;
            var candidate = $"#{Mix(red, ink, cover):x2}{Mix(green, ink, cover):x2}{Mix(blue, ink, cover):x2}";
            // WCAG asks for 4.5 in a text of a normal size.
            if (step == 32 || Contrast(candidate, background) >= 4.5)
            {
                return candidate;
            }
        }
    }

    /// <summary>The contrast between two colors, from 1 to 21.</summary>
    internal static double Contrast(string first, string second)
    {
        var (a, b) = (Luminance(first) + 0.05, Luminance(second) + 0.05);
        return Math.Max(a, b) / Math.Min(a, b);

        static double Luminance(string color)
        {
            var (red, green, blue) = Channels(color);
            return (0.2126 * Linear(red)) + (0.7152 * Linear(green)) + (0.0722 * Linear(blue));
        }

        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    /// <summary>Puts a PNG image inside an icon file of Windows.</summary>
    internal static byte[] ToIco(byte[] png)
    {
        const int HeaderLength = 22;
        var icon = new byte[HeaderLength + png.Length];
        icon[2] = 1; // An icon, and not a cursor.
        icon[4] = 1; // One image. Its width and height stay at 0, which means 256 or more.
        icon[10] = 1;
        icon[12] = 32;
        BinaryPrimitives.WriteInt32LittleEndian(icon.AsSpan(14), png.Length);
        BinaryPrimitives.WriteInt32LittleEndian(icon.AsSpan(18), HeaderLength);
        png.CopyTo(icon, HeaderLength);
        return icon;
    }

    /// <summary>Returns a PNG image without transparency.</summary>
    internal static byte[] Draw(string color, int side)
    {
        var (red, green, blue) = Channels(color);
        var ink = TextColor(color) == "#ffffff" ? 255 : 0;
        var rows = new byte[side * ((side * 3) + 1)];
        for (var y = 0; y < side; y++)
        {
            var row = rows.AsSpan(y * ((side * 3) + 1) + 1);
            for (var x = 0; x < side; x++)
            {
                var cover = Cover((double)x / side, (double)y / side, 1.0 / side);
                row[x * 3] = Mix(red, ink, cover);
                row[(x * 3) + 1] = Mix(green, ink, cover);
                row[(x * 3) + 2] = Mix(blue, ink, cover);
            }
        }

        using var image = new MemoryStream();
        image.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, side);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], side);
        header[8] = 8;
        header[9] = 2;
        header[10..].Clear();
        Chunk(image, "IHDR"u8, header);
        using var data = new MemoryStream();
        using (var compressed = new ZLibStream(data, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            compressed.Write(rows);
        }

        Chunk(image, "IDAT"u8, data.ToArray());
        Chunk(image, "IEND"u8, []);
        return image.ToArray();
    }

    /// <summary>How much of a pixel the drawing covers, from 0 to 1, measured in sixteen points.</summary>
    private static double Cover(double x, double y, double size)
    {
        var inside = 0;
        for (var sample = 0; sample < 16; sample++)
        {
            var px = x + (((sample % 4) + 0.5) * size / 4);
            var py = y + (((sample / 4) + 0.5) * size / 4);
            if (Contains(MainSail, px, py) || Contains(FrontSail, px, py) || Contains(Hull, px, py))
            {
                inside++;
            }
        }

        return inside / 16.0;
    }

    private static bool Contains((double X, double Y)[] shape, double x, double y)
    {
        var isInside = false;
        for (int index = 0, previous = shape.Length - 1; index < shape.Length; previous = index++)
        {
            var (a, b) = (shape[index], shape[previous]);
            if (a.Y > y != b.Y > y && x < ((b.X - a.X) * (y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                isInside = !isInside;
            }
        }

        return isInside;
    }

    private static byte Mix(byte color, int ink, double cover) => (byte)Math.Round(color + ((ink - color) * cover));

    private static (byte Red, byte Green, byte Blue) Channels(string color) => (Channel(color, 1), Channel(color, 3), Channel(color, 5));

    private static byte Channel(string color, int start) => byte.Parse(color.AsSpan(start, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    private static void Chunk(MemoryStream image, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        image.Write(number);
        image.Write(name);
        image.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, Checksum(data, Checksum(name, uint.MaxValue)) ^ uint.MaxValue);
        image.Write(number);
    }

    private static uint Checksum(ReadOnlySpan<byte> data, uint value)
    {
        foreach (var item in data)
        {
            value ^= item;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? (value >> 1) ^ 0xEDB88320u : value >> 1;
            }
        }

        return value;
    }
}
