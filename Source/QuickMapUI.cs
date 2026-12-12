using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimQuickMap
{
    /// <summary>
    /// Adds one icon to RimWorld's top dev toolbar (the one visible on the main menu and in game
    /// when dev mode is on). The icon opens <see cref="Dialog_QuickMap"/>.
    /// </summary>
    internal static class QuickMapToolbar
    {
        private static readonly AccessTools.FieldRef<DebugWindowsOpener, WidgetRow> WidgetRowRef =
            AccessTools.FieldRefAccess<DebugWindowsOpener, WidgetRow>("widgetRow");

        private static readonly AccessTools.FieldRef<DebugWindowsOpener, float> FinalXRef =
            AccessTools.FieldRefAccess<DebugWindowsOpener, float>("widgetRowFinalX");

        public static void Postfix(DebugWindowsOpener __instance)
        {
            try
            {
                if (!Prefs.DevMode)
                {
                    return;
                }

                var row = WidgetRowRef(__instance);
                if (row == null)
                {
                    return;
                }

                var icon = ContentFinder<Texture2D>.Get("UI/RimQuickMapButton", false)
                           ?? TexButton.OpenDebugActionsMenu;
                if (row.ButtonIcon(icon, "RimQuickMap.Tooltip".Translate().ToString()))
                {
                    Find.WindowStack.Add(new Dialog_QuickMap());
                }

                // The immediate window width is computed from this field before DrawButtons runs.
                // Updating it here makes the toolbar wide enough on the next frame.
                FinalXRef(__instance) = row.FinalX;
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] toolbar button failed: " + e.Message);
            }
        }
    }

    /// <summary>
    /// Development-tool dialog: pick map conditions, then either start a new colony (main menu)
    /// or queue a new map in the current game. The file-based interface remains available.
    /// </summary>
    public class Dialog_QuickMap : Window
    {
        private enum CoastMode
        {
            Any,
            Inland,
            Coastal,
            SingleSided
        }

        private static List<BiomeDef> buildableBiomes;

        private static List<BiomeDef> BuildableBiomes
        {
            get
            {
                if (buildableBiomes == null)
                {
                    buildableBiomes = DefDatabase<BiomeDef>.AllDefsListForReading
                        .Where(b => b != null && b.implemented && b.canBuildBase)
                        .OrderBy(b => b.LabelCap.ToString())
                        .ToList();
                }

                return buildableBiomes;
            }
        }

        private string preset = "custom";
        private BiomeDef biome;
        private Hilliness? hilliness;
        private CoastMode coast = CoastMode.Any;
        private int mapSize = 250;
        private string seed = "";
        private string saveName = "";
        private float coverage = 0.3f;
        private int minOcean = -1;
        private int maxOcean = -1;
        private string mutators = "";
        private string focus = "auto";
        private bool showAdvanced;
        private Vector2 scroll;

        public Dialog_QuickMap()
        {
            doCloseX = true;
            closeOnCancel = true;
            absorbInputAroundWindow = true;
            draggable = true;
            onlyOneOfTypeAllowed = true;
            preventCameraMotion = true;
        }

        public override Vector2 InitialSize => new Vector2(580f, 660f);

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 34f), "RimQuickMap.Title".Translate());
            Text.Font = GameFont.Small;

            bool startup = Current.ProgramState == ProgramState.Entry;
            Widgets.Label(new Rect(0f, 32f, inRect.width, 42f),
                startup ? "RimQuickMap.Mode.Startup".Translate() : "RimQuickMap.Mode.Ingame".Translate());

            Rect outRect = new Rect(0f, 78f, inRect.width, inRect.height - 132f);
            Rect viewRect = new Rect(0f, 0f, outRect.width - 18f, showAdvanced ? 780f : 520f);
            Widgets.BeginScrollView(outRect, ref scroll, viewRect);
            var list = new Listing_Standard { maxOneColumn = true };
            list.Begin(viewRect);
            try
            {
                DrawBasic(list);
                list.GapLine();
                if (list.ButtonText(showAdvanced
                        ? "RimQuickMap.Advanced.Hide".Translate().ToString()
                        : "RimQuickMap.Advanced.Show".Translate().ToString()))
                {
                    showAdvanced = !showAdvanced;
                }

                if (showAdvanced)
                {
                    DrawAdvanced(list);
                }
            }
            finally
            {
                list.End();
                Widgets.EndScrollView();
            }

            Rect footer = new Rect(0f, inRect.height - 44f, inRect.width, 38f);
            if (Widgets.ButtonText(new Rect(footer.x, footer.y, 170f, 38f),
                    "RimQuickMap.Generate".Translate().ToString()))
            {
                TryGenerate();
            }

            if (Widgets.ButtonText(new Rect(footer.x + 180f, footer.y, 120f, 38f),
                    "RimQuickMap.Cancel".Translate().ToString()))
            {
                Close();
            }
        }

        private void DrawBasic(Listing_Standard list)
        {
            list.Label("RimQuickMap.Preset".Translate());
            Rect presetRect = list.GetRect(30f);
            float width = (presetRect.width - 16f) / 3f;
            if (Widgets.ButtonText(new Rect(presetRect.x, presetRect.y, width, 30f),
                    "RimQuickMap.Preset.Plain".Translate().ToString()))
            {
                ApplyPlain();
            }

            if (Widgets.ButtonText(new Rect(presetRect.x + width + 8f, presetRect.y, width, 30f),
                    "RimQuickMap.Preset.Coastal".Translate().ToString()))
            {
                ApplyCoastal();
            }

            if (Widgets.ButtonText(new Rect(presetRect.x + (width + 8f) * 2f, presetRect.y, width, 30f),
                    "RimQuickMap.Preset.Custom".Translate().ToString()))
            {
                preset = "custom";
            }

            list.Gap(4f);
            if (list.ButtonText("RimQuickMap.Biome".Translate().ToString() + ": " + BiomeLabel))
            {
                OpenBiomeMenu();
            }

            if (list.ButtonText("RimQuickMap.Hilliness".Translate().ToString() + ": " + HillinessLabel))
            {
                OpenHillinessMenu();
            }

            if (list.ButtonText("RimQuickMap.Coast".Translate().ToString() + ": " + CoastLabel))
            {
                OpenCoastMenu();
            }

            list.Label("RimQuickMap.MapSize".Translate().ToString() + ": " + mapSize);
            Rect sizeRect = list.GetRect(28f);
            mapSize = Mathf.RoundToInt(Widgets.HorizontalSlider(sizeRect, mapSize, 50f, 500f, false,
                null, null, null, 10f));
            mapSize = Mathf.Clamp(mapSize, 50, 500);

            seed = list.TextEntryLabeled("RimQuickMap.Seed".Translate().ToString(), seed);
            if (list.ButtonText("RimQuickMap.Randomize".Translate().ToString()))
            {
                RandomizeAll();
            }

            Text.Font = GameFont.Tiny;
            list.Label("RimQuickMap.RandomizeHint".Translate());
            Text.Font = GameFont.Small;
        }

        private void DrawAdvanced(Listing_Standard list)
        {
            if (list.ButtonText("RimQuickMap.MinOcean".Translate().ToString() + ": " + OceanLabel(minOcean)))
            {
                OpenOceanMenu(true);
            }

            if (list.ButtonText("RimQuickMap.MaxOcean".Translate().ToString() + ": " + OceanLabel(maxOcean)))
            {
                OpenOceanMenu(false);
            }

            float newCoverage = list.SliderLabeled("RimQuickMap.Coverage".Translate().ToString(),
                coverage, 0.05f, 1f);
            coverage = Mathf.Round(newCoverage * 20f) / 20f;
            coverage = Mathf.Clamp(coverage, 0.05f, 1f);

            mutators = list.TextEntryLabeled("RimQuickMap.Mutators".Translate().ToString(), mutators);
            saveName = list.TextEntryLabeled("RimQuickMap.SaveName".Translate().ToString(), saveName);
            if (list.ButtonText("RimQuickMap.Focus".Translate().ToString() + ": " + FocusLabel))
            {
                OpenFocusMenu();
            }
        }

        private string BiomeLabel =>
            biome == null ? "RimQuickMap.Any".Translate().ToString() : biome.LabelCap.ToString();

        private string HillinessLabel =>
            hilliness.HasValue ? HillinessName(hilliness.Value) : "RimQuickMap.Any".Translate().ToString();

        private string CoastLabel
        {
            get
            {
                switch (coast)
                {
                    case CoastMode.Inland:
                        return "RimQuickMap.Coast.Inland".Translate().ToString();
                    case CoastMode.Coastal:
                        return "RimQuickMap.Coast.Coastal".Translate().ToString();
                    case CoastMode.SingleSided:
                        return "RimQuickMap.Coast.SingleSided".Translate().ToString();
                    default:
                        return "RimQuickMap.Any".Translate().ToString();
                }
            }
        }

        private static string HillinessName(Hilliness value)
        {
            switch (value)
            {
                case Hilliness.Flat:
                    return "RimQuickMap.Hilliness.Flat".Translate().ToString();
                case Hilliness.SmallHills:
                    return "RimQuickMap.Hilliness.SmallHills".Translate().ToString();
                case Hilliness.LargeHills:
                    return "RimQuickMap.Hilliness.LargeHills".Translate().ToString();
                case Hilliness.Mountainous:
                    return "RimQuickMap.Hilliness.Mountainous".Translate().ToString();
                default:
                    return value.ToString();
            }
        }

        private string FocusLabel
        {
            get
            {
                switch (focus)
                {
                    case "none":
                        return "RimQuickMap.Focus.None".Translate().ToString();
                    case "center":
                        return "RimQuickMap.Focus.Center".Translate().ToString();
                    case "shore":
                        return "RimQuickMap.Focus.Shore".Translate().ToString();
                    default:
                        return "RimQuickMap.Focus.Auto".Translate().ToString();
                }
            }
        }

        private static string OceanLabel(int value)
        {
            return value < 0 ? "RimQuickMap.Any".Translate().ToString() : value.ToString();
        }

        private void OpenBiomeMenu()
        {
            var options = new List<FloatMenuOption>
            {
                new FloatMenuOption("RimQuickMap.Any".Translate().ToString(), delegate
                {
                    biome = null;
                    preset = "custom";
                })
            };

            foreach (var def in BuildableBiomes)
            {
                var chosen = def;
                options.Add(new FloatMenuOption(chosen.LabelCap.ToString(), delegate
                {
                    biome = chosen;
                    preset = "custom";
                }));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void OpenHillinessMenu()
        {
            var options = new List<FloatMenuOption>
            {
                new FloatMenuOption("RimQuickMap.Any".Translate().ToString(), delegate
                {
                    hilliness = null;
                    preset = "custom";
                })
            };

            foreach (var value in new[]
                     {
                         Hilliness.Flat, Hilliness.SmallHills, Hilliness.LargeHills, Hilliness.Mountainous
                     })
            {
                var chosen = value;
                options.Add(new FloatMenuOption(HillinessName(chosen), delegate
                {
                    hilliness = chosen;
                    preset = "custom";
                }));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void OpenCoastMenu()
        {
            var values = new[]
            {
                CoastMode.Any, CoastMode.Inland, CoastMode.Coastal, CoastMode.SingleSided
            };
            var labels = new[]
            {
                "RimQuickMap.Any".Translate().ToString(),
                "RimQuickMap.Coast.Inland".Translate().ToString(),
                "RimQuickMap.Coast.Coastal".Translate().ToString(),
                "RimQuickMap.Coast.SingleSided".Translate().ToString()
            };
            var options = new List<FloatMenuOption>();
            for (var i = 0; i < values.Length; i++)
            {
                var chosen = values[i];
                options.Add(new FloatMenuOption(labels[i], delegate
                {
                    coast = chosen;
                    preset = "custom";
                    switch (chosen)
                    {
                        case CoastMode.Inland:
                            minOcean = 0;
                            maxOcean = 0;
                            break;
                        case CoastMode.Coastal:
                            minOcean = 1;
                            maxOcean = -1;
                            break;
                        case CoastMode.SingleSided:
                            minOcean = 1;
                            maxOcean = 1;
                            break;
                        default:
                            minOcean = -1;
                            maxOcean = -1;
                            break;
                    }
                }));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void OpenOceanMenu(bool minimum)
        {
            var options = new List<FloatMenuOption>
            {
                new FloatMenuOption("RimQuickMap.Any".Translate().ToString(), delegate
                {
                    if (minimum) minOcean = -1;
                    else maxOcean = -1;
                    coast = CoastMode.Any;
                    preset = "custom";
                })
            };

            for (var value = 0; value <= 6; value++)
            {
                var chosen = value;
                options.Add(new FloatMenuOption(chosen.ToString(), delegate
                {
                    if (minimum)
                    {
                        minOcean = chosen;
                        if (maxOcean >= 0 && maxOcean < minOcean) maxOcean = minOcean;
                    }
                    else
                    {
                        maxOcean = chosen;
                        if (minOcean >= 0 && minOcean > maxOcean) minOcean = maxOcean;
                    }

                    coast = CoastMode.Any;
                    preset = "custom";
                }));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void OpenFocusMenu()
        {
            var options = new List<FloatMenuOption>
            {
                new FloatMenuOption("RimQuickMap.Focus.Auto".Translate().ToString(), delegate { focus = "auto"; }),
                new FloatMenuOption("RimQuickMap.Focus.None".Translate().ToString(), delegate { focus = "none"; }),
                new FloatMenuOption("RimQuickMap.Focus.Center".Translate().ToString(), delegate { focus = "center"; }),
                new FloatMenuOption("RimQuickMap.Focus.Shore".Translate().ToString(), delegate { focus = "shore"; })
            };
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void ApplyPlain()
        {
            preset = "plain";
            hilliness = Hilliness.Flat;
            coast = CoastMode.Inland;
            minOcean = 0;
            maxOcean = 0;
        }

        private void ApplyCoastal()
        {
            preset = "coastal";
            hilliness = Hilliness.Flat;
            coast = CoastMode.Coastal;
            minOcean = 1;
            maxOcean = -1;
        }

        private void RandomizeAll()
        {
            preset = "custom";

            if (BuildableBiomes.Count > 0 && Rand.Value < 0.5f)
            {
                biome = BuildableBiomes[Rand.Range(0, BuildableBiomes.Count)];
            }
            else
            {
                biome = null;
            }

            float hillRoll = Rand.Value;
            if (hillRoll < 0.1f)
            {
                hilliness = null;
            }
            else if (hillRoll < 0.55f)
            {
                hilliness = Hilliness.Flat;
            }
            else if (hillRoll < 0.8f)
            {
                hilliness = Hilliness.SmallHills;
            }
            else if (hillRoll < 0.95f)
            {
                hilliness = Hilliness.LargeHills;
            }
            else
            {
                hilliness = Hilliness.Mountainous;
            }

            coast = (CoastMode)Rand.Range(0, 4);
            switch (coast)
            {
                case CoastMode.Inland:
                    minOcean = 0;
                    maxOcean = 0;
                    break;
                case CoastMode.Coastal:
                    minOcean = 1;
                    maxOcean = -1;
                    break;
                case CoastMode.SingleSided:
                    minOcean = 1;
                    maxOcean = 1;
                    break;
                default:
                    minOcean = -1;
                    maxOcean = -1;
                    break;
            }

            var sizes = new[] { 150, 200, 250, 300, 350 };
            mapSize = sizes[Rand.Range(0, sizes.Length)];
            seed = GenText.RandomSeedString();
            coverage = Mathf.Round(Rand.Range(0.2f, 0.4f) * 20f) / 20f;
            mutators = "";
            saveName = "";
            focus = "auto";
        }

        private QuickMapRequest BuildRequest()
        {
            var req = new QuickMapRequest
            {
                Kind = preset,
                Source = "(ui)",
                Seed = string.IsNullOrWhiteSpace(seed) ? null : seed.Trim(),
                Coverage = coverage,
                MapSize = mapSize,
                Biome = biome == null ? null : biome.defName,
                Hilliness = hilliness,
                Mutators = string.IsNullOrWhiteSpace(mutators) ? null : mutators.Trim(),
                Save = string.IsNullOrWhiteSpace(saveName) ? null : saveName.Trim(),
                Focus = focus,
                InGame = Current.ProgramState == ProgramState.Playing
            };

            switch (coast)
            {
                case CoastMode.Inland:
                    req.Coastal = false;
                    req.MinOceanNeighbors = 0;
                    req.MaxOceanNeighbors = 0;
                    break;
                case CoastMode.Coastal:
                    req.Coastal = true;
                    req.MinOceanNeighbors = 1;
                    req.MaxOceanNeighbors = -1;
                    break;
                case CoastMode.SingleSided:
                    req.Coastal = true;
                    req.MinOceanNeighbors = 1;
                    req.MaxOceanNeighbors = 1;
                    break;
                default:
                    req.Coastal = null;
                    req.MinOceanNeighbors = minOcean;
                    req.MaxOceanNeighbors = maxOcean;
                    break;
            }

            return req;
        }

        private void TryGenerate()
        {
            var req = BuildRequest();
            if (Current.ProgramState == ProgramState.Entry)
            {
                Close();
                LongEventHandler.QueueLongEvent(delegate
                {
                    try
                    {
                        if (QuickMapStartup.StartFromUI(req))
                        {
                            PageUtility.InitGameStart();
                        }
                    }
                    catch (Exception e)
                    {
                        Log.Error("[RimQuickMap] UI startup failed: " + e);
                        QuickMapReport.WriteFailure(req, e.GetType().Name + ": " + e.Message);
                    }
                }, "GeneratingMap", true, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
                return;
            }

            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                "RimQuickMap.ConfirmIngame".Translate(),
                delegate
                {
                    try
                    {
                        QuickMapGate.WriteRequest(QuickMapGate.NextFileName, req);
                        Close();
                        Messages.Message("RimQuickMap.Queued".Translate(),
                            MessageTypeDefOf.NeutralEvent, false);
                    }
                    catch (Exception e)
                    {
                        Log.Error("[RimQuickMap] UI in-game request failed: " + e);
                        Messages.Message("RimQuickMap.QueueFailed".Translate() + ": " + e.Message,
                            MessageTypeDefOf.RejectInput, false);
                    }
                },
                true,
                "RimQuickMap.Title".Translate().ToString()));
        }
    }
}
