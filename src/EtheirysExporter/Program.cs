using Lumina;

namespace EtheirysExporter;

internal static class Program
{
    public static int Main(string[] args)
    {
        Options opt;
        try { opt = Options.Parse(args); }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            Console.Error.WriteLine(Options.Usage);
            return 2;
        }
        if (opt.Help) { Console.WriteLine(Options.Usage); return 0; }

        string? sqpack;
        if (opt.Sqpack != null)
        {
            sqpack = SqpackLocator.Normalize(opt.Sqpack);
            if (sqpack is null)
            {
                Console.Error.WriteLine($"Could not find FFXIV sqpack data at '{opt.Sqpack}'. Point --sqpack at the 'sqpack' folder (the one containing the 'ffxiv' folder).");
                return 2;
            }
        }
        else
        {
            sqpack = SqpackLocator.AutoDetect();
            if (sqpack is null)
            {
                Console.Error.WriteLine("Could not auto-detect an FFXIV install. Tried:");
                foreach (var c in SqpackLocator.Candidates()) Console.Error.WriteLine("  " + c);
                Console.Error.WriteLine("Pass the path explicitly with --sqpack \"<path to game/sqpack>\".");
                return 2;
            }
            Console.WriteLine($"Auto-detected sqpack: {sqpack}");
        }

        var outRoot = Path.GetFullPath(opt.Out);
        if (IsInside(outRoot, sqpack))
        {
            Console.Error.WriteLine("Refusing to write output inside the game's sqpack folder.");
            return 2;
        }

        GameData data;
        try { // CacheFileResources=false: Lumina otherwise keeps weak references to every opened file resource.
            data = new GameData(sqpack, new LuminaOptions { CacheFileResources = false }); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not open game data at {sqpack}: {ex.Message}");
            return 2;
        }

        using (data)
        {
            var versions = data.Repositories.Values
                .OrderBy(r => r.ExpansionId)
                .ToDictionary(r => r.Name, r => r.Version);

            List<TerritoryInfo> all;
            try { all = Catalog.Load(data); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Could not read the TerritoryType sheet: " + ex.Message);
                return 1;
            }
            var selected = Catalog.Select(all, opt);
            Console.WriteLine($"Game version: {string.Join(", ", versions.Select(kv => kv.Key + "=" + kv.Value))}");
            Console.WriteLine($"{all.Count} territories with background data; {selected.Count} selected.");

            if (opt.ListOnly)
            {
                foreach (var t in selected)
                    Console.WriteLine($"{t.Id,6}  {t.Name,-12} {t.PlaceName,-30} {t.Bg}");
                return 0;
            }

            Directory.CreateDirectory(outRoot);
            var source = new LuminaGameSource(data);
            var layoutReader = new LayoutReader(data);
            var exporter = new ZoneExporter(source, layoutReader, opt)
            {
                Progress = stage => { Console.WriteLine(); Console.WriteLine("      " + stage); Console.Out.Flush(); },
            };
            if (opt.Verbose)
            {
                Action<string> trace = msg =>
                {
                    long ws;
                    using (var proc = System.Diagnostics.Process.GetCurrentProcess()) { proc.Refresh(); ws = proc.WorkingSet64 / 1048576; }
                    var gc = GC.GetTotalMemory(false) / 1048576;
                    Console.WriteLine();
                    Console.WriteLine($"      [trace] {msg} ws={ws}MB gc={gc}MB");
                    Console.Out.Flush();
                };
                exporter.Trace = trace;
                layoutReader.Trace = trace;
                Console.WriteLine("Verbose trace enabled.");
            }
            var allById = all.ToDictionary(t => t.Id);
            var summaries = new List<ZoneSummary>();

            var total = System.Diagnostics.Stopwatch.StartNew();
            var skipped = 0;
            for (var n = 0; n < selected.Count; n++)
            {
                var t = selected[n];
                var label = $"[{n + 1}/{selected.Count}] {t.Id} {t.Name} ({t.PlaceName})";
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    ZoneSummary s;
                    if (opt.SkipExisting && ZoneExporter.IsExported(t, outRoot))
                    {
                        s = exporter.LoadExisting(t, outRoot, allById);
                        skipped++;
                        Console.WriteLine($"{label}: already exported, skipped ({s.Width}x{s.Depth} cells)");
                    }
                    else
                    {
                        Console.Write($"{label} ... ");
                        Console.Out.Flush();
                        s = exporter.Export(t, outRoot, allById);
                        var warn = s.Warnings.Count > 0 ? $", {s.Warnings.Count} warning(s)" : "";
                        Console.WriteLine($"{s.Status}, {s.Width}x{s.Depth} cells, terrain={(s.HasTerrain ? "yes" : "no")}, collision={(s.HasCollision ? "yes" : "no")}, exits={s.ExitCount}{warn}, {sw.Elapsed.TotalSeconds:0.0}s, memory {MemoryMb():0} MB");
                        foreach (var w in s.Warnings.Take(8)) Console.WriteLine("      - " + w);
                    }
                    summaries.Add(s);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"{label}: FAILED ({ex.Message})");
                    summaries.Add(new ZoneSummary { TerritoryId = t.Id, Folder = "zones/" + t.Folder, Name = t.Name, PlaceName = t.PlaceName, Status = "failed", Warnings = { ex.ToString() } });
                }
                exporter.ReleaseZoneResources();
                GC.Collect(2, GCCollectionMode.Optimized, blocking: true);
            }

            var exported = summaries.Where(s => s.Status != "failed").Select(s => s.TerritoryId).ToHashSet();
            HeightmapCodec.WriteJson(Path.Combine(outRoot, "manifest.json"), new
            {
                exporter = "etheirys-ffxiv-exporter",
                generatedUtc = DateTime.UtcNow.ToString("o"),
                gameVersions = versions,
                selection = new { mode = opt.Zones is { Count: > 0 } ? "zones" : opt.AllTerritories ? "all" : "overworld", zones = opt.Zones, filter = opt.Filter },
                resolution = new { scaleYalmsPerCell = 1.0, layers = opt.Layers, includeVisuals = opt.IncludeVisuals, note = "1 yalm = 1 Minecraft block" },
                materialPalette = MaterialClassifier.Palette,
                zones = summaries,
                adjacency = AdjacencyGraph.Build(exporter.ZoneLines, exported),
                zoneLines = exporter.ZoneLines,
            });

            var failed = summaries.Count(s => s.Status == "failed");
            Console.WriteLine($"Done. {summaries.Count - failed - skipped} exported, {skipped} skipped (already exported), {failed} failed in {total.Elapsed.TotalMinutes:0.0} min. Output: {outRoot}");
            return failed == 0 ? 0 : 1;
        }
    }

    private static double MemoryMb()
    {
        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        proc.Refresh();
        return proc.WorkingSet64 / (1024.0 * 1024.0);
    }

    private static bool IsInside(string child, string parent)
    {
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar;
        var c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child)) + Path.DirectorySeparatorChar;
        return c.StartsWith(p, cmp);
    }
}
