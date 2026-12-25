using System;
using System.Collections.Generic;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Roster
{
    public static class FloorRosterService
    {
        private static readonly AccessTools.FieldRef<LibraryFloorModel, List<UnitDataModel>> UnitDataListRef =
            AccessTools.FieldRefAccess<LibraryFloorModel, List<UnitDataModel>>("_unitDataList");

        public static List<UnitDataModel> GetRawUnitDataList(LibraryFloorModel floor)
        {
            if (floor == null) return null;
            return UnitDataListRef(floor);
        }

        public static bool EnsureFloorUnitCount(LibraryFloorModel floor, int targetCount)
        {
            if (floor == null) return false;

            int clamped = Math.Max(1, Math.Min(CoopSessionState.MaxUnitsPerFloor, targetCount));

            try
            {
                List<UnitDataModel> rawUnits = GetRawUnitDataList(floor);
                if (rawUnits == null) return false;

                int guard = 0;
                while (rawUnits.Count < clamped && guard++ < CoopSessionState.MaxUnitsPerFloor)
                {
                    int nextIndex = rawUnits.Count;
                    floor.AddNewUnit(false, nextIndex);
                }

                floor.SetOpenedUnitCount(Math.Min(clamped, rawUnits.Count));
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to adjust floor {floor.Sephirah} roster: {ex.Message}");
                return false;
            }
        }

        public static int ApplyToAllOpenedFloors(int targetCount)
        {
            var library = LibraryModel.Instance;
            if (library == null) return 0;

            List<LibraryFloorModel> floors = library.GetOpenedFloorList();
            if (floors == null) return 0;

            int updated = 0;
            foreach (var floor in floors)
            {
                if (EnsureFloorUnitCount(floor, targetCount))
                {
                    updated++;
                }
            }

            CoopSessionState.StatusMessage = $"Updated {updated} opened floor(s) to {targetCount} librarian(s).";
            RefreshActiveRosterUi();
            return updated;
        }

        public static int EnsureAllOpenedFloorsUnitCountSilent(int targetCount)
        {
            var library = LibraryModel.Instance;
            if (library == null) return 0;

            List<LibraryFloorModel> floors = library.GetOpenedFloorList();
            if (floors == null) return 0;

            int updated = 0;
            foreach (var floor in floors)
            {
                if (EnsureFloorUnitCount(floor, targetCount))
                {
                    updated++;
                }
            }
            return updated;
        }

        public static bool IsModalEditorOpen()
        {
            try
            {
                var ctrl = global::UI.UIController.Instance;
                if (ctrl != null && ctrl.CurrentUIPhase == global::UI.UIPhase.Customize_Librarian)
                {
                    return true;
                }

                var customizePopup = global::UI.UICustomizePopup.Instance;
                if (customizePopup != null && customizePopup.IsOpened())
                {
                    return true;
                }

                var passivePopup = global::UI.UIPassiveSuccessionPopup.Instance;
                if (passivePopup != null && passivePopup.IsOpened())
                {
                    return true;
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// Restores every opened floor's unlocked librarian slot count back to its native
        /// save-file value (based on each floor's actual Level) when returning to Offline mode.
        /// </summary>
        public static void RestoreNativeFloorUnitCounts()
        {
            try
            {
                var library = LibraryModel.Instance;
                if (library == null) return;

                var floors = library.GetOpenedFloorList();
                if (floors == null) return;

                for (int i = 0; i < floors.Count; i++)
                {
                    var floor = floors[i];
                    if (floor == null) continue;
                    floor.UpdateOpenedCount();
                }

                RefreshActiveRosterUi();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] RestoreNativeFloorUnitCounts warning: {ex.Message}");
            }
        }

        private static readonly System.Reflection.MethodInfo BattleSettingSelectFloorMethod =
            AccessTools.Method(typeof(global::UI.UIBattleSettingPanel), "SelectCurrentFloor");
        private static readonly System.Reflection.MethodInfo BattleSettingSetTogglesMethod =
            AccessTools.Method(typeof(global::UI.UIBattleSettingPanel), "SetToggles");
        private static readonly System.Reflection.MethodInfo BattleSettingSetAvailableTextMethod =
            AccessTools.Method(typeof(global::UI.UIBattleSettingPanel), "SetAvailibleText");
        private static readonly System.Reflection.MethodInfo StageFloorInitUnitListMethod =
            AccessTools.Method(typeof(StageLibraryFloorModel), "InitUnitList", new[] { typeof(StageModel), typeof(LibraryFloorModel) });
        private static readonly AccessTools.FieldRef<StageLibraryFloorModel, List<UnitBattleDataModel>> StageFloorUnitListRef =
            AccessTools.FieldRefAccess<StageLibraryFloorModel, List<UnitBattleDataModel>>("_unitList");
        private static readonly AccessTools.FieldRef<UnitBattleDataModel, bool> UnitIsAddedBattleRef =
            AccessTools.FieldRefAccess<UnitBattleDataModel, bool>("_isAddedBattle");
        private static readonly AccessTools.FieldRef<global::UI.UIController, global::UI.UIPanel[]> ControllerPanelsRef =
            AccessTools.FieldRefAccess<global::UI.UIController, global::UI.UIPanel[]>("Panels");
        private static readonly AccessTools.FieldRef<global::UI.UICharacterListPanel, global::UI.UICharacterList> CharListPanelListRef =
            AccessTools.FieldRefAccess<global::UI.UICharacterListPanel, global::UI.UICharacterList>("CharacterList");
        private static readonly System.Reflection.MethodInfo CharListSetDefaultMethod =
            AccessTools.Method(typeof(global::UI.UILibrarianCharacterListPanel), "SetLibrarianCharacterListPanel_Default");
        private static readonly AccessTools.FieldRef<global::UI.UICardPanel, global::UI.UILibrarianEquipDeckPanel> CardPanelDeckRef =
            AccessTools.FieldRefAccess<global::UI.UICardPanel, global::UI.UILibrarianEquipDeckPanel>("_equipInfoDeckPanel");
        private static readonly AccessTools.FieldRef<global::UI.UICardPanel, global::UI.UIInvenCardListScroll> CardPanelInvenScrollRef =
            AccessTools.FieldRefAccess<global::UI.UICardPanel, global::UI.UIInvenCardListScroll>("_invenCardList");
        private static readonly AccessTools.FieldRef<global::UI.UICardPanel, global::UI.UILibrarianInfoInCardPhase> CardPanelLibInfoRef =
            AccessTools.FieldRefAccess<global::UI.UICardPanel, global::UI.UILibrarianInfoInCardPhase>("librarianInfoPanel");
        private static readonly AccessTools.FieldRef<global::UI.UIInvenCardListScroll, int> InvenScrollCurRowRef =
            AccessTools.FieldRefAccess<global::UI.UIInvenCardListScroll, int>("curRow");
        private static readonly AccessTools.FieldRef<global::UI.UIInvenCardListScroll, UICustomScrollBar> InvenScrollBarRef =
            AccessTools.FieldRefAccess<global::UI.UIInvenCardListScroll, UICustomScrollBar>("scrollBar");
        private static readonly AccessTools.FieldRef<UICustomScrollBar, float> CustomScrollBarValueRef =
            AccessTools.FieldRefAccess<UICustomScrollBar, float>("value");
        private static readonly AccessTools.FieldRef<global::UI.UIInvenCardListScroll, UnitDataModel> InvenScrollUnitDataRef =
            AccessTools.FieldRefAccess<global::UI.UIInvenCardListScroll, UnitDataModel>("_unitdata");
        private static readonly System.Reflection.MethodInfo InvenScrollGetMaxRowMethod =
            AccessTools.Method(typeof(global::UI.UIInvenCardListScroll), "GetMaxRow");
        private static readonly System.Reflection.MethodInfo InvenScrollUpdatePageButtonsMethod =
            AccessTools.Method(typeof(global::UI.UIInvenCardListScroll), "UpdatePageButtons");
        private static readonly System.Reflection.MethodInfo InvenScrollGetCurrentPageListMethod =
            AccessTools.Method(typeof(global::UI.UIInvenCardListScroll), "GetCurrentPageList");
        private static readonly AccessTools.FieldRef<global::UI.UIEquipPageInventoryPanel, global::UI.UIEquipPageScrollList> EquipPanelScrollRef =
            AccessTools.FieldRefAccess<global::UI.UIEquipPageInventoryPanel, global::UI.UIEquipPageScrollList>("_equipPageScrollListPanel");
        private static readonly AccessTools.FieldRef<global::UI.UIEquipPageScrollList, UnityEngine.UI.ScrollRect> EquipScrollRectRef =
            AccessTools.FieldRefAccess<global::UI.UIEquipPageScrollList, UnityEngine.UI.ScrollRect>("scrollrect_SlotList");
        private static readonly AccessTools.FieldRef<global::UI.UIEquipPageScrollList, UnityEngine.UI.Scrollbar> EquipScrollbarRef =
            AccessTools.FieldRefAccess<global::UI.UIEquipPageScrollList, UnityEngine.UI.Scrollbar>("scrollbar");
        private static readonly AccessTools.FieldRef<global::UI.UIEquipPageScrollList, RectTransform> EquipScrollRootRef =
            AccessTools.FieldRefAccess<global::UI.UIEquipPageScrollList, RectTransform>("rect_slotListRoot");
        private static readonly AccessTools.FieldRef<global::UI.UIEquipPageScrollList, int> EquipScrollSlotCountRef =
            AccessTools.FieldRefAccess<global::UI.UIEquipPageScrollList, int>("currentslotcount");
        private static readonly AccessTools.FieldRef<global::UI.UIEquipPageScrollList, UnitDataModel> EquipScrollUnitRef =
            AccessTools.FieldRefAccess<global::UI.UIEquipPageScrollList, UnitDataModel>("_selectedUnit");
        private static readonly AccessTools.FieldRef<global::UI.UICharacterList, global::UI.UICharacterSlot> CharListCurrentSelectedRef =
            AccessTools.FieldRefAccess<global::UI.UICharacterList, global::UI.UICharacterSlot>("currentSelectedSlot");
        private static readonly AccessTools.FieldRef<global::UI.UILibrarianInfoPanel, global::UI.UILibrarianAppearanceInfoPanel> LibInfoAppearancePanelRef =
            AccessTools.FieldRefAccess<global::UI.UILibrarianInfoPanel, global::UI.UILibrarianAppearanceInfoPanel>("LibrarianAppearanceInfoPanel");
        private static readonly AccessTools.FieldRef<global::UI.UILibrarianAppearanceInfoPanel, global::UI.UIGiftInventory> AppearanceGiftInvenRef =
            AccessTools.FieldRefAccess<global::UI.UILibrarianAppearanceInfoPanel, global::UI.UIGiftInventory>("giftInventory");
        private static readonly AccessTools.FieldRef<global::UI.UIGiftInventory, CanvasGroup> GiftInvenCgRef =
            AccessTools.FieldRefAccess<global::UI.UIGiftInventory, CanvasGroup>("canvasGroup");
        private static readonly AccessTools.FieldRef<global::UI.UIGiftInventory, UnitDataModel> GiftInvenUnitRef =
            AccessTools.FieldRefAccess<global::UI.UIGiftInventory, UnitDataModel>("_currentUnit");
        private static readonly AccessTools.FieldRef<global::UI.UIGiftInventory, GiftPosition> GiftInvenPartRef =
            AccessTools.FieldRefAccess<global::UI.UIGiftInventory, GiftPosition>("_currentPart");
        private static readonly AccessTools.FieldRef<global::UI.UIGiftInventory, int> GiftInvenPageRef =
            AccessTools.FieldRefAccess<global::UI.UIGiftInventory, int>("currentPageIdx");

        public static void RefreshActiveRosterUi(bool reloadPortraits = true, UnitDataModel singlePortraitUnit = null)
        {
            try
            {
                if (IsModalEditorOpen()) return;

                var ctrl = global::UI.UIController.Instance;
                var library = LibraryModel.Instance;
                if (ctrl == null || library == null) return;

                SephirahType currentSep = ctrl.CurrentSephirah;
                if (currentSep == SephirahType.None) return;

                var activeFloor = library.GetFloor(currentSep);
                var activeUnits = GetRawUnitDataList(activeFloor);

                // Remember which librarian slot the player currently had selected on this floor
                int prevSelectedSlot = -1;
                var prevUnit = ctrl.CurrentUnit;
                if (prevUnit != null && activeUnits != null)
                {
                    for (int i = 0; i < activeUnits.Count; i++)
                    {
                        if (ReferenceEquals(activeUnits[i], prevUnit))
                        {
                            prevSelectedSlot = i;
                            break;
                        }
                    }
                }

                // Ensure CurrentUnit points to a live UnitDataModel in the current floor list
                UnitDataModel selectedUnit = null;
                if (activeUnits != null && prevSelectedSlot >= 0 && prevSelectedSlot < activeUnits.Count)
                {
                    selectedUnit = activeUnits[prevSelectedSlot];
                    if (selectedUnit != null && !ReferenceEquals(ctrl.CurrentUnit, selectedUnit))
                    {
                        ctrl.SetSelectedUnit(selectedUnit);
                    }
                }

                // 1. Force-reload portrait render textures only outside active battle so we never stall scene loads
                bool inBattle = BattleSync.BattleTurnSyncService.IsBattleActive;
                var renderer = (reloadPortraits && !inBattle) ? global::UI.UICharacterRenderer.Instance : null;
                if (renderer != null && renderer.isActiveAndEnabled && activeUnits != null)
                {
                    if (singlePortraitUnit != null)
                    {
                        renderer.ReloadCharacter(singlePortraitUnit);
                    }
                    else
                    {
                        for (int i = 0; i < activeUnits.Count; i++)
                        {
                            if (activeUnits[i] != null)
                            {
                                renderer.ReloadCharacter(activeUnits[i]);
                            }
                        }
                    }
                }

                var phase = ctrl.CurrentUIPhase;
                var charListPanel = ctrl.GetUIPanel(global::UI.UIPanelType.CharacterList_Right) as global::UI.UILibrarianCharacterListPanel;

                // 2. Phase-specific in-place UI refresh (NEVER call UIController.CallUIPhase or OnOpen on background panels)
                switch (phase)
                {
                    case global::UI.UIPhase.BattleSetting:
                    {
                        var battleSetting = ctrl.GetUIPanel(global::UI.UIPanelType.BattleSetting) as global::UI.UIBattleSettingPanel;
                        if (battleSetting != null && battleSetting.IsActivated)
                        {
                            SyncStageFloorUnitsForBattleSetting(library);
                            if (charListPanel != null && charListPanel.IsActivated)
                            {
                                charListPanel.OnSetSephirah(currentSep);
                                HighlightCharacterSlotWithoutPhaseChange(charListPanel, prevSelectedSlot);
                            }
                            BattleSettingSelectFloorMethod?.Invoke(battleSetting, null);
                            BattleSettingSetTogglesMethod?.Invoke(battleSetting, null);
                            BattleSettingSetAvailableTextMethod?.Invoke(battleSetting, null);
                        }
                        break;
                    }

                    case global::UI.UIPhase.Sephirah:
                    {
                        var mainPanel = ctrl.GetUIPanel(global::UI.UIPanelType.Main) as global::UI.UIMainPanel;
                        if (mainPanel != null && mainPanel.IsActivated)
                        {
                            mainPanel.InitSephirahList();
                            mainPanel.OnUpdatePhase();
                        }

                        var floorPanel = ctrl.GetUIPanel(global::UI.UIPanelType.FloorInfo) as global::UI.UIFloorPanel;
                        if (floorPanel != null && floorPanel.IsActivated)
                        {
                            floorPanel.OnSetSephirah(currentSep);
                        }

                        if (charListPanel != null && charListPanel.IsActivated)
                        {
                            charListPanel.OnSetSephirah(currentSep);
                        }
                        break;
                    }

                    case global::UI.UIPhase.Librarian:
                    {
                        RefreshCharacterListInPlace(charListPanel, currentSep, prevSelectedSlot);

                        var libInfo = ctrl.GetUIPanel(global::UI.UIPanelType.LibrarianInfo) as global::UI.UILibrarianInfoPanel;
                        if (libInfo != null && libInfo.IsActivated)
                        {
                            // Preserve Battle Symbol selector (UIGiftInventory) open state if the player is browsing gifts
                            bool wasGiftInvenOpen = false;
                            GiftPosition openPart = default;
                            int openPage = 0;
                            global::UI.UIGiftInventory giftInven = null;

                            var appPanel = LibInfoAppearancePanelRef != null ? LibInfoAppearancePanelRef(libInfo) : null;
                            if (appPanel != null && AppearanceGiftInvenRef != null)
                            {
                                giftInven = AppearanceGiftInvenRef(appPanel);
                                if (giftInven != null && giftInven.gameObject.activeInHierarchy)
                                {
                                    var cg = GiftInvenCgRef != null ? GiftInvenCgRef(giftInven) : null;
                                    if (cg == null || (cg.alpha > 0.5f && cg.interactable))
                                    {
                                        wasGiftInvenOpen = true;
                                        if (GiftInvenPartRef != null) openPart = GiftInvenPartRef(giftInven);
                                        if (GiftInvenPageRef != null) openPage = GiftInvenPageRef(giftInven);
                                    }
                                }
                            }

                            libInfo.OnUpdatePhase();

                            if (wasGiftInvenOpen && giftInven != null && selectedUnit != null)
                            {
                                if (GiftInvenUnitRef != null) GiftInvenUnitRef(giftInven) = selectedUnit;
                                giftInven.SetGiftData(openPart);
                                if (GiftInvenPageRef != null && openPage > 0)
                                {
                                    GiftInvenPageRef(giftInven) = openPage;
                                    giftInven.UpdateList();
                                }
                            }
                        }
                        break;
                    }

                    case global::UI.UIPhase.Librarian_CardList:
                    {
                        if (reloadPortraits)
                        {
                            RefreshCharacterListInPlace(charListPanel, currentSep, prevSelectedSlot);
                        }

                        var cardPanel = ctrl.GetUIPanel(global::UI.UIPanelType.Page) as global::UI.UICardPanel;
                        if (cardPanel != null && cardPanel.IsActivated && selectedUnit != null)
                        {
                            var deckPanel = CardPanelDeckRef != null ? CardPanelDeckRef(cardPanel) : null;
                            deckPanel?.SetData();

                            var invenScroll = CardPanelInvenScrollRef != null ? CardPanelInvenScrollRef(cardPanel) : null;
                            if (invenScroll != null && InventoryModel.Instance != null)
                            {
                                var currentScrollUnit = InvenScrollUnitDataRef != null ? InvenScrollUnitDataRef(invenScroll) : null;
                                bool otherUnitOnlyChanged = singlePortraitUnit != null && !ReferenceEquals(singlePortraitUnit, selectedUnit);
                                bool sameUnitIncrementalUpdate = ReferenceEquals(currentScrollUnit, selectedUnit) &&
                                                                 (!reloadPortraits || otherUnitOnlyChanged);

                                if (sameUnitIncrementalUpdate)
                                {
                                    // For Combat Page add/remove/empty-deck deltas, NEVER call SetData() —
                                    // SetData() resets curRow & scrollBar to top. RefreshCardSlotsByInven()
                                    // updates all visible card counts in-place without touching scroll or filters!
                                    invenScroll.RefreshCardSlotsByInven();
                                }
                                else
                                {
                                    int savedRow = InvenScrollCurRowRef != null ? InvenScrollCurRowRef(invenScroll) : 0;
                                    var sb = InvenScrollBarRef != null ? InvenScrollBarRef(invenScroll) : null;
                                    Vector2 savedWinPos = (sb != null && sb.scrollWindow != null) ? sb.scrollWindow.anchoredPosition : Vector2.zero;
                                    float savedSbVal = (sb != null && sb.scrollbar != null) ? sb.scrollbar.value : 0f;
                                    float savedRectNorm = (sb != null && sb.scrollRect != null) ? sb.scrollRect.verticalNormalizedPosition : 1f;
                                    float savedInternalVal = (sb != null && CustomScrollBarValueRef != null) ? CustomScrollBarValueRef(sb) : 0f;
                                    bool hadScrollPos = savedRow > 0 || savedWinPos.y != 0f || savedSbVal > 0f;

                                    invenScroll.SetData(InventoryModel.Instance.GetCardList(), selectedUnit);

                                    if (hadScrollPos)
                                    {
                                        int maxRow = InvenScrollGetMaxRowMethod != null
                                            ? (int)InvenScrollGetMaxRowMethod.Invoke(invenScroll, null)
                                            : savedRow;
                                        int clampedRow = Math.Min(Math.Max(0, savedRow), Math.Max(0, maxRow));
                                        if (InvenScrollCurRowRef != null)
                                        {
                                            InvenScrollCurRowRef(invenScroll) = clampedRow;
                                        }

                                        if (sb != null)
                                        {
                                            if (CustomScrollBarValueRef != null) CustomScrollBarValueRef(sb) = savedInternalVal;
                                            sb.SetWindowPosition(savedWinPos.x, savedWinPos.y);
                                            if (sb.scrollRect != null)
                                            {
                                                sb.scrollRect.verticalNormalizedPosition = savedRectNorm;
                                            }
                                            if (sb.scrollbar != null)
                                            {
                                                float targetVal = maxRow > 0 ? Mathf.Clamp01((float)clampedRow / maxRow) : savedSbVal;
                                                sb.scrollbar.SetValueWithoutNotify(targetVal);
                                            }
                                        }

                                        if (InvenScrollCurRowRef != null)
                                        {
                                            InvenScrollCurRowRef(invenScroll) = clampedRow;
                                        }
                                        InvenScrollUpdatePageButtonsMethod?.Invoke(invenScroll, null);
                                        if (InvenScrollGetCurrentPageListMethod != null)
                                        {
                                            var pageCards = InvenScrollGetCurrentPageListMethod.Invoke(invenScroll, null) as List<DiceCardItemModel>;
                                            if (pageCards != null)
                                            {
                                                invenScroll.SetCardsData(pageCards);
                                            }
                                        }
                                        invenScroll.RefreshCardSlotsByInven();
                                    }
                                }
                            }

                            var libInfoInCard = CardPanelLibInfoRef != null ? CardPanelLibInfoRef(cardPanel) : null;
                            libInfoInCard?.SetData(selectedUnit);
                        }
                        break;
                    }

                    case global::UI.UIPhase.Main_ItemList:
                    {
                        if (reloadPortraits)
                        {
                            RefreshCharacterListInPlace(charListPanel, currentSep, prevSelectedSlot);
                        }

                        var equipPanel = ctrl.GetUIPanel(global::UI.UIPanelType.ItemList) as global::UI.UIEquipPageInventoryPanel;
                        if (equipPanel != null && equipPanel.IsActivated && selectedUnit != null)
                        {
                            if (reloadPortraits)
                            {
                                var scrollList = EquipPanelScrollRef != null ? EquipPanelScrollRef(equipPanel) : null;
                                if (scrollList != null && BookInventoryModel.Instance != null)
                                {
                                    var scrollRect = EquipScrollRectRef != null ? EquipScrollRectRef(scrollList) : null;
                                    var scrollbar = EquipScrollbarRef != null ? EquipScrollbarRef(scrollList) : null;
                                    var slotRoot = EquipScrollRootRef != null ? EquipScrollRootRef(scrollList) : null;
                                    var currentEquipUnit = EquipScrollUnitRef != null ? EquipScrollUnitRef(scrollList) : null;

                                    if (ReferenceEquals(currentEquipUnit, selectedUnit))
                                    {
                                        // Same librarian: refresh visible Key Page slots in-place without calling SetData()
                                        // (which rebuilds layout and snaps the scrollbar back to top).
                                        scrollList.UpdateSlotList();
                                    }
                                    else
                                    {
                                        float savedNormPos = scrollRect != null ? scrollRect.verticalNormalizedPosition : 1f;
                                        float savedBarVal = scrollbar != null ? scrollbar.value : 0f;
                                        Vector2 savedRootPos = slotRoot != null ? slotRoot.anchoredPosition : Vector2.zero;
                                        int savedSlotCount = EquipScrollSlotCountRef != null ? EquipScrollSlotCountRef(scrollList) : 0;

                                        scrollList.SetData(BookInventoryModel.Instance.GetBookList_equip(), selectedUnit, false);

                                        if (EquipScrollSlotCountRef != null) EquipScrollSlotCountRef(scrollList) = savedSlotCount;
                                        if (slotRoot != null) slotRoot.anchoredPosition = savedRootPos;
                                        if (scrollRect != null) scrollRect.verticalNormalizedPosition = savedNormPos;
                                        if (scrollbar != null) scrollbar.SetValueWithoutNotify(savedBarVal);
                                        scrollList.UpdateSlotList();
                                    }
                                }
                                equipPanel.UpdateLeftPanel();
                                equipPanel.UpdateRightPanel();
                            }
                        }
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] RefreshActiveRosterUi warning: {ex.Message}");
            }
        }

        private static void RefreshCharacterListInPlace(global::UI.UILibrarianCharacterListPanel charListPanel, SephirahType currentSep, int selectedSlotIndex)
        {
            if (charListPanel == null || !charListPanel.IsActivated) return;

            if (CharListSetDefaultMethod != null)
            {
                CharListSetDefaultMethod.Invoke(charListPanel, new object[] { currentSep });
            }
            else
            {
                charListPanel.OnSetSephirah(currentSep);
            }

            HighlightCharacterSlotWithoutPhaseChange(charListPanel, selectedSlotIndex);
        }

        private static void HighlightCharacterSlotWithoutPhaseChange(global::UI.UICharacterListPanel charListPanel, int slotIndex)
        {
            if (charListPanel == null || slotIndex < 0 || CharListPanelListRef == null) return;
            var charList = CharListPanelListRef(charListPanel);
            if (charList == null || charList.slotList == null || slotIndex >= charList.slotList.Count) return;

            var targetSlot = charList.slotList[slotIndex];
            if (targetSlot != null)
            {
                // IMPORTANT: NEVER call charList.OnSelect(targetSlot) — UICharacterList.OnSelect invokes
                // this.panel.OnSelect(slot) -> UIController.CallUIPhase(), which re-opens the active screen
                // and resets EVERY scrollbar (Combat Pages, Key Pages, Librarian Info) back to the top!
                if (CharListCurrentSelectedRef != null)
                {
                    var prev = CharListCurrentSelectedRef(charList);
                    if (prev != null && !ReferenceEquals(prev, targetSlot))
                    {
                        prev.SetSelected(false);
                    }
                    CharListCurrentSelectedRef(charList) = targetSlot;
                }
                targetSlot.SetSelected(true);
            }
        }

        private static void SyncStageFloorUnitsForBattleSetting(LibraryModel library)
        {
            if (library == null || StageFloorInitUnitListMethod == null) return;

            var stageController = StageController.Instance;
            var stageModel = stageController != null ? stageController.GetStageModel() : null;
            if (stageModel == null) return;

            int desired = CoopSessionState.GetDesiredUnitCount();
            var openedFloors = library.GetOpenedFloorList();
            if (openedFloors == null) return;

            foreach (var floor in openedFloors)
            {
                var stageFloor = stageModel.GetFloor(floor.Sephirah);
                if (stageFloor == null) continue;

                var existingUnits = StageFloorUnitListRef(stageFloor);
                existingUnits?.Clear();
                StageFloorInitUnitListMethod.Invoke(stageFloor, new object[] { stageModel, floor });

                var rebuiltUnits = stageFloor.GetUnitBattleDataList();
                if (rebuiltUnits != null)
                {
                    for (int i = 0; i < rebuiltUnits.Count; i++)
                    {
                        UnitIsAddedBattleRef(rebuiltUnits[i]) = i < desired;
                    }
                }
            }
        }

        public static List<LibraryFloorModel> GetOpenedFloorsSafe()
        {
            var library = LibraryModel.Instance;
            if (library == null) return new List<LibraryFloorModel>();
            return library.GetOpenedFloorList() ?? new List<LibraryFloorModel>();
        }
    }
}
