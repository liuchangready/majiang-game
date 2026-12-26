#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mahjong.Unity.UI.Prototype
{
    [Serializable]
    public sealed class V3Appearance
    {
        public int face, edge, back;
        public int meldDepth = 230, riverDepth = 200;
        public Vector2[] offsets = new Vector2[12];
        public float[] scales = { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };

        public Color[]? facePalette;
        public Color[]? edgePalette;
        public Color[]? backPalette;

        public bool Valid()
        {
            if (face < 0 || face > 2 || edge < 0 || edge > 2 || back < 0 || back > 2 ||
                meldDepth < 100 || meldDepth > 230 || riverDepth < 100 || riverDepth > 220 ||
                offsets == null || offsets.Length != 12 || scales == null || scales.Length != 12) return false;
            for (int i = 0; i < 12; i++)
                if (!(scales[i] >= .6f && scales[i] <= 1.5f && offsets[i].sqrMagnitude < 1800000)) return false;
            return true;
        }
    }

    public sealed class V3Group
    {
        public readonly int[] Values;
        public readonly bool[] Marked;
        public readonly int Called;
        public readonly bool Added;
        public readonly int AddedValue;
        public readonly bool AddedMarked;
        public readonly uint?[] TileIds;
        public readonly uint? AddedTileId;
        public int Width => Values.Length * 34 + (Called < 0 ? 0 : 10);

        public V3Group(
            int[] values,
            int called,
            bool added = false,
            int addedValue = -1,
            bool[]? marked = null,
            bool addedMarked = false,
            uint?[]? tileIds = null,
            uint? addedTileId = null)
        {
            Values = values ?? Array.Empty<int>();
            Marked = marked != null && marked.Length == Values.Length
                ? marked
                : new bool[Values.Length];
            Called = called;
            Added = added;
            AddedValue = addedValue;
            AddedMarked = addedMarked;
            TileIds = tileIds != null && tileIds.Length == Values.Length ? tileIds : new uint?[Values.Length];
            AddedTileId = addedTileId;
        }
    }

    public sealed class V3PublicSeat
    {
        public int Count;
        public bool SplitDraw;
        public bool Riichi;
        public int Marker; // 1-based position among remaining discards, zero while absent or claimed.
        public int Wind = -1; // 0=East, 1=South, 2=West, 3=North, -1=unknown
        public long Score;
        public bool HasScore;
        public bool IsDealer;
        public bool IsCurrentTurn;
        public readonly List<int> River = new List<int>();
        public readonly List<uint?> RiverTileIds = new List<uint?>();
        public readonly List<bool> RiverMarked = new List<bool>();
        public readonly List<V3Group> Groups = new List<V3Group>();
        public readonly List<int> KnownHandSlotFaces = new List<int>(14);
        public readonly List<uint> KnownHandTileIds = new List<uint>(12);
        public readonly List<int> KnownHandFaces = new List<int>(12);
    }

    /// <summary>
    /// Pure render state consumed by <see cref="V3TableGraphic"/> and the central compass HUD.
    /// Seat indices 0..3 follow screen relative order: 0=Bottom (own), 1=Left (kamicha), 2=Top (toimen), 3=Right (shimocha).
    /// </summary>
    public sealed class V3WallSlot
    {
        public int Kind;
        public int Index;
        public int Page;
        public int Column;
        public int Row;
        public bool Occupied;
        public bool Selectable;
        public bool Marked;
        public uint? MarkedTileId;
        public bool Selected;
        public int Face = -1;
        // True only when this face is authorized independently of the mark.
        public bool FaceIndependentlyVisible;
        public uint? CandidateTileId;
        public string CandidateId = string.Empty;
    }

    public sealed class V3TableRenderState
    {
        public const string Winds = "东南西北";

        public readonly V3PublicSeat[] Public =
        {
            new V3PublicSeat(), new V3PublicSeat(), new V3PublicSeat(), new V3PublicSeat()
        };

        // Display order only. OPPONENT_HAND authorizes the holder and entity, never a concealed index.
        public void CollectOpponentMarks(int screenSeat, List<uint> destination)
        {
            destination.Clear();
            if (!HasBoardData || !IsPrivateAuthorized || screenSeat < 1 || screenSeat > 3) return;
            V3PublicSeat seat = Public[screenSeat];
            if (seat.Count <= 0) return;
            foreach (uint id in seat.KnownHandTileIds)
            {
                if (id < 136 && AuthorizedMarkedIds.Contains(id) && !destination.Contains(id))
                    destination.Add(id);
            }
            // Entity numbers group the four copies of each tile kind, including red fives.
            if (destination.Count > 1) destination.Sort();
            if (destination.Count > seat.Count) destination.RemoveRange(seat.Count, destination.Count - seat.Count);
        }

        public readonly List<int> Hand = new List<int>();
        // Physical identities are private and follow the displayed hand order.
        public readonly List<uint> HandTileIds = new List<uint>();
        public uint? DrawnTileId;
        // Owner-only mark identities, including marks with no visible position.
        public readonly Dictionary<uint,int> MarkRounds = new Dictionary<uint,int>();
        public readonly HashSet<uint> AuthorizedMarkedIds = new HashSet<uint>();
        public readonly List<bool> HandDisabled = new List<bool>();
        public readonly List<bool> HandMarked = new List<bool>();
        public readonly List<bool> HandPreselected = new List<bool>();
        public int Drawn = -1;
        public bool DrawnDisabled;
        public bool DrawnMarked;
        public bool DrawnPreselected;
        public int Selected = -1;
        public readonly List<uint> OwnDiscardHistory = new List<uint>();
        public bool ShowTenpai;
        public bool TenpaiPreview;
        public bool Furiten;

        public readonly List<int> SleeveTiles = new List<int>();
        public readonly List<uint> SleeveTileIds = new List<uint>();
        public readonly List<bool> SleeveTileMarked = new List<bool>();

        public int DrawnSlotIndex => Drawn >= 0 ? Hand.Count : -1;

        public bool HasBoardData;
        public bool IsPrivateAuthorized;
        public int ViewerSeat = -1;
        public string RoundName = "-";
        public int Remaining;
        public int RiichiSticks;
        public int Honba;
        public int DealerSeat = -1;
        public int CurrentTurnSeat = -1;
        public int LatestDiscardSeat = -1;
        public int LatestDiscardIndex = -1;
        public readonly List<int> DoraIndicators = new List<int>(5);
        public readonly List<uint> DoraIndicatorIds = new List<uint>(5);
        public readonly List<bool> DoraIndicatorsMarked = new List<bool>(5);
        public bool HasLocalWallPositions;
        public int WallStartSlot;
        public int WallSpan;
        public int RinshanPointer;
        public int ReplacementCount;
        public int WallNextDrawSeat = -1;
        public readonly List<V3WallSlot> WallSlots = new List<V3WallSlot>();
        public string WallOfferId = string.Empty;
        public string WallAuthorityKey = string.Empty;
        public string WallSelectionKey = string.Empty;
        public string WallSnapshotKey = string.Empty;
        public bool HasWallOffer;
        // Screen seats are bottom, left, top, right. Play advances in the opposite direction.
        private static readonly string[] WallSeatNames = { "本家", "上家", "对家", "下家" };
        public int WallProjectedDrawSeat = -1;
        public int WallRowSeat(int row)
        {
            int first = WallNextDrawSeat >= 0 ? WallNextDrawSeat : WallProjectedDrawSeat;
            return first >= 0 && first < 4 && row >= 0 && row < 4 ? (first + 4 - row) % 4 : -1;
        }

        public string WallRowLabel(int row)
        {
            int seat = WallRowSeat(row);
            if (seat < 0) return $"第{row + 1}位";
            int wind = Wind(seat);
            return wind >= 0 && wind < Winds.Length
                ? $"{WallSeatNames[seat]}（{Winds[wind]}）" : WallSeatNames[seat];
        }

        public string WallDrawHint => WallRowSeat(0) < 0 ? "摸牌顺序未知" :
            (WallNextDrawSeat >= 0 ? "当前待摸：" : "预计先摸：") + WallRowLabel(0);
        public bool WallCanModeAction;
        public string WallModeActionLabel = "暂不可换";

        public V3Appearance Skin = new V3Appearance();

        public int Wind(int screenSeat) => screenSeat >= 0 && screenSeat < 4 ? Public[screenSeat].Wind : -1;
        public long Score(int screenSeat) => screenSeat >= 0 && screenSeat < 4 ? Public[screenSeat].Score : 0L;
    }

    /// <summary>
    /// Project Riichi Mahjong dora derivation and red-five helpers over V3 canonical face indices (0..36).
    /// Face indices: 0..8=Man1..9, 9..17=Pin1..9, 18..26=Sou1..9, 27..30=Wind1..4,
    /// 31..33=Dragon1..3, 34=Man5r, 35=Pin5r, 36=Sou5r.
    /// </summary>
    public static class V3DoraRules
    {
        public const int MaxDoraIndicators = 5;

        public static bool IsRedFiveFace(int faceIndex)
        {
            return faceIndex == 34 || faceIndex == 35 || faceIndex == 36;
        }

        public static int ToBaseFaceIndex(int faceIndex)
        {
            return faceIndex switch
            {
                34 => 4,  // man5r -> man5
                35 => 13, // pin5r -> pin5
                36 => 22, // sou5r -> sou5
                _ => faceIndex >= 0 && faceIndex < 34 ? faceIndex : -1
            };
        }

        public static int DeriveDoraBaseFace(int indicatorFaceIndex)
        {
            int baseFace = ToBaseFaceIndex(indicatorFaceIndex);
            if (baseFace < 0) return -1;

            if (baseFace < 9) return (baseFace + 1) % 9;
            if (baseFace < 18) return 9 + ((baseFace - 9 + 1) % 9);
            if (baseFace < 27) return 18 + ((baseFace - 18 + 1) % 9);
            if (baseFace < 31) return 27 + ((baseFace - 27 + 1) % 4);
            return 31 + ((baseFace - 31 + 1) % 3);
        }

        public static bool IsDoraOrRedFive(int faceIndex, IReadOnlyList<int>? doraIndicators)
        {
            if (faceIndex < 0) return false;
            if (IsRedFiveFace(faceIndex)) return true;
            if (doraIndicators == null || doraIndicators.Count == 0) return false;

            int baseFace = ToBaseFaceIndex(faceIndex);
            if (baseFace < 0) return false;

            for (int i = 0; i < doraIndicators.Count; i++)
            {
                int target = DeriveDoraBaseFace(doraIndicators[i]);
                if (target >= 0 && target == baseFace) return true;
            }
            return false;
        }
    }
}
