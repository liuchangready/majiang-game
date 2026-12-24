using System;
using Mahjong.Unity.Table;
using Xunit;

namespace Mahjong.Unity.TableModel.Tests
{
    public sealed class V3ConfirmedClosedKanTests
    {
        private static PlayerMeldState Hidden(int ordinal) => new PlayerMeldState(PlayerMeldKind.ClosedKan, Array.Empty<uint>(), null, -1, true, ordinal);
        private static PlayerMeldState Pon(uint a) => new PlayerMeldState(PlayerMeldKind.Pon, new[] { a, a + 1, a + 2 }, a, 0, false);

        [Fact]
        public void ConfirmedAddedKanAndRedactedClosedKanCanShareOneBatch()
        {
            var before = new[] { Pon(4) };
            var after = new[] { new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 4, 5, 6, 7 }, 4, 0, false), Hidden(0) };
            var ev = new ConfirmedVisibleEvent(2, 0, ConfirmedVisibleEventKind.KanDeclared, ConfirmedEventVisibility.Public, -1, 1, null,
                new Mahjong.Contracts.MeldView(Mahjong.Contracts.ProtocolMeldType.AddedKan, new uint[] { 4, 5, 6, 7 }, 4, 0), Mahjong.Contracts.ProtocolMeldType.AddedKan);
            Assert.True(V3ConfirmedAddedKan.TryMatch(before, after, ev, out int added)); Assert.Equal(0, added);
            Assert.True(V3ConfirmedClosedKan.TryMatch(before, after, 1, new[] { ev }, out int closed)); Assert.Equal(1, closed);
            Assert.False(V3ConfirmedClosedKan.TryMatch(before, after, 1, out _));
            Assert.False(V3ConfirmedClosedKan.TryMatch(before, after, 1, new[] { ev, ev }, out _));
            var wrong = new ConfirmedVisibleEvent(2, 1, ConfirmedVisibleEventKind.KanDeclared, ConfirmedEventVisibility.Public, -1, 1, null,
                new Mahjong.Contracts.MeldView(Mahjong.Contracts.ProtocolMeldType.AddedKan, new uint[] { 4, 5, 6, 8 }, 4, 0), Mahjong.Contracts.ProtocolMeldType.AddedKan);
            Assert.False(V3ConfirmedMeldReconciliation.PreservesOldMelds(before, after, new[] { wrong }));
            Assert.False(V3ConfirmedAddedKan.TryMatch(before, after, wrong, out _));
        }

        [Fact]
        public void TwoIndependentAddedKansMatchTheirOwnConfirmedPublicEntities()
        {
            var before = new[] { Pon(4), Pon(8) };
            var after = new[] { new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 4, 5, 6, 7 }, 4, 0, false),
                new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 8, 9, 10, 11 }, 8, 0, false) };
            ConfirmedVisibleEvent Kan(uint a, uint ordinal) => new ConfirmedVisibleEvent(2, ordinal, ConfirmedVisibleEventKind.KanDeclared,
                ConfirmedEventVisibility.Public, -1, 1, null, new Mahjong.Contracts.MeldView(Mahjong.Contracts.ProtocolMeldType.AddedKan,
                    new[] { a, a + 1, a + 2, a + 3 }, a, 0), Mahjong.Contracts.ProtocolMeldType.AddedKan);
            Assert.True(V3ConfirmedAddedKan.TryMatch(before, after, Kan(4, 0), out int first)); Assert.Equal(0, first);
            Assert.True(V3ConfirmedAddedKan.TryMatch(before, after, Kan(8, 1), out int second)); Assert.Equal(1, second);
            Assert.False(V3ConfirmedAddedKan.TryMatch(before, after, Kan(12, 2), out _));
            Assert.False(V3ConfirmedAddedKan.TryMatch(new[] { Pon(4), Pon(4) }, after, Kan(4, 0), out _));
            Assert.False(V3ConfirmedAddedKan.TryMatch(before, before, Kan(4, 0), out _));
        }

        [Fact]
        public void OneRedactedEventMatchesOneNewPlaceholderAlongsidePublicMeld()
        {
            Assert.True(V3ConfirmedClosedKan.TryMatch(Array.Empty<PlayerMeldState>(), new[] { Pon(4), Hidden(0) }, 1, out int group));
            Assert.Equal(1, group);
        }

        [Fact]
        public void ExistingPlaceholderCanMoveWhenPublicProjectionReordersGroups()
        {
            Assert.True(V3ConfirmedClosedKan.TryMatch(new[] { Hidden(0) }, new[] { Pon(4), Hidden(0), Hidden(1) }, 1, out int group));
            Assert.Equal(2, group);
        }

        [Fact]
        public void AmbiguousOrUnconfirmedPlaceholdersAreRejectedWithoutAnIndex()
        {
            Assert.False(V3ConfirmedClosedKan.TryMatch(Array.Empty<PlayerMeldState>(), new[] { Hidden(0) }, 2, out int group));
            Assert.Equal(-1, group);
            Assert.False(V3ConfirmedClosedKan.TryMatch(Array.Empty<PlayerMeldState>(), new[] { Hidden(0), Hidden(1) }, 1, out group));
            Assert.Equal(-1, group);
            Assert.False(V3ConfirmedClosedKan.TryMatch(new[] { Hidden(0) }, new[] { Hidden(1) }, 1, out group));
            Assert.Equal(-1, group);
            Assert.False(V3ConfirmedClosedKan.TryMatch(Array.Empty<PlayerMeldState>(), new[] { Hidden(0) }, 0, out group));
            Assert.Equal(-1, group);
        }

        [Fact]
        public void DuplicateKeysAndInvalidPublicMetadataCannotIdentifyAPlaceholder()
        {
            var duplicated = new[] { Hidden(0), Hidden(0) };
            Assert.False(V3ConfirmedClosedKan.TryMatch(Array.Empty<PlayerMeldState>(), duplicated, 1, out int group));
            Assert.Equal(-1, group);
            var wrongSource = new PlayerMeldState(PlayerMeldKind.ClosedKan, Array.Empty<uint>(), null, 1, true);
            Assert.False(V3ConfirmedClosedKan.TryMatch(Array.Empty<PlayerMeldState>(), new[] { wrongSource }, 1, out group));
            Assert.Equal(-1, group);
            Assert.False(V3ConfirmedClosedKan.TryMatch(new[] { wrongSource }, new[] { wrongSource, Hidden(0) }, 1, out group));
            Assert.Equal(-1, group);
            var called = new PlayerMeldState(PlayerMeldKind.ClosedKan, Array.Empty<uint>(), 4, -1, true);
            Assert.False(V3ConfirmedClosedKan.TryMatch(Array.Empty<PlayerMeldState>(), new[] { called }, 1, out group));
            Assert.Equal(-1, group);
            Assert.Throws<ArgumentException>(() => new PlayerMeldState(PlayerMeldKind.ClosedKan, new uint[] { 1 }, null, -1, true));
        }
    }
}
