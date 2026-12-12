using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimQuickMap
{
    /// <summary>
    /// 一次 quickmap 请求（门控文件解析结果）。两种模式共用：
    /// - 启动模式：&lt;savedatafolder&gt;\quickmap.txt，配合 -quicktest；
    /// - 游戏内模式：&lt;savedatafolder&gt;\quickmap-next.txt，在当前世界里新开一张图。
    /// </summary>
    public sealed class QuickMapRequest
    {
        public string Kind = "custom";
        public string Seed;
        public float Coverage = 0.3f;
        public int MapSize = 250;
        public int TileId = -1;
        public Hilliness? Hilliness;
        public bool? Coastal;
        public string Biome;
        public int MinOceanNeighbors = -1;
        public int MaxOceanNeighbors = -1;
        /// <summary>要求地块必须带有的 mutator defName（逗号分隔，全部命中；2026-12-11 加）。</summary>
        public string Mutators;
        public string Save;
        public float SaveDelaySeconds = 8f;
        public string Dump;
        /// <summary>dumpall=1（2026-12-12）：在 dump 目录下按 map uid 各写一份 dump，外加 pairs.txt
        /// （每对相邻图的边索引/多边形中点 delta/真实 tileOrigin 差），用于跨图比对与偏移坍缩排查。</summary>
        public bool DumpAll;
        /// <summary>shotmap=1（2026-12-12）：读档后不生成地图，只按 camera= 拍整张殖民地
        /// （before = 刚读档、after = 邻居铺完），并 dumpall。配合 `camera=x,z,size` 用。</summary>
        public bool ShotMap;
        /// <summary>shotmap 等几张图再拍 after（默认 2；新建殖民地只有 1 张时传 1）。</summary>
        public int ShotMapWaitMaps = 2;
        /// <summary>第二机位（通常更远/更广），用于每次加载邻居的细节图与最终广角图。</summary>
        public string Camera2;
        public bool DumpRoofs = true;
        public readonly List<string> SkipSteps = new List<string>();
        public string Camera;
        /// <summary>regen=1：在已加载的存档里把当前地图原地重生成（世界/地块/种子不变），用于同世界复现。</summary>
        public bool Regen;
        /// <summary>截图前把游戏时钟钉到指定小时（0–23，-1 = 不处理）。用于同图 A/B 时光照一致。</summary>
        public int Hour = -1;
        public bool RevealFog;
        public string Shots;
        public string LoadShots;
        /// <summary>全景截图目录：等生成完成后按 4x3 格、RootSize=60 拍 12 张，离线拼接。</summary>
        public string Panorama;
        public string Focus = "auto";
        public string Source = "(none)";
        public string RawText = "";
        public bool InGame;

        // 只在解析期用：区分“用户显式写了这条”与“preset 补的默认值”。
        internal bool CoastalExplicit;
        internal bool MinOceanExplicit;

        public readonly List<string> Warnings = new List<string>();

        public bool HasAnyFilter
        {
            get
            {
                return TileId >= 0 || Hilliness.HasValue || Coastal.HasValue
                    || !string.IsNullOrEmpty(Biome) || MinOceanNeighbors >= 0
                    || !string.IsNullOrEmpty(Mutators);
            }
        }
    }

    /// <summary>
    /// 门控文件读取。目录优先级：
    /// 1) 环境变量 RIMQUICKMAP_DIR（离线探针/测试用）；
    /// 2) 启动参数 -savedatafolder 指向的 profile；
    /// 3) %TEMP%\RimQuickMap。
    /// 同名文件也会在 %TEMP%\RimQuickMap 下兜底。
    /// </summary>
    public static class QuickMapGate
    {
        public const string StartupFileName = "quickmap.txt";
        public const string NextFileName = "quickmap-next.txt";
        public const string TempFolderName = "RimQuickMap";

        public static string DataDir()
        {
            var env = Environment.GetEnvironmentVariable("RIMQUICKMAP_DIR");
            if (!string.IsNullOrEmpty(env))
            {
                return env;
            }

            try
            {
                if (GenCommandLine.TryGetCommandLineArg("savedatafolder", out var folder)
                    && !string.IsNullOrEmpty(folder))
                {
                    return GenFilePaths.SaveDataFolderPath;
                }
            }
            catch
            {
                // 离线探针没有 Unity 环境时会抛；退到 %TEMP%。
            }

            return Path.Combine(Path.GetTempPath(), TempFolderName);
        }

        public static string FindGate(string fileName)
        {
            try
            {
                var primary = Path.Combine(DataDir(), fileName);
                if (File.Exists(primary))
                {
                    return primary;
                }

                var fallback = Path.Combine(Path.GetTempPath(), TempFolderName, fileName);
                if (File.Exists(fallback))
                {
                    return fallback;
                }
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] gate lookup failed: " + e.Message);
            }

            return null;
        }

        public static QuickMapRequest Read(string fileName, bool inGame)
        {
            var path = FindGate(fileName);
            if (path == null)
            {
                return null;
            }

            try
            {
                var req = Parse(path, File.ReadAllLines(path), inGame);
                Log.Message("[RimQuickMap] gate=" + path + " kind=" + req.Kind + " ingame=" + inGame);
                return req;
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] failed to read gate " + path + ": " + e);
                return null;
            }
        }

        /// <summary>纯解析（离线探针可直接喂字符串数组）。</summary>
        public static QuickMapRequest Parse(string source, string[] lines, bool inGame)
        {
            var req = new QuickMapRequest
            {
                Source = source,
                InGame = inGame,
                RawText = lines == null ? "" : string.Join("\n", lines)
            };

            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("//"))
                {
                    continue;
                }

                var eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    req.Warnings.Add("ignored line without '=': " + line);
                    continue;
                }

                var key = line.Substring(0, eq).Trim().ToLowerInvariant();
                var value = line.Substring(eq + 1).Trim().Trim('"');
                if (value.Length == 0)
                {
                    req.Warnings.Add("empty value for " + key);
                    continue;
                }

                try
                {
                    switch (key)
                    {
                        case "kind":
                            req.Kind = value.ToLowerInvariant();
                            break;
                        case "seed":
                            req.Seed = value;
                            break;
                        case "coverage":
                            req.Coverage = Clamp(float.Parse(value, CultureInfo.InvariantCulture), 0.05f, 1f);
                            break;
                        case "mapsize":
                            req.MapSize = Clamp(int.Parse(value, CultureInfo.InvariantCulture), 50, 500);
                            break;
                        case "tile":
                            req.TileId = int.Parse(value, CultureInfo.InvariantCulture);
                            break;
                        case "hilliness":
                            Hilliness h;
                            if (Enum.TryParse(value, true, out h))
                            {
                                req.Hilliness = h;
                            }
                            else
                            {
                                req.Warnings.Add("unknown hilliness: " + value);
                            }
                            break;
                        case "coastal":
                            req.Coastal = ParseBool(value, req);
                            req.CoastalExplicit = true;
                            break;
                        case "biome":
                            req.Biome = value;
                            break;
                        // 2026-12-11：按地块 mutator 过滤（bug94-96 取证用）。
                        // 例：mutator=Coast → 只要带原版 Coast 的地块；多值用逗号，要求全部命中。
                        case "mutator":
                        case "mutators":
                            req.Mutators = value;
                            break;
                        case "minoceanneighbors":
                        case "minoceanneighbours":
                        case "oceanneighbors":
                        case "minocean":
                            req.MinOceanNeighbors = Math.Max(0, int.Parse(value, CultureInfo.InvariantCulture));
                            req.MinOceanExplicit = true;
                            break;
                        case "maxoceanneighbors":
                        case "maxoceanneighbours":
                        case "maxocean":
                            req.MaxOceanNeighbors = Math.Max(0, int.Parse(value, CultureInfo.InvariantCulture));
                            break;
                        case "save":
                            req.Save = value;
                            break;
                        case "dump":
                            req.Dump = value;
                            break;
                        case "dumpall":
                            req.DumpAll = ParseBool(value, req);
                            break;
                        case "shotmap":
                            req.ShotMap = ParseBool(value, req);
                            break;
                        case "waitmaps":
                            req.ShotMapWaitMaps = int.Parse(value.Trim(), CultureInfo.InvariantCulture);
                            break;
                        case "dumproofs":
                            req.DumpRoofs = ParseBool(value, req);
                            break;
                        case "camera":
                            req.Camera = value;
                            break;
                        case "camera2":
                            req.Camera2 = value;
                            break;
                        case "regen":
                            req.Regen = ParseBool(value, req);
                            break;
                        case "hour":
                            req.Hour = (int)Clamp(int.Parse(value.Trim(), CultureInfo.InvariantCulture), 0, 23);
                            break;
                        case "revealfog":
                            req.RevealFog = ParseBool(value, req);
                            break;
                        case "shots":
                            req.Shots = value;
                            break;
                        case "loadshots":
                            req.LoadShots = value;
                            break;
                        case "panorama":
                            req.Panorama = value;
                            break;
                        case "skip":
                        case "skipgensteps":
                            req.SkipSteps.Clear();
                            foreach (var part in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                req.SkipSteps.Add(part.Trim());
                            }
                            break;
                        case "savedelayseconds":
                            req.SaveDelaySeconds = Clamp(float.Parse(value, CultureInfo.InvariantCulture), 1f, 600f);
                            break;
                        case "focus":
                            req.Focus = value.ToLowerInvariant();
                            break;
                        default:
                            req.Warnings.Add("unknown key: " + key);
                            break;
                    }
                }
                catch (Exception e)
                {
                    req.Warnings.Add("bad value for " + key + ": " + value + " (" + e.Message + ")");
                }
            }

            ApplyPreset(req);
            return req;
        }

        private static void ApplyPreset(QuickMapRequest req)
        {
            switch (req.Kind)
            {
                case "plain":
                    if (!req.Hilliness.HasValue) req.Hilliness = Hilliness.Flat;
                    if (!req.CoastalExplicit) req.Coastal = false;
                    if (!req.MinOceanExplicit) req.MinOceanNeighbors = 0;
                    break;
                case "coastal":
                    if (!req.Hilliness.HasValue) req.Hilliness = Hilliness.Flat;
                    if (!req.CoastalExplicit) req.Coastal = true;
                    if (!req.MinOceanExplicit) req.MinOceanNeighbors = 1;
                    break;
                case "custom":
                    break;
                default:
                    req.Warnings.Add("unknown kind '" + req.Kind + "'; treated as custom");
                    req.Kind = "custom";
                    break;
            }

            if (req.Coastal == true && req.MinOceanNeighbors < 0)
            {
                req.MinOceanNeighbors = 1;
            }

            if (req.MaxOceanNeighbors >= 0 && req.MinOceanNeighbors > req.MaxOceanNeighbors)
            {
                req.Warnings.Add("minOceanNeighbors=" + req.MinOceanNeighbors
                                 + " > maxOceanNeighbors=" + req.MaxOceanNeighbors + "; using max only");
                req.MinOceanNeighbors = req.MaxOceanNeighbors;
            }

            if (req.Coastal == false && req.MinOceanNeighbors > 0)
            {
                if (req.CoastalExplicit)
                {
                    req.Warnings.Add("coastal=false conflicts with minOceanNeighbors="
                                     + req.MinOceanNeighbors + "; clearing the ocean-neighbor filter");
                    req.MinOceanNeighbors = 0;
                }
                else
                {
                    req.Warnings.Add("minOceanNeighbors>0 implies coastal=true");
                    req.Coastal = true;
                }
            }

            if (!IsKnownFocus(req.Focus))
            {
                req.Warnings.Add("unknown focus '" + req.Focus + "'; using auto");
                req.Focus = "auto";
            }
        }

        private static bool IsKnownFocus(string focus)
        {
            return focus == "auto" || focus == "none" || focus == "center" || focus == "shore";
        }

        private static bool ParseBool(string value, QuickMapRequest req)
        {
            switch (value.ToLowerInvariant())
            {
                case "1":
                case "true":
                case "yes":
                case "on":
                    return true;
                case "0":
                case "false":
                case "no":
                case "off":
                    return false;
                default:
                    req.Warnings.Add("bad bool: " + value);
                    return false;
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private static float Clamp(float value, float min, float max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}
