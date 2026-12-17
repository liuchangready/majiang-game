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
        public readonly int Called;
        public readonly bool Added;
        public readonly int AddedValue;
        public int Width => Values.Length * 34 + (Called < 0 ? 0 : 10);

        public V3Group(int[] values, int called, bool added = false, int addedValue = -1)
        {
            Values = values ?? Array.Empty<int>();
            Called = called;
            Added = added;
            AddedValue = addedValue;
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
        public readonly List<V3Group> Groups = new List<V3Group>();
    }

    /// <summary>
    /// Pure render state consumed by <see cref="V3TableGraphic"/> and the central compass HUD.
    /// Seat indices 0..3 follow screen relative order: 0=Bottom (own), 1=Left (kamicha), 2=Top (toimen), 3=Right (shimocha).
    /// </summary>
    public sealed class V3TableRenderState
    {
        public const string Winds = "东南西北";

        public readonly V3PublicSeat[] Public =
        {
            new V3PublicSeat(), new V3PublicSeat(), new V3PublicSeat(), new V3PublicSeat()
        };

        public readonly List<int> Hand = new List<int>();
        public readonly List<bool> HandDisabled = new List<bool>();
        public readonly List<bool> HandMarked = new List<bool>();
        public int Drawn = -1;
        public bool DrawnDisabled;
        public bool DrawnMarked;
        public int Selected = -1;

        public int DrawnSlotIndex => Drawn >= 0 ? Hand.Count : -1;

        public bool HasBoardData;
        public string RoundName = "-";
        public int Remaining;
        public int RiichiSticks;
        public int Honba;
        public int DealerSeat = -1;
        public int CurrentTurnSeat = -1;
        public readonly List<int> DoraIndicators = new List<int>(5);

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
