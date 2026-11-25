using System.Numerics;

namespace Serra.Core.Imaging;

/// <summary>
/// 64-bit difference hash (dHash) for screenshot checkpoints. Small rendering differences (anti-aliasing,
/// a blinking caret) move the hash by a few bits, while a missing panel or an error dialog moves it a lot.
/// </summary>
public static class PerceptualHash
{
    /// <summary>Hashes an image given as 8-bit luminance values, row-major.</summary>
    public static ulong Compute(ReadOnlySpan<byte> luminance, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (luminance.Length < width * height)
        {
            throw new ArgumentException("Luminance buffer is smaller than width * height.", nameof(luminance));
        }

        // Downscale to 9x8 with box averaging, then compare horizontally adjacent cells.
        Span<double> cells = stackalloc double[9 * 8];
        for (var cy = 0; cy < 8; cy++)
        {
            var y0 = cy * height / 8;
            var y1 = Math.Max(y0 + 1, (cy + 1) * height / 8);
            for (var cx = 0; cx < 9; cx++)
            {
                var x0 = cx * width / 9;
                var x1 = Math.Max(x0 + 1, (cx + 1) * width / 9);
                double sum = 0;
                var count = 0;
                for (var y = y0; y < Math.Min(y1, height); y++)
                {
                    for (var x = x0; x < Math.Min(x1, width); x++)
                    {
                        sum += luminance[(y * width) + x];
                        count++;
                    }
                }

                cells[(cy * 9) + cx] = count == 0 ? 0 : sum / count;
            }
        }

        ulong hash = 0;
        var bit = 0;
        for (var cy = 0; cy < 8; cy++)
        {
            for (var cx = 0; cx < 8; cx++)
            {
                if (cells[(cy * 9) + cx] > cells[(cy * 9) + cx + 1])
                {
                    hash |= 1UL << bit;
                }

                bit++;
            }
        }

        return hash;
    }

    /// <summary>Converts 32-bit BGRA pixels to luminance (ITU-R BT.601 weights).</summary>
    public static byte[] LuminanceFromBgra(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        var result = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * stride) + (x * 4);
                result[(y * width) + x] = (byte)Math.Clamp((0.114 * bgra[i]) + (0.587 * bgra[i + 1]) + (0.299 * bgra[i + 2]), 0, 255);
            }
        }

        return result;
    }

    /// <summary>Number of differing bits between two hashes.</summary>
    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);
}
