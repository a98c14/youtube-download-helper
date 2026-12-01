using System.Buffers.Binary;
using System.Reflection.PortableExecutable;

namespace YoutubeDownloadHelper.Tests.Shared;

/// <summary>
/// Reads the icon a Windows executable carries (its first RT_GROUP_ICON resource) straight from the PE file, without
/// loading it: the sizes the shell can pick from.
/// </summary>
public static class PeIcon
{
    private const int GroupIconType = 14; // RT_GROUP_ICON
    private const uint SubdirectoryFlag = 0x8000_0000;

    /// <summary>The pixel sizes in the executable's first icon group; empty if it has none.</summary>
    public static IReadOnlyList<int> GroupSizes(string path)
    {
        using var stream = System.IO.File.OpenRead(path);
        using var reader = new PEReader(stream);
        var directory = reader.PEHeaders.PEHeader!.ResourceTableDirectory;
        if (directory.Size == 0)
        {
            return [];
        }

        var section = reader.GetSectionData(directory.RelativeVirtualAddress).GetContent().ToArray();
        // Resource tree: type → name → language → data entry. Take the first name and language of RT_GROUP_ICON.
        if (Find(section, 0, GroupIconType) is not { } names || First(section, names) is not { } languages
            || First(section, languages) is not { } dataEntry)
        {
            return [];
        }

        var dataRva = BinaryPrimitives.ReadInt32LittleEndian(section.AsSpan(dataEntry));
        var dataSize = BinaryPrimitives.ReadInt32LittleEndian(section.AsSpan(dataEntry + 4));
        var group = reader.GetSectionData(dataRva).GetContent(0, dataSize).AsSpan();

        // GRPICONDIR: reserved, type, count; then 14-byte entries starting with width (0 = 256).
        var count = BinaryPrimitives.ReadUInt16LittleEndian(group[4..]);
        var sizes = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            var width = group[6 + (i * 14)];
            sizes.Add(width == 0 ? 256 : width);
        }

        return sizes;
    }

    // IMAGE_RESOURCE_DIRECTORY (16 bytes, named then ID entry counts at 12 and 14), then 8-byte entries
    // (name or ID, offset with the subdirectory flag).
    private static int? Find(byte[] section, int table, int id)
    {
        var named = BinaryPrimitives.ReadUInt16LittleEndian(section.AsSpan(table + 12));
        var ids = BinaryPrimitives.ReadUInt16LittleEndian(section.AsSpan(table + 14));
        for (var i = named; i < named + ids; i++)
        {
            var entry = table + 16 + (i * 8);
            if (BinaryPrimitives.ReadUInt32LittleEndian(section.AsSpan(entry)) == (uint)id)
            {
                return Target(section, entry);
            }
        }

        return null;
    }

    private static int? First(byte[] section, int table)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(section.AsSpan(table + 12))
            + BinaryPrimitives.ReadUInt16LittleEndian(section.AsSpan(table + 14));
        return count == 0 ? null : Target(section, table + 16);
    }

    private static int Target(byte[] section, int entry) =>
        (int)(BinaryPrimitives.ReadUInt32LittleEndian(section.AsSpan(entry + 4)) & ~SubdirectoryFlag);
}
