#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mahjong.Unity.UI.Prototype
{
    // Only the interactive prototype owns these fixtures. No game commands or domain state.
    public enum V3Scene { Reference, ThreeMelds, Normal, Draw, Discard, Chi, Pon, OpenKan, AddedKan, ClosedKan, Riichi, River, FullRiver, Choice2, Choice3 }
    public enum V3Call { Chi, Pon, OpenKan, AddedKan, ClosedKan }

    [Serializable]
    public sealed class V3Appearance
    {
        public int face, edge, back;
        public int meldDepth = 230, riverDepth = 200;
        public Vector2[] offsets = new Vector2[12];
        public float[] scales = {1,1,1,1,1,1,1,1,1,1,1,1};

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
        public int Width => Values.Length * 34 + (Called < 0 ? 0 : 10);
        public V3Group(int[] values, int called, bool added = false)
        {
            Values = values;
            Called = called;
            Added = added;
        }

        // Source is local to the caller, in order left, across, right.
        public static V3Group From(V3Call kind, int seat, int source)
        {
            switch (kind)
            {
                case V3Call.Chi: return new V3Group(new[] {4,3,5}, 0);
                case V3Call.ClosedKan: return new V3Group(seat == 0 ? new[] {-1,29,29,-1} : new[] {-1,-1,-1,-1}, -1);
                case V3Call.OpenKan: return new V3Group(new[] {30,30,30,30}, source == 2 ? 3 : source);
                default: return new V3Group(new[] {11,11,11}, source, kind == V3Call.AddedKan);
            }
        }
    }

    public sealed class V3PublicSeat
    {
        public int Count = 13;
        public bool SplitDraw, Riichi;
        public int Marker; // 1-based position among remaining discards, zero while pending.
        public readonly List<int> River = new List<int>();
        public readonly List<V3Group> Groups = new List<V3Group>();
    }

    public sealed class V3TablePreview
    {
        public static readonly string[] Seats = {"本家","上家","对家","下家"};
        public static readonly string[] Scenes = {"手牌参考","三家副露","常态","摸牌","出牌","吃后待打","碰牌","大明杠","加杠","暗杠","立直","牌河演示","四家牌河","袖里藏花 · 二选一","袖里藏花 · 三选一"};
        public static readonly string[] MarkModes = {"普通","立直留河","宣言被鸣","下张补位"};
        private static readonly int[][] Rivers = {
            new[] {27,8,28,12,32,13}, new[] {13,33,9,28,31,7},
            new[] {0,8,32,16,27,4}, new[] {7,33,16,32,5,9}
        };
        private static readonly int[] Initial = {7,8,12,12,14,19,19,20,36,23,24,25,25};
        private static readonly int[] Ready = {3,4,5,12,12,12,14,14,14,19,19,19,32};
        public readonly V3PublicSeat[] Public = {new V3PublicSeat(),new V3PublicSeat(),new V3PublicSeat(),new V3PublicSeat()};
        public readonly List<int> Hand = new List<int>();
        public readonly List<int> Choices = new List<int>();
        public const int DrawSlot = 13, FirstChoice = 14, MaxRiver = 24;
        public int FullRiverCount = 18;
        public int Drawn = -1, Selected = -1, Seat, Source = 1, MarkMode = 1, MarkAt = 3, RiverCount = 6;
        public V3Scene Scene;
        public bool Finished;
        public bool Choosing => Choices.Count != 0;
        public int Owner => Scene == V3Scene.Choice2 || Scene == V3Scene.Choice3 ? 0 : Seat;
        public V3Appearance Skin = new V3Appearance();

        // Local preview data only. Seat order on screen is bottom, left, top, right.
        public const string Winds = "东南西北";
        public int RoundIndex, OpeningDealer, Honba, CarriedSticks, Remaining = 45;
        public readonly int[] StartScores = {25000,25000,25000,25000};
        public int Dealer => (OpeningDealer+16-RoundIndex)%4;
        public int Wind(int seat) => (Dealer+4-seat)%4;
        public string RoundName => $"{Winds[RoundIndex/4]}{"一二三四"[RoundIndex%4]}局";
        public int Score(int seat) => StartScores[seat] - (Public[seat].Riichi ? 1000 : 0);
        public int RiichiSticks
        {
            get
            {
                int total=CarriedSticks;
                foreach(var p in Public) if(p.Riichi)total++;
                return total;
            }
        }

        public void CompassExample(bool sample)
        {
            OpeningDealer=0;
            RoundIndex=sample?5:0;
            Honba=sample?2:0;
            CarriedSticks=sample?1:0;
            Remaining=sample?38:45;
            int[] values={31400,19700,21600,26300};
            for(int s=0;s<4;s++)StartScores[s]=sample?values[s]:25000;
            Seat=sample?3:0;
            MarkMode=1;
            MarkAt=sample?4:3;
            RiverCount=sample?10:6;
            Reset(sample?V3Scene.River:V3Scene.Reference);
        }

        public V3TablePreview() { Reset(V3Scene.Reference); }
        public void Reset(V3Scene scene)
        {
            Scene = scene;
            if (scene == V3Scene.Choice2 || scene == V3Scene.Choice3) Seat = 0;
            Selected = Drawn = -1;
            Finished = false;
            Hand.Clear();
            Choices.Clear();
            for (int s = 0; s < 4; s++)
            {
                var p = Public[s] = new V3PublicSeat();
                bool target = s == Seat;
                int n = 5;
                if (scene == V3Scene.Reference || scene == V3Scene.ThreeMelds)
                {
                    if (s == 1) p.Groups.Add(V3Group.From(V3Call.Chi,s,0));
                    if (s == 2)
                    {
                        p.Groups.Add(scene == V3Scene.Reference ? V3Group.From(V3Call.Pon,s,1) : new V3Group(new[]{11,9,10},0));
                        p.SplitDraw = scene == V3Scene.Reference;
                    }
                    if (s == 3 && scene == V3Scene.ThreeMelds)
                    {
                        p.Groups.Add(new V3Group(new[]{31,31,31},2));
                        p.Groups.Add(new V3Group(new[]{14,14,14},0));
                    }
                }
                else if (scene == V3Scene.FullRiver)
                {
                    n = FullRiverCount;
                    int mark = new[] {6,3,7,12}[s];
                    p.Riichi = mark <= n;
                    p.Marker = p.Riichi ? mark : 0;
                }
                else if (target)
                {
                    if (scene >= V3Scene.Chi && scene <= V3Scene.ClosedKan)
                        p.Groups.Add(V3Group.From((V3Call)(scene - V3Scene.Chi),s,Source));
                    if (scene == V3Scene.Discard) n++;
                    if (scene == V3Scene.Riichi) { p.Riichi = true; p.Marker = ++n; }
                    if (scene == V3Scene.River)
                    {
                        p.Riichi = MarkMode != 0;
                        p.Marker = MarkMode == 1 || MarkMode == 3 ? MarkAt : 0;
                        n = MarkMode == 2 ? MarkAt - 1 : Math.Max(p.Marker,RiverCount);
                    }
                    p.SplitDraw = scene == V3Scene.Draw || scene == V3Scene.Riichi;
                }
                p.Count = 13 - p.Groups.Count*3 + (p.SplitDraw || (target && scene == V3Scene.Chi) ? 1 : 0);
                for (int i = 0; i < n; i++)
                {
                    int index = i + (target && scene == V3Scene.River && MarkMode == 3 && i >= MarkAt-1 ? 1 : 0);
                    p.River.Add(index < 6 ? Rivers[s][index] : (index*7+s*5)%34);
                }
            }
            var self = Public[0];
            var sample = self.Riichi ? Ready : Initial;
            for (int i = 0; i < self.Count-(self.SplitDraw?1:0); i++) Hand.Add(sample[i]);
            if (self.SplitDraw) Drawn = self.Riichi ? 30 : 13;
            if (scene == V3Scene.Choice2 || scene == V3Scene.Choice3)
            {
                Choices.Add(13);
                Choices.Add(25);
                if (scene == V3Scene.Choice3) Choices.Add(32);
                Selected = FirstChoice+1;
            }
        }

        public void SetRiverCount(int count)
        {
            count = Mathf.Clamp(count,0,MaxRiver);
            if (Scene == V3Scene.FullRiver)
            {
                FullRiverCount = count;
                Reset(Scene);
                return;
            }
            RiverCount = count;
            if (MarkMode == 2 && count >= MarkAt) MarkMode = 3;
            if (MarkMode == 2) MarkAt = count + 1;
            else if (count < MarkAt && MarkMode != 0)
            {
                if (count == 0) MarkMode = 0;
                else MarkAt = count;
            }
            Reset(V3Scene.River);
        }

        public bool CanPick(int slot)
        {
            if (Finished || slot < 0) return false;
            if (Choosing) return slot >= FirstChoice && slot < FirstChoice+Choices.Count;
            return slot == DrawSlot ? Drawn >= 0 : slot < Hand.Count && !Public[0].Riichi;
        }

        public void Pick(int slot)
        {
            if (CanPick(slot)) Selected = Selected == slot ? -1 : slot;
        }

        public void Take()
        {
            if (!CanPick(Selected)) return;
            if (Choosing)
            {
                Drawn = Choices[Selected-FirstChoice];
                Choices.Clear();
                Public[0].Count++;
                Public[0].SplitDraw = true;
            }
            Selected = -1;
        }

        private static int Order(int value) => value >= 34 ? (value-34)*9+4 : value;
        public void Discard()
        {
            if (Choosing || Public[0].River.Count >= MaxRiver || !CanPick(Selected)) return;
            var self = Public[0];
            self.River.Add(Selected == DrawSlot ? Drawn : Hand[Selected]);
            if (Selected != DrawSlot)
            {
                Hand.RemoveAt(Selected);
                if (Drawn >= 0) Hand.Add(Drawn);
                Hand.Sort((x,y)=>Order(x).CompareTo(Order(y)));
            }
            Drawn = Selected = -1;
            self.Count = Hand.Count;
            self.SplitDraw = false;
            Finished = true;
        }
    }
}
