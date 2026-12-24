using System.Buffers.Binary;
using System.Text;
using EtheirysExporter;

namespace EtheirysExporter.Tests;

public class LayoutHeaderTests
{
    private static byte[] Lgb(string magic = "LGB1", string chunk = "LGP1", int layers = 179, int size = 4096)
    {
        var b = new byte[size];
        Encoding.ASCII.GetBytes(magic).CopyTo(b, 0);
        Encoding.ASCII.GetBytes(chunk).CopyTo(b, 12);
        if (size >= 36) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(32), layers);
        return b;
    }

    private static byte[] Sgb(string magic = "SGB1", int groups = 1, int size = 1024)
    {
        var b = new byte[size];
        Encoding.ASCII.GetBytes(magic).CopyTo(b, 0);
        Encoding.ASCII.GetBytes("SCN1").CopyTo(b, 12);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24), groups);
        return b;
    }

    [Fact]
    public void LayoutFiles_DoNotIncludePlannerLgb()
    {
        Assert.DoesNotContain("planner.lgb", LayoutReader.LayoutFiles);
        Assert.Equal(new[] { "bg.lgb", "planmap.lgb", "planevent.lgb", "planlive.lgb" }, LayoutReader.LayoutFiles);
    }

    [Fact]
    public void Lgb_ValidHeader_Accepted()
    {
        Assert.True(LayoutHeader.IsValidLgb(Lgb(), out var reason), reason);
        Assert.True(LayoutHeader.IsValidLgb(Lgb(layers: 0, size: 36), out reason), reason);
        Assert.True(LayoutHeader.IsValidLgb(Lgb(layers: 288), out reason), reason);
    }

    [Theory]
    [InlineData(2_000_000_000)] // ~82 GB Layers array, the planner.lgb failure
    [InlineData(-1)]
    [InlineData(65_537)]
    [InlineData(5000)] // > Data.Length / 4 for a 4096-byte file
    public void Lgb_HugeOrNegativeLayerCount_Rejected(int layers)
    {
        Assert.False(LayoutHeader.IsValidLgb(Lgb(layers: layers), out var reason));
        Assert.Contains("layers count", reason);
    }

    [Fact]
    public void Lgb_WrongMagicOrShort_Rejected()
    {
        Assert.False(LayoutHeader.IsValidLgb(Lgb(magic: "XXXX"), out _));
        Assert.False(LayoutHeader.IsValidLgb(Lgb(chunk: "SCN1"), out _));
        Assert.False(LayoutHeader.IsValidLgb(Lgb(size: 20), out _));
        Assert.False(LayoutHeader.IsValidLgb(ReadOnlySpan<byte>.Empty, out _));
    }

    [Fact]
    public void Sgb_ValidAccepted_BadRejected()
    {
        Assert.True(LayoutHeader.IsValidSgb(Sgb(), out var reason), reason);
        Assert.False(LayoutHeader.IsValidSgb(Sgb(groups: 1_500_000_000), out _));
        Assert.False(LayoutHeader.IsValidSgb(Sgb(groups: -3), out _));
        Assert.False(LayoutHeader.IsValidSgb(Sgb(magic: "LGB1"), out _));
        Assert.False(LayoutHeader.IsValidSgb(new byte[10], out _));
    }
}
