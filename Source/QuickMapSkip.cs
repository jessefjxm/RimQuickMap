using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimQuickMap
{
    /// <summary>
    /// 生成对比时的可选清理：gate 里写 `skip=ScatterShrines` 就跳过对应的 GenStep。
    ///
    /// 为什么需要：原版 ScatterShrines（古代遗迹）内部房间/地板会因进程内静态随机状态而
    /// 在“同 seed + 同 tile”的两次运行之间出现约 0.3% 的格差（实测 172 格），
    /// 会污染跨 mod 的逐格对比。跳过它之后基准地形应 100% 可复现。
    ///
    /// 只 patch <see cref="GenStep_Scatterer.Generate"/>（ScatterShrines 继承它，未重写 Generate）。
    /// 匹配值可以是 GenStepDef.defName、类名 `GenStep_ScatterShrines` 或短名 `ScatterShrines`。
    /// </summary>
    internal static class QuickMapSkip
    {
        public static bool Prefix(GenStep __instance)
        {
            try
            {
                var req = QuickMapContext.ActiveRequest;
                if (req == null || req.SkipSteps.Count == 0 || __instance == null)
                {
                    return true;
                }

                for (var i = 0; i < req.SkipSteps.Count; i++)
                {
                    var value = req.SkipSteps[i];
                    if (value == "*" || string.Equals(value, "allscatterers", StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Message("[RimQuickMap] skip all scatterer gensteps (" + __instance.GetType().Name + ")");
                        return false;
                    }
                }

                string defName = null;
                var defs = DefDatabase<GenStepDef>.AllDefsListForReading;
                for (var i = 0; i < defs.Count; i++)
                {
                    if (defs[i] != null && ReferenceEquals(defs[i].genStep, __instance))
                    {
                        defName = defs[i].defName;
                        break;
                    }
                }

                var typeName = __instance.GetType().Name;
                var shortName = typeName.StartsWith("GenStep_", StringComparison.Ordinal)
                    ? typeName.Substring("GenStep_".Length)
                    : typeName;
                for (var i = 0; i < req.SkipSteps.Count; i++)
                {
                    var value = req.SkipSteps[i];
                    if (string.Equals(value, defName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(value, typeName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(value, shortName, StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Message("[RimQuickMap] skip genstep " + (defName ?? typeName));
                        return false;
                    }
                }

                return true;
            }
            catch (Exception e)
            {
                Log.Warning("[RimQuickMap] skip-genstep prefix failed: " + e.Message);
                return true;
            }
        }
    }
}
