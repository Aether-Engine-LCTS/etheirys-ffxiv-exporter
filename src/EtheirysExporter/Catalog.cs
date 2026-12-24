using Lumina;
using Lumina.Excel.Sheets;

namespace EtheirysExporter;

internal sealed record TerritoryInfo(
    uint Id,
    string Name,
    string Bg,
    string BasePath,
    uint IntendedUse,
    uint PlaceNameId,
    string PlaceName,
    uint PlaceNameZoneId,
    string PlaceNameZone,
    uint PlaceNameRegionId,
    string PlaceNameRegion,
    uint MapId,
    string MapKey,
    ushort SizeFactor,
    short OffsetX,
    short OffsetY,
    uint ExVersion)
{
    public string Folder => $"{Id}_{Slug}";

    public string Slug
    {
        get
        {
            var parts = BasePath.TrimEnd('/').Split('/');
            var last = parts.Length > 0 ? parts[^1] : "zone";
            var chars = last.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray();
            return new string(chars);
        }
    }

    /// <summary>bg/ffxiv/sea_s1/twn/s1t1/ -> "twn"</summary>
    public string BgKind
    {
        get
        {
            var parts = BasePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 4 ? parts[3] : "";
        }
    }
}

internal static class Catalog
{
    public static string BasePathFromBg(string bg)
    {
        bg = bg.Replace('\\', '/');
        var i = bg.IndexOf("/level/", StringComparison.Ordinal);
        var prefix = i >= 0 ? bg[..(i + 1)] : bg.TrimEnd('/') + "/";
        return "bg/" + prefix.TrimStart('/');
    }

    public static List<TerritoryInfo> Load(GameData data)
    {
        var sheet = data.GetExcelSheet<TerritoryType>();
        var list = new List<TerritoryInfo>();
        foreach (var t in sheet!)
        {
            var bg = t.Bg.ToString();
            if (string.IsNullOrWhiteSpace(bg)) continue;
            var map = t.Map.ValueNullable;
            list.Add(new TerritoryInfo(
                t.RowId,
                t.Name.ToString(),
                bg,
                BasePathFromBg(bg),
                t.TerritoryIntendedUse.RowId,
                t.PlaceName.RowId,
                t.PlaceName.ValueNullable?.Name.ToString() ?? "",
                t.PlaceNameZone.RowId,
                t.PlaceNameZone.ValueNullable?.Name.ToString() ?? "",
                t.PlaceNameRegion.RowId,
                t.PlaceNameRegion.ValueNullable?.Name.ToString() ?? "",
                t.Map.RowId,
                map?.Id.ToString() ?? "",
                map?.SizeFactor ?? 100,
                map?.OffsetX ?? 0,
                map?.OffsetY ?? 0,
                t.ExVersion.RowId));
        }
        return list;
    }

    /// <summary>
    /// Default "overworld" selection: field zones (/fld/), towns and cities (/twn/), housing districts (/hou/)
    /// and the Gold Saucer (/etc/), keeping only the lowest TerritoryType row for each background
    /// (higher rows are usually instanced/quest copies of the same place).
    /// </summary>
    public static bool IsOverworld(TerritoryInfo t) => t.BgKind is "fld" or "twn" or "hou" or "etc";

    public static List<TerritoryInfo> Select(List<TerritoryInfo> all, Options o)
    {
        IEnumerable<TerritoryInfo> q = all;
        if (o.Zones is { Count: > 0 })
        {
            var set = o.Zones.ToHashSet();
            q = q.Where(t => set.Contains(t.Id));
        }
        else if (!o.AllTerritories)
        {
            q = q.Where(IsOverworld).GroupBy(t => t.BasePath).Select(g => g.OrderBy(t => t.Id).First());
        }

        if (!string.IsNullOrEmpty(o.Filter))
        {
            var f = o.Filter;
            q = q.Where(t => t.Name.Contains(f, StringComparison.OrdinalIgnoreCase)
                          || t.Bg.Contains(f, StringComparison.OrdinalIgnoreCase)
                          || t.PlaceName.Contains(f, StringComparison.OrdinalIgnoreCase)
                          || t.PlaceNameZone.Contains(f, StringComparison.OrdinalIgnoreCase)
                          || t.Id.ToString() == f);
        }
        return q.OrderBy(t => t.Id).ToList();
    }
}
