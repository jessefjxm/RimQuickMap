using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimQuickMap
{
    /// <summary>
    /// 启动模式：替换原版 <c>Root_Play.SetupForQuickTestPlay()</c> 的随机起始地块。
    ///
    /// 原版 quicktest 的流程是：
    ///   SetupForQuickTestPlay()  → 生成一个随机世界 + 随机起始地块
    ///   PrepForMapGen() / PreMapGenerate() → 在建殖民地前创建 Settlement
    ///   Game.InitNewGame()       → 按村庄地块生成 250×250 主图
    /// 我们只改中间“选哪一格”，其余完全走原版路径（包括 RE/Borderless 对
    /// MapGenerator 的挂钩、ScenPart_PlayerFaction、pawn 生成）。
    ///
    /// 门控文件：&lt;savedatafolder&gt;\quickmap.txt（或 %TEMP%\RimQuickMap.txt）。
    /// 没有门控文件时 prefix 返回 true，原版行为一字不改。
    /// </summary>
    public static class QuickMapStartup
    {
        /// <summary>Harmony prefix on Verse.Root_Play.SetupForQuickTestPlay().</summary>
        public static bool Prefix()
        {
            QuickMapRequest req;
            try
            {
                req = QuickMapGate.Read(QuickMapGate.StartupFileName, false);
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] gate read failed: " + e);
                return true;
            }

            if (req == null)
            {
                return true;
            }

            QuickMapContext.PendingStartup = req;
            QuickMapContext.PendingSelection = null;
            QuickMapContext.WorldSeedString = null;
            QuickMapContext.ActiveRequest = req;

            try
            {
                Run(req);
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] startup setup failed: " + e);
                QuickMapReport.WriteFailure(req, e.GetType().Name + ": " + e.Message);
                QuickMapContext.PendingStartup = null;
                QuickMapContext.PendingSelection = null;
                QuickMapContext.ActiveRequest = null;
                try
                {
                    RunVanillaFallback();
                }
                catch (Exception e2)
                {
                    Log.Error("[RimQuickMap] vanilla fallback also failed: " + e2);
                }
            }

            // 无论成败都跳过原版方法体：我们已经完整做过它该做的初始化
            // （失败时做了等价的随机 quicktest 初始化）。
            return false;
        }

        /// <summary>主菜单 UI 入口：直接使用给定请求，不经过门控文件。</summary>
        public static bool StartFromUI(QuickMapRequest req)
        {
            if (req == null)
            {
                return false;
            }

            QuickMapContext.PendingStartup = req;
            QuickMapContext.PendingSelection = null;
            QuickMapContext.WorldSeedString = null;
            QuickMapContext.ActiveRequest = req;

            try
            {
                Run(req);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] UI startup failed: " + e);
                QuickMapReport.WriteFailure(req, e.GetType().Name + ": " + e.Message);
                QuickMapContext.PendingStartup = null;
                QuickMapContext.PendingSelection = null;
                QuickMapContext.ActiveRequest = null;
                return false;
            }
        }

        private static void Run(QuickMapRequest req)
        {
            Current.ProgramState = ProgramState.Entry;
            Game.ClearCaches();
            Current.Game = new Game();
            Current.Game.InitData = new GameInitData();
            Current.Game.Scenario = ScenarioDefOf.Crashlanded.scenario;
            Find.Scenario.PreConfigure();
            Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, DifficultyDefOf.Rough);

            var seedString = string.IsNullOrEmpty(req.Seed) ? GenText.RandomSeedString() : req.Seed;
            Current.Game.World = WorldGenerator.GenerateWorld(
                req.Coverage,
                seedString,
                OverallRainfall.Normal,
                OverallTemperature.Normal,
                OverallPopulation.Normal,
                LandmarkDensity.Normal);

            Find.GameInitData.mapSize = req.MapSize;

            var selection = QuickMapSelector.Select(req);
            if (selection.Found)
            {
                Find.GameInitData.startingTile = selection.Chosen.Tile;
                Log.Message("[RimQuickMap] selected " + selection.Chosen.ShortLine
                            + " (matches=" + selection.MatchCount + ")");
            }
            else
            {
                Log.Error("[RimQuickMap] no matching tile: " + selection.Failure);
                Find.GameInitData.ChooseRandomStartingTile();
            }

            Find.Scenario.PostIdeoChosen();

            QuickMapContext.WorldSeedString = Current.Game.World != null ? Current.Game.World.info.seedString : seedString;
            QuickMapContext.PendingSelection = selection;
            QuickMapReport.WriteStartupPending(req, selection, QuickMapContext.WorldSeedString);
        }

        /// <summary>与 Root_Play.SetupForQuickTestPlay 等价的兜底（随机地形）。</summary>
        private static void RunVanillaFallback()
        {
            Current.ProgramState = ProgramState.Entry;
            Game.ClearCaches();
            Current.Game = new Game();
            Current.Game.InitData = new GameInitData();
            Current.Game.Scenario = ScenarioDefOf.Crashlanded.scenario;
            Find.Scenario.PreConfigure();
            Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, DifficultyDefOf.Rough);
            Current.Game.World = WorldGenerator.GenerateWorld(
                0.3f,
                GenText.RandomSeedString(),
                OverallRainfall.Normal,
                OverallTemperature.Normal,
                OverallPopulation.Normal,
                LandmarkDensity.Normal);
            Find.GameInitData.ChooseRandomStartingTile();
            Find.GameInitData.mapSize = 250;
            Find.Scenario.PostIdeoChosen();
            Log.Warning("[RimQuickMap] fell back to vanilla quicktest (random terrain).");
        }
    }
}
