using System;
using System.Collections.Generic;

namespace RuinaSimpleCoop.Network.Packets
{
    [Serializable]
    public class UnitProjectionDto
    {
        public int Sephirah;
        public int SlotIndex;
        public bool HasCustomBook;
        public int CustomBookId;
        public string CustomBookPackageId;
        public string WorkshopSkin;
    }

    [Serializable]
    public class FloorLevelDto
    {
        public int Sephirah;
        public int Level;
        public int Progress;
    }

    [Serializable]
    public class HostStateSnapshotPacket
    {
        public long Version;
        public string Notice;
        public int SaveVersion = 18;
        public List<int> PackageTableKeys = new List<int>();
        public List<string> PackageTableValues = new List<string>();
        public string BookInventoryGzipB64;
        public string CardInventoryGzipB64;
        public string LibraryGzipB64;
        public List<UnitProjectionDto> UnitProjections = new List<UnitProjectionDto>();
        public List<FloorLevelDto> FloorLevels = new List<FloorLevelDto>();
    }

    [Serializable]
    public class EquipBookRequestPacket
    {
        public int Sephirah;
        public int SlotIndex;
        public int BookInstanceId; // -1 means unequip to default book
    }

    [Serializable]
    public class AddCardRequestPacket
    {
        public int Sephirah;
        public int SlotIndex;
        public int CardId;
        public string CardPackageId;
        public int DeckIndex;
    }

    [Serializable]
    public class RemoveCardRequestPacket
    {
        public int Sephirah;
        public int SlotIndex;
        public int CardId;
        public string CardPackageId;
        public int DeckIndex;
    }

    [Serializable]
    public class EmptyDeckRequestPacket
    {
        public int Sephirah;
        public int SlotIndex;
        public bool AllDecks;
    }

    [Serializable]
    public class PassiveSyncRequestPacket
    {
        public int Sephirah;
        public int SlotIndex;
        public List<int> EquippedPassiveBookInstanceIds = new List<int>();
        public List<int> ActivatedPassiveIds = new List<int>();
        public List<string> ActivatedPassivePackageIds = new List<string>();
    }

    [Serializable]
    public class LoadoutActionResultPacket
    {
        public bool Accepted;
        public string Reason;
    }

    [Serializable]
    public class StoryOpenSyncPacket
    {
        public int Mode; // 0 = storyId string, 1 = chapter/group/episode
        public string StoryId;
        public int Chapter;
        public int Group;
        public int Episode;
        public bool SkipEnable;
    }

    [Serializable]
    public class StoryEndSyncPacket
    {
        public bool Forcely;
    }

    [Serializable]
    public class StagePrepareSyncPacket
    {
        public int StageId;
        public string StagePackageId;
        public int Sephirah;
        public bool IsCreatureBattle;
        public bool IsBluePrimary;
        public bool IsEndContents;
        public bool IsStoryLocked;
        public List<int> DropBookIds = new List<int>();
    }

    [Serializable]
    public class StageStartBattleSyncPacket
    {
        public int BattleSessionId;
        public int StageId;
        public string StagePackageId;
        public int Sephirah;
        public int CurrentWaveIndex = -1;
        public bool IsCreatureBattle;
        public bool IsStoryLocked;
        public bool ClientIsSpectator;
        public List<int> EnabledSlotIndices = new List<int>();
    }

    [Serializable]
    public class StageToggleSyncPacket
    {
        public int Sephirah;
        public List<int> EnabledSlotIndices = new List<int>();
    }

    [Serializable]
    public class BattleSymbolSyncRequestPacket
    {
        public int Sephirah;
        public int SlotIndex;
        public List<int> EquippedGiftIds = new List<int>();
        public List<int> HiddenGiftIds = new List<int>();
    }

    public static class LoadoutDeltaAction
    {
        public const int EquipBook = 0;
        public const int AddCard = 1;
        public const int RemoveCard = 2;
        public const int EmptyDeck = 3;
        public const int PassiveSync = 4;
        public const int BattleSymbolSync = 5;
        public const int ProjectionSync = 6;
    }

    [Serializable]
    public class LoadoutDeltaPacket
    {
        public int Action;
        public int Sephirah;
        public int SlotIndex;
        public int BookInstanceId = -1;
        public int CardId;
        public string CardPackageId = "";
        public int DeckIndex;
        public bool AllDecks;
        public List<int> EquippedPassiveBookInstanceIds = new List<int>();
        public List<int> ActivatedPassiveIds = new List<int>();
        public List<string> ActivatedPassivePackageIds = new List<string>();
        public List<int> EquippedGiftIds = new List<int>();
        public List<int> HiddenGiftIds = new List<int>();
        public bool HasCustomBook;
        public int CustomBookId;
        public string CustomBookPackageId = "";
        public string WorkshopSkin = "";
        public string Notice = "";
    }
}
