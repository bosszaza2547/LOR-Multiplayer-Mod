using System;
using System.Collections.Generic;

namespace RuinaSimpleCoop.Network.Packets
{
    public static class BattleSeedPhase
    {
        public const int StartBattle = 0;
        public const int RoundStart = 1;
        public const int CombatStart = 2;
    }

    public static class BattleCardActionType
    {
        public const int Equip = 0;
        public const int Unequip = 1;
        public const int SwitchTarget = 2;
        public const int UnequipAll = 3;
    }

    [Serializable]
    public class BattleRngSeedSyncPacket
    {
        public int BattleSessionId;
        public int SeedPhase; // BattleSeedPhase
        public int RoundTurn;
        public int Seed;
    }

    [Serializable]
    public class BattleSpeedSyncPacket
    {
        public int TimeLevel; // 1 = 1x, 2 = 2x
    }

    [Serializable]
    public class BattleCardActionPacket
    {
        public int ActionType; // BattleCardActionType
        public int UnitIndex;
        public int SlotOrder;
        public int HandIndex;
        public int CardId;
        public string CardPackageId;
        public int TargetFaction; // (int)Faction
        public int TargetUnitIndex;
        public int TargetSlotOrder;
        public bool IsInstanceCard; // True for On Play (CardRange.Instance) cards
        public string SenderPlayerId;
    }

    [Serializable]
    public class BattleSlotAssignmentDto
    {
        public int UnitIndex;
        public int SlotOrder;
        public int HandIndex;
        public int CardId;
        public string CardPackageId;
        public int TargetFaction;
        public int TargetUnitIndex;
        public int TargetSlotOrder;
    }

    [Serializable]
    public class BattleTurnStartSyncPacket
    {
        public int BattleSessionId;
        public int RoundTurn;
        public int CombatSeed;
        public bool Auto;
        public List<BattleSlotAssignmentDto> Assignments = new List<BattleSlotAssignmentDto>();
    }

    [Serializable]
    public class BattleReadyTogglePacket
    {
        public string PlayerId;
        public bool IsReady;
    }

    [Serializable]
    public class BattleSceneReadyPacket
    {
        public string PlayerId;
        public int BattleSessionId;
    }

    [Serializable]
    public class BattleStateNoticePacket
    {
        public bool InBattle;
        public bool WaitingForBattleEnd;
        public string Notice;
    }

    [Serializable]
    public class StageFloorSyncPacket
    {
        public int Sephirah;
    }

    [Serializable]
    public class BattleRollDiceSyncPacket
    {
        public int BattleSessionId;
        public int Action; // 0 = StopSpeedDiceRoll, 1 = SkipRoundStartUI
        public int RoundTurn;
        public int StagePhase; // (int)StageController.StagePhase when Host triggered it
    }

    [Serializable]
    public class UnitKeywordBufDto
    {
        public int BufType; // (int)KeywordBuf
        public int Stack;
    }

    [Serializable]
    public class UnitRoundStateDto
    {
        public int Faction;
        public int UnitIndex;
        public bool HasStats;
        public int Hp;
        public int BreakGauge;
        public int PlayPoint;
        public int EmotionLevel;
        public bool IsDead;
        public List<int> SpeedValues = new List<int>();
        public List<bool> SpeedBreaked = new List<bool>();
        public List<UnitKeywordBufDto> KeywordBufs = new List<UnitKeywordBufDto>();
        public List<int> HandCardIds = new List<int>();
        public List<string> HandCardPackageIds = new List<string>();
    }

    [Serializable]
    public class EnemyCardSlotDto
    {
        public int EnemyUnitIndex;
        public int SlotOrder;
        public int CardId;
        public string CardPackageId;
        public int TargetFaction;
        public int TargetUnitIndex;
        public int TargetSlotOrder;
    }

    [Serializable]
    public class BattleRoundStateSyncPacket
    {
        public int BattleSessionId;
        public int RoundTurn;
        public bool IsMidRoundHandRefresh;
        public bool IsPreRollStatSync;
        public List<UnitRoundStateDto> Units = new List<UnitRoundStateDto>();
        public List<EnemyCardSlotDto> EnemyCards = new List<EnemyCardSlotDto>();
    }

    [Serializable]
    public class AppearanceSyncPacket
    {
        public string PlayerId;
        public int SlotIndex;
        public RuinaSimpleCoop.Config.PlayerAppearanceDto Appearance;
    }

    [Serializable]
    public class AppearanceBatchSyncPacket
    {
        public List<AppearanceSyncPacket> Items = new List<AppearanceSyncPacket>();
    }
}
