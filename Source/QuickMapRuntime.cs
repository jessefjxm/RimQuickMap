using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimQuickMap
{
    /// <summary>
    /// 运行期：InitNewGame 收尾（写报告/对镜头/安排存盘）、每帧门控检查、游戏内新图生成、延迟存盘。
    /// 全部状态都是 static 运行态，不参与存档序列化（避免读档时重复触发）。
    /// </summary>
    internal static class QuickMapRuntime
    {
        private static int lastPollFrame = -9999;
        private static bool inGamePending;
        private static bool saveScheduled;
        private static string pendingSaveName;
        private static float pendingSaveDue;
        private static int saveAttempts;

        private sealed class ShotTask
        {
            public IntVec3 Cell;
            public float Size;
            public string Path;
        }

        private static readonly List<ShotTask> shotTasks = new List<ShotTask>();
        private static int shotWaitFrames;
        private static bool shotCameraApplied;

        // 邻居加载观察：固定镜头，先拍 early，再等 Find.Maps 稳定后拍 loaded。
        private static bool loadShotsActive;
        private static string loadShotsDir;
        private static QuickMapRequest loadReq;
        private static Map loadMap;
        private static QuickMapSelection loadSelection;
        private static float loadStartRealtime;
        private static float loadNextProgress;
        private static float loadStableSince = -1f;
        private static int loadLastMapCount = -1;
        private static bool loadEarlyCaptured;
        private static bool loadLoadedCaptured;
        private static readonly System.Collections.Generic.HashSet<int> loadStageCaptured =
            new System.Collections.Generic.HashSet<int>();
        private static int camPinFrame;
        private static IntVec3 pinnedCell;
        private static float pinnedSize;
        // 时钟钉住：每次截图前把 TicksGame 调到目标小时，保证同图 A/B 光照一致。
        private static int pinnedHour = -1;
        // 地图生成是否已完成（status=OK 之后才允许截图，否则会拍到半成品地形）
        private static bool generationDone;
        private static int hourPinLogged;

        // 全景截图：等生成完成后按 4 行 x 3 列、RootSize=60 拍 12 张，供离线拼接。
        private static string panoDir;
        private static float panoStartRealtime;
        private static int panoIndex;
        private static int panoWaitFrames;
        private static bool panoCameraApplied;
        private static readonly List<IntVec3> panoCells = new List<IntVec3>();
        private const int panoCols = 3;
        private const float panoCellSize = 60f;   // 原版最大 zoom：9 px/格 @1080p

        /// <summary>Harmony postfix on Verse.Game.InitNewGame().</summary>
        public static void OnNewGameInitialized()
        {
            generationDone = false;
            var req = QuickMapContext.PendingStartup;
            if (req == null)
            {
                return;
            }

            try
            {
                var selection = QuickMapContext.PendingSelection;
                var map = Current.Game != null ? Current.Game.CurrentMap : null;
                if (map == null)
                {
                    map = Find.AnyPlayerHomeMap;
                }

                if (map == null)
                {
                    QuickMapReport.WriteFailure(req, "InitNewGame finished but there is no player map");
                    return;
                }

                ApplyFocus(req, selection, map);
                ApplyCamera(req);
                if (req.RevealFog)
                {
                    map.fogGrid.ClearAllFog();
                    Log.Message("[RimQuickMap] fog cleared for screenshots");
                }

                ScheduleShots(req, map);
                if (!string.IsNullOrEmpty(req.LoadShots))
                {
                    StartLoadShots(req, map, selection);
                }
                if (!string.IsNullOrEmpty(req.Panorama))
                {
                    StartPanorama(req, map);
                }

                var dumpPath = QuickMapDump.Write(req, map, selection, "startup");
                generationDone = true;
                QuickMapReport.WriteSuccess(req, selection, "OK", map, "startup", dumpPath);
                ScheduleSave(req);
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] post-init failed: " + e);
                QuickMapReport.WriteFailure(req, e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                QuickMapContext.PendingStartup = null;
                QuickMapContext.PendingSelection = null;
                QuickMapContext.ActiveRequest = null;
            }
        }

        /// <summary>Harmony postfix on Verse.Root_Play.Update()（每帧，不受暂停影响）。</summary>
        public static void OnFrame()
        {
            try
            {
                PollInGameGate();
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] in-game gate poll failed: " + e);
            }

            try
            {
                PollSave();
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] save scheduler failed: " + e);
            }

            try
            {
                PollShots();
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] screenshot scheduler failed: " + e);
            }

            try
            {
                PollRingProbe();
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] ring probe failed: " + e.Message);
            }

            try
            {
                PollPanorama();
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] panorama scheduler failed: " + e);
            }

            try
            {
                PollLoadShots();
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] load-shot scheduler failed: " + e);
            }

            try
            {
                PollShotMap();
                PollShotMapWide();
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] shotmap scheduler failed: " + e);
            }
        }

        // ------------------------------------------------------------------
        // shotmap（2026-12-12，用户要求“整个殖民地截图”）：
        //   读档后不生成任何地图，只把相机钉到 camera=x,z,size 拍整张殖民地，
        //   先拍 before（刚读档、邻居还没铺），再等 Find.Maps 稳定 ≥5s 拍 after（邻居加载完），
        //   同时 dumpall 一份。门控：quickmap-next.txt 里 shotmap=1。
        // ------------------------------------------------------------------
        private static bool shotMapActive;
        private static int shotMapStage;
        private static int shotMapLastMaps = -1;
        private static float shotMapStableSince = -1f;
        private static string shotMapDir;
        private static QuickMapRequest shotMapReq;
        private static int shotMapFrame;
        private static float shotMapStart;
        private static readonly System.Collections.Generic.Queue<int> shotMapPending = new System.Collections.Generic.Queue<int>();
        private static int shotMapCaptureFrame = -1;
        private static int shotMapSub;
        private static int shotMapWideFrame = -1;

        private static void StartShotMap(QuickMapRequest req)
        {
            var raw = !string.IsNullOrEmpty(req.Shots) ? req.Shots : req.LoadShots;
            shotMapDir = ResolveLoadShotsDir(raw);
            if (string.IsNullOrEmpty(shotMapDir))
            {
                Log.Warning("[RimQuickMap] shotmap: no shots/loadshots dir; aborting");
                return;
            }
            Directory.CreateDirectory(shotMapDir);
            shotMapReq = req;
            ApplyCamera(req);
            ApplyPinnedHour();
            shotMapActive = true;
            shotMapStage = 0;
            shotMapFrame = 0;
            shotMapLastMaps = -1;
            shotMapStableSince = -1f;
            shotMapStart = Time.realtimeSinceStartup;
            Log.Message("[RimQuickMap] shotmap begin dir=" + shotMapDir + " maps=" + Find.Maps.Count
                        + " camera=" + (string.IsNullOrEmpty(req.Camera) ? "-" : req.Camera));
        }

        private static void PollShotMap()
        {
            if (!shotMapActive) return;
            if (Current.Game == null || Find.Maps.Count == 0)
            {
                shotMapActive = false;
                return;
            }

            var now = Time.realtimeSinceStartup;
            shotMapFrame++;
            if (shotMapStage >= 2) return;
            if (shotMapFrame % 15 == 0) ApplyPinnedCamera();

            if (shotMapStage == 0)
            {
                if (shotMapFrame < 3) return;   // 让相机先落位
                ApplyPinnedCamera();
                ApplyPinnedHour();
                var beforePath = Path.Combine(shotMapDir, "colony-before-neighbours.png");
                ScreenCapture.CaptureScreenshot(beforePath);
                shotMapLastMaps = Find.Maps.Count;
                shotMapStableSince = -1f;
                shotMapStage = 1;
                Log.Message("[RimQuickMap] shotmap before path=" + beforePath + " maps=" + Find.Maps.Count
                            + " rootSize=" + (Find.CameraDriver != null ? Find.CameraDriver.RootSize.ToString("0.#") : "?"));
                return;
            }

            // stage 1：等邻居铺完（Find.Maps 稳定 >=5s，至少 2 张图；或 90s 超时）
            var maps = Find.Maps.Count;
            if (maps != shotMapLastMaps)
            {
                var grew = maps > shotMapLastMaps;
                var prev = shotMapLastMaps;
                shotMapLastMaps = maps;
                shotMapStableSince = now;
                if (grew && maps > 1)
                {
                    // 每加载一张新邻居都要留一张：把跳过的中间数量也补进队列（1→2→3…）
                    var from = prev > 1 ? prev + 1 : 2;
                    for (var n = from; n <= maps; n++) shotMapPending.Enqueue(n);
                    if (shotMapCaptureFrame < 0) shotMapCaptureFrame = shotMapFrame + 20;
                }
                return;
            }
            if (shotMapPending.Count > 0 && shotMapFrame >= shotMapCaptureFrame)
            {
                // 每次触发都先拍近景，再（若有）拍广角；用 shotMapSub 记录子步骤
                var n = shotMapPending.Peek();
                if (shotMapSub == 0)
                {
                    ApplyPinnedCamera();
                    ApplyPinnedHour();
                    var loadPath = Path.Combine(shotMapDir, "load-" + n + ".png");
                    ScreenCapture.CaptureScreenshot(loadPath);
                    WriteHostTerrainDigest(shotMapReq, "load-" + n);
                    Log.Message("[RimQuickMap] shotmap load=" + n + " path=" + loadPath + " (maps now " + maps + ")");
                    shotMapSub = string.IsNullOrEmpty(shotMapReq.Camera2) ? 2 : 1;
                    shotMapCaptureFrame = shotMapFrame + 10;
                    return;
                }
                if (shotMapSub == 1)
                {
                    // 先切到广角机位，等相机真的落位（下一轮再拍），否则拍到的是上一机位
                    var savedCamera = shotMapReq.Camera;
                    shotMapReq.Camera = shotMapReq.Camera2;
                    ApplyCamera(shotMapReq);
                    shotMapReq.Camera = savedCamera;
                    ApplyPinnedCamera();
                    shotMapSub = 2;
                    shotMapCaptureFrame = shotMapFrame + 12;
                    return;
                }
                if (shotMapSub == 2)
                {
                    ApplyPinnedCamera();
                    ApplyPinnedHour();
                    var widePath = Path.Combine(shotMapDir, "load-" + n + "-wide.png");
                    ScreenCapture.CaptureScreenshot(widePath);
                    Log.Message("[RimQuickMap] shotmap load=" + n + " wide path=" + widePath);
                    shotMapSub = 3;
                    shotMapCaptureFrame = shotMapFrame + 10;
                    return;
                }
                // 恢复近景机位，给下一张留给下一次
                var savedBack = shotMapReq.Camera;
                if (!string.IsNullOrEmpty(shotMapReq.Camera))
                {
                    ApplyCamera(shotMapReq);
                    ApplyPinnedCamera();
                }
                shotMapPending.Dequeue();
                shotMapSub = 0;
                shotMapCaptureFrame = shotMapPending.Count > 0 ? shotMapFrame + 14 : -1;
                return;
            }
            if (shotMapStableSince < 0f) shotMapStableSince = now;
            var stable = now - shotMapStableSince;
            var timeout = now - shotMapStart > 90f;
            if (maps >= (shotMapReq.ShotMapWaitMaps > 0 ? shotMapReq.ShotMapWaitMaps : 2) && stable >= 5f || timeout)
            {
                ApplyPinnedCamera();
                ApplyPinnedHour();
                var afterPath = Path.Combine(shotMapDir, "colony-after-neighbours.png");
                ScreenCapture.CaptureScreenshot(afterPath);
                if (!string.IsNullOrEmpty(shotMapReq.Dump)) DumpAllMaps(shotMapReq, "shotmap");
                if (!string.IsNullOrEmpty(shotMapReq.Camera2))
                {
                    // 再拍一张广角：切到第二机位，20 帧后拍
                    var savedCamera = shotMapReq.Camera;
                    shotMapReq.Camera = shotMapReq.Camera2;
                    ApplyCamera(shotMapReq);
                    shotMapReq.Camera = savedCamera;
                    shotMapStage = 3;
                    shotMapWideFrame = shotMapFrame + 20;
                }
                else
                {
                    shotMapActive = false;
                }
                shotMapStage = shotMapStage == 3 ? 3 : 2;
                Log.Message("[RimQuickMap] shotmap ok maps=" + maps + " path=" + afterPath
                            + " stable=" + stable.ToString("0.0") + "s dumpall=" + (shotMapReq.DumpAll ? 1 : 0));
            }
        }


        private static void PollShotMapWide()
        {
            if (!shotMapActive || shotMapStage != 3) return;
            if (shotMapFrame < shotMapWideFrame) return;
            ApplyPinnedCamera();
            ApplyPinnedHour();
            var wide = Path.Combine(shotMapDir, "colony-after-neighbours-wide.png");
            ScreenCapture.CaptureScreenshot(wide);
            Log.Message("[RimQuickMap] shotmap wide path=" + wide);
            shotMapStage = 4;
            shotMapActive = false;
        }

        /// <summary>把游戏时钟拨到 <see cref="pinnedHour"/> 点（同图 A/B 光照一致）；-1 时不动。</summary>
        private static void ApplyPinnedHour()
        {
            if (pinnedHour < 0 || Current.Game == null)
            {
                return;
            }
            var map = Find.CurrentMap;
            var tm = Find.TickManager;
            if (map == null || tm == null || Find.WorldGrid == null)
            {
                return;
            }
            try
            {
                var before = GenLocalDate.HourOfDay(map);
                var delta = (pinnedHour - before) * (GenDate.TicksPerDay / 24);
                if (delta != 0)
                {
                    tm.DebugSetTicksGame((int)(tm.TicksGame + delta));
                }
                var after = GenLocalDate.HourOfDay(map);
                if (after != pinnedHour || hourPinLogged < 3)
                {
                    hourPinLogged++;
                    Log.Message("[RimQuickMap] hour pin: target=" + pinnedHour + " before=" + before
                                + " after=" + after + " ticksAbs=" + tm.TicksAbs
                                + " speed=" + tm.CurTimeSpeed);
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce("[RimQuickMap] pin hour failed: " + e.Message, 0x5A17);
            }
        }

        private static void ApplyCamera(QuickMapRequest req)
        {
            pinnedHour = req != null ? req.Hour : -1;
            ApplyPinnedHour();
            if (string.IsNullOrEmpty(req.Camera))
            {
                return;
            }

            var parts = req.Camera.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            float x, z, size;
            if (parts.Length != 3
                || !float.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out x)
                || !float.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out z)
                || !float.TryParse(parts[2].Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out size))
            {
                Log.Warning("[RimQuickMap] bad camera='" + req.Camera + "' (expected x,z,size)");
                return;
            }

            pinnedCell = new IntVec3((int)x, 0, (int)z);
            pinnedSize = size;
            // 全景截图用：原版相机 sizeRange.max=60，SetRootSize 之后会被 Update 每帧夹回 60。
            // dev 工具需要 zoom-out 到 130 拍整张 250 地图，所以先把上限抬高（只影响本次进程）。
            var driver = Find.CameraDriver;
            if (driver != null && driver.config != null && driver.config.sizeRange.max < size)
            {
                driver.config.sizeRange = new FloatRange(driver.config.sizeRange.min, size + 20f);
                Log.Message("[RimQuickMap] camera sizeRange max raised to " + driver.config.sizeRange.max.ToString("0.#"));
            }

            Find.CameraDriver.JumpToCurrentMapLoc(pinnedCell);
            Find.CameraDriver.SetRootSize(size);
            Log.Message("[RimQuickMap] camera=" + (int)x + "," + (int)z + "," + size.ToString("0.#"));
        }

        private static void StartLoadShots(QuickMapRequest req, Map map, QuickMapSelection selection)
        {
            var dir = ResolveLoadShotsDir(req.LoadShots);
            if (dir == null || map == null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(dir);
                loadReq = req;
                loadMap = map;
                loadSelection = selection;
                loadShotsDir = dir;
                loadStartRealtime = Time.realtimeSinceStartup;
                loadNextProgress = loadStartRealtime + 10f;
                loadStableSince = -1f;
                loadLastMapCount = -1;
                loadEarlyCaptured = false;
                loadStageCaptured.Clear();
                loadLoadedCaptured = false;
                camPinFrame = 0;
                loadShotsActive = true;
                if (pinnedSize <= 0f)
                {
                    pinnedCell = map.Center;
                    pinnedSize = 60f;
                }

                ApplyPinnedCamera();
                File.WriteAllText(Path.Combine(dir, "loadshots-plan.txt"),
                    "camera=" + pinnedCell.x + "," + pinnedCell.z + "," + pinnedSize.ToString("0.#") + "\n"
                    + "mainMap=" + map.uniqueID + " size=" + map.Size.x + "x" + map.Size.z + "\n"
                    + "expected=Find.Maps.Count grows from 1 to ring count; loaded when stable >=5s\n");
                Log.Message("[RimQuickMap] loadshots begin dir=" + dir + " camera=" + pinnedCell.x + ","
                            + pinnedCell.z + "," + pinnedSize.ToString("0.#") + " maps=" + Find.Maps.Count);
            }
            catch (Exception e)
            {
                loadShotsActive = false;
                Log.Error("[RimQuickMap] start loadshots failed: " + e);
            }
        }

        private static string ResolveLoadShotsDir(string raw)
        {
            try
            {
                return Path.IsPathRooted(raw)
                    ? Path.GetFullPath(raw)
                    : Path.GetFullPath(Path.Combine(QuickMapGate.DataDir(), "quickmap-loadshots", raw));
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] bad loadshots path '" + raw + "': " + e.Message);
                return null;
            }
        }

        private static void ApplyPinnedCamera()
        {
            if (pinnedSize <= 0f || Find.CameraDriver == null)
            {
                return;
            }

            Find.CameraDriver.JumpToCurrentMapLoc(pinnedCell);
            Find.CameraDriver.SetRootSize(pinnedSize);
        }

        private static void CaptureLoadShot(string label)
        {
            if (string.IsNullOrEmpty(loadShotsDir))
            {
                return;
            }

            ApplyPinnedCamera();
            ApplyPinnedHour();
            var path = Path.Combine(loadShotsDir, label + ".png");
            ScreenCapture.CaptureScreenshot(path);
            var cd = Find.CameraDriver;
            Log.Message("[RimQuickMap] loadshot=" + label + " path=" + path
                        + " maps=" + Find.Maps.Count
                        + " mapPos=" + (cd != null ? cd.MapPosition.ToString() : "null")
                        + " rootSize=" + (cd != null ? cd.RootSize.ToString("0.#") : "?")
                        + " elapsed=" + (Time.realtimeSinceStartup - loadStartRealtime).ToString("0.0") + "s");
        }

        private static void PollLoadShots()
        {
            if (!loadShotsActive || !generationDone)
            {
                return;
            }

            if (Current.Game == null || loadMap == null)
            {
                loadShotsActive = false;
                return;
            }

            var now = Time.realtimeSinceStartup;
            if (++camPinFrame % 15 == 0)
            {
                ApplyPinnedCamera();
            }

            if (!loadEarlyCaptured)
            {
                if (LongEventHandler.ShouldWaitForEvent || now - loadStartRealtime < 1f)
                {
                    return;
                }

                CaptureLoadShot("early");
                loadEarlyCaptured = true;
                loadNextProgress = now + 10f;
                return;
            }

            var maps = Find.Maps.Count;
            if (maps != loadLastMapCount)
            {
                loadLastMapCount = maps;
                loadStableSince = now;
                Log.Message("[RimQuickMap] loadshots maps=" + maps + " at "
                            + (now - loadStartRealtime).ToString("0.0") + "s");
                if (loadStageCaptured.Add(maps))
                {
                    LogMapStates("stage-" + maps);
                    CaptureLoadShot("stage-" + maps);
                }
            }
            else if (loadStableSince < 0f)
            {
                loadStableSince = now;
            }

            if (loadLoadedCaptured)
            {
                return;
            }

            if (!LongEventHandler.ShouldWaitForEvent && maps >= 2 && now - loadStableSince >= 5f)
            {
                CaptureLoadShot("loaded");
                if (Find.Maps.Contains(loadMap))
                {
                    QuickMapDump.Write(loadReq, loadMap, loadSelection, "loaded", "mapdump-loaded.txt");
                }
                DumpAllMaps(loadReq, "loaded");

                loadLoadedCaptured = true;
                loadShotsActive = false;
                Log.Message("[RimQuickMap] loadshots done maps=" + maps + " loadedAt="
                            + (now - loadStartRealtime).ToString("0.0") + "s");
                return;
            }

            if (now - loadStartRealtime > 180f)
            {
                CaptureLoadShot("loaded-timeout");
                if (Find.Maps.Contains(loadMap))
                {
                    QuickMapDump.Write(loadReq, loadMap, loadSelection, "loaded", "mapdump-loaded.txt");
                }

                loadLoadedCaptured = true;
                loadShotsActive = false;
                Log.Warning("[RimQuickMap] loadshots timeout maps=" + maps);
                return;
            }

            if (now >= loadNextProgress)
            {
                CaptureLoadShot("progress-" + (int)(now - loadStartRealtime) + "s");
                loadNextProgress = now + 10f;
            }
        }

        // ===== dev 门控：运行时把 RE 的 autoLoadRing 从 0 切到 N（复现"地图先生成完、邻图后加载"）=====
        private static int ringProbeLast = -1;
        private static int ringProbeFrame;
        private static int SetRing(Type modType, int value, string label)
        {
            try
            {
                var settingsProp = modType != null ? AccessTools.Property(modType, "Settings") : null;
                var settings = settingsProp != null ? settingsProp.GetValue(null, null) : null;
                var ringField = settings != null ? AccessTools.Field(settings.GetType(), "autoLoadRing") : null;
                if (ringField == null) return 0;
                ringField.SetValue(settings, value);
                return 1;
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] ring probe (" + label + ") failed: " + e.Message);
                return 0;
            }
        }

        private static void PollRingProbe()
        {
            if (Time.frameCount - ringProbeFrame < 60) return;
            ringProbeFrame = Time.frameCount;
            try
            {
                var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rex-ring.txt");
                if (!System.IO.File.Exists(path)) return;
                var text = System.IO.File.ReadAllText(path).Trim();
                int value;
                if (!int.TryParse(text, out value)) return;
                if (value == ringProbeLast) return;

                var applied = 0;
                applied += SetRing(AccessTools.TypeByName("RimExodus.RimExodusMod"), value, "RimExodus");
                applied += SetRing(AccessTools.TypeByName("RimExodusBorderless.BorderlessMod"), value, "Borderless");
                if (applied == 0)
                {
                    Log.Warning("[RimQuickMap] ring probe: no mod settings/autoLoadRing found.");
                    return;
                }
                ringProbeLast = value;
                Log.Message("[RimQuickMap] ring probe: autoLoadRing = " + value + " (applied to " + applied + " mod(s))");
            }
            catch (Exception e)
            {
                ringProbeLast = -2;
                Log.Warning("[RimQuickMap] ring probe failed: " + e.Message);
            }
        }

        // ===== 全景截图（4 行 x 3 列 @ RootSize=60，离线拼接） =====
        private static void StartPanorama(QuickMapRequest req, Map map)
        {
            try
            {
                var dir = ResolvePanoramaDir(req.Panorama);
                if (dir == null || map == null) return;
                Directory.CreateDirectory(dir);
                panoCells.Clear();
                foreach (var z in new[] { 25, 100, 175, 240 })
                {
                    foreach (var x in new[] { 60, 125, 190 })
                    {
                        panoCells.Add(new IntVec3(x, 0, z));
                    }
                }
                panoDir = dir;
                panoStartRealtime = Time.realtimeSinceStartup;
                panoIndex = 0;
                panoWaitFrames = 0;
                panoCameraApplied = false;
                Log.Message("[RimQuickMap] panorama scheduled dir=" + dir + " shots=" + panoCells.Count
                            + " size=" + panoCellSize.ToString("0.#"));
            }
            catch (Exception e)
            {
                panoDir = null;
                Log.Error("[RimQuickMap] start panorama failed: " + e);
            }
        }

        private static string ResolvePanoramaDir(string raw)
        {
            try
            {
                return Path.IsPathRooted(raw)
                    ? Path.GetFullPath(raw)
                    : Path.GetFullPath(Path.Combine(QuickMapGate.DataDir(), "quickmap-panorama", raw));
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] bad panorama path '" + raw + "': " + e.Message);
                return null;
            }
        }

        private static void PollPanorama()
        {
            if (panoDir == null) return;
            if (Current.Game == null || Find.CurrentMap == null || LongEventHandler.ShouldWaitForEvent) return;
            // 等分帧生成结束：固定 60s 足够（13 mod 档 43 步约 40–50s）。
            if (Time.realtimeSinceStartup - panoStartRealtime < 60f) return;
            if (panoIndex >= panoCells.Count)
            {
                Log.Message("[RimQuickMap] panorama done dir=" + panoDir + " shots=" + panoIndex);
                panoDir = null;
                return;
            }
            if (panoWaitFrames > 0)
            {
                panoWaitFrames--;
                return;
            }
            var cell = panoCells[panoIndex];
            if (!panoCameraApplied)
            {
                var driver = Find.CameraDriver;
                if (driver == null) return;
                driver.JumpToCurrentMapLoc(cell);
                driver.SetRootSize(panoCellSize);
                panoCameraApplied = true;
                panoWaitFrames = 12;
                return;
            }
            var r = panoIndex / panoCols;
            var c = panoIndex % panoCols;
            var path = Path.Combine(panoDir, "pano-" + r + "-" + c + ".png");
            ApplyPinnedHour();
            ScreenCapture.CaptureScreenshot(path);
            Log.Message("[RimQuickMap] panorama shot=" + path + " cell=" + cell.x + "," + cell.z);
            panoIndex++;
            panoCameraApplied = false;
            panoWaitFrames = 6;
        }

        /// <summary>
        /// dev（`dumpall=1`，2026-12-12）：把当前所有地图各 dump 一份到 `dump\map-<uid>\`，
        /// 并写 `dump\pairs.txt`：每对相邻图在各自 GetTileNeighbors 里的边索引、多边形边中点 delta
        /// （= Borderless `VertexPatch.TryComputeOffset` 的算法）、真实 tileOrigin 差。
        /// 目的：抓「跨图地形按同一局部坐标被复制」这类偏移坍缩（delta 应为真实 origin 差）。
        /// 只读，不改地形/存档。
        /// </summary>
        /// <summary>
        /// 每次加载新邻居时，把**宿主地图**的地形摘要写盘：总数 + 顺序哈希 + 各地形计数（前 12）。
        /// 用途：判断“加载第 N 个邻居”是否真的改动了宿主的 terrainGrid（数据层），
        /// 而不是只看像素。输出：<dump>/<tag>/terrain-digest.txt。
        /// </summary>
        private static void WriteHostTerrainDigest(QuickMapRequest req, string tag)
        {
            if (req == null || string.IsNullOrEmpty(req.Dump)) return;
            try
            {
                var map = Find.CurrentMap;
                if (map == null || map.terrainGrid == null) return;
                var grid = map.terrainGrid.topGrid;
                if (grid == null) return;

                uint hash = 2166136261u;
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                for (var i = 0; i < grid.Length; i++)
                {
                    var def = grid[i];
                    var idx = def != null ? (uint)def.shortHash : 0u;
                    hash = (hash ^ (idx & 0xFF)) * 16777619u;
                    hash = (hash ^ ((idx >> 8) & 0xFF)) * 16777619u;
                    hash = (hash ^ ((idx >> 16) & 0xFF)) * 16777619u;
                    if (def != null)
                    {
                        counts.TryGetValue(def.defName, out var c);
                        counts[def.defName] = c + 1;
                    }
                }

                var dir = Path.Combine(req.Dump, tag);
                Directory.CreateDirectory(dir);
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("# host terrain digest tag=" + tag + " maps=" + Find.Maps.Count
                              + " uid=" + map.uniqueID + " tile=" + map.Tile.tileId
                              + " size=" + map.Size.x + "x" + map.Size.z);
                sb.AppendLine("count=" + grid.Length + " fnv1a=" + hash.ToString("x8"));
                var top = new List<KeyValuePair<string, int>>(counts);
                top.Sort((x, y) => y.Value.CompareTo(x.Value));
                for (var ti = 0; ti < top.Count && ti < 12; ti++)
                    sb.AppendLine(top[ti].Key + " " + top[ti].Value);
                foreach (var kv in new List<KeyValuePair<string, int>>())
                    sb.AppendLine(kv.Key + " " + kv.Value);
                File.WriteAllText(Path.Combine(dir, "terrain-digest.txt"), sb.ToString());
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] terrain digest failed: " + e.Message);
            }
        }

        private static void DumpAllMaps(QuickMapRequest req, string mode)
        {
            if (req == null || !req.DumpAll || string.IsNullOrEmpty(req.Dump)) return;
            var baseDir = req.Dump;
            try
            {
                Directory.CreateDirectory(baseDir);
                var seamlessType = AccessTools.TypeByName("RimExodus.MapParent_SeamlessTile");
                var originField = seamlessType != null ? AccessTools.Field(seamlessType, "tileOrigin") : null;
                var buildPolygon = AccessTools.Method(AccessTools.TypeByName("RimExodus.SeamlessPolygonGeometry"),
                    "BuildPolygonVertices", new[] { typeof(int), typeof(int) });

                var sb = new System.Text.StringBuilder();
                sb.AppendLine("# pairs v1 mode=" + mode + " maps=" + Find.Maps.Count
                              + " polygonFn=" + (buildPolygon != null ? 1 : 0)
                              + " seamlessType=" + (seamlessType != null ? 1 : 0));

                foreach (var m in Find.Maps)
                {
                    var origin = Vector2.zero;
                    if (originField != null && m.Parent != null && seamlessType.IsInstanceOfType(m.Parent))
                    {
                        try { origin = (Vector2)originField.GetValue(m.Parent); } catch { }
                    }
                    sb.AppendLine("map uid=" + m.uniqueID + " tile=" + m.Tile.tileId
                                  + " layer=" + m.Tile.Layer + " size=" + m.Size.x
                                  + " parent=" + (m.Parent == null ? "null" : m.Parent.GetType().Name)
                                  + " origin=" + origin.x.ToString("0") + "," + origin.y.ToString("0"));
                }

                for (var i = 0; i < Find.Maps.Count; i++)
                {
                    for (var j = i + 1; j < Find.Maps.Count; j++)
                    {
                        var a = Find.Maps[i];
                        var b = Find.Maps[j];
                        int aEdge, bEdge;
                        string delta;
                        try
                        {
                            var na = new List<PlanetTile>();
                            var nb = new List<PlanetTile>();
                            Find.WorldGrid.GetTileNeighbors(a.Tile, na);
                            Find.WorldGrid.GetTileNeighbors(b.Tile, nb);
                            aEdge = IndexOfTile(na, b.Tile.tileId);
                            bEdge = IndexOfTile(nb, a.Tile.tileId);
                            delta = "-";
                            if (aEdge >= 0 && bEdge >= 0 && buildPolygon != null)
                            {
                                var pa = (List<Vector2>)buildPolygon.Invoke(null, new object[] { a.Tile.tileId, a.Size.x });
                                var pb = (List<Vector2>)buildPolygon.Invoke(null, new object[] { b.Tile.tileId, b.Size.x });
                                if (pa != null && pb != null && aEdge < pa.Count && bEdge < pb.Count)
                                {
                                    var mA = (pa[aEdge] + pa[(aEdge + 1) % pa.Count]) * 0.5f;
                                    var mB = (pb[bEdge] + pb[(bEdge + 1) % pb.Count]) * 0.5f;
                                    var d = mA - mB;
                                    delta = Mathf.RoundToInt(d.x) + "," + Mathf.RoundToInt(d.y);
                                }
                            }
                        }
                        catch (Exception e)
                        {
                            aEdge = bEdge = -1;
                            delta = "err:" + e.GetType().Name;
                        }
                        sb.AppendLine("pair a=" + a.uniqueID + "/" + a.Tile.tileId + " b=" + b.uniqueID + "/" + b.Tile.tileId
                                      + " aEdge=" + aEdge + " bEdge=" + bEdge + " polyDelta=" + delta);
                    }
                }

                File.WriteAllText(Path.Combine(baseDir, "pairs.txt"), sb.ToString());

                foreach (var m in Find.Maps)
                {
                    req.Dump = Path.Combine(baseDir, "map-" + m.uniqueID);
                    try { QuickMapDump.Write(req, m, null, mode, "mapdump.txt"); }
                    catch (Exception e)
                    {
                        Log.Warning("[RimQuickMap] dumpall map " + m.uniqueID + " failed: " + e.Message);
                    }
                    finally { req.Dump = baseDir; }
                }

                Log.Message("[RimQuickMap] dumpall ok maps=" + Find.Maps.Count + " dir=" + baseDir);
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] dumpall failed: " + e.Message);
            }
            finally
            {
                req.Dump = baseDir;
            }
        }

        private static int IndexOfTile(List<PlanetTile> tiles, int tileId)
        {
            for (var i = 0; i < tiles.Count; i++)
            {
                if (tiles[i].tileId == tileId) return i;
            }
            return -1;
        }

        private static void LogMapStates(string label)
        {
            try
            {
                var modType = AccessTools.TypeByName("RimExodus.IncrementalMapGenerator");
                var curField = modType != null ? AccessTools.Field(modType, "current") : null;
                var genField = modType != null ? AccessTools.Field(modType, "generatingMap") : null;
                var finField = modType != null ? AccessTools.Field(modType, "finalizing") : null;
                var current = curField != null ? curField.GetValue(null) : null;
                var generatingMap = current != null && genField != null ? genField.GetValue(current) as Map : null;
                var finalizing = current != null && finField != null && (bool)finField.GetValue(current);
                var sb = new System.Text.StringBuilder("[RimQuickMap] maps @ " + label + ":");
                for (var i = 0; i < Find.Maps.Count; i++)
                {
                    var m = Find.Maps[i];
                    var parent = m.Parent;
                    var origin = "-";
                    if (parent != null && parent.GetType().Name == "MapParent_SeamlessTile")
                    {
                        var originField = AccessTools.Field(parent.GetType(), "tileOrigin");
                        if (originField != null) origin = originField.GetValue(parent).ToString();
                    }
                    sb.Append(" [").Append(i).Append("] uid=").Append(m.uniqueID)
                      .Append(" tile=").Append(m.Tile)
                      .Append(" parent=").Append(parent != null ? parent.GetType().Name : "null")
                      .Append(" origin=").Append(origin)
                      .Append(" generating=").Append(m == generatingMap)
                      .Append(" finalizing=").Append(m == generatingMap && finalizing);
                }
                Log.Message(sb.ToString());
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] map states log failed: " + e.Message);
            }
        }

        /// <summary>
        /// 真实游戏截图（ScreenCapture，含 UI）：在固定镜头位置拍 center / coast / detail 三张。
        /// 只等 LongEventHandler 结束、相机放好后再拍；产图在 &lt;shots&gt; 目录。
        /// </summary>
        private static void ScheduleShots(QuickMapRequest req, Map map)
        {
            shotTasks.Clear();
            shotCameraApplied = false;
            shotWaitFrames = 0;
            if (string.IsNullOrEmpty(req.Shots) || map == null)
            {
                return;
            }

            var dir = ResolveShotsDir(req.Shots);
            if (dir == null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(dir);
                var center = map.Center;
                AddShot(center, 60f, Path.Combine(dir, "center-60.png"));
                var rot = Find.World.CoastDirectionAt(map.Tile);
                if (rot.IsValid)
                {
                    AddShot(CoastCell(map, rot, 30), 40f, Path.Combine(dir, "coast-40.png"));
                }

                AddShot(center, 24f, Path.Combine(dir, "center-24.png"));
                var plan = "shots=" + shotTasks.Count + "\n"
                           + "mapSize=" + map.Size.x + "x" + map.Size.z + "\n"
                           + "center=" + center.x + "," + center.z + "\n"
                           + "coastCell=" + (rot.IsValid ? CoastCell(map, rot, 30).x + "," + CoastCell(map, rot, 30).z : "-") + "\n";
                File.WriteAllText(Path.Combine(dir, "shots-plan.txt"), plan);
                shotWaitFrames = 60; // 先等界面稳定
                Log.Message("[RimQuickMap] shots scheduled dir=" + dir + " count=" + shotTasks.Count);
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] schedule shots failed: " + e);
            }
        }

        private static IntVec3 CoastCell(Map map, Rot4 rot, int margin)
        {
            var w = map.Size.x;
            var h = map.Size.z;
            if (rot == Rot4.North) return new IntVec3(w / 2, 0, h - margin);
            if (rot == Rot4.South) return new IntVec3(w / 2, 0, margin);
            if (rot == Rot4.East) return new IntVec3(w - margin, 0, h / 2);
            if (rot == Rot4.West) return new IntVec3(margin, 0, h / 2);
            return map.Center;
        }

        private static void AddShot(IntVec3 cell, float size, string path)
        {
            shotTasks.Add(new ShotTask { Cell = cell, Size = size, Path = path });
        }

        private static string ResolveShotsDir(string raw)
        {
            try
            {
                return Path.IsPathRooted(raw)
                    ? Path.GetFullPath(raw)
                    : Path.GetFullPath(Path.Combine(QuickMapGate.DataDir(), "quickmap-shots", raw));
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] bad shots path '" + raw + "': " + e.Message);
                return null;
            }
        }

        private static void PollShots()
        {
            if (shotTasks.Count == 0 || !generationDone || Current.Game == null || LongEventHandler.ShouldWaitForEvent)
            {
                return;
            }

            if (shotWaitFrames > 0)
            {
                shotWaitFrames--;
                return;
            }

            if (!shotCameraApplied)
            {
                var task = shotTasks[0];
                Find.CameraDriver.JumpToCurrentMapLoc(task.Cell);
                Find.CameraDriver.SetRootSize(task.Size);
                shotCameraApplied = true;
                shotWaitFrames = 15;
                return;
            }

            var shot = shotTasks[0];
            shotTasks.RemoveAt(0);
            shotCameraApplied = false;
            shotWaitFrames = 10;
            try
            {
                ApplyPinnedHour();
                ScreenCapture.CaptureScreenshot(shot.Path);
                Log.Message("[RimQuickMap] shot=" + shot.Path + " cam=" + shot.Cell.x + "," + shot.Cell.z
                            + " size=" + shot.Size.ToString("0.#"));
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] screenshot failed: " + e);
            }
        }

        /// <summary>
        /// 游戏内模式：读 &lt;savedatafolder&gt;\quickmap-next.txt，在当前世界里按条件
        /// 新开一张玩家地图（SettleUtility.AddNewHome + GetOrGenerateMap），并切过去。
        /// 每 30 帧检查一次；读到文件后先搬到 consumed 目录，失败不会每帧重试。
        /// </summary>
        private static void PollInGameGate()
        {
            if (Time.frameCount - lastPollFrame < 30)
            {
                return;
            }

            lastPollFrame = Time.frameCount;
            if (inGamePending || Current.Game == null || Current.ProgramState != ProgramState.Playing
                || LongEventHandler.ShouldWaitForEvent || Find.WorldGrid == null)
            {
                return;
            }

            var path = QuickMapGate.FindGate(QuickMapGate.NextFileName);
            if (path == null)
            {
                return;
            }

            QuickMapRequest req;
            try
            {
                req = QuickMapGate.Parse(path, File.ReadAllLines(path), true);
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] in-game gate parse failed: " + e);
                MoveConsumed(path);
                return;
            }

            MoveConsumed(path);
            Log.Message("[RimQuickMap] in-game gate=" + path + " kind=" + req.Kind);

            if (req.ShotMap)
            {
                StartShotMap(req);
                return;
            }

            if (req.Regen)
            {
                var cur = Find.CurrentMap;
                if (cur == null)
                {
                    QuickMapReport.WriteFailure(req, "regen: no current map");
                    return;
                }
                inGamePending = true;
                QuickMapContext.ActiveRequest = req;
                var srcMap = cur;
                // 必须同步在主线程跑：放进 long event 会被切到别的线程，
                // MapGenerator 会抛 "Cannot complete map generation recursively or from another thread"。
                try
                {
                    inGamePending = false;
                    {
                        // 先 dump 一份原始地形，作为 core-match 的基准（同 legend/同 id 口径）
                        var dumpDir = req.Dump;
                        if (!string.IsNullOrEmpty(dumpDir))
                        {
                            req.Dump = System.IO.Path.Combine(dumpDir, "before");
                            try { QuickMapDump.Write(req, srcMap, null, "regen-before"); }
                            catch (Exception db) { Log.Warning("[RimQuickMap] regen-before dump failed: " + db.Message); }
                            req.Dump = dumpDir;
                        }
                        // 诊断：邻居枚举顺序 vs 多边形顶点数（不改 RE/REF，只在 dev 工具里探）
                        try
                        {
                            var nb = new List<PlanetTile>();
                            Find.WorldGrid.GetTileNeighbors(srcMap.Tile, nb);
                            var tv = new List<UnityEngine.Vector3>();
                            Find.WorldGrid.GetTileVertices(srcMap.Tile, tv);
                            var sb = new System.Text.StringBuilder();
                            for (var j = 0; j < nb.Count; j++)
                            {
                                var b = Find.WorldGrid[nb[j]].PrimaryBiome;
                                sb.Append(j + ":" + (b == null ? "null" : b.defName) + " ");
                            }
                            Log.Message("[RimQuickMap] edge-pairing tile=" + srcMap.Tile
                                        + " neighbors=" + nb.Count + " verts=" + tv.Count + " -> " + sb);
                        }
                        catch (Exception ep) { Log.Warning("[RimQuickMap] edge-pairing probe failed: " + ep.Message); }
                        var parent = srcMap.Parent;
                        var genDef = parent != null && parent.MapGeneratorDef != null
                            ? parent.MapGeneratorDef : MapGeneratorDefOf.Base_Player;
                        Log.Message("[RimQuickMap] regen begin tile=" + srcMap.Tile + " size=" + srcMap.Size
                                    + " parent=" + (parent == null ? "null" : parent.GetType().Name)
                                    + " genDef=" + (genDef == null ? "null" : genDef.defName)
                                    + " maps=" + Find.Maps.Count);
                        // 同一 parent 上不能并存两张图：MapGenerator 会因 parent.Map 已存在而越界。
                        // 先卸载旧图（不通知玩家），再在同一 tile 上重新生成。
                        if (Current.Game != null)
                        {
                            Current.Game.DeinitAndRemoveMap(srcMap, false);
                        }
                        var newMap = MapGenerator.GenerateMap(srcMap.Size, parent, genDef, null);
                        if (newMap == null) throw new InvalidOperationException("GenerateMap returned null");
                        if (Current.Game != null) Current.Game.CurrentMap = newMap;
                        pinnedHour = req.Hour;
                        var dumpPath = QuickMapDump.Write(req, newMap, null, "regen");
                        DumpAllMaps(req, "regen");
                        generationDone = true;   // 读档路径不会走 OnNewGameInitialized，截图门要在这里开
                        ScheduleShots(req, newMap);
                        Log.Message("[RimQuickMap] regen ok tile=" + newMap.Tile + " dump=" + dumpPath
                                    + " maps=" + Find.Maps.Count);
                    }
                }
                catch (Exception e)
                {
                    Log.Error("[RimQuickMap] regen failed: " + e);
                }
                return;
            }

            var selection = QuickMapSelector.Select(req);
            if (!selection.Found)
            {
                QuickMapReport.WriteFailure(req, selection.Failure);
                return;
            }

            var tile = selection.Chosen.Tile;
            var mapSize = req.MapSize;
            inGamePending = true;
            QuickMapContext.ActiveRequest = req;
            // 必须同步（主线程）生成：REF 的 MapGenerationCoordinator 要求 generation 在
            // 同一线程完成；异步 long event 会走 RunEventFromAnotherThread，Drain() 直接抛
            // "Cannot complete map generation recursively or from another thread"（2026-12-11 实机）。
            LongEventHandler.QueueLongEvent(delegate
            {
                inGamePending = false;
                Settlement home = null;
                try
                {
                    // 把 AddNewHome 也放进主线程 long event：生成失败时能撤掉这个没有地图的定居点，
                    // 不给后续测试留脏地块。
                    home = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
                    var map = GetOrGenerateMapUtility.GetOrGenerateMap(
                        tile, new IntVec3(mapSize, 1, mapSize), null);
                    if (map == null)
                    {
                        throw new InvalidOperationException("GetOrGenerateMap returned null");
                    }

                    if (Current.Game != null)
                    {
                        Current.Game.CurrentMap = map;
                    }

                    ApplyFocus(req, selection, map);
                    var dumpPath = QuickMapDump.Write(req, map, selection, "ingame");
                    QuickMapReport.WriteSuccess(req, selection, "OK", map, "ingame", dumpPath);
                    ScheduleSave(req);
                }
                catch (Exception e)
                {
                    Log.Error("[RimQuickMap] in-game map generation failed: " + e);
                    if (home != null)
                    {
                        try
                        {
                            Find.WorldObjects.Remove(home);
                            home.Destroy();
                        }
                        catch (Exception cleanup)
                        {
                            Log.Warning("[RimQuickMap] could not remove failed home: " + cleanup.Message);
                        }
                    }

                    QuickMapReport.WriteFailure(req, e.GetType().Name + ": " + e.Message);
                }
                finally
                {
                    QuickMapContext.ActiveRequest = null;
                }
            }, "GeneratingMap", false, null);
        }

        private static void MoveConsumed(string path)
        {
            try
            {
                var dir = Path.Combine(QuickMapGate.DataDir(), "quickmap-consumed");
                Directory.CreateDirectory(dir);
                var target = Path.Combine(dir,
                    "quickmap-next-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".txt");
                File.Move(path, target);
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] could not move consumed gate " + path + ": " + e.Message);
                try
                {
                    File.Move(path, path + ".used");
                }
                catch
                {
                    // 下一轮还会读到；不致命
                }
            }
        }

        private static void ScheduleSave(QuickMapRequest req)
        {
            if (req == null || string.IsNullOrEmpty(req.Save))
            {
                return;
            }

            pendingSaveName = SanitizeSaveName(req.Save);
            pendingSaveDue = Time.realtimeSinceStartup + Mathf.Max(1f, req.SaveDelaySeconds);
            saveAttempts = 0;
            saveScheduled = true;
            Log.Message("[RimQuickMap] save scheduled: " + pendingSaveName
                        + " in " + req.SaveDelaySeconds.ToString("0.#") + "s");
        }

        private static void PollSave()
        {
            if (!saveScheduled || Time.realtimeSinceStartup < pendingSaveDue)
            {
                return;
            }

            var name = pendingSaveName;
            if (string.IsNullOrEmpty(name))
            {
                saveScheduled = false;
                return;
            }

            var path = GenFilePaths.FilePathForSavedGame(name);
            var before = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            try
            {
                GameDataSaveLoader.SaveGame(name);
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] SaveGame('" + name + "') failed: " + e);
            }

            // SaveGame is void and other mods may reject it (for example while an incremental
            // neighbour-map generation is running). Report success only when the file was really
            // (re)written; retry a few times before giving up.
            var after = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (after > before)
            {
                saveScheduled = false;
                pendingSaveName = null;
                saveAttempts = 0;
                QuickMapReport.AppendSaved(path);
                return;
            }

            saveAttempts++;
            if (saveAttempts >= 5)
            {
                saveScheduled = false;
                pendingSaveName = null;
                Log.Warning("[RimQuickMap] save was not written after " + saveAttempts + " attempts: " + name);
                QuickMapReport.AppendSaveFailed(name);
            }
            else
            {
                pendingSaveDue = Time.realtimeSinceStartup + 6f;
                Log.Warning("[RimQuickMap] save not written (attempt " + saveAttempts + "/5); retrying in 6s: " + name);
            }
        }

        private static void ApplyFocus(QuickMapRequest req, QuickMapSelection selection, Map map)
        {
            var mode = req.Focus;
            if (mode == "auto")
            {
                mode = selection != null && selection.Found && selection.Chosen.Coastal ? "shore" : "none";
            }

            if (mode == "none")
            {
                return;
            }

            var cell = map.Center;
            if (mode == "shore" && selection != null && selection.Found)
            {
                var rot = Find.World.CoastDirectionAt(selection.Chosen.Tile);
                if (rot.IsValid)
                {
                    var w = map.Size.x;
                    var h = map.Size.z;
                    var margin = Mathf.Clamp(w / 6, 12, 40);
                    if (rot == Rot4.North)
                    {
                        cell = new IntVec3(w / 2, 0, h - margin);
                    }
                    else if (rot == Rot4.South)
                    {
                        cell = new IntVec3(w / 2, 0, margin);
                    }
                    else if (rot == Rot4.East)
                    {
                        cell = new IntVec3(w - margin, 0, h / 2);
                    }
                    else if (rot == Rot4.West)
                    {
                        cell = new IntVec3(margin, 0, h / 2);
                    }
                }
            }

            Find.CameraDriver.JumpToCurrentMapLoc(cell);
        }

        private static string SanitizeSaveName(string raw)
        {
            var name = raw.Trim();
            foreach (var c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            if (name.Length == 0)
            {
                name = "quickmap";
            }

            return name;
        }
    }
}
