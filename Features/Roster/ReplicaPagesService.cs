using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Mod;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Loadout;
using UnityEngine;

/// <summary>
/// Passive script referenced by Data/PassiveList.xml (<Script>CoopAngelaReplicaEgo</Script>).
/// Must live in the global namespace so Library of Ruina's Assembly.CreateInstance finds it.
/// </summary>
public class PassiveAbility_CoopAngelaReplicaEgo : PassiveAbilityBase
{
    public override void OnWaveStart()
    {
        if (owner == null || owner.personalEgoDetail == null) return;
        // Angela's 9 E.G.O pages (9910011 .. 9910019)
        for (int id = 9910011; id <= 9910019; id++)
        {
            owner.personalEgoDetail.AddCard(id);
        }
    }
}

namespace RuinaSimpleCoop.Features.Roster
{
    /// <summary>
    /// Built-in unlocked Replica Key Pages & Combat Pages for:
    /// - The Black Silence (ID 10000001 + cards 1..9)
    /// - Patron Librarian of Philosophy / Binah (ID 10000002 + cards 10..14)
    /// - Angela (ID 10000003 + cards 15..19 + 9 personal E.G.O pages via passive)
    /// All assets live inside RuinaSimpleCoop (packageId: local.ruinasimplecoop) so Host & Client
    /// need no external Workshop mod.
    /// </summary>
    public static class ReplicaPagesService
    {
        public const string DefaultPackageId = "local.ruinasimplecoop";
        private static string _resolvedPackageId;

        /// <summary>
        /// Dynamically resolves the mod's PackageId from ModContentManager so the mod works
        /// both as a local mod (local.ruinasimplecoop) and as a Steam Workshop subscription
        /// (where Library of Ruina assigns the numeric Workshop ID as uniqueId).
        /// </summary>
        public static string PackageId
        {
            get
            {
                if (string.IsNullOrEmpty(_resolvedPackageId))
                {
                    _resolvedPackageId = ResolvePackageId();
                }
                return _resolvedPackageId;
            }
        }

        public static string ResolvePackageId()
        {
            try
            {
                var manager = Singleton<ModContentManager>.Instance;
                var mods = manager?.GetAllMods();
                if (mods != null && mods.Count > 0)
                {
                    string modRoot = GetModRootDirectory();
                    if (!string.IsNullOrEmpty(modRoot))
                    {
                        for (int i = 0; i < mods.Count; i++)
                        {
                            var info = mods[i];
                            string dirPath = NormalizePath(info?.dirInfo?.FullName);
                            if (string.Equals(dirPath, modRoot, StringComparison.OrdinalIgnoreCase))
                            {
                                string uid = info?.invInfo?.workshopInfo?.uniqueId;
                                if (!string.IsNullOrWhiteSpace(uid))
                                {
                                    return uid.Trim();
                                }
                            }
                        }
                    }

                    // Fallback: match by activated mod title if assembly location was unavailable.
                    for (int i = 0; i < mods.Count; i++)
                    {
                        var info = mods[i];
                        var ws = info?.invInfo?.workshopInfo;
                        if (info != null && info.activated && ws != null &&
                            string.Equals(ws.title, "Ruina Simple Co-op", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(ws.uniqueId))
                        {
                            return ws.uniqueId.Trim();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to resolve dynamic PackageId, falling back to '{DefaultPackageId}': {ex.Message}");
            }

            return DefaultPackageId;
        }

        private static string GetModRootDirectory()
        {
            try
            {
                string asmPath = Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrEmpty(asmPath)) return null;
                string asmDir = Path.GetDirectoryName(asmPath);
                if (string.IsNullOrEmpty(asmDir)) return null;
                var parent = Directory.GetParent(asmDir);
                return NormalizePath(parent?.FullName ?? asmDir);
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                return Path.GetFullPath(path)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        public const int BlackSilenceBookId = 10000001;
        public const int BinahBookId = 10000002;
        public const int AngelaBookId = 10000003;
        public const int AngelaFullSkinBookId = 10000004;

        private static readonly int[] ReplicaBookIds =
        {
            BlackSilenceBookId,
            BinahBookId,
            AngelaBookId,
            AngelaFullSkinBookId
        };

        // Black Silence cards (1..9): 1 copy each; Binah (10..14) & Angela (15..19): 3 copies each
        private const int FirstCardId = 1;
        private const int LastCardId = 19;

        public static bool GrantAllReplicaPages()
        {
            if (CoopSessionState.Role == CoopRole.Client)
            {
                CoopSessionState.StatusMessage = "Only Host can unlock pages into the shared inventory.";
                return false;
            }

            var bookInv = BookInventoryModel.Instance;
            var cardInv = InventoryModel.Instance;
            if (bookInv == null || cardInv == null)
            {
                CoopSessionState.StatusMessage = "Load a save first before unlocking Replica Pages.";
                return false;
            }

            int addedBooks = 0;
            int addedCards = 0;

            try
            {
                for (int i = 0; i < ReplicaBookIds.Length; i++)
                {
                    var bookLorId = new LorId(PackageId, ReplicaBookIds[i]);
                    if (bookInv.GetBookCount(bookLorId) <= 0)
                    {
                        var created = bookInv.CreateBook(bookLorId);
                        if (created != null)
                        {
                            addedBooks++;
                        }
                        else
                        {
                            Debug.LogWarning($"[RuinaSimpleCoop] Could not create replica Key Page {bookLorId}. Check Data/EquipPage_Librarian.xml.");
                        }
                    }
                }

                for (int cardId = FirstCardId; cardId <= LastCardId; cardId++)
                {
                    var cardLorId = new LorId(PackageId, cardId);
                    int targetCopies = cardId <= 9 ? 1 : 3;
                    int owned = cardInv.GetCardCount(cardLorId);
                    if (owned < targetCopies)
                    {
                        int toAdd = targetCopies - owned;
                        cardInv.AddCard(cardLorId, toAdd);
                        addedCards += toAdd;
                    }
                }

                FloorRosterService.RefreshActiveRosterUi();

                string summary = addedBooks == 0 && addedCards == 0
                    ? "All 3 Replica Key Pages & Combat Pages are already in inventory."
                    : $"Unlocked {addedBooks} Replica Key Page(s) & {addedCards} Combat Page(s) (Black Silence / Binah / Angela).";

                CoopSessionState.StatusMessage = summary;

                if (CoopSessionState.Role == CoopRole.Host)
                {
                    SharedInventoryService.HostBroadcastSnapshot(summary);
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RuinaSimpleCoop] GrantAllReplicaPages failed: {ex}");
                CoopSessionState.StatusMessage = $"Unlock failed: {ex.Message}";
                return false;
            }
        }
    }

    /// <summary>
    /// Renders Angela's native head when a librarian equips or projects our Angela Replica Key Page.
    /// </summary>
    [HarmonyPatch]
    internal static class ReplicaAngelaSkinPatches
    {
        private static readonly FieldInfo CustomizeDataField =
            AccessTools.Field(typeof(UnitDataModel), "_customizeData");

        private static UnitCustomizingData _angelaLook;

        private static UnitCustomizingData AngelaLook
        {
            get
            {
                if (_angelaLook == null)
                {
                    _angelaLook = new UnitCustomizingData(9100501, true);
                }
                return _angelaLook;
            }
        }

        private static bool IsWearingAngelaReplica(UnitDataModel unit)
        {
            if (unit == null) return false;
            var displayBook = unit.CustomBookItem ?? unit.bookItem;
            if (displayBook == null || !displayBook.IsWorkshop) return false;
            var id = displayBook.BookId;
            // Only Angela's Page (Full Skin) overrides the librarian's head;
            // normal Angela's Page (10000003) preserves the player's custom head.
            return id != null &&
                   id.id == ReplicaPagesService.AngelaFullSkinBookId &&
                   string.Equals(id.packageId, ReplicaPagesService.PackageId, StringComparison.Ordinal);
        }

        [HarmonyPatch(typeof(SdCharacterUtil), nameof(SdCharacterUtil.CreateSkin))]
        [HarmonyPrefix]
        private static void CreateSkin_Prefix(UnitDataModel unit, ref UnitCustomizingData __state)
        {
            SwapInAngelaHead(unit, ref __state);
        }

        [HarmonyPatch(typeof(SdCharacterUtil), nameof(SdCharacterUtil.CreateSkin))]
        [HarmonyFinalizer]
        private static void CreateSkin_Finalizer(UnitDataModel unit, UnitCustomizingData __state)
        {
            RestoreHead(unit, __state);
        }

        [HarmonyPatch(typeof(global::UI.UICharacterRenderer), nameof(global::UI.UICharacterRenderer.SetCharacter))]
        [HarmonyPrefix]
        private static void SetCharacter_Prefix(UnitDataModel unit, ref UnitCustomizingData __state)
        {
            SwapInAngelaHead(unit, ref __state);
        }

        [HarmonyPatch(typeof(global::UI.UICharacterRenderer), nameof(global::UI.UICharacterRenderer.SetCharacter))]
        [HarmonyFinalizer]
        private static void SetCharacter_Finalizer(UnitDataModel unit, UnitCustomizingData __state)
        {
            RestoreHead(unit, __state);
        }

        [HarmonyPatch(typeof(CharacterAppearance), nameof(CharacterAppearance.InitCustomData))]
        [HarmonyPrefix]
        private static void InitCustomData_Prefix(ref UnitCustomizingData customizeData)
        {
            if (customizeData == null || ReferenceEquals(customizeData, _angelaLook)) return;
            var bom = BattleObjectManager.instance;
            if (bom == null) return;

            var units = bom.GetList();
            if (units == null) return;
            for (int i = 0; i < units.Count; i++)
            {
                var u = units[i]?.UnitData?.unitData;
                if (u != null && ReferenceEquals(u.customizeData, customizeData) && IsWearingAngelaReplica(u))
                {
                    customizeData = AngelaLook;
                    return;
                }
            }
        }

        private static void SwapInAngelaHead(UnitDataModel unit, ref UnitCustomizingData original)
        {
            original = null;
            if (CustomizeDataField == null || !IsWearingAngelaReplica(unit)) return;

            original = unit.customizeData;
            CustomizeDataField.SetValue(unit, AngelaLook);
        }

        private static void RestoreHead(UnitDataModel unit, UnitCustomizingData original)
        {
            if (original != null && unit != null && CustomizeDataField != null)
            {
                CustomizeDataField.SetValue(unit, original);
            }
        }
    }
}
