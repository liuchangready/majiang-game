#nullable enable
using System;
using UnityEngine;

namespace Mahjong.Unity.UI.Prototype
{
    public sealed partial class V3TableGraphic
    {
        // Local plate artwork has a half-width of 109. Project its outer rim and
        // the adjacent river against the same two lines in table coordinates.
        private const float CompassY = 267, CompassHalfHeight = 62, CompassHalfWidth = 119;

        private static float RimOffset(int seat, float y) =>
            (seat == 1 ? -CompassHalfWidth : CompassHalfWidth) + FeltSlope(seat) * y;

        public static Vector2 CompassPoint(float x, float y, bool usePerspective = false)
        {
            float screenX = usePerspective
                ? FeltX(540 + x * CompassHalfWidth / 109f, CompassY, CompassY + y)
                : 540 + Mathf.Abs(x) / 109f * RimOffset(x < 0 ? 1 : 3, y);
            return new Vector2(screenX, CompassY + y);
        }

        public Vector2 DialPoint(float x, float y) => CompassPoint(x, y, Perspective);
        public Vector2 WindPoint(int s) => DialPoint(s < 2 ? -92 : 92, s == 0 || s == 3 ? 49 : -49);

        // A clipped rectangle with a single uninterrupted vertical gradient.
        private void Plate(float x, float y, float w, float h, float cut, Color top, Color bottom)
        {
            float l = x - w / 2, r = x + w / 2, t = y - h / 2, b = y + h / 2;
            var leftTop = DialPoint(l, t + cut);
            var rightTop = DialPoint(r, t + cut);
            var leftBase = DialPoint(l, b - cut);
            var rightBase = DialPoint(r, b - cut);
            var a = Color.Lerp(top, bottom, cut / h);
            var z = Color.Lerp(bottom, top, cut / h);
            Quad(DialPoint(l + cut, t), DialPoint(r - cut, t), rightTop, leftTop, top, a);
            Quad(leftTop, rightTop, rightBase, leftBase, a, z);
            Quad(leftBase, rightBase, DialPoint(r - cut, b), DialPoint(l + cut, b), z, bottom);
        }

        private void Dot(float x, float y, float radius, Color color)
        {
            float d = radius * 2;
            Plate(x, y, d, d, radius * .58f, color, color);
        }

        private void StickSlot(int s)
        {
            bool side = (s & 1) != 0;
            var center = Rotate(s, 0, side ? 98 : 55);
            void Strip(float w, float h, float cut, Color high, Color low) =>
                Plate(center.x, center.y, side ? h : w, side ? w : h, cut, high, low);
            Strip(side ? 72 : 138, 11, 4, C(0x0a101c), C(0x657182));
            Strip(side ? 70 : 136, 9, 3.5f, C(0x080c17), C(0x202332));
            if (!Model.Public[s].Riichi) return;
            if (RiichiMovingSeat == s)
            {
                float t = Mathf.Clamp01((RiichiStickNow - RiichiStickStart) / 160f);
                t = t * t * (3f - 2f * t);
                center += Rotate(s, 0, -20f * (1f - t));
            }
            Strip(side ? 62 : 85, 6.5f, 1.2f, C(0xffffff), C(0xdddccc));
            Dot(center.x, center.y, 2.5f, C(0xdc293a));
        }

        private void TurnIndicator(int s)
        {
            bool side = (s & 1) != 0;
            float span = side ? 26f : 42f;
            float offset = side ? 83f : 46.5f;
            Vector2 p0 = Rotate(s, -span, offset);
            Vector2 p1 = Rotate(s, span, offset);
            var a = DialPoint(p0.x, p0.y);
            var b = DialPoint(p1.x, p1.y);
            Line(a, b, C(0x6cecf4, .35f), 5.5f);
            Line(a, b, C(0x6cecf4, .95f), 2.4f);
        }

        // Conventional seven-segment masks, starting at the top and moving clockwise.
        private static readonly int[] Digits = { 0x3f, 0x06, 0x5b, 0x4f, 0x66, 0x6d, 0x7d, 0x07, 0x7f, 0x6f };

        private void CompassScore(int s)
        {
            if (!Model.Public[s].HasScore) return;
            long score = Model.Score(s);
            long value = Math.Abs(score);
            int count = 1;
            for (long n = value; n >= 10; n /= 10) count++;
            if (score < 0) count++;
            bool side = (s & 1) != 0;
            float scale = side ? Mathf.Min(1f, 62f / (count * 12f)) : 1.06f;
            var origin = Rotate(s, 0, side ? 71 : 39);
            var ink = score < 0 ? C(0xff8175) : C(0xffdb63);
            Vector2 Point(float u, float v)
            {
                var p = origin + Rotate(s, u * scale, v * scale);
                return DialPoint(p.x, p.y);
            }
            for (int i = 0; i < count; i++, value /= 10)
            {
                float x = ((count - 1) * .5f - i) * 12;
                int mask = score < 0 && i == count - 1 ? 0x40 : Digits[(int)(value % 10)];
                void Segment(int bit, float x0, float y0, float x1, float y1)
                {
                    if ((mask & (1 << bit)) == 0) return;
                    Line(Point(x + x0, y0), Point(x + x1, y1), ink, 1.68f * scale);
                }
                Segment(0, -3.2f, -7, 3.2f, -7);
                Segment(1, 4, -6.2f, 4, -.85f);
                Segment(2, 4, .85f, 4, 6.2f);
                Segment(3, -3.2f, 7, 3.2f, 7);
                Segment(4, -4, .85f, -4, 6.2f);
                Segment(5, -4, -6.2f, -4, -.85f);
                Segment(6, -3.2f, 0, 3.2f, 0);
            }
        }

        private void Center()
        {
            Plate(0, 2, 219, 124, 9, C(0x090e1a), C(0x080d17));
            Plate(0, 0, 218, 2 * CompassHalfHeight, 8, C(0x8594a4), C(0x384354));
            Plate(0, 0, 215, 121, 7, C(0x3d475a), C(0x23293b));
            Plate(0, 0, 180, 102, 19, C(0x141b2b), C(0x626f80));
            Plate(0, 0, 176, 99, 18, C(0xad9a72), C(0x75684f));
            Plate(0, 0, 174, 97, 18, C(0x131623), C(0x232534));
            for (int s = 0; s < 4; s++)
            {
                bool east = Model.HasBoardData && (Model.Public[s].IsDealer || Model.Wind(s) == 0);
                bool activeTurn = Model.HasBoardData && (Model.Public[s].IsCurrentTurn || Model.CurrentTurnSeat == s);
                float x = s < 2 ? -92 : 92, y = s == 0 || s == 3 ? 49 : -49;
                Line(DialPoint(x * .54f, y * .54f), DialPoint(x * .88f, y * .88f), C(0x686453), .7f);
                StickSlot(s);
                if (activeTurn) TurnIndicator(s);
                Plate(x, y, 31, 25, 5, activeTurn ? C(0x6cecf4) : C(0x141829), activeTurn ? Gold : C(0x090d18));
                Plate(x, y, 28, 22, 4, east ? C(0xffac80) : C(0x8493ac), east ? C(0xa84437) : C(0x485066));
                Plate(x, y, 26, 20, 3, east ? C(0xe55143) : C(0x364157), east ? C(0xa91c29) : C(0x171d31));
                CompassScore(s);
            }
            Plate(0, 0, 109, 60, 8, C(0x728899), C(0x445966));
            Plate(0, 0, 106, 57, 7, C(0x090f1b), C(0x142738));
            Plate(0, 0, 102, 54, 6, C(0x152937), C(0x0c1929));
            Line(DialPoint(-41, 9), DialPoint(41, 9), C(0x466070), .6f);
            // One red pip for the riichi pool and eight dark pips for honba.
            Plate(-36, 18, 21, 6, 1, C(0xfffef2), C(0xd9dbd4));
            Dot(-36, 18, 2.1f, C(0xd32e3e));
            Plate(10, 18, 21, 6, 1, C(0xfffef2), C(0xd9dbd4));
            for (int i = 0; i < 4; i++)
            {
                Dot(4 + 4 * i, 16.8f, .86f, C(0x19273a));
                Dot(4 + 4 * i, 19.2f, .86f, C(0x19273a));
            }
        }
    }
}
