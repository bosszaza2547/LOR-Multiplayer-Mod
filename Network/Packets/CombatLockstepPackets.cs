using System;
using System.Collections.Generic;

namespace RuinaSimpleCoop.Network.Packets
{
    [Serializable]
    public class ActionQueueEntryDto
    {
        public int Faction;
        public int UnitIndex;
        public int SlotOrder;
        public int CardId;
        public string CardPackageId;
        public int TargetFaction;
        public int TargetUnitIndex;
        public int TargetSlotOrder;
        public bool IsClash;
    }

    [Serializable]
    public class BattleActionQueueSyncPacket
    {
        public int BattleSessionId;
        public int RoundTurn;
        public List<ActionQueueEntryDto> Entries = new List<ActionQueueEntryDto>();
    }

    [Serializable]
    public class BattleDiceRollStreamSyncPacket
    {
        public int BattleSessionId;
        public int RoundTurn;
        public int ActionSeq;
        public int DiceSeq;
        public int Faction;
        public int UnitIndex;
        public int SlotOrder;
        public int DiceIndex;
        public int Attempt;
        public int RolledValue;
        public int FinalValue;
    }

    [Serializable]
    public class UnitCombatStateDto
    {
        public int Faction;
        public int UnitIndex;
        public int Hp;
        public int BreakGauge;
        public int BreakLife;
        public int PlayPoint;
        public bool IsDead;
        public List<UnitKeywordBufDto> KeywordBufs = new List<UnitKeywordBufDto>();
    }

    [Serializable]
    public class BattlePostActionSyncPacket
    {
        public int BattleSessionId;
        public int RoundTurn;
        public int ActionSeq;
        public List<UnitCombatStateDto> Units = new List<UnitCombatStateDto>();
    }
}
