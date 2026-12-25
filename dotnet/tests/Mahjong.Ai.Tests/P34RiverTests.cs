using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P34RiverTests
    {
        private static TileId T(int type, int copy = 0) => ModelTileMapping.ToTile(type, copy);

        private static SeatFrame SkipWindow(bool call, bool reachAndLateDora = false, bool openKan = false)
        {
            var hand = Enumerable.Range(0, 13).Select(t => T(t)).ToArray();
            var events = new List<VisibleEvent> { new VisibleEvent(VisibleEventKind.Start, 0, hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { T(20) }) };
            var discards = new List<AiVisibleDiscard>();
            void Turn(int seat, int type)
            {
                var tile = T(type);
                events.Add(new VisibleEvent(VisibleEventKind.Draw, seat, seat == 0 ? new[] { tile } : Array.Empty<TileId>()));
                if (reachAndLateDora && seat == 2)
                    events.Add(new VisibleEvent(VisibleEventKind.RiichiDeclared, seat, Array.Empty<TileId>()));
                events.Add(new VisibleEvent(VisibleEventKind.Discard, seat, new[] { tile }, tsumogiri: !(reachAndLateDora && seat == 2)));
                discards.Add(new AiVisibleDiscard(seat, tile));
                if (reachAndLateDora && seat == 2)
                {
                    events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted, seat, Array.Empty<TileId>()));
                    events.Add(new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { T(21, 1) }));
                }
            }
            Turn(0, 13); Turn(1, 21); Turn(2, 22); Turn(3, 23); Turn(0, 14); Turn(1, 24);
            var groups = new List<AiVisibleMeld>();
            if (call)
            {
                var tiles = openKan ? new[] { T(24), T(24, 1), T(24, 2), T(24, 3) } : new[] { T(24), T(24, 1), T(24, 2) };
                events.Add(new VisibleEvent(openKan ? VisibleEventKind.OpenKan : VisibleEventKind.Pon, 3, tiles, 1));
                groups.Add(new AiVisibleMeld(3, tiles));
                if (openKan)
                {
                    events.Add(new VisibleEvent(VisibleEventKind.RinshanDraw, 3, Array.Empty<TileId>()));
                    events.Add(new VisibleEvent(VisibleEventKind.Discard, 3, new[] { T(25) }, tsumogiri: false));
                    discards.Add(new AiVisibleDiscard(3, T(25)));
                }
            }
            var key = new DecisionKey("p34-river", 0, "window");
            var scores = new long[] { 25000, 25000, 25000, 25000 };
            var finalScores = (long[])scores.Clone();
            if (reachAndLateDora) finalScores[2] -= 1000;
            var observation = new AiObservation("s", key, 0, 0, 100, RoundPhase.ResponseWindow,
                0, 1, 0, 0, reachAndLateDora ? 1 : 0, openKan ? 63 : 64, hand, null, Array.Empty<AiVisibleMeld>(), groups, discards,
                reachAndLateDora ? new[] { T(20), T(21, 1) } : new[] { T(20) }, finalScores, new[] { new LegalActionOption(LegalActionKind.Pass, 0) });
            return new SeatFrame(observation, new VisibleHistory("s", key, 0, 0, 100,
                RoundPhase.ResponseWindow, scores, 0, events));
        }

        [Fact]
        public void PonPadsSkippedRiverBeforeTheCallerDiscards()
        {
            var before = Local1300V4Encoder.Diagnose(SkipWindow(false), EncoderStage.Normal, TestContext.Current.CancellationToken);
            var after = Local1300V4Encoder.Diagnose(SkipWindow(true), EncoderStage.Normal, TestContext.Current.CancellationToken);
            const int seat2 = 327;
            Assert.Equal(1f, before.ReadRow(seat2 + 8 * 6 + 3)[22]);
            Assert.Equal(0f, after.ReadRow(seat2 + 8 * 6 + 3)[22]);
            Assert.Equal(1f, after.ReadRow(seat2 + 8 * 7 + 3)[22]);
            Assert.Equal(1f, after.ReadRow(751 + 3 * 20)[24]);
            Assert.Equal(1f, after.ReadRow(751 + 3 * 20 + 2)[24]);
        }

        [Fact]
        public void LateDoraDoesNotRewriteDeclarationOrHandCutFlags()
        {
            var d = Local1300V4Encoder.Diagnose(SkipWindow(false, true), EncoderStage.Normal, TestContext.Current.CancellationToken);
            Assert.Equal(1f, d.ReadRow(330)[22]);
            Assert.Equal(0f, d.ReadRow(332)[0]);
            Assert.Equal(1f, d.ReadRow(333)[0]);
            Assert.Equal(1f, d.ReadRow(334)[0]);
            Assert.Equal(1f, d.ReadRow(839)[22]);
            Assert.Equal(0f, d.ReadRow(841)[0]);
            Assert.Equal(1f, d.ReadRow(848)[22]);
            Assert.Equal(0f, d.ReadRow(850)[0]);
            Assert.Equal(1f, d.ReadRow(855)[0]);
            Assert.Equal(1f, d.ReadRow(858)[0]);
        }

        [Fact]
        public void OpenKanAndHandCutAreAttachedToTheCallersNextRiverEntry()
        {
            var d = Local1300V4Encoder.Diagnose(SkipWindow(true, openKan: true), EncoderStage.Normal, TestContext.Current.CancellationToken);
            const int seat3 = 522;
            Assert.Equal(1f, d.ReadRow(seat3 + 8 + 2)[24]);
            Assert.Equal(1f, d.ReadRow(seat3 + 8 + 3)[25]);
            Assert.Equal(1f, d.ReadRow(seat3 + 8 + 6)[0]);
            Assert.Equal(1f, d.ReadRow(836 + 2 * 3)[25]);
        }
    }
}
