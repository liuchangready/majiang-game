#nullable enable
using Mahjong.Unity.UI.Prototype;

namespace Mahjong.Unity.Table
{
    /// <summary>
    /// Unified Table-layer mapping between authoritative entity IDs (0..135)
    /// and the 37 canonical tile face slots/resource names (including red fives).
    /// </summary>
    public static class TileFaceMapper
    {
        public const int TileTypeCount = V3FaceCatalog.TileTypeCount;

        public static bool TryToV3FaceIndex(uint tileId, out int faceIndex)
        {
            return V3FaceCatalog.TryMapTileIdToFaceIndex(tileId, out faceIndex);
        }

        public static int ToV3FaceIndex(uint tileId)
        {
            return TryToV3FaceIndex(tileId, out int faceIndex) ? faceIndex : -1;
        }

        public static string? ToResourceName(uint tileId)
        {
            return V3FaceCatalog.GetResourceName(tileId);
        }
    }
}
