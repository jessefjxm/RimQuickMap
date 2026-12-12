using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using RimQuickMap;

namespace RimQuickMapProbe
{
    /// <summary>
    /// Offline probe（不启动游戏）：加载真实的 RimWorld 1.7 Assembly-CSharp.dll 和构建出的
    /// RimQuickMap.dll，检查目标签名、Harmony 绑定、门控解析和“没有门控时 prefix 返回 true”。
    /// 不调用 Prefix 的生成路径（那会真的生成世界）。
    /// </summary>
    internal static class Program
    {
        private static int failures;

        private static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  OK   " : "  FAIL ") + what);
            if (!ok)
            {
                failures++;
            }
        }

        private static MethodInfo Method(Type type, string name, Type[] args = null,
            BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
        {
            if (args != null)
            {
                return type.GetMethod(name, flags, null, args, null);
            }

            return type.GetMethods(flags).FirstOrDefault(m => m.Name == name);
        }

        private static void Main()
        {
            Console.WriteLine("=== 1. 真实 Assembly-CSharp 上的目标签名 ===");
            var setup = Method(typeof(Root_Play), "SetupForQuickTestPlay",
                Type.EmptyTypes, BindingFlags.Public | BindingFlags.Static);
            Check(setup != null && setup.ReturnType == typeof(void), "Root_Play.SetupForQuickTestPlay() static void");

            var initNewGame = Method(typeof(Game), "InitNewGame",
                Type.EmptyTypes, BindingFlags.Public | BindingFlags.Instance);
            Check(initNewGame != null, "Game.InitNewGame()");

            var rootUpdate = Method(typeof(Root_Play), "Update",
                Type.EmptyTypes, BindingFlags.Public | BindingFlags.Instance);
            Check(rootUpdate != null, "Root_Play.Update()");

            var isCoastal = typeof(Tile).GetProperty("IsCoastal");
            Check(isCoastal != null && isCoastal.PropertyType == typeof(bool), "Tile.IsCoastal");

            var coast = Method(typeof(World), "CoastDirectionAt");
            Check(coast != null && coast.ReturnType == typeof(Rot4), "World.CoastDirectionAt(PlanetTile) -> Rot4");

            var genWorld = Method(typeof(WorldGenerator), "GenerateWorld");
            Check(genWorld != null && genWorld.ReturnType == typeof(World), "WorldGenerator.GenerateWorld(...) -> World");

            var isValid = Method(typeof(TileFinder), "IsValidTileForNewSettlement");
            Check(isValid != null && isValid.ReturnType == typeof(bool), "TileFinder.IsValidTileForNewSettlement(...)");

            var addHome = Method(typeof(SettleUtility), "AddNewHome");
            Check(addHome != null, "SettleUtility.AddNewHome(PlanetTile, Faction)");

            var getMap = Method(typeof(GetOrGenerateMapUtility), "GetOrGenerateMap");
            Check(getMap != null, "GetOrGenerateMapUtility.GetOrGenerateMap(...)");

            var save = Method(typeof(GameDataSaveLoader), "SaveGame");
            Check(save != null, "GameDataSaveLoader.SaveGame(string)");

            var queue = Method(typeof(LongEventHandler), "QueueLongEvent");
            Check(queue != null, "LongEventHandler.QueueLongEvent(...)");

            if (setup == null || initNewGame == null || rootUpdate == null)
            {
                Console.WriteLine("FAILED: 基础目标缺失，后续检查无意义。");
                Environment.Exit(2);
            }

            Console.WriteLine();
            Console.WriteLine("=== 2. 跑 mod 的 static 构造器（真 Harmony 绑定）===");
            Check(typeof(QuickMapBootstrap).GetCustomAttributes(typeof(StaticConstructorOnStartup), false).Length == 1,
                "QuickMapBootstrap 带 [Verse.StaticConstructorOnStartup]");
            try
            {
                RuntimeHelpers.RunClassConstructor(typeof(QuickMapBootstrap).TypeHandle);
            }
            catch (Exception e)
            {
                Check(false, "static 构造器抛异常: " + e.GetType().Name + ": " + e.Message);
            }

            CheckPatched(setup, "SetupForQuickTestPlay", prefix: true, postfix: false);

            var scatterer = AccessTools.TypeByName("Verse.GenStep_Scatterer");
            Check(scatterer != null && scatterer.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic)
                    .Any(m => m.Name == "Generate"),
                "Verse.GenStep_Scatterer.Generate 存在");
            if (scatterer != null)
            {
                var scattererGenerate = AccessTools.Method(scatterer, "Generate");
                CheckPatched(scattererGenerate, "GenStep_Scatterer.Generate", prefix: true, postfix: false);
            }
            CheckPatched(initNewGame, "InitNewGame", prefix: false, postfix: true);
            CheckPatched(rootUpdate, "Root_Play.Update", prefix: false, postfix: true);

            var debugOpener = AccessTools.TypeByName("Verse.DebugWindowsOpener");
            Check(debugOpener != null, "Verse.DebugWindowsOpener");
            if (debugOpener != null)
            {
                var drawButtons = Method(debugOpener, "DrawButtons", Type.EmptyTypes,
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Check(drawButtons != null && drawButtons.ReturnType == typeof(void),
                    "DebugWindowsOpener.DrawButtons()");
                if (drawButtons != null)
                {
                    CheckPatched(drawButtons, "DebugWindowsOpener.DrawButtons (dev toolbar)",
                        prefix: false, postfix: true);
                }
            }

            Console.WriteLine();
            Console.WriteLine("=== 3. 门控解析 ===");
            var plain = QuickMapGate.Parse("probe", new[] { "kind=plain" }, false);
            Check(plain.Kind == "plain" && plain.Hilliness == Hilliness.Flat
                  && plain.Coastal == false && plain.MinOceanNeighbors == 0,
                "plain -> Flat + coastal=false + minOcean=0");
            Check(plain.Warnings.Count == 0, "plain 无警告");

            var coastal = QuickMapGate.Parse("probe",
                new[] { "kind=coastal", "seed=probe-seed", "minoceanneighbors=2", "save=probe-save" }, false);
            Check(coastal.Kind == "coastal" && coastal.Hilliness == Hilliness.Flat
                  && coastal.Coastal == true && coastal.MinOceanNeighbors == 2,
                "coastal -> Flat + coastal=true + minOcean=2");
            Check(coastal.Seed == "probe-seed" && coastal.Save == "probe-save", "seed/save 解析");

            var overrideCoastal = QuickMapGate.Parse("probe",
                new[] { "kind=coastal", "hilliness=LargeHills", "coastal=false" }, false);
            Check(overrideCoastal.Hilliness == Hilliness.LargeHills
                  && overrideCoastal.Coastal == false
                  && overrideCoastal.MinOceanNeighbors == 0,
                "显式 hilliness/coastal 覆盖 preset，冲突被清掉");
            Check(overrideCoastal.Warnings.Count == 1, "冲突给出 1 条警告");

            var bad = QuickMapGate.Parse("probe",
                new[] { "kind=nonsense", "hilliness=Banana", "unknownkey=1", "coverage=9" }, false);
            Check(bad.Kind == "custom" && bad.Warnings.Count >= 3, "未知 kind/枚举/键都进 warnings");
            Check(Math.Abs(bad.Coverage - 1f) < 0.0001f, "coverage 被夹到 1");

            var inGame = QuickMapGate.Parse("probe", new[] { "kind=custom", "tile=123", "mapsize=120" }, true);
            Check(inGame.InGame && inGame.TileId == 123 && inGame.MapSize == 120, "ingame 模式 tile/mapSize");

            var dumpReq = QuickMapGate.Parse("probe",
                new[] { "kind=custom", "tile=123", "dump=D:\\tmp\\qm-dump", "dumproofs=0", "skip=ScatterShrines,ScatterRuins" }, false);
            Check(dumpReq.Dump == "D:\\tmp\\qm-dump" && dumpReq.DumpRoofs == false,
                "dump/dumproofs 解析");
            Check(dumpReq.SkipSteps.Count == 2 && dumpReq.SkipSteps[0] == "ScatterShrines",
                "skip 解析");
            Check(QuickMapDump.WorldFingerprint(null) == "-", "null world fingerprint -> -");
            Check(QuickMapDump.ActiveModIds() != null, "ActiveModIds 不抛异常");

            Console.WriteLine();
            Console.WriteLine("=== 4. 没有门控文件时 prefix 必须放行原版 ===");
            // The DSH file sandbox may deny %TEMP% writes to a child process; allow an override
            // so the probe can run inside the workspace. Public default is still %TEMP%.
            var probeRoot = Environment.GetEnvironmentVariable("RIMQUICKMAP_PROBE_DIR");
            if (string.IsNullOrEmpty(probeRoot)) probeRoot = Path.GetTempPath();
            var dir = Path.Combine(probeRoot, "rimquickmap-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            Environment.SetEnvironmentVariable("RIMQUICKMAP_DIR", dir);
            var fallbackGate = Path.Combine(Path.GetTempPath(), "RimQuickMap", "quickmap.txt");
            if (File.Exists(fallbackGate))
            {
                Console.WriteLine("  SKIP   %TEMP%\\RimQuickMap\\quickmap.txt 存在，跳过 prefix 测试（避免真的生成世界）");
            }
            else
            {
                var result = QuickMapStartup.Prefix();
                Check(result, "无门控时 QuickMapStartup.Prefix() == true（原版路径）");
            }

            Console.WriteLine();
            Console.WriteLine("=== 5. 报告写入（不依赖游戏）===");
            var reportReq = QuickMapGate.Parse(Path.Combine(dir, "quickmap.txt"), new[] { "kind=plain" }, false);
            QuickMapReport.WriteFailure(reportReq, "probe-only");
            var reportPath = Path.Combine(dir, "quickmap-report.txt");
            var reportText = File.Exists(reportPath) ? File.ReadAllText(reportPath) : "";
            Check(reportText.Contains("status=FAILED") && reportText.Contains("kind=plain"),
                "quickmap-report.txt 写入 status/kind");

            Console.WriteLine();
            Console.WriteLine(failures == 0
                ? "结果: 全部通过（0 项失败）"
                : "结果: " + failures + " 项失败");
            Environment.Exit(failures == 0 ? 0 : 1);
        }

        private static void CheckPatched(MethodInfo target, string label, bool prefix, bool postfix)
        {
            Patches info = Harmony.GetPatchInfo(target);
            var prefixes = info != null && info.Prefixes != null
                ? info.Prefixes.Count(p => p.owner == QuickMapBootstrap.HarmonyId)
                : 0;
            var postfixes = info != null && info.Postfixes != null
                ? info.Postfixes.Count(p => p.owner == QuickMapBootstrap.HarmonyId)
                : 0;
            Check(prefix ? prefixes == 1 : prefixes == 0, label + " prefix owner=" + QuickMapBootstrap.HarmonyId);
            Check(postfix ? postfixes == 1 : postfixes == 0, label + " postfix owner=" + QuickMapBootstrap.HarmonyId);
        }
    }
}
