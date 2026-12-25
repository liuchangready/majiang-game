using System;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class ModelTileMappingTests
    {
        [Fact]
        public void EveryPhysicalTileRoundTripsAndPreservesRedIdentity()
        {
            for (int id = 0; id < TileId.Count; id++)
            {
                var tile = new TileId(id);
                int type = ModelTileMapping.FromTile(tile);
                Assert.Equal(tile, ModelTileMapping.ToTile(type, tile.CopyIndex));
                Assert.Equal(tile.TypeIndex, ModelTileMapping.ToDomainType(type));
                Assert.Equal(tile.IsRedFive, ModelTileMapping.DiscardSlot(tile) >= 34);
            }
        }

        [Fact]
        public void SuitOrderAndRedSlotsMatchContract()
        {
            Assert.Equal(18, ModelTileMapping.FromDomainType(9));
            Assert.Equal(9, ModelTileMapping.FromDomainType(18));
            Assert.Equal(34, ModelTileMapping.DiscardSlot(TileId.FromTypeIndex(4, 3)));
            Assert.Equal(35, ModelTileMapping.DiscardSlot(TileId.FromTypeIndex(22, 3)));
            Assert.Equal(36, ModelTileMapping.DiscardSlot(TileId.FromTypeIndex(13, 3)));
            Assert.Throws<ArgumentOutOfRangeException>(() => ModelTileMapping.ToDomainType(34));
            Assert.Throws<ArgumentOutOfRangeException>(() => ModelTileMapping.FromDomainType(-1));
        }

        [Fact]
        public void RelativeSeatsRotateForEachObserver()
        {
            for (int observer = 0; observer < 4; observer++)
                for (int relative = 0; relative < 4; relative++)
                    Assert.Equal(relative, ModelTileMapping.RelativeSeat(observer, (observer + relative) % 4));
            Assert.Throws<ArgumentOutOfRangeException>(() => ModelTileMapping.RelativeSeat(4, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => ModelTileMapping.RelativeSeat(0, -1));
        }
    }
}
