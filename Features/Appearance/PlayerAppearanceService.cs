using System;
using System.Collections.Generic;
using GameSave;
using HarmonyLib;
using LOR_XML;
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
    /// Captures, generates, syncs, and applies Librarian identity & cosmetics (hair, face, colors,
    /// height, name, prefix/postfix titles, battle dialogues, Core Page Projection, and Workshop Skin)
    /// across all opened floors keyed by PlayerId.
    /// </summary>
    public static class PlayerAppearanceService
    {
        private static readonly AccessTools.FieldRef<UnitCustomizingData, bool> UseCustomDataRef =
            AccessTools.FieldRefAccess<UnitCustomizingData, bool>("_bUseCustomData");
        private static readonly AccessTools.FieldRef<UnitDataModel, string> UnitRawNameRef =
            AccessTools.FieldRefAccess<UnitDataModel, string>("_name");
        private static readonly AccessTools.FieldRef<UnitDataModel, int> UnitNameIdRef =
            AccessTools.FieldRefAccess<UnitDataModel, int>("_nameID");
        private static readonly AccessTools.FieldRef<UnitDataModel, int> UnitPrefixIdRef =
            AccessTools.FieldRefAccess<UnitDataModel, int>("prefixID");
        private static readonly AccessTools.FieldRef<UnitDataModel, int> UnitPostfixIdRef =
            AccessTools.FieldRefAccess<UnitDataModel, int>("postfixID");
        private static readonly AccessTools.FieldRef<UnitDataModel, Gender> UnitGenderRef =
            AccessTools.FieldRefAccess<UnitDataModel, Gender>("gender");
        private static readonly AccessTools.FieldRef<UnitDataModel, BookModel> UnitCustomBookItemRef =
            AccessTools.FieldRefAccess<UnitDataModel, BookModel>("_CustomBookItem");

        private static readonly DialogType[] SyncedDialogTypes =
        {
            DialogType.START_BATTLE,
            DialogType.BATTLE_VICTORY,
            DialogType.DEATH,
            DialogType.COLLEAGUE_DEATH,
            DialogType.KILLS_OPPONENT
        };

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

        private static readonly Color[] FallbackSkinPalette =
        {
            new Color(0.98f, 0.90f, 0.84f, 1f),
            new Color(0.95f, 0.84f, 0.76f, 1f),
            new Color(0.90f, 0.76f, 0.66f, 1f),
            new Color(0.82f, 0.66f, 0.54f, 1f)
        };

        private static readonly Color[] FallbackHairPalette =
        {
            new Color(0.24f, 0.21f, 0.20f, 1f),
            new Color(0.45f, 0.30f, 0.20f, 1f),
            new Color(0.75f, 0.62f, 0.42f, 1f),
            new Color(0.62f, 0.24f, 0.22f, 1f),
            new Color(0.26f, 0.36f, 0.52f, 1f),
            new Color(0.76f, 0.78f, 0.82f, 1f)
        };

        private static readonly Color[] FallbackEyePalette =
        {
            new Color(0.26f, 0.22f, 0.20f, 1f),
            new Color(0.24f, 0.42f, 0.64f, 1f),
            new Color(0.28f, 0.52f, 0.36f, 1f),
            new Color(0.64f, 0.48f, 0.22f, 1f),
            new Color(0.56f, 0.24f, 0.28f, 1f)
        };

        public static bool HasCorruptedBlackHeadColors(PlayerAppearanceDto dto)
        {
            if (dto == null) return false;
            return (dto.SkinR + dto.SkinG + dto.SkinB) < 0.05f &&
                   (dto.HairR + dto.HairG + dto.HairB) < 0.05f;
        }

        /// <summary>
        /// Generates a brand-new native Librarian look (random hair, face, colors, title, dialogues)
        /// with zero equipped projections/skins for a player or assistant with no saved profile yet.
        /// Main units default to the player's own name; extra assistants receive a random native librarian name.
        /// </summary>
        public static PlayerAppearanceDto CreateFreshDefaultAppearance(string playerName, bool isExtraAssistant)
        {
            try
            {
                var tempUnit = new UnitDataModel(31, SephirahType.Keter, isSephirahChar: false);
                var randCustom = new UnitCustomizingData(0, useCustomdata: true);
                tempUnit.SetCustomizingData(randCustom);

                var dto = CaptureFromUnit(tempUnit) ?? new PlayerAppearanceDto();
                dto.HasCustomAppearance = true;
                dto.UseCustomData = true;

                // Guard against uninitialized black (0,0,0) colors when UnitCustomizingData doesn't populate RGB
                if ((dto.SkinR + dto.SkinG + dto.SkinB) < 0.05f)
                {
                    var skin = FallbackSkinPalette[UnityEngine.Random.Range(0, FallbackSkinPalette.Length)];
                    dto.SkinR = skin.r; dto.SkinG = skin.g; dto.SkinB = skin.b;
                }
                if ((dto.HairR + dto.HairG + dto.HairB) < 0.02f)
                {
                    var hair = FallbackHairPalette[UnityEngine.Random.Range(0, FallbackHairPalette.Length)];
                    dto.HairR = hair.r; dto.HairG = hair.g; dto.HairB = hair.b;
                }
                if ((dto.EyeR + dto.EyeG + dto.EyeB) < 0.02f)
                {
                    var eye = FallbackEyePalette[UnityEngine.Random.Range(0, FallbackEyePalette.Length)];
                    dto.EyeR = eye.r; dto.EyeG = eye.g; dto.EyeB = eye.b;
                }
                if (dto.Height < 140 || dto.Height > 210)
                {
                    dto.Height = UnityEngine.Random.Range(162, 180);
                }

                if (!isExtraAssistant && !string.IsNullOrWhiteSpace(playerName))
                {
                    dto.CustomName = StripOwnerTag(playerName);
                }
                else if (string.IsNullOrWhiteSpace(dto.CustomName))
                {
                    dto.CustomName = !string.IsNullOrWhiteSpace(tempUnit.name) ? tempUnit.name : "Librarian";
                }

                // Start completely unequipped (no Projection, no Workshop Skin)
                dto.ProjectionSynced = true;
                dto.HasCustomBook = false;
                dto.CustomBookId = 0;
                dto.CustomBookPackageId = "";
                dto.WorkshopSkin = "";
                return dto;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] CreateFreshDefaultAppearance fallback: {ex.Message}");
                var skin = FallbackSkinPalette[0];
                var hair = FallbackHairPalette[0];
                var eye = FallbackEyePalette[0];
                return new PlayerAppearanceDto
                {
                    HasCustomAppearance = true,
                    UseCustomData = true,
                    CustomName = !string.IsNullOrWhiteSpace(playerName) ? StripOwnerTag(playerName) : "Librarian",
                    Height = 170,
                    SkinR = skin.r, SkinG = skin.g, SkinB = skin.b,
                    HairR = hair.r, HairG = hair.g, HairB = hair.b,
                    EyeR = eye.r, EyeG = eye.g, EyeB = eye.b,
                    ProjectionSynced = true,
                    HasCustomBook = false,
                    WorkshopSkin = ""
                };
            }
        }

        public static PlayerAppearanceDto CaptureFromUnit(UnitDataModel unit)
        {
            if (unit == null) return null;

            var custom = unit.customizeData;
            if (custom == null) return null;

            string rawCustomName = UnitRawNameRef != null ? UnitRawNameRef(unit) : null;
            string cleanName = StripOwnerTag(!string.IsNullOrWhiteSpace(rawCustomName) ? rawCustomName : (unit.isSephirah ? "" : unit.name));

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

            var dto = new PlayerAppearanceDto
            {
                HasCustomAppearance = true,
                UseCustomData = GetUseCustomData(custom),
                CustomName = cleanName,
                HasTitleIds = true,
                NameId = UnitNameIdRef != null ? UnitNameIdRef(unit) : 0,
                PrefixId = UnitPrefixIdRef != null ? UnitPrefixIdRef(unit) : 0,
                PostfixId = UnitPostfixIdRef != null ? UnitPostfixIdRef(unit) : 0,
                UnitGender = UnitGenderRef != null ? (int)UnitGenderRef(unit) : (int)unit.appearanceType,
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

            if (unit.battleDialogModel != null)
            {
                for (int i = 0; i < SyncedDialogTypes.Length; i++)
                {
                    var dt = SyncedDialogTypes[i];
                    try
                    {
                        var dlgData = unit.battleDialogModel.GetDialogData(dt);
                        if (dlgData == null) continue;
                        if (!string.IsNullOrEmpty(dlgData.customText))
                        {
                            dto.Dialogues.Add(new DialogueEntryDto
                            {
                                DialogType = (int)dt,
                                IsCustom = true,
                                Text = dlgData.customText
                            });
                        }
                        else if (dlgData.xmlData != null && !string.IsNullOrEmpty(dlgData.xmlData.dialogID))
                        {
                            dto.Dialogues.Add(new DialogueEntryDto
                            {
                                DialogType = (int)dt,
                                IsCustom = false,
                                XmlId = dlgData.xmlData.dialogID
                            });
                        }
                    }
                    catch { }
                }
            }

            return dto;
        }

        public static void ApplyCustomizeFieldsOnly(UnitDataModel unit, PlayerAppearanceDto dto)
        {
            if (unit == null || dto == null) return;
            var custom = unit.customizeData ?? new UnitCustomizingData();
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
            if (unit.customizeData == null)
            {
                unit.SetCustomizingData(custom);
            }
        }

        public static void ApplyToUnit(UnitDataModel unit, PlayerAppearanceDto dto, bool applyProjection = true)
        {
            if (unit == null || dto == null || !dto.HasCustomAppearance) return;

            try
            {
                BackupPatronSpecialId(unit);
                var custom = unit.customizeData ?? new UnitCustomizingData();
                ApplyCustomizeFieldsOnly(unit, dto);
                SetUseCustomData(custom, true);

                if (dto.HasTitleIds)
                {
                    if (UnitNameIdRef != null && dto.NameId > 0) UnitNameIdRef(unit) = dto.NameId;
                    if (UnitPrefixIdRef != null && dto.PrefixId > 0) UnitPrefixIdRef(unit) = dto.PrefixId;
                    if (UnitPostfixIdRef != null && dto.PostfixId > 0) UnitPostfixIdRef(unit) = dto.PostfixId;
                    if (UnitGenderRef != null) UnitGenderRef(unit) = (Gender)dto.UnitGender;
                }

                unit.appearanceType = (Gender)dto.AppearanceType;
                unit.SetCustomizingData(custom);

                if (!string.IsNullOrWhiteSpace(dto.CustomName))
                {
                    unit.SetCustomName(StripOwnerTag(dto.CustomName));
                }
                else if (UnitRawNameRef != null)
                {
                    UnitRawNameRef(unit) = "";
                }

                if (dto.Dialogues != null && dto.Dialogues.Count > 0 && unit.battleDialogModel != null)
                {
                    for (int i = 0; i < dto.Dialogues.Count; i++)
                    {
                        var entry = dto.Dialogues[i];
                        if (entry == null) continue;
                        try
                        {
                            var dt = (DialogType)entry.DialogType;
                            if (entry.IsCustom)
                            {
                                unit.battleDialogModel.SetDialogByCustom(dt, entry.Text ?? "");
                            }
                            else if (!string.IsNullOrEmpty(entry.XmlId))
                            {
                                unit.battleDialogModel.SetDialogById(dt, entry.XmlId);
                            }
                        }
                        catch { }
                    }
                }

                if (applyProjection && dto.ProjectionSynced)
                {
                    ApplyProjectionFromDto(unit, dto);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyToUnit appearance warning: {ex.Message}");
            }
        }

        public static void ApplyProjectionFromDto(UnitDataModel unit, PlayerAppearanceDto dto)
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

        public static void HostApplyAllSavedAppearances(ProfileStore profileStore)
        {
            if (CoopSessionState.Role != CoopRole.Host || profileStore == null) return;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null || string.IsNullOrEmpty(slot.OwnerPlayerId)) continue;

                var profile = profileStore.Find(slot.OwnerPlayerId);
                if (profile == null) continue;

                int ord = PlayerLoadoutProfileService.ComputeAssistantOrdinal(s);
                var unitDto = profileStore.GetOrCreateUnitLoadout(profile, slot.IsExtraAssistant, ord);
                var appDto = unitDto?.Appearance ?? (!slot.IsExtraAssistant ? profile.Appearance : null);
                if (appDto == null || !appDto.HasCustomAppearance) continue;

                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slot.SlotIndex >= rawUnits.Count) continue;

                    ApplyToUnit(rawUnits[slot.SlotIndex], appDto, applyProjection: false);
                }
            }
        }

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

                int ord = PlayerLoadoutProfileService.ComputeAssistantOrdinal(s);
                var unitDto = profileStore.GetOrCreateUnitLoadout(profile, slot.IsExtraAssistant, ord);
                var appDto = unitDto?.Appearance ?? (!slot.IsExtraAssistant ? profile.Appearance : null);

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
                if (!ClientSlotAppearanceCache.TryGetValue(slot.SlotIndex, out dto) || dto == null)
                {
                    if (!slot.IsExtraAssistant)
                    {
                        ClientAppearanceCache.TryGetValue(slot.OwnerPlayerId, out dto);
                    }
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

        public static string StripOwnerTag(string name)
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
