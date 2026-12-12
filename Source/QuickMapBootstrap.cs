using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimQuickMap
{
    /// <summary>
    /// 补丁注册。按 AGENTS.md 的纪律：不用 PatchAll(assembly)，每个目标单独 try/catch；
    /// Mod 构造器和 [StaticConstructorOnStartup] 都尝试一次（-quicktest 会在静态构造器
    /// 执行之前就切进 Play 场景，双保险）。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class QuickMapBootstrap
    {
        public const string HarmonyId = "jessefjxm.RimQuickMap";
        private static bool installed;

        static QuickMapBootstrap()
        {
            Install("static ctor");
        }

        public static void Install(string source)
        {
            if (installed)
            {
                return;
            }

            installed = true;
            var harmony = new Harmony(HarmonyId);

            TryPatch(harmony, "Root_Play.SetupForQuickTestPlay",
                () => AccessTools.Method(typeof(Root_Play), "SetupForQuickTestPlay"),
                () => AccessTools.Method(typeof(QuickMapStartup), "Prefix"),
                null);

            TryPatch(harmony, "Game.InitNewGame",
                () => AccessTools.Method(typeof(Game), "InitNewGame"),
                null,
                () => AccessTools.Method(typeof(QuickMapRuntime), "OnNewGameInitialized"));

            TryPatch(harmony, "Root_Play.Update",
                () => AccessTools.Method(typeof(Root_Play), "Update"),
                null,
                () => AccessTools.Method(typeof(QuickMapRuntime), "OnFrame"));

            TryPatch(harmony, "GenStep_Scatterer.Generate (optional skip)",
                () => AccessTools.Method(AccessTools.TypeByName("Verse.GenStep_Scatterer"), "Generate"),
                () => AccessTools.Method(typeof(QuickMapSkip), "Prefix"),
                null);

            TryPatch(harmony, "DebugWindowsOpener.DrawButtons (dev toolbar)",
                () => AccessTools.Method(typeof(DebugWindowsOpener), "DrawButtons"),
                null,
                () => AccessTools.Method(typeof(QuickMapToolbar), "Postfix"));


            Log.Message("[RimQuickMap] ready (" + source + "); gate dir=" + QuickMapGate.DataDir()
                        + "; startup gate=" + QuickMapGate.StartupFileName
                        + "; in-game gate=" + QuickMapGate.NextFileName);
        }

        private static void TryPatch(Harmony harmony, string label,
            Func<MethodInfo> targetFactory, Func<MethodInfo> prefixFactory, Func<MethodInfo> postfixFactory)
        {
            try
            {
                var target = targetFactory();
                if (target == null)
                {
                    Log.Error("[RimQuickMap] patch target not found: " + label);
                    return;
                }

                var prefix = prefixFactory != null ? prefixFactory() : null;
                var postfix = postfixFactory != null ? postfixFactory() : null;
                if (prefix == null && postfix == null)
                {
                    Log.Error("[RimQuickMap] patch methods missing: " + label);
                    return;
                }

                harmony.Patch(target,
                    prefix != null ? new HarmonyMethod(prefix) : null,
                    postfix != null ? new HarmonyMethod(postfix) : null);
                Log.Message("[RimQuickMap] bound: " + label);
            }
            catch (Exception e)
            {
                Log.Error("[RimQuickMap] patch failed (" + label + "): " + e);
            }
        }
    }

    /// <summary>让 RimWorld 把它当普通 mod 加载（Mod 构造器里也能尽早装补丁）。</summary>
    public class QuickMapMod : Mod
    {
        public QuickMapMod(ModContentPack content) : base(content)
        {
            QuickMapBootstrap.Install("mod ctor");
        }
    }
}
