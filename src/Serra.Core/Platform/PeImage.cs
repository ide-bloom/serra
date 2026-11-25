using System.Buffers.Binary;

namespace Serra.Core.Platform;

/// <summary>The few PE header facts Serra needs: bitness, machine and whether the image is a GUI program.</summary>
public sealed record PeImage(ushort Machine, bool Is64Bit, ushort Subsystem)
{
    public const ushort SubsystemWindowsGui = 2;
    public const ushort SubsystemWindowsCui = 3;

    public int Bitness => Is64Bit ? 64 : 32;

    public bool IsGui => Subsystem == SubsystemWindowsGui;

    public string MachineName => Machine switch
    {
        0x014C => "x86",
        0x8664 => "x64",
        0xAA64 => "arm64",
        0x01C4 => "arm",
        _ => $"0x{Machine:X4}",
    };

    public static PeImage Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    public static PeImage Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Span<byte> dos = stackalloc byte[64];
        stream.ReadExactly(dos);
        if (dos[0] != 'M' || dos[1] != 'Z')
        {
            throw new InvalidDataException("Not a PE image (missing MZ header).");
        }

        var peOffset = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
        if (peOffset <= 0 || peOffset > 16 * 1024 * 1024)
        {
            throw new InvalidDataException("Not a PE image (bad PE header offset).");
        }

        stream.Seek(peOffset, SeekOrigin.Begin);
        Span<byte> header = stackalloc byte[24 + 70];
        stream.ReadExactly(header);
        if (header[0] != 'P' || header[1] != 'E' || header[2] != 0 || header[3] != 0)
        {
            throw new InvalidDataException("Not a PE image (missing PE signature).");
        }

        var machine = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
        var optional = header[24..];
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(optional);
        var is64 = magic switch
        {
            0x10B => false,
            0x20B => true,
            _ => throw new InvalidDataException($"Unknown optional header magic 0x{magic:X4}."),
        };

        // Subsystem sits at the same offset (68) in PE32 and PE32+ optional headers.
        var subsystem = BinaryPrimitives.ReadUInt16LittleEndian(optional[68..]);
        return new PeImage(machine, is64, subsystem);
    }
}
