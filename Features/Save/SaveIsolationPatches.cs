using System;
using System.Collections.Generic;
using GameSave;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Roster;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Save
{
    /// <summary>
    /// Guarantees Client's local save files are never overwritten while connected to a Host.
    /// Captures an exact in-memory backup of Client's LibraryModel + SaveManager packageIdTable/iver
    /// before applying Host state, and restores them cleanly upon disconnect without triggering
    /// legacy SaveManager.iver==0 migration bugs (Keter LevelDown 6->5, chapter reset, wrong projections).
    /// </summary>
    [HarmonyPatch(typeof(SaveManager))]
    public static class SaveIsolationPatches
    {
        public const int CurrentLorSaveVersion = 18;

        private static readonly AccessTools.FieldRef<SaveManager, Dictionary<string, int>> PkgTableRef =
            AccessTools.FieldRefAccess<SaveManager, Dictionary<string, int>>("_packageIdTable");
        private static readonly AccessTools.FieldRef<SaveManager, Dictionary<int, string>> PkgTableRevRef =
            AccessTools.FieldRefAccess<SaveManager, Dictionary<int, string>>("_packageIdTableReverse");
        private static readonly AccessTools.FieldRef<SaveManager, int> PkgIndexRef =
            AccessTools.FieldRefAccess<SaveManager, int>("_packageIdIndex");

        private static SaveData _backupLibrary;
        private static Dictionary<int, string> _backupPkgReverse;
        private static int _backupSaveIver = CurrentLorSaveVersion;
        private static List<Network.Packets.UnitProjectionDto> _backupProjections;
        private static bool _hasBackup;
        private static float _suppressChapterCutsceneUntil;

        public static bool HasLocalBackup => _hasBackup;

        public static bool IsSuppressingChapterCutscene =>
            CoopSessionState.IsApplyingNetworkSync || Time.realtimeSinceStartup < _suppressChapterCutsceneUntil;

        public static void SuppressChapterCutscenesBriefly(float seconds = 3.0f)
        {
            _suppressChapterCutsceneUntil = Math.Max(_suppressChapterCutsceneUntil, Time.realtimeSinceStartup + seconds);
        }

        private static bool ShouldBlockDiskSave()
        {
            return CoopSessionState.Role == CoopRole.Client || CoopSessionState.IsClientSaveIsolated;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(SaveManager.SavePlayData), new Type[] { typeof(int), typeof(bool) })]
        private static bool SavePlayData_Prefix(ref bool __result)
        {
            if (!ShouldBlockDiskSave()) return true;

            __result = true;
            Debug.Log("[RuinaSimpleCoop] Save Isolation: Blocked SavePlayData on Client.");
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(SaveManager.SaveData), new Type[] { typeof(string), typeof(SaveData) })]
        private static bool SaveData_Prefix(ref bool __result)
        {
            if (!ShouldBlockDiskSave()) return true;

            __result = true;
            Debug.Log("[RuinaSimpleCoop] Save Isolation: Blocked SaveData write on Client.");
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(SaveManager.SaveLatestData), new Type[] { typeof(LatestDataModel) })]
        private static bool SaveLatestData_Prefix()
        {
            if (!ShouldBlockDiskSave()) return true;

            Debug.Log("[RuinaSimpleCoop] Save Isolation: Blocked SaveLatestData on Client.");
            return false;
        }

        /// <summary>
        /// Captures LibraryModel.GetSaveData() using a fresh SaveManager._packageIdTable (matching
        /// SaveManager.SavePlayData) so modded LorIds serialize cleanly and SaveManager.iver is valid.
        /// </summary>
        public static SaveData CaptureCleanLibrarySaveData(out Dictionary<int, string> reversePkgTable, out int capturedIver)
        {
            reversePkgTable = new Dictionary<int, string>();
            capturedIver = CurrentLorSaveVersion;

            var sm = SaveManager.Instance;
            var lib = LibraryModel.Instance;
            if (lib == null) return null;

            Dictionary<string, int> prevTable = null;
            Dictionary<int, string> prevRev = null;
            int prevIdx = 0;
            int prevIver = CurrentLorSaveVersion;

            if (sm != null)
            {
                prevIver = sm.iver > 0 ? sm.iver : CurrentLorSaveVersion;
                capturedIver = prevIver;
                if (PkgTableRef != null) prevTable = PkgTableRef(sm);
                if (PkgTableRevRef != null) prevRev = PkgTableRevRef(sm);
                if (PkgIndexRef != null) prevIdx = PkgIndexRef(sm);

                sm.iver = CurrentLorSaveVersion;
                var freshTable = new Dictionary<string, int>();
                if (PkgTableRef != null) PkgTableRef(sm) = freshTable;
                if (PkgIndexRef != null) PkgIndexRef(sm) = 0;
            }

            try
            {
                var data = lib.GetSaveData();
                if (sm != null && PkgTableRef != null && PkgTableRef(sm) != null)
                {
                    foreach (var kv in PkgTableRef(sm))
                    {
                        reversePkgTable[kv.Value] = kv.Key;
                    }
                }
                return data;
            }
            finally
            {
                if (sm != null)
                {
                    sm.iver = prevIver;
                    if (PkgTableRef != null && prevTable != null) PkgTableRef(sm) = prevTable;
                    if (PkgTableRevRef != null && prevRev != null) PkgTableRevRef(sm) = prevRev;
                    if (PkgIndexRef != null) PkgIndexRef(sm) = prevIdx;
                }
            }
        }

        /// <summary>
        /// Loads LibraryModel SaveData with SaveManager.iver = 18 and the matching packageIdTableReverse
        /// so LibraryModel.LoadFromSaveData never runs legacy migration code (which otherwise downgrades
        /// Keter 6->5, resets EndContents/Chapter, and corrupts custom projections).
        /// </summary>
        public static void LoadCleanLibrarySaveData(SaveData libData, Dictionary<int, string> reversePkgTable, int saveIver = CurrentLorSaveVersion)
        {
            if (libData == null || LibraryModel.Instance == null) return;

            var sm = SaveManager.Instance;
            int prevIver = sm != null ? sm.iver : CurrentLorSaveVersion;

            if (sm != null)
            {
                sm.iver = saveIver >= CurrentLorSaveVersion ? saveIver : CurrentLorSaveVersion;

                var revCopy = new Dictionary<int, string>();
                var fwdCopy = new Dictionary<string, int>();
                int maxIdx = 0;
                if (reversePkgTable != null)
                {
                    foreach (var kv in reversePkgTable)
                    {
                        revCopy[kv.Key] = kv.Value ?? "";
                        if (!string.IsNullOrEmpty(kv.Value))
                        {
                            fwdCopy[kv.Value] = kv.Key;
                        }
                        if (kv.Key > maxIdx) maxIdx = kv.Key;
                    }
                }

                if (PkgTableRevRef != null) PkgTableRevRef(sm) = revCopy;
                if (PkgTableRef != null) PkgTableRef(sm) = fwdCopy;
                if (PkgIndexRef != null) PkgIndexRef(sm) = maxIdx;
            }

            try
            {
                BookInventoryModel.Instance?.Init();
                InventoryModel.Instance?.Init();
                LibraryModel.Instance.Init();
                // Note: LibraryModel.LoadFromSaveData internally loads InventoryModel, BookInventoryModel,
                // DropBookInventoryModel, DeckListModel, ClearInfo, FloorList, OpenedSephirah, and PlayHistory!
                LibraryModel.Instance.LoadFromSaveData(libData);
            }
            finally
            {
                if (sm != null && prevIver >= CurrentLorSaveVersion)
                {
                    sm.iver = prevIver;
                }
                else if (sm != null)
                {
                    sm.iver = CurrentLorSaveVersion;
                }
            }
        }

        public static void EnsureLocalBackup()
        {
            if (_hasBackup) return;

            try
            {
                _backupLibrary = CaptureCleanLibrarySaveData(out _backupPkgReverse, out _backupSaveIver)?.Copy();
                _backupProjections = HostSaveSnapshotService.CaptureUnitProjections();
                _hasBackup = _backupLibrary != null;
                CoopSessionState.IsClientSaveIsolated = true;
                Debug.Log("[RuinaSimpleCoop] Save Isolation: Captured clean local in-memory save backup.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Save Isolation backup warning: {ex.Message}");
            }
        }

        public static void RestoreLocalBackup()
        {
            if (!_hasBackup)
            {
                CoopSessionState.IsClientSaveIsolated = false;
                return;
            }

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                SuppressChapterCutscenesBriefly(3.0f);

                if (_backupLibrary != null)
                {
                    LoadCleanLibrarySaveData(_backupLibrary, _backupPkgReverse, _backupSaveIver);
                    HostSaveSnapshotService.ApplyUnitProjections(_backupProjections);
                }

                Debug.Log("[RuinaSimpleCoop] Save Isolation: Restored Client's original local state in memory.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Save Isolation restore warning: {ex.Message}");
            }
            finally
            {
                _backupLibrary = null;
                _backupPkgReverse = null;
                _backupProjections = null;
                _hasBackup = false;
                CoopSessionState.IsApplyingNetworkSync = false;
                CoopSessionState.IsClientSaveIsolated = false;
                RefreshMainUiAfterSaveSwap();
                FloorRosterService.RefreshActiveRosterUi();
            }
        }

        /// <summary>
        /// Refreshes the main floor tree / chapter grade header after swapping between
        /// Host snapshot and Client's local save, and ensures CurrentSephirah is an opened floor.
        /// </summary>
        public static void RefreshMainUiAfterSaveSwap()
        {
            try
            {
                var ctrl = global::UI.UIController.Instance;
                var lib = LibraryModel.Instance;
                if (ctrl == null || lib == null) return;

                if (ctrl.CurrentSephirah != SephirahType.None && !lib.IsOpenedSephirah(ctrl.CurrentSephirah))
                {
                    ctrl.SetCurrentSephirah(SephirahType.Keter);
                }

                var mainPanel = ctrl.GetUIPanel(global::UI.UIPanelType.Main) as global::UI.UIMainPanel;
                if (mainPanel != null && mainPanel.IsActivated && ctrl.CurrentUIPhase == global::UI.UIPhase.Sephirah)
                {
                    mainPanel.InitSephirahList();
                    mainPanel.OnUpdatePhase();
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] RefreshMainUiAfterSaveSwap warning: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Prevents chapter-grade transition cutscenes ("Scene 1 Canard", etc.) from firing
    /// spuriously when Client swaps between local save and Host snapshot on join/leave.
    /// </summary>
    [HarmonyPatch]
    internal static class ChapterCutsceneSuppressionPatches
    {
        [HarmonyPatch(typeof(LibraryModel), nameof(LibraryModel.CheckLibraryChapterUp))]
        [HarmonyPrefix]
        private static bool CheckLibraryChapterUp_Prefix(ref bool __result)
        {
            if (CoopSessionState.Role == CoopRole.Client || SaveIsolationPatches.IsSuppressingChapterCutscene)
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(StoryScene.StoryChapterStartProloguePanel), nameof(StoryScene.StoryChapterStartProloguePanel.Open))]
        [HarmonyPrefix]
        private static bool StoryChapterStartProloguePanel_Open_Prefix()
        {
            if (SaveIsolationPatches.IsSuppressingChapterCutscene)
            {
                Debug.Log("[RuinaSimpleCoop] Suppressed spurious chapter prologue cutscene during save swap.");
                return false;
            }
            return true;
        }
    }
}
