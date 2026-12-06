using System;
using System.Collections.Generic;

namespace RuinaSimpleCoop.Network.Packets
{
    public enum EmotionOfferKind
    {
        Abnormality = 0,
        Ego = 1
    }

    [Serializable]
    public class EmotionOptionDto
    {
        public int CardId;          // EmotionCardXmlInfo.id (Abno) or EmotionEgoXmlInfo.CardId.id (E.G.O)
        public int Sephirah;        // SephirahType cast to int
        public string InternalName; // EmotionCardXmlInfo.Name (Abno) or empty (E.G.O)
        public string Title;        // Localized display title
        public string Description;  // Localized ability description
        public int EmotionLevel;    // Grade / level
        public int MentalState;     // Positive (0) / Negative (1)
        public int TargetType;      // EmotionTargetType cast to int
    }

    [Serializable]
    public class PlayerEmotionOfferDto
    {
        public string PlayerId;
        public string PlayerName;
        public bool IsTakenOverByHost;
        public int FloorAffinity; // Resolved SephirahType cast to int
        public List<int> AliveUnitIndices = new List<int>();
        public List<string> AliveUnitNames = new List<string>();
        public List<EmotionOptionDto> Options = new List<EmotionOptionDto>();
    }

    [Serializable]
    public class EmotionOfferBatchPacket
    {
        public int SessionId;
        public int RoundTurn;
        public int TeamEmotionLevel;
        public EmotionOfferKind Kind;
        public List<PlayerEmotionOfferDto> Offers = new List<PlayerEmotionOfferDto>();
    }

    [Serializable]
    public class EmotionChoiceSubmitPacket
    {
        public int SessionId;
        public string PlayerId;
        public int OptionIndex;
        public int TargetUnitIndex; // BattleUnitModel.index (-1 if TargetType == All or default)
    }

    [Serializable]
    public class EmotionStatusUpdatePacket
    {
        public int SessionId;
        public List<string> CompletedPlayerIds = new List<string>();
        public string StatusText;
    }

    [Serializable]
    public class AppliedEmotionChoiceDto
    {
        public string PlayerId;
        public string PlayerName;
        public EmotionOfferKind Kind;
        public int Sephirah;
        public int CardId;
        public int TargetUnitIndex;
        public List<int> AllOwnedAliveUnitIndices = new List<int>();
    }

    [Serializable]
    public class EmotionApplyBatchPacket
    {
        public int SessionId;
        public int RoundTurn;
        public bool SessionFinished; // True when RoundEndPhase_ChoiceEmotionCard can resume
        public List<AppliedEmotionChoiceDto> Choices = new List<AppliedEmotionChoiceDto>();
    }
}
