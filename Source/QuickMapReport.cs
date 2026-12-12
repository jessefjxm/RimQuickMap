using System;
using System.IO;
using System.Text;
using Verse;

namespace RimQuickMap
{
    /// <summary>启动模式里 prefix → InitNewGame postfix 之间的交接状态（运行态，不参与存档）。</summary>
    internal static class QuickMapContext
    {
        public static QuickMapRequest PendingStartup;
        public static QuickMapSelection PendingSelection;
        public static string WorldSeedString;

        /// <summary>当前正在走 MapGenerator 的请求（供 GenStep 跳过 patch 读取）。</summary>
        public static QuickMapRequest ActiveRequest;
    }

    /// <summary>
    /// 人类可读报告：&lt;savedatafolder&gt;\quickmap-report.txt（另在 %TEMP%\RimQuickMap\ 兜底一份）。
    /// 同时打一行机器可 grep 的 [RimQuickMap] 日志，供 verify-queue 的 marker 使用。
    /// </summary>
    public static class QuickMapReport
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static void WriteStartupPending(QuickMapRequest req, QuickMapSelection sel, string seed)
        {
            var sb = new StringBuilder();
            Begin(sb, "PENDING", "startup", req);
            sb.AppendLine("seed=" + (seed ?? "-"));
            AppendSelection(sb, sel);
            sb.AppendLine("note=world generated; waiting for Game.InitNewGame()");
            Flush(sb, req);
            Log.Message("[RimQuickMap] status=PENDING mode=startup kind=" + req.Kind
                        + " seed=" + (seed ?? "-")
                        + " tile=" + (sel != null && sel.Found ? sel.Chosen.TileId.ToString() : "-"));
        }

        public static void WriteSuccess(QuickMapRequest req, QuickMapSelection sel, string status, Map map, string mode,
            string dumpPath = null)
        {
            var sb = new StringBuilder();
            Begin(sb, status, mode, req);
            AppendSelection(sb, sel);
            if (map != null)
            {
                sb.AppendLine("mapUid=" + map.uniqueID);
                sb.AppendLine("mapSize=" + map.Size.x + "x" + map.Size.z);
                sb.AppendLine("mapCount=" + Find.Maps.Count);
                sb.AppendLine("mapTile=" + map.Tile.tileId);
            }

            if (!string.IsNullOrEmpty(req.Save))
            {
                sb.AppendLine("save=" + req.Save + " (scheduled)");
            }

            if (!string.IsNullOrEmpty(dumpPath))
            {
                sb.AppendLine("dump=" + dumpPath);
            }
            else if (!string.IsNullOrEmpty(req.Dump))
            {
                sb.AppendLine("dump=" + req.Dump + " (FAILED)");
            }

            AppendWorldFingerprint(sb, map);
            Flush(sb, req);
            Log.Message("[RimQuickMap] status=" + status + " mode=" + mode
                        + " kind=" + req.Kind
                        + " seed=" + (QuickMapContext.WorldSeedString ?? CurrentWorldSeed() ?? req.Seed ?? "-")
                        + " tile=" + (sel != null && sel.Found ? sel.Chosen.TileId.ToString() : "-")
                        + " biome=" + (sel != null && sel.Found ? sel.Chosen.BiomeDefName : "-")
                        + " hilliness=" + (sel != null && sel.Found ? sel.Chosen.Hilliness.ToString() : "-")
                        + " coastal=" + (sel != null && sel.Found ? sel.Chosen.Coastal.ToString() : "-")
                        + " oceanNeighbors=" + (sel != null && sel.Found ? sel.Chosen.OceanNeighbors.ToString() : "-")
                        + " mutators=" + (sel != null && sel.Found && sel.Chosen.Mutators.Length > 0 ? sel.Chosen.Mutators : "-")
                        + " mapUid=" + (map != null ? map.uniqueID.ToString() : "-")
                        + " dump=" + (dumpPath ?? "-")
                        + " worldFp=" + WorldFingerprintText());
        }

        public static void WriteFailure(QuickMapRequest req, string reason)
        {
            var sb = new StringBuilder();
            Begin(sb, "FAILED", req != null && req.InGame ? "ingame" : "startup", req);
            sb.AppendLine("reason=" + (reason ?? "unknown"));
            Flush(sb, req);
            Log.Error("[RimQuickMap] status=FAILED mode=" + (req != null && req.InGame ? "ingame" : "startup")
                      + " kind=" + (req != null ? req.Kind : "-")
                      + " reason=" + (reason ?? "unknown"));
        }

        public static void AppendSaved(string savePath)
        {
            try
            {
                var dir = QuickMapGate.DataDir();
                Directory.CreateDirectory(dir);
                var line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] saved=" + savePath + Environment.NewLine;
                File.AppendAllText(Path.Combine(dir, "quickmap-log.txt"), line, Utf8NoBom);
            }
            catch
            {
                // 报告失败不影响游戏
            }

            Log.Message("[RimQuickMap] saved=" + savePath);
        }

        public static void AppendSaveFailed(string name)
        {
            try
            {
                var dir = QuickMapGate.DataDir();
                Directory.CreateDirectory(dir);
                var line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] saveFailed=" + name + Environment.NewLine;
                File.AppendAllText(Path.Combine(dir, "quickmap-log.txt"), line, Utf8NoBom);
            }
            catch
            {
                // 报告失败不影响游戏
            }

            Log.Warning("[RimQuickMap] save not written: " + name);
        }

        private static void AppendWorldFingerprint(StringBuilder sb, Map map)
        {
            sb.AppendLine("worldFingerprint=" + WorldFingerprintText());
            sb.AppendLine("modsHash=" + ModsHashText());
            if (map != null)
            {
                try
                {
                    sb.AppendLine("mapSeed=" + Gen.HashCombineInt(Find.World.info.Seed, map.Tile.GetHashCode()));
                }
                catch
                {
                    sb.AppendLine("mapSeed=-");
                }
            }
        }

        private static string WorldFingerprintText()
        {
            try
            {
                return QuickMapDump.WorldFingerprint(Find.WorldGrid != null ? Find.WorldGrid.Surface : null);
            }
            catch
            {
                return "-";
            }
        }

        private static string ModsHashText()
        {
            try
            {
                var ids = QuickMapDump.ActiveModIds();
                var h = 14695981039346656037UL;
                foreach (var id in ids)
                {
                    foreach (var ch in id)
                    {
                        h ^= ch;
                        h *= 1099511628211UL;
                    }

                    h ^= 0xFF;
                    h *= 1099511628211UL;
                }

                return h.ToString("x16");
            }
            catch
            {
                return "-";
            }
        }

        private static string CurrentWorldSeed()
        {
            try
            {
                return Find.World != null && Find.World.info != null ? Find.World.info.seedString : null;
            }
            catch
            {
                return null;
            }
        }

        private static void Begin(StringBuilder sb, string status, string mode, QuickMapRequest req)
        {
            sb.AppendLine("# RimQuickMap report");
            sb.AppendLine("status=" + status);
            sb.AppendLine("mode=" + mode);
            sb.AppendLine("time=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            if (req == null)
            {
                return;
            }

            sb.AppendLine("gate=" + req.Source);
            sb.AppendLine("kind=" + req.Kind);
            sb.AppendLine("requestSeed=" + (string.IsNullOrEmpty(req.Seed) ? "-" : req.Seed));
            sb.AppendLine("mapSizeRequested=" + req.MapSize);
            sb.AppendLine("coverage=" + req.Coverage.ToString("0.###"));
            sb.AppendLine("worldSeed=" + (QuickMapContext.WorldSeedString ?? CurrentWorldSeed() ?? "-"));
            if (req.Warnings.Count > 0)
            {
                sb.AppendLine("warnings=" + string.Join(" | ", req.Warnings.ToArray()));
            }
        }

        private static void AppendSelection(StringBuilder sb, QuickMapSelection sel)
        {
            if (sel == null)
            {
                sb.AppendLine("selection=none");
                return;
            }

            if (!sel.Found)
            {
                sb.AppendLine("selection=NOT_FOUND");
                sb.AppendLine("matches=" + sel.MatchCount);
                sb.AppendLine("scannedBuildable=" + sel.ScannedBuildable);
                if (!string.IsNullOrEmpty(sel.Failure))
                {
                    sb.AppendLine("failure=" + sel.Failure);
                }

                for (var i = 0; i < sel.NearMisses.Count && i < 8; i++)
                {
                    sb.AppendLine("near=" + sel.NearMisses[i].ShortLine);
                }

                return;
            }

            var chosen = sel.Chosen;
            sb.AppendLine("selection=FOUND");
            sb.AppendLine("matches=" + sel.MatchCount);
            sb.AppendLine("scannedBuildable=" + sel.ScannedBuildable);
            sb.AppendLine("tile=" + chosen.TileId);
            sb.AppendLine("tileLayer=" + chosen.Tile.Layer.LayerID);
            sb.AppendLine("biome=" + chosen.BiomeDefName);
            sb.AppendLine("biomeLabel=" + chosen.BiomeLabel);
            sb.AppendLine("hilliness=" + chosen.Hilliness);
            sb.AppendLine("coastal=" + chosen.Coastal);
            sb.AppendLine("oceanNeighbors=" + chosen.OceanNeighbors);
            sb.AppendLine("lakeAdjacent=" + chosen.LakeAdjacent);
            sb.AppendLine("canAutoChoose=" + chosen.CanAutoChoose);
            sb.AppendLine("settlementWeight=" + chosen.Weight.ToString("0.###"));
            sb.AppendLine("mutators=" + (chosen.Mutators.Length == 0 ? "-" : chosen.Mutators));
            sb.AppendLine("filterMatch=" + chosen.FilterMatch);
            for (var i = 0; i < sel.Alternatives.Count; i++)
            {
                sb.AppendLine("alt=" + sel.Alternatives[i].ShortLine);
            }
        }

        private static void Flush(StringBuilder sb, QuickMapRequest req)
        {
            var text = sb.ToString();
            try
            {
                var dir = QuickMapGate.DataDir();
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "quickmap-report.txt");
                File.WriteAllText(path, text, Utf8NoBom);
                File.AppendAllText(Path.Combine(dir, "quickmap-log.txt"),
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] "
                    + (req != null ? "kind=" + req.Kind + " " : "")
                    + "report=" + path + Environment.NewLine, Utf8NoBom);

                var tempDir = Path.Combine(Path.GetTempPath(), QuickMapGate.TempFolderName);
                if (!string.Equals(Path.GetFullPath(tempDir), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(tempDir);
                    File.WriteAllText(Path.Combine(tempDir, "quickmap-report.txt"), text, Utf8NoBom);
                }
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] report write failed: " + e.Message);
            }
        }
    }
}
