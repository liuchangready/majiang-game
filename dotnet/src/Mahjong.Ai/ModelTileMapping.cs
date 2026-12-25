using System;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    /// <summary>Version 1 model tile order: man, pin, sou, winds, dragons.</summary>
    public static class ModelTileMapping
    {
        public static int FromDomainType(int type)
        {
            if (type < 0 || type >= TileId.TypeCount)
                throw new ArgumentOutOfRangeException(nameof(type));
            return type >= 9 && type < 18 ? type + 9 :
                   type >= 18 && type < 27 ? type - 9 : type;
        }

        public static int ToDomainType(int type) => FromDomainType(type);

        public static int FromTile(TileId tile) => FromDomainType(tile.TypeIndex);

        public static TileId ToTile(int modelType, int copyIndex) =>
            TileId.FromTypeIndex(ToDomainType(modelType), copyIndex);

        /// <summary>Returns the discard slot, including distinct red-five slots.</summary>
        public static int DiscardSlot(TileId tile)
        {
            int type = FromTile(tile);
            return tile.IsRedFive ? 34 + type / 9 : type;
        }

        public static int RelativeSeat(int observer, int actor)
        {
            AiGuard.CheckSeat(observer, nameof(observer));
            AiGuard.CheckSeat(actor, nameof(actor));
            return (actor - observer + 4) % 4;
        }
    }
}
