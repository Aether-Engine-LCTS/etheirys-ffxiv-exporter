using System.Buffers.Binary;
using System.Text;

namespace EtheirysExporter;

/// <summary>
/// Cheap sanity check of raw .lgb / .sgb bytes before Lumina parses them.
/// Lumina allocates <c>new Layer[LayersCount]</c> straight from the header, so a file whose header is not a
/// layout header (e.g. planner.lgb, which made LayersCount read as ~2 billion and tried to allocate ~82 GB)
/// can exhaust memory before Lumina throws.
///
/// Layout (little-endian), from Lumina's LgbFile / SgbFile / LayerCommon.LayerChunk / SceneChunk:
///   file header:  0 FileID (4 chars) "LGB1" / "SGB1", 4 FileSize, 8 TotalChunkCount
///   .lgb chunk @12: "LGP1", 16 ChunkSize, 20 LayerGroupId, 24 NameOffset, 28 LayersOffset, 32 LayersCount
///   .sgb chunk @12: ChunkID, 16 ChunkSize, 20 LayerGroupsOffset, 24 LayerGroupCount
/// </summary>
internal static class LayoutHeader
{
    /// <summary>Upper bound on layers in one .lgb or layer groups in one .sgb. Real files have a few hundred at most.</summary>
    public const int MaxCount = 65_536;

    /// <summary>Bytes needed to read LayersCount / LayerGroupCount.</summary>
    public const int HeaderSize = 36;

    public static bool IsValidLgb(ReadOnlySpan<byte> data, out string reason) =>
        Validate(data, "LGB1", checkChunk: "LGP1", countOffset: 32, what: "layers", out reason);

    public static bool IsValidSgb(ReadOnlySpan<byte> data, out string reason) =>
        Validate(data, "SGB1", checkChunk: null, countOffset: 24, what: "layer groups", out reason);

    private static bool Validate(ReadOnlySpan<byte> data, string fileMagic, string? checkChunk, int countOffset, string what, out string reason)
    {
        reason = "";
        if (data.Length < HeaderSize)
        {
            reason = $"too short ({data.Length} bytes)";
            return false;
        }
        var magic = Encoding.ASCII.GetString(data.Slice(0, 4));
        if (magic != fileMagic)
        {
            reason = $"magic '{Printable(magic)}' is not {fileMagic}";
            return false;
        }
        if (checkChunk != null)
        {
            var chunk = Encoding.ASCII.GetString(data.Slice(12, 4));
            if (chunk != checkChunk)
            {
                reason = $"chunk magic '{Printable(chunk)}' is not {checkChunk}";
                return false;
            }
        }
        var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(countOffset, 4));
        if (count < 0 || count > MaxCount || count > data.Length / 4)
        {
            reason = $"implausible {what} count {count} for a {data.Length}-byte file";
            return false;
        }
        return true;
    }

    private static string Printable(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(c >= 0x20 && c < 0x7f ? c : '?');
        return sb.ToString();
    }
}
