using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimQuickMap
{
    /// <summary>
    /// 地图落盘（进阶对比用）：把生成后的 terrainGrid / roofGrid 全格写成可逐格 diff 的文本，
    /// 同时记录世界指纹、地图种子、mod 列表，方便比较「同 seed + 同 tile、不同 mod 组合」的生成差异。
    ///
    /// 文件：&lt;dump&gt;/mapdump.txt（+ request.txt 原始门控）。
    /// 格式：
    ///   # meta 区  key=value
    ///   # terrain legend      下标=defName
    ///   # terrain grid        每行 mapSize.x 个整数（下标），行序 z 从 0 到 size-1
    ///   # roof legend / roof grid（可选，dumproofs=0 关闭）
    /// 逐格比较脚本见 tools/quickmap/compare-mapdumps.py。
    /// </summary>
    public static class QuickMapDump
    {
        private const string FormatVersion = "rimquickmap mapdump v1";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>最近一次成功落盘的路径（供报告/日志使用）。</summary>
        internal static string LastPath;

        internal static string Write(QuickMapRequest req, Map map, QuickMapSelection selection, string mode, string fileName = "mapdump.txt")
        {
            if (req == null || map == null || string.IsNullOrEmpty(req.Dump))
            {
                return null;
            }

            var dir = ResolveDumpDir(req);
            if (dir == null)
            {
                return null;
            }

            try
            {
                Directory.CreateDirectory(dir);
                var terrainNames = new List<string>();
                var terrainIndex = new Dictionary<string, int>();
                var terrainRows = BuildGrid(map, false, terrainNames, terrainIndex, out var terrainCounts);
                var roofNames = new List<string>();
                var roofIndex = new Dictionary<string, int>();
                var roofRows = req.DumpRoofs
                    ? BuildGrid(map, true, roofNames, roofIndex, out _)
                    : null;

                var sb = new StringBuilder(1 << 20);
                sb.AppendLine("# " + FormatVersion);
                sb.AppendLine("mode=" + mode);
                sb.AppendLine("gate=" + OneLine(req.Source));
                sb.AppendLine("kind=" + req.Kind);
                sb.AppendLine("seedString=" + OneLine(Find.World != null ? Find.World.info.seedString : "-"));
                sb.AppendLine("worldSeed=" + (Find.World != null ? Find.World.info.Seed.ToString(CultureInfo.InvariantCulture) : "-"));
                sb.AppendLine("mapSeed=" + MapSeed(map).ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("planetCoverage=" + (Find.World != null ? Find.World.info.planetCoverage.ToString("0.###", CultureInfo.InvariantCulture) : "-"));
                sb.AppendLine("overallRainfall=" + (Find.World != null ? Find.World.info.overallRainfall.ToString() : "-"));
                sb.AppendLine("overallTemperature=" + (Find.World != null ? Find.World.info.overallTemperature.ToString() : "-"));
                sb.AppendLine("overallPopulation=" + (Find.World != null ? Find.World.info.overallPopulation.ToString() : "-"));
                sb.AppendLine("landmarkDensity=" + (Find.World != null ? Find.World.info.landmarkDensity.ToString() : "-"));
                sb.AppendLine("tile=" + map.Tile.tileId.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("tileLayer=" + map.Tile.Layer.LayerID.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("tileHash=" + map.Tile.GetHashCode().ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("mapUniqueId=" + map.uniqueID.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("mapCount=" + Find.Maps.Count.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("mapSize=" + map.Size.x.ToString(CultureInfo.InvariantCulture) + "x" + map.Size.z.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("playerStartSpot=" + PlayerStartSpotText());
                AppendTileInfo(sb, map.Tile, selection);
                sb.AppendLine("worldFingerprint=" + WorldFingerprint(Find.WorldGrid != null ? Find.WorldGrid.Surface : null));
                sb.AppendLine("worldTileCount=" + (Find.WorldGrid != null ? Find.WorldGrid.Surface.TilesCount.ToString(CultureInfo.InvariantCulture) : "-"));
                var mods = ActiveModIds();
                sb.AppendLine("modsHash=" + FnvHex(string.Join("|", mods)));
                sb.AppendLine("mods=" + string.Join("|", mods));
                sb.AppendLine("terrainDefCount=" + terrainNames.Count.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("roofDefCount=" + roofNames.Count.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("generatedAt=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                AppendTopCounts(sb, "terrainTop", terrainCounts, 20);
                if (req.DumpRoofs)
                {
                    AppendTopCounts(sb, "roofTop", BuildRoofCounts(roofRows, roofNames), 20);
                }

                sb.AppendLine();
                sb.AppendLine("# terrain legend");
                for (var i = 0; i < terrainNames.Count; i++)
                {
                    sb.AppendLine(i.ToString(CultureInfo.InvariantCulture) + "=" + terrainNames[i]);
                }
                sb.AppendLine("# terrain grid");
                foreach (var row in terrainRows)
                {
                    sb.AppendLine(row);
                }

                if (req.DumpRoofs)
                {
                    sb.AppendLine("# roof legend");
                    for (var i = 0; i < roofNames.Count; i++)
                    {
                        sb.AppendLine(i.ToString(CultureInfo.InvariantCulture) + "=" + roofNames[i]);
                    }
                    sb.AppendLine("# roof grid");
                    foreach (var row in roofRows)
                    {
                        sb.AppendLine(row);
                    }
                }

                var path = Path.Combine(dir, string.IsNullOrEmpty(fileName) ? "mapdump.txt" : fileName);
                File.WriteAllText(path, sb.ToString(), Utf8NoBom);
                try
                {
                    if (fileName == "mapdump.txt" && !string.IsNullOrEmpty(req.RawText))
                    {
                        File.WriteAllText(Path.Combine(dir, "request.txt"), req.RawText, Utf8NoBom);
                    }
                }
                catch (Exception e)
                {
                    Log.Warning("[RimQuickMap] could not write request.txt: " + e.Message);
                }

                LastPath = path;
                Log.Message("[RimQuickMap] dump=" + path + " bytes=" + new FileInfo(path).Length
                            + " worldFp=" + WorldFingerprint(Find.WorldGrid != null ? Find.WorldGrid.Surface : null)
                            + " mods=" + mods.Count);
                return path;
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] dump failed: " + e);
                return null;
            }
        }

        private static string ResolveDumpDir(QuickMapRequest req)
        {
            var raw = req.Dump.Trim();
            if (raw.Length == 0)
            {
                return null;
            }

            try
            {
                if (Path.IsPathRooted(raw))
                {
                    return Path.GetFullPath(raw);
                }

                return Path.GetFullPath(Path.Combine(QuickMapGate.DataDir(), "quickmap-dumps", raw));
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] bad dump path '" + raw + "': " + e.Message);
                return null;
            }
        }

        private static List<string> BuildGrid(Map map, bool roof, List<string> names,
            Dictionary<string, int> index, out Dictionary<string, int> counts)
        {
            counts = new Dictionary<string, int>();
            var rows = new List<string>(map.Size.z);
            var row = new int[map.Size.x];
            for (var z = 0; z < map.Size.z; z++)
            {
                for (var x = 0; x < map.Size.x; x++)
                {
                    var c = new IntVec3(x, 0, z);
                    string name;
                    if (roof)
                    {
                        var def = map.roofGrid.RoofAt(c);
                        name = def == null ? "<none>" : def.defName;
                    }
                    else
                    {
                        var def = map.terrainGrid.TerrainAt(c);
                        name = def == null ? "<null>" : def.defName;
                    }

                    int idx;
                    if (!index.TryGetValue(name, out idx))
                    {
                        idx = names.Count;
                        names.Add(name);
                        index[name] = idx;
                    }

                    row[x] = idx;
                    int count;
                    counts.TryGetValue(name, out count);
                    counts[name] = count + 1;
                }

                rows.Add(string.Join(" ", row.Select(v => v.ToString(CultureInfo.InvariantCulture)).ToArray()));
            }

            return rows;
        }

        private static Dictionary<string, int> BuildRoofCounts(List<string> rows, List<string> names)
        {
            var counts = new Dictionary<string, int>();
            if (rows == null)
            {
                return counts;
            }

            foreach (var row in rows)
            {
                foreach (var part in row.Split(' '))
                {
                    int idx;
                    if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)
                        || idx < 0 || idx >= names.Count)
                    {
                        continue;
                    }

                    int count;
                    counts.TryGetValue(names[idx], out count);
                    counts[names[idx]] = count + 1;
                }
            }

            return counts;
        }

        private static void AppendTileInfo(StringBuilder sb, PlanetTile tile, QuickMapSelection selection)
        {
            try
            {
                var t = tile.Tile;
                var biome = t.PrimaryBiome;
                sb.AppendLine("tileBiome=" + (biome != null ? biome.defName : "-"));
                sb.AppendLine("tileHilliness=" + t.hilliness);
                sb.AppendLine("tileLandmark=" + (t.Landmark != null ? t.Landmark.def.defName : "-"));
                sb.AppendLine("tileMutators=" + (t.Mutators == null || t.Mutators.Count == 0
                    ? "-"
                    : string.Join(",", t.Mutators.Select(m => m.defName).OrderBy(s => s).ToArray())));
                var coast = Find.World.CoastDirectionAt(tile);
                sb.AppendLine("tileCoastDirection=" + (coast.IsValid ? coast.ToString() : "-"));
                if (selection != null && selection.Found)
                {
                    sb.AppendLine("selectionOceanNeighbors=" + selection.Chosen.OceanNeighbors.ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine("selectionCoastal=" + selection.Chosen.Coastal);
                }
            }
            catch (Exception e)
            {
                sb.AppendLine("tileInfoError=" + OneLine(e.GetType().Name + ": " + e.Message));
            }
        }

        private static string PlayerStartSpotText()
        {
            try
            {
                return MapGenerator.PlayerStartSpotValid
                    ? MapGenerator.PlayerStartSpot.x + "," + MapGenerator.PlayerStartSpot.z
                    : "-";
            }
            catch
            {
                return "-";
            }
        }

        private static int MapSeed(Map map)
        {
            try
            {
                return Gen.HashCombineInt(Find.World.info.Seed, map.Tile.GetHashCode());
            }
            catch
            {
                return 0;
            }
        }

        private static void AppendTopCounts(StringBuilder sb, string key, Dictionary<string, int> counts, int top)
        {
            if (counts == null || counts.Count == 0)
            {
                sb.AppendLine(key + "=-");
                return;
            }

            var parts = counts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Take(top)
                .Select(kv => kv.Key + ":" + kv.Value.ToString(CultureInfo.InvariantCulture))
                .ToArray();
            sb.AppendLine(key + "=" + string.Join(",", parts));
        }

        public static List<string> ActiveModIds()
        {
            try
            {
                return LoadedModManager.RunningModsListForReading
                    .Select(m => m == null ? "?" : (m.PackageId ?? "?"))
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        public static string WorldFingerprint(PlanetLayer layer)
        {
            if (layer == null)
            {
                return "-";
            }

            try
            {
                var h = 14695981039346656037UL;
                h = Mix(h, Find.World.info.seedString);
                h = Mix(h, Find.World.info.planetCoverage);
                h = Mix(h, (int)Find.World.info.overallRainfall);
                h = Mix(h, (int)Find.World.info.overallTemperature);
                h = Mix(h, (int)Find.World.info.overallPopulation);
                h = Mix(h, (int)Find.World.info.landmarkDensity);
                h = Mix(h, layer.TilesCount);
                for (var i = 0; i < layer.TilesCount; i++)
                {
                    var t = layer[i];
                    if (t == null)
                    {
                        h = Mix(h, i);
                        h = Mix(h, "<null-tile>");
                        continue;
                    }

                    h = Mix(h, i);
                    var biome = t.PrimaryBiome;
                    h = Mix(h, biome != null ? biome.defName : "<null-biome>");
                    h = Mix(h, (int)t.hilliness);
                    h = Mix(h, t.elevation);
                    h = Mix(h, t.rainfall);
                    h = Mix(h, t.temperature);
                    h = Mix(h, t.swampiness);
                    h = Mix(h, t.pollution);
                    h = Mix(h, t.Landmark != null ? t.Landmark.def.defName : "");
                    if (t.Mutators != null)
                    {
                        foreach (var m in t.Mutators.Select(x => x.defName).OrderBy(x => x, StringComparer.Ordinal))
                        {
                            h = Mix(h, m);
                        }
                    }
                }

                return h.ToString("x16", CultureInfo.InvariantCulture);
            }
            catch (Exception e)
            {
                return "ERR(" + e.GetType().Name + ")";
            }
        }

        private static ulong Mix(ulong h, string value)
        {
            if (value == null)
            {
                value = "";
            }

            for (var i = 0; i < value.Length; i++)
            {
                h ^= value[i];
                h *= 1099511628211UL;
            }

            h ^= 0xFF;
            h *= 1099511628211UL;
            return h;
        }

        private static ulong Mix(ulong h, int value)
        {
            h ^= (uint)value;
            h *= 1099511628211UL;
            return h;
        }

        private static ulong Mix(ulong h, float value)
        {
            var bits = BitConverter.SingleToInt32Bits(value);
            h ^= (uint)bits;
            h *= 1099511628211UL;
            return h;
        }

        private static string FnvHex(string text)
        {
            var h = 14695981039346656037UL;
            h = Mix(h, text);
            return h.ToString("x16", CultureInfo.InvariantCulture);
        }

        private static string OneLine(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "-";
            }

            return value.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/');
        }
    }
}
