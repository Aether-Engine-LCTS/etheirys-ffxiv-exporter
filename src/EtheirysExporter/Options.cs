namespace EtheirysExporter;

internal sealed class Options
{
    public string? Sqpack { get; set; }
    public string Out { get; set; } = "etheirys-export";
    public List<uint>? Zones { get; set; }
    public bool AllTerritories { get; set; }
    public string? Filter { get; set; }
    public int Layers { get; set; } = 8;
    public bool IncludeVisuals { get; set; } = true;
    public int MaxCells { get; set; } = 25_000_000;
    public bool ListOnly { get; set; }
    public bool SkipExisting { get; set; }
    public bool Help { get; set; }
    public bool Verbose { get; set; }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string Next(string name)
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"{name} needs a value");
                return args[++i];
            }
            switch (a)
            {
                case "--sqpack": case "-s": o.Sqpack = Next(a); break;
                case "--out": case "-o": o.Out = Next(a); break;
                case "--zones": case "-z":
                    o.Zones = Next(a).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => uint.TryParse(s, out var v) ? v : throw new ArgumentException($"bad zone id '{s}'")).ToList();
                    break;
                case "--mode":
                {
                    var m = Next(a).ToLowerInvariant();
                    if (m == "all") o.AllTerritories = true;
                    else if (m != "overworld") throw new ArgumentException("--mode must be overworld or all");
                    break;
                }
                case "--all-territories": o.AllTerritories = true; break;
                case "--filter": o.Filter = Next(a); break;
                case "--layers": o.Layers = int.Parse(Next(a)); break;
                case "--max-cells": o.MaxCells = int.Parse(Next(a)); break;
                case "--include-visuals": o.IncludeVisuals = true; break;
                case "--collision-only": o.IncludeVisuals = false; break;
                case "--list": o.ListOnly = true; break;
                case "--skip-existing": case "--resume": o.SkipExisting = true; break;
                case "--verbose": case "-v": o.Verbose = true; break;
                case "--territories": o.Zones = Next(a).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => uint.TryParse(s, out var v) ? v : throw new ArgumentException($"bad territory id '{s}'")).ToList(); break;
                case "--help": case "-h": case "/?": o.Help = true; break;
                default: throw new ArgumentException($"unknown argument '{a}'");
            }
        }
        return o;
    }

    public const string Usage = """
        etheirys-ffxiv-exporter - read-only FFXIV whole-world zone exporter

        Usage:
          etheirys-ffxiv-exporter [--sqpack <path>] [--out <dir>] [--zones <id1,id2>] [--mode overworld|all]
                                  [--filter <text>] [--layers <n>] [--collision-only] [--list] [--skip-existing]

          --sqpack, -s   Path to the game's sqpack folder (or the game folder / install folder above it).
                         If omitted, common Windows and macOS install locations are auto-detected.
          --out, -o      Output folder (default: ./etheirys-export)
          --zones, -z    Comma-separated TerritoryType ids to export (overrides --mode)
          --territories  Same as --zones (e.g. --territories 130 for Ul'dah - Steps of Nald only)
          --mode         overworld (default): field zones, cities/towns, housing districts, Gold Saucer
                         all: every territory with background data (duties, inn rooms, ...)
          --all-territories  same as --mode all
          --filter       Only territories whose internal name, bg path or place name contains this text
          --layers       Walkable surface layers stored per cell, highest first (default 8)
          --include-visuals  Rasterize placed .mdl render meshes and classify materials (default: on)
          --collision-only   Skip placed .mdl visual meshes; rasterize terrain + .pcb collision only
          --max-cells    Safety cap on grid cells per zone (default 25000000)
          --list         Only list the territories that would be exported
          --skip-existing, --resume
                         Keep zones already exported (zones/<id>_<name>/meta.json exists) and only export the rest
          --verbose, -v  Print a flushed [trace] line (with working-set and GC heap MB) before every file read and
                         major step, so a RAM spike can be pinned to the exact terrain.tera / list.pcb / .lgb / .sgb
          --help, -h     Show this help

        The exporter only reads the game files; it never writes to the sqpack folder.
        """;
}

internal static class SqpackLocator
{
    /// <summary>Accepts the sqpack folder itself, the "game" folder, or the install root.</summary>
    public static string? Normalize(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (path.StartsWith("~")) path = Path.Combine(Home, path[1..].TrimStart('/', '\\'));
        foreach (var c in new[] { path, Path.Combine(path, "sqpack"), Path.Combine(path, "game", "sqpack") })
            if (Directory.Exists(c) && File.Exists(Path.Combine(c, "ffxiv", "0a0000.win32.index")))
                return Path.GetFullPath(c);
        return null;
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static List<string> Candidates()
    {
        var list = new List<string>();
        var home = Home;
        if (OperatingSystem.IsWindows())
        {
            foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                if (string.IsNullOrEmpty(pf)) continue;
                list.Add(Path.Combine(pf, "SquareEnix", "FINAL FANTASY XIV - A Realm Reborn", "game", "sqpack"));
                list.Add(Path.Combine(pf, "Steam", "steamapps", "common", "FINAL FANTASY XIV Online", "game", "sqpack"));
                list.Add(Path.Combine(pf, "Steam", "steamapps", "common", "FINAL FANTASY XIV - A Realm Reborn", "game", "sqpack"));
            }
            var appdata = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appdata)) list.Add(Path.Combine(appdata, "XIVLauncher", "ffxiv", "game", "sqpack"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            // XIV on Mac (Wine prefix)
            list.Add(Path.Combine(home, "Library", "Application Support", "XIV on Mac", "wineprefix", "drive_c", "Program Files (x86)", "SquareEnix", "FINAL FANTASY XIV - A Realm Reborn", "game", "sqpack"));
            // Official Mac client (Wine bottle)
            list.Add(Path.Combine(home, "Library", "Application Support", "FINAL FANTASY XIV ONLINE", "Bottles", "published_Final_Fantasy", "drive_c", "Program Files (x86)", "SquareEnix", "FINAL FANTASY XIV - A Realm Reborn", "game", "sqpack"));
            // CrossOver default bottle
            list.Add(Path.Combine(home, "Library", "Application Support", "CrossOver", "Bottles", "FINAL FANTASY XIV", "drive_c", "Program Files (x86)", "SquareEnix", "FINAL FANTASY XIV - A Realm Reborn", "game", "sqpack"));
        }
        else
        {
            list.Add(Path.Combine(home, ".xlcore", "ffxiv", "game", "sqpack"));
            list.Add(Path.Combine(home, ".steam", "steam", "steamapps", "common", "FINAL FANTASY XIV Online", "game", "sqpack"));
            list.Add(Path.Combine(home, ".steam", "steam", "steamapps", "common", "FINAL FANTASY XIV - A Realm Reborn", "game", "sqpack"));
        }
        return list;
    }

    public static string? AutoDetect()
    {
        foreach (var c in Candidates())
        {
            var n = Normalize(c);
            if (n != null) return n;
        }
        return null;
    }
}
