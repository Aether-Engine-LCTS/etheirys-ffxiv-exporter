using System.IO.Compression;
using System.Text.Json;

namespace EtheirysExporter;

internal static class HeightmapCodec
{
    /// <summary>Writes little-endian float32 samples, gzip compressed.</summary>
    public static void WriteFloat32Gz(string path, ReadOnlySpan<float> values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), values[i]);
        if (!BitConverter.IsLittleEndian)
            for (var i = 0; i < values.Length; i++) Array.Reverse(bytes, i * 4, 4);
        WriteGz(path, bytes);
    }

    public static float[] ReadFloat32Gz(string path)
    {
        var bytes = ReadGz(path);
        var values = new float[bytes.Length / 4];
        for (var i = 0; i < values.Length; i++)
        {
            var slice = bytes.AsSpan(i * 4, 4);
            if (!BitConverter.IsLittleEndian) slice = slice.ToArray().Reverse().ToArray();
            values[i] = BitConverter.ToSingle(slice);
        }
        return values;
    }

    public static void WriteGz(string path, ReadOnlySpan<byte> bytes)
    {
        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.SmallestSize);
        gz.Write(bytes);
    }

    public static byte[] ReadGz(string path)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        return ms.ToArray();
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, value.GetType(), Json) + "\n");
}
