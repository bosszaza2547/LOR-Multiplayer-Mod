using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.Serialization.Formatters.Binary;
using GameSave;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Roster;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Save
{
    /// <summary>
    /// Compresses and transfers Host's full LibraryModel state (which natively includes
    /// BookInventory, CardInventory, ClearInfo, PlayHistory, and FloorList) along with
    /// SaveManager's packageIdTable & iver=18 so Clients match Host 100% (including Keter VI / MAX).
    /// </summary>
    public static class HostSaveSnapshotService
    {
        private static readonly AccessTools.FieldRef<UnitDataModel, BookModel> UnitCustomBookItemRef =
            AccessTools.FieldRefAccess<UnitDataModel, BookModel>("_CustomBookItem");

        public static HostStateSnapshotPacket CaptureHostSnapshot(long version, string notice)
        {
            try
            {
                var libData = SaveIsolationPatches.CaptureCleanLibrarySaveData(out var revPkgTable, out int saveIver);
                var pkt = new HostStateSnapshotPacket
                {
                    Version = version,
                    Notice = notice ?? "",
                    SaveVersion = saveIver,
                    LibraryGzipB64 = SerializeSaveData(libData),
                    UnitProjections = CaptureUnitProjections()
                };

                if (revPkgTable != null)
                {
                    foreach (var kv in revPkgTable)
                    {
                        pkt.PackageTableKeys.Add(kv.Key);
                        pkt.PackageTableValues.Add(kv.Value ?? "");
                    }
                }

                return pkt;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RuinaSimpleCoop] Failed to capture Host snapshot: {ex}");
                return null;
            }
        }

        public static bool ApplyHostSnapshot(HostStateSnapshotPacket packet)
        {
            if (packet == null) return false;

            SaveIsolationPatches.EnsureLocalBackup();

            // Preserve Client's currently selected floor, librarian slot, and multi-deck tab BEFORE
            // LoadCleanLibrarySaveData replaces all UnitDataModel instances in LibraryModel!
            var ctrl = global::UI.UIController.Instance;
            SephirahType prevSep = ctrl != null ? ctrl.CurrentSephirah : SephirahType.None;
            int prevSlot = -1;
            int prevDeckIdx = -1;
            if (ctrl != null && ctrl.CurrentUnit != null)
            {
                if (Loadout.UnitOwnershipService.TryLocateUnit(ctrl.CurrentUnit, out SephirahType unitSep, out int slotIdx))
                {
                    if (prevSep == SephirahType.None) prevSep = unitSep;
                    if (unitSep == prevSep) prevSlot = slotIdx;
                }
                if (ctrl.CurrentUnit.bookItem != null)
                {
                    prevDeckIdx = ctrl.CurrentUnit.bookItem.GetCurrentDeckIndex();
                }
            }

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                SaveIsolationPatches.SuppressChapterCutscenesBriefly(3.0f);

                if (!string.IsNullOrEmpty(packet.LibraryGzipB64) && LibraryModel.Instance != null)
                {
                    var libData = DeserializeSaveData(packet.LibraryGzipB64);
                    if (libData != null)
                    {
                        var revPkgTable = new Dictionary<int, string>();
                        if (packet.PackageTableKeys != null && packet.PackageTableValues != null)
                        {
                            int count = Math.Min(packet.PackageTableKeys.Count, packet.PackageTableValues.Count);
                            for (int i = 0; i < count; i++)
                            {
                                revPkgTable[packet.PackageTableKeys[i]] = packet.PackageTableValues[i] ?? "";
                            }
                        }

                        int saveVer = packet.SaveVersion > 0 ? packet.SaveVersion : SaveIsolationPatches.CurrentLorSaveVersion;
                        SaveIsolationPatches.LoadCleanLibrarySaveData(libData, revPkgTable, saveVer);
                        ApplyUnitProjections(packet.UnitProjections);
                    }
                }

                CoopSessionState.SnapshotVersion = packet.Version;

                if (CoopSessionState.Config != null && CoopSessionState.Config.RosterOverrideEnabled)
                {
                    FloorRosterService.EnsureAllOpenedFloorsUnitCountSilent(CoopSessionState.GetDesiredUnitCount());
                }

                // Re-bind UIController.CurrentUnit to the new UnitDataModel at the same slot index
                // BEFORE any UI refresh runs so Client never snaps back to Host's Patron slot #0!
                if (ctrl != null && LibraryModel.Instance != null && prevSep != SephirahType.None && prevSlot >= 0)
                {
                    if (!LibraryModel.Instance.IsOpenedSephirah(prevSep))
                    {
                        prevSep = SephirahType.Keter;
                    }
                    var floor = LibraryModel.Instance.GetFloor(prevSep);
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
                    if (rawUnits != null && rawUnits.Count > 0)
                    {
                        int clampedSlot = Math.Min(prevSlot, rawUnits.Count - 1);
                        var restoredUnit = rawUnits[clampedSlot];
                        if (restoredUnit != null)
                        {
                            if (restoredUnit.bookItem != null && prevDeckIdx >= 0 && restoredUnit.bookItem.GetCurrentDeckIndex() != prevDeckIdx)
                            {
                                try { restoredUnit.bookItem.ChangeDeck(prevDeckIdx); } catch { }
                            }
                            ctrl.SetSelectedUnit(restoredUnit);
                        }
                    }
                }

                SaveIsolationPatches.RefreshMainUiAfterSaveSwap();

                if (!string.IsNullOrEmpty(packet.Notice))
                {
                    CoopSessionState.StatusMessage = packet.Notice;
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RuinaSimpleCoop] Failed to apply Host snapshot: {ex}");
                return false;
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        internal static List<UnitProjectionDto> CaptureUnitProjections()
        {
            var result = new List<UnitProjectionDto>();
            try
            {
                var floors = FloorRosterService.GetOpenedFloorsSafe();
                for (int f = 0; f < floors.Count; f++)
                {
                    var floor = floors[f];
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
                    if (rawUnits == null) continue;

                    for (int u = 0; u < rawUnits.Count; u++)
                    {
                        var unit = rawUnits[u];
                        if (unit == null) continue;

                        var customBook = unit.GetCustomBookItemData();
                        string wsSkin = unit.workshopSkin ?? "";
                        if (customBook == null && string.IsNullOrEmpty(wsSkin)) continue;

                        var dto = new UnitProjectionDto
                        {
                            Sephirah = (int)floor.Sephirah,
                            SlotIndex = u,
                            WorkshopSkin = wsSkin
                        };

                        if (customBook != null)
                        {
                            var id = customBook.GetBookClassInfoId();
                            if (id != null && id != LorId.None)
                            {
                                dto.HasCustomBook = true;
                                dto.CustomBookId = id.id;
                                dto.CustomBookPackageId = id.packageId ?? "";
                            }
                        }

                        result.Add(dto);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] CaptureUnitProjections warning: {ex.Message}");
            }
            return result;
        }

        internal static void ApplyUnitProjections(List<UnitProjectionDto> projections)
        {
            if (projections == null || projections.Count == 0 || LibraryModel.Instance == null) return;

            try
            {
                for (int i = 0; i < projections.Count; i++)
                {
                    var dto = projections[i];
                    if (dto == null) continue;

                    var floor = LibraryModel.Instance.GetFloor((SephirahType)dto.Sephirah);
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
                    if (rawUnits == null || dto.SlotIndex < 0 || dto.SlotIndex >= rawUnits.Count) continue;

                    var unit = rawUnits[dto.SlotIndex];
                    if (unit == null) continue;

                    if (dto.HasCustomBook && BookXmlList.Instance != null)
                    {
                        var lorId = string.IsNullOrEmpty(dto.CustomBookPackageId)
                            ? new LorId(dto.CustomBookId)
                            : new LorId(dto.CustomBookPackageId, dto.CustomBookId);
                        var xmlInfo = BookXmlList.Instance.GetData(lorId);
                        if (xmlInfo != null)
                        {
                            xmlInfo.canNotEquip = false;
                            var customBook = new BookModel(xmlInfo);
                            if (UnitCustomBookItemRef != null)
                            {
                                UnitCustomBookItemRef(unit) = customBook;
                            }
                            else
                            {
                                unit.EquipCustomCoreBook(customBook);
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(dto.WorkshopSkin) &&
                        CustomizingResourceLoader.Instance != null &&
                        CustomizingResourceLoader.Instance.IsExistWorkshopSkinData(dto.WorkshopSkin))
                    {
                        unit.workshopSkin = dto.WorkshopSkin;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyUnitProjections warning: {ex.Message}");
            }
        }

        internal static string SerializeSaveData(SaveData data)
        {
            if (data == null) return "";

            object raw = data.GetSerializedData();
            if (raw == null) return "";

            using (var ms = new MemoryStream())
            {
                using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, true))
                {
                    var formatter = new BinaryFormatter();
                    formatter.Serialize(gzip, raw);
                }
                return Convert.ToBase64String(ms.ToArray());
            }
        }

        internal static SaveData DeserializeSaveData(string gzipB64)
        {
            if (string.IsNullOrEmpty(gzipB64)) return null;

            byte[] compressed = Convert.FromBase64String(gzipB64);
            using (var ms = new MemoryStream(compressed))
            using (var gzip = new GZipStream(ms, CompressionMode.Decompress))
            {
                var formatter = new BinaryFormatter();
                object raw = formatter.Deserialize(gzip);
                var data = new SaveData();
                data.LoadFromSerializedData(raw);
                return data;
            }
        }
    }
}
