using System;
using System.Collections.Generic;
using GameSave;
using HarmonyLib;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Loadout;
using RuinaSimpleCoop.Features.Roster;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Appearance
{
    /// <summary>
    /// Saves and restores each player's Librarian appearance (hair, face, colors, height, name)
    /// keyed by PlayerId in coop_profiles.json, applying it to their main unit across all opened
    /// floors regardless of which slot (0..4) they occupy.
    /// </summary>
    public static class PlayerAppearanceService
    {
        private static readonly AccessTools.FieldRef<UnitCustomizingData, bool> UseCustomDataRef =
            AccessTools.FieldRefAccess<UnitCustomizingData, bool>("_bUseCustomData");
        private static readonly AccessTools.FieldRef<UnitDataModel, string> UnitRawNameRef =
            AccessTools.FieldRefAccess<UnitDataModel, string>("_name");
        private static readonly AccessTools.FieldRef<UnitDataModel, BookModel> UnitCustomBookItemRef =
            AccessTools.FieldRefAccess<UnitDataModel, BookModel>("_CustomBookItem");

        // Client-side cache of synced appearances (by PlayerId for main slot, and by SlotIndex for assistants)
        // so we can re-apply custom heads, Core Page Projections, and local Workshop Skins after snapshots.
        private static readonly Dictionary<string, PlayerAppearanceDto> ClientAppearanceCache =
            new Dictionary<string, PlayerAppearanceDto>();
        private static readonly Dictionary<int, PlayerAppearanceDto> ClientSlotAppearanceCache =
            new Dictionary<int, PlayerAppearanceDto>();
        private static readonly Dictionary<SephirahType, LorId> OriginalPatronSpecialIds =
            new Dictionary<SephirahType, LorId>();
        private static readonly Dictionary<SephirahType, SaveData> OriginalPatronCustomizeData =
            new Dictionary<SephirahType, SaveData>();

        public static void BackupPatronSpecialId(UnitDataModel unit)
        {
            if (unit == null || !unit.isSephirah || unit.customizeData == null) return;
            if (unit.OwnerSephirah == SephirahType.None) return;
            if (!OriginalPatronCustomizeData.ContainsKey(unit.OwnerSephirah) && !GetUseCustomData(unit.customizeData))
            {
                var snap = unit.customizeData.GetSaveData();
                if (snap != null)
                {
                    OriginalPatronCustomizeData[unit.OwnerSephirah] = snap.Copy();
                }
            }
            if (!OriginalPatronSpecialIds.ContainsKey(unit.OwnerSephirah) &&
                unit.customizeData.specialCustomID != null &&
                unit.customizeData.specialCustomID != LorId.None)
            {
                OriginalPatronSpecialIds[unit.OwnerSephirah] = unit.customizeData.specialCustomID;
            }
        }

        public static bool TryRestoreNativePatronCustomizeData(UnitDataModel patron)
        {
            if (patron == null || !patron.isSephirah || patron.customizeData == null) return false;

            if (OriginalPatronCustomizeData.TryGetValue(patron.OwnerSephirah, out var saved) && saved != null)
            {
                patron.customizeData.LoadFromSaveData(saved.Copy());
            }

            LorId nativeSpecialId = null;
            if (OriginalPatronSpecialIds.TryGetValue(patron.OwnerSephirah, out var origId) && origId != null && origId != LorId.None)
            {
                nativeSpecialId = origId;
            }
            else if (patron.defaultBook != null)
            {
                nativeSpecialId = patron.defaultBook.GetBookClassInfoId();
            }

            if (nativeSpecialId == null || nativeSpecialId == LorId.None) return false;

            // CRITICAL: In Library of Ruina, native Sephirah heads (Roland, Malkuth, etc.) require
            // BOTH specialCustomID = defaultBookId AND _bUseCustomData = TRUE!
            // Setting _bUseCustomData = false disables CustomizedAppearance and shows enemy Key Page heads!
            patron.customizeData.specialCustomID = nativeSpecialId;
            patron.customizeData.SetCustomData(true);
            if (UseCustomDataRef != null)
            {
                UseCustomDataRef(patron.customizeData) = true;
            }
            return true;
        }

        public static bool HasPlayerCustomLook(UnitDataModel unit)
        {
            if (unit == null || unit.customizeData == null) return false;
            if (!GetUseCustomData(unit.customizeData)) return false;
            if (unit.isSephirah)
            {
                return unit.customizeData.specialCustomID == null || unit.customizeData.specialCustomID == LorId.None;
            }
            return true;
        }

        public static void ClearClientCache()
        {
            ClientAppearanceCache.Clear();
            ClientSlotAppearanceCache.Clear();
        }

        /// <summary>
        /// Restores Patron Librarians (isSephirah == true, e.g. Roland/Malkuth/Yesod) back to
        /// their original Sephirah head & name when closing/leaving a Co-op lobby.
        /// </summary>
        public static void RestoreAllPatronDefaults()
        {
            try
            {
                var floors = FloorRosterService.GetOpenedFloorsSafe();
                if (floors == null) return;

                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || rawUnits.Count == 0) continue;

                    var patron = rawUnits[0];
                    if (patron == null || !patron.isSephirah) continue;

                    if (patron.customizeData != null)
                    {
                        TryRestoreNativePatronCustomizeData(patron);
                    }

                    if (UnitRawNameRef != null)
                    {
                        UnitRawNameRef(patron) = "";
                    }
                    patron.ResetTempName();
                }

                FloorRosterService.RefreshActiveRosterUi();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] RestoreAllPatronDefaults warning: {ex.Message}");
            }
        }

        public static void SetUseCustomData(UnitCustomizingData data, bool value)
        {
            if (data == null) return;
            data.SetCustomData(value);
            if (value)
            {
                // Clear Sephirah special head override (e.g. Roland/Malkuth/Yesod) so custom hair/face/skin render!
                data.specialCustomID = LorId.None;
            }
            if (UseCustomDataRef != null)
            {
                UseCustomDataRef(data) = value;
            }
        }

        public static bool GetUseCustomData(UnitCustomizingData data)
        {
            return data != null && UseCustomDataRef != null && UseCustomDataRef(data);
        }

        public static PlayerAppearanceDto CaptureFromUnit(UnitDataModel unit)
        {
            if (unit == null) return null;

            var custom = unit.customizeData;
            if (custom == null) return null;

            string rawCustomName = UnitRawNameRef != null ? UnitRawNameRef(unit) : null;
            string cleanName = StripOwnerTag(!string.IsNullOrWhiteSpace(rawCustomName) ? rawCustomName : unit.name);

            bool hasCustomBook = false;
            int customBookId = 0;
            string customBookPkg = "";
            var customBook = unit.GetCustomBookItemData();
            if (customBook != null)
            {
                var cid = customBook.GetBookClassInfoId();
                if (cid != null && cid != LorId.None)
                {
                    hasCustomBook = true;
                    customBookId = cid.id;
                    customBookPkg = cid.packageId ?? "";
                }
            }

            return new PlayerAppearanceDto
            {
                HasCustomAppearance = true,
                CustomName = cleanName,
                AppearanceType = (int)unit.appearanceType,
                FrontHairId = custom.frontHairID,
                BackHairId = custom.backHairID,
                EyeId = custom.eyeID,
                BrowId = custom.browID,
                MouthId = custom.mouthID,
                HeadId = custom.headID,
                Height = custom.height,
                HairR = custom.hairColor.r,
                HairG = custom.hairColor.g,
                HairB = custom.hairColor.b,
                EyeR = custom.eyeColor.r,
                EyeG = custom.eyeColor.g,
                EyeB = custom.eyeColor.b,
                SkinR = custom.skinColor.r,
                SkinG = custom.skinColor.g,
                SkinB = custom.skinColor.b,
                ProjectionSynced = true,
                HasCustomBook = hasCustomBook,
                CustomBookId = customBookId,
                CustomBookPackageId = customBookPkg,
                WorkshopSkin = unit.workshopSkin ?? ""
            };
        }

        public static void ApplyToUnit(UnitDataModel unit, PlayerAppearanceDto dto)
        {
            if (unit == null || dto == null || !dto.HasCustomAppearance) return;

            try
            {
                BackupPatronSpecialId(unit);
                var custom = unit.customizeData ?? new UnitCustomizingData();
                SetUseCustomData(custom, true);
                custom.frontHairID = dto.FrontHairId;
                custom.backHairID = dto.BackHairId;
                custom.eyeID = dto.EyeId;
                custom.browID = dto.BrowId;
                custom.mouthID = dto.MouthId;
                custom.headID = dto.HeadId;
                custom.height = dto.Height;
                custom.hairColor = new Color(dto.HairR, dto.HairG, dto.HairB, 1f);
                custom.eyeColor = new Color(dto.EyeR, dto.EyeG, dto.EyeB, 1f);
                custom.skinColor = new Color(dto.SkinR, dto.SkinG, dto.SkinB, 1f);

                unit.appearanceType = (Gender)dto.AppearanceType;
                unit.SetCustomizingData(custom);

                if (!string.IsNullOrWhiteSpace(dto.CustomName))
                {
                    unit.SetCustomName(dto.CustomName);
                }

                if (dto.ProjectionSynced)
                {
                    ApplyProjectionFromDto(unit, dto);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyToUnit appearance warning: {ex.Message}");
            }
        }

        private static void ApplyProjectionFromDto(UnitDataModel unit, PlayerAppearanceDto dto)
        {
            if (unit == null || dto == null) return;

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
                else if (UnitCustomBookItemRef != null)
                {
                    // Fallback gracefully to default outfit if modded projection book is missing locally
                    UnitCustomBookItemRef(unit) = null;
                }
            }
            else
            {
                if (UnitCustomBookItemRef != null)
                {
                    UnitCustomBookItemRef(unit) = null;
                }
                else
                {
                    unit.EquipCustomCoreBook(null);
                }
            }

            // Apply Workshop Skin if installed on this machine; otherwise fall back safely without crashing
            if (!string.IsNullOrEmpty(dto.WorkshopSkin) &&
                CustomizingResourceLoader.Instance != null &&
                CustomizingResourceLoader.Instance.IsExistWorkshopSkinData(dto.WorkshopSkin))
            {
                unit.workshopSkin = dto.WorkshopSkin;
            }
            else
            {
                unit.workshopSkin = "";
            }
        }

        /// <summary>
        /// Host-side: applies every lobby player's saved Appearance (by PlayerId)
        /// to their main unit slot across all opened floors so it follows them across floors and slot changes.
        /// </summary>
        public static void HostApplyAllSavedAppearances(ProfileStore profileStore)
        {
            if (CoopSessionState.Role != CoopRole.Host || profileStore == null) return;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null || slot.IsExtraAssistant) continue;

                var profile = profileStore.Find(slot.OwnerPlayerId);
                if (profile == null || profile.Appearance == null || !profile.Appearance.HasCustomAppearance)
                {
                    continue;
                }

                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slot.SlotIndex >= rawUnits.Count) continue;

                    ApplyToUnit(rawUnits[slot.SlotIndex], profile.Appearance);
                }
            }
        }

        /// <summary>
        /// Host-side: broadcasts all lobby players' saved appearances to Clients so Clients
        /// can apply Patron/Sephirah custom heads even after LibraryModel.LoadFromSaveData().
        /// </summary>
        public static void HostBroadcastAllSavedAppearances(ProfileStore profileStore, string targetConnId = null)
        {
            if (CoopSessionState.Role != CoopRole.Host || profileStore == null) return;

            var batch = new AppearanceBatchSyncPacket();
            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null || string.IsNullOrEmpty(slot.OwnerPlayerId)) continue;

                var profile = profileStore.Find(slot.OwnerPlayerId);
                if (profile == null) continue;

                PlayerAppearanceDto appDto = null;
                if (!slot.IsExtraAssistant)
                {
                    appDto = profile.Appearance;
                }
                else
                {
                    int ord = PlayerLoadoutProfileService.ComputeAssistantOrdinal(s);
                    var asstDto = profileStore.GetOrCreateUnitLoadout(profile, true, ord);
                    appDto = asstDto?.Appearance;
                }

                if (appDto != null && appDto.HasCustomAppearance)
                {
                    batch.Items.Add(new AppearanceSyncPacket
                    {
                        PlayerId = slot.OwnerPlayerId,
                        SlotIndex = slot.SlotIndex,
                        Appearance = appDto
                    });
                }
            }

            if (batch.Items.Count == 0) return;
            string payload = PacketSerializer.Serialize(batch);
            if (!string.IsNullOrEmpty(targetConnId))
            {
                CoopLobbyManager.HostSendTo(targetConnId, PacketType.AppearanceSyncBroadcast, payload);
            }
            else
            {
                CoopLobbyManager.HostBroadcast(PacketType.AppearanceSyncBroadcast, payload);
            }
        }

        public static void ClientHandleAppearanceBatch(AppearanceBatchSyncPacket batch)
        {
            if (CoopSessionState.Role != CoopRole.Client || batch == null || batch.Items == null) return;

            for (int i = 0; i < batch.Items.Count; i++)
            {
                var item = batch.Items[i];
                if (item != null && item.Appearance != null)
                {
                    ClientSlotAppearanceCache[item.SlotIndex] = item.Appearance;
                    var slot = UnitOwnershipService.GetSlotByIndex(item.SlotIndex);
                    if ((slot == null || !slot.IsExtraAssistant) && !string.IsNullOrEmpty(item.PlayerId))
                    {
                        ClientAppearanceCache[item.PlayerId] = item.Appearance;
                    }
                }
            }

            // Defer touching LibraryModel / UI if Client is actively inside Customize or Passive popup
            if (FloorRosterService.IsModalEditorOpen()) return;

            ClientApplyCachedAppearances();
            UnitOwnershipService.ApplyOwnerNameTags();
            FloorRosterService.RefreshActiveRosterUi();
        }

        public static void ClientApplyCachedAppearances()
        {
            if (CoopSessionState.Role != CoopRole.Client) return;
            if (ClientAppearanceCache.Count == 0 && ClientSlotAppearanceCache.Count == 0) return;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null) continue;

                PlayerAppearanceDto dto = null;
                if (slot.IsExtraAssistant)
                {
                    ClientSlotAppearanceCache.TryGetValue(slot.SlotIndex, out dto);
                }
                else if (!ClientAppearanceCache.TryGetValue(slot.OwnerPlayerId, out dto) || dto == null)
                {
                    ClientSlotAppearanceCache.TryGetValue(slot.SlotIndex, out dto);
                }

                if (dto == null) continue;

                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slot.SlotIndex >= rawUnits.Count) continue;

                    ApplyToUnit(rawUnits[slot.SlotIndex], dto);
                }
            }
        }

        /// <summary>
        /// Called when the local player clicks Save in UICustomizePopup.
        /// </summary>
        public static void OnLocalCustomizeSaved(UnitDataModel unit)
        {
            if (CoopSessionState.Role == CoopRole.Offline || unit == null) return;
            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(unit, out _)) return;
            if (!UnitOwnershipService.TryLocateUnit(unit, out _, out int slotIndex)) return;

            var dto = CaptureFromUnit(unit);
            if (dto == null) return;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                CoopLobbyManager.HostSaveAndBroadcastAppearance(CoopSessionState.LocalPlayerId, slotIndex, dto);
            }
            else if (CoopSessionState.Role == CoopRole.Client)
            {
                // Cache & propagate across all opened floors locally right away so Client's skin/projection never snaps back
                ClientSlotAppearanceCache[slotIndex] = dto;
                var slot = UnitOwnershipService.GetSlotByIndex(slotIndex);
                if (slot == null || !slot.IsExtraAssistant)
                {
                    ClientAppearanceCache[CoopSessionState.LocalPlayerId] = dto;
                }

                var floors = FloorRosterService.GetOpenedFloorsSafe();
                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits != null && slotIndex >= 0 && slotIndex < rawUnits.Count)
                    {
                        ApplyToUnit(rawUnits[slotIndex], dto);
                    }
                }

                var pkt = new AppearanceSyncPacket
                {
                    PlayerId = CoopSessionState.LocalPlayerId,
                    SlotIndex = slotIndex,
                    Appearance = dto
                };
                CoopLobbyManager.ClientSend(PacketType.AppearanceSyncRequest, PacketSerializer.Serialize(pkt));
                CoopSessionState.StatusMessage = "Saved appearance & skin — syncing with Host...";
            }
        }

        public static void HostHandleAppearanceSyncRequest(LobbyPlayerState sender, AppearanceSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Host || sender == null || pkt == null || pkt.Appearance == null) return;

            if (!UnitOwnershipService.CanPlayerModifySlot(sender.PlayerId, pkt.SlotIndex, out _))
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Rejected AppearanceSync from {sender.PlayerName} for slot {pkt.SlotIndex}.");
                return;
            }

            CoopLobbyManager.HostSaveAndBroadcastAppearance(sender.PlayerId, pkt.SlotIndex, pkt.Appearance);
        }

        private static string StripOwnerTag(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string trimmed = name.Trim();
            if (trimmed.StartsWith("["))
            {
                int closeIdx = trimmed.IndexOf(']');
                if (closeIdx > 0 && closeIdx + 1 < trimmed.Length)
                {
                    return trimmed.Substring(closeIdx + 1).Trim();
                }
            }
            return trimmed;
        }
    }
}
