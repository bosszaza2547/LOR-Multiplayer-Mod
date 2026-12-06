using System;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.StageSync;

namespace RuinaSimpleCoop.Features.Roster
{
    [HarmonyPatch(typeof(LibraryFloorModel))]
    internal static class RosterPatches
    {
        private static bool _suppressRecursion;

        [HarmonyPostfix]
        [HarmonyPatch(nameof(LibraryFloorModel.GetOpendUnitCount))]
        private static void GetOpendUnitCount_Postfix(LibraryFloorModel __instance, ref int __result)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;
            var cfg = CoopSessionState.Config;
            if (cfg == null || !cfg.RosterOverrideEnabled) return;
            if (_suppressRecursion) return;

            int target = CoopSessionState.GetDesiredUnitCount();
            try
            {
                _suppressRecursion = true;
                var rawUnits = FloorRosterService.GetRawUnitDataList(__instance);
                if (rawUnits != null)
                {
                    int guard = 0;
                    while (rawUnits.Count < target && guard++ < CoopSessionState.MaxUnitsPerFloor)
                    {
                        __instance.AddNewUnit(false, rawUnits.Count);
                    }
                    __result = Math.Min(target, rawUnits.Count);
                }
            }
            finally
            {
                _suppressRecursion = false;
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(LibraryFloorModel.UpdateOpenedCount), new Type[] { typeof(int) })]
        private static void UpdateOpenedCount_Postfix(LibraryFloorModel __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;
            var cfg = CoopSessionState.Config;
            if (cfg == null || !cfg.RosterOverrideEnabled) return;
            if (_suppressRecursion) return;

            try
            {
                _suppressRecursion = true;
                FloorRosterService.EnsureFloorUnitCount(__instance, CoopSessionState.GetDesiredUnitCount());
            }
            finally
            {
                _suppressRecursion = false;
            }
        }
    }

    [HarmonyPatch(typeof(StageWaveModel), nameof(StageWaveModel.AvailableUnitNumber), MethodType.Getter)]
    internal static class StageWaveLimitPatch
    {
        private static void Postfix(ref int __result)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;
            var cfg = CoopSessionState.Config;
            if (cfg == null || !cfg.RosterOverrideEnabled) return;
            if (StageSyncService.IsCurrentStageStoryLocked) return;

            int target = CoopSessionState.GetDesiredUnitCount();
            if (target > __result)
            {
                __result = Math.Min(CoopSessionState.MaxUnitsPerFloor, target);
            }
        }
    }

    [HarmonyPatch(typeof(StageLibraryFloorModel), "InitUnitList", new Type[] { typeof(StageModel), typeof(LibraryFloorModel) })]
    internal static class StageFloorAutoSelectPatch
    {
        private static readonly AccessTools.FieldRef<UnitBattleDataModel, bool> UnitIsAddedBattleRef =
            AccessTools.FieldRefAccess<UnitBattleDataModel, bool>("_isAddedBattle");

        private static void Postfix(StageLibraryFloorModel __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;
            var cfg = CoopSessionState.Config;
            if (cfg == null || !cfg.RosterOverrideEnabled) return;
            if (StageSyncService.IsCurrentStageStoryLocked) return;

            var units = __instance.GetUnitBattleDataList();
            if (units == null) return;

            int target = CoopSessionState.GetDesiredUnitCount();
            for (int i = 0; i < units.Count && i < target; i++)
            {
                UnitIsAddedBattleRef(units[i]) = true;
            }
        }
    }
}
