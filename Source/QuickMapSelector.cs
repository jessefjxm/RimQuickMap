using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimQuickMap
{
    public sealed class QuickMapCandidate
    {
        public PlanetTile Tile;
        public int TileId;
        public string BiomeDefName;
        public string BiomeLabel;
        public Hilliness Hilliness;
        public bool Coastal;
        public int OceanNeighbors;
        public bool LakeAdjacent;
        public bool CanAutoChoose;
        public float Weight;
        public string Mutators = "";
        public bool FilterMatch = true;

        public string ShortLine
        {
            get
            {
                return "tile=" + TileId
                       + " biome=" + BiomeDefName
                       + " hilliness=" + Hilliness
                       + " coastal=" + Coastal
                       + " oceanNeighbors=" + OceanNeighbors
                       + " weight=" + Weight.ToString("0.###")
                       + " mutators=" + (Mutators.Length == 0 ? "-" : Mutators);
            }
        }
    }

    public sealed class QuickMapSelection
    {
        public bool Found;
        public QuickMapCandidate Chosen;
        public int MatchCount;
        public int ScannedBuildable;
        public string Failure;
        public readonly List<QuickMapCandidate> Alternatives = new List<QuickMapCandidate>();
        public readonly List<QuickMapCandidate> NearMisses = new List<QuickMapCandidate>();
    }

    /// <summary>
    /// 在世界地块里按条件挑一张图的位置。
    ///
    /// 语义（都基于原版字段）：
    /// - plain  = hilliness=Flat + 周围没有 Ocean 邻居（不临海）；
    /// - coastal= hilliness=Flat + 至少 1 个 Ocean 邻居（自己 canBuildBase，因此不是海）；
    /// - custom = 只按显式过滤器。
    ///
    /// 排序（确定性）：canAutoChoose → settlementSelectionWeight → 海洋邻居数多者优先 → tileId。
    /// 候选列表不取随机数，同一世界 + 同一请求永远选同一格；报告里的 tile 可直接用于复现。
    /// </summary>
    public static class QuickMapSelector
    {
        private static readonly List<PlanetTile> NeighborBuffer = new List<PlanetTile>();

        public static QuickMapSelection Select(QuickMapRequest req)
        {
            var result = new QuickMapSelection();

            PlanetLayer layer = Find.WorldGrid != null ? Find.WorldGrid.Surface : null;
            if (layer == null)
            {
                result.Failure = "no surface planet layer";
                return result;
            }

            if (req.TileId >= 0)
            {
                QuickMapCandidate explicitCandidate;
                string reason;
                if (!TryDescribeTile(req.TileId, layer, out explicitCandidate, out reason))
                {
                    result.Failure = "explicit tile=" + req.TileId + " rejected: " + reason;
                    return result;
                }

                explicitCandidate.FilterMatch = Matches(req, explicitCandidate);
                result.Chosen = explicitCandidate;
                result.Found = true;
                result.MatchCount = 1;
                if (!explicitCandidate.FilterMatch)
                {
                    req.Warnings.Add("explicit tile=" + req.TileId + " does not match the requested filter; using it anyway");
                }

                return result;
            }

            var matches = new List<QuickMapCandidate>();
            var near = new List<QuickMapCandidate>();
            for (var i = 0; i < layer.TilesCount; i++)
            {
                QuickMapCandidate candidate;
                string reason;
                if (!TryDescribeTile(i, layer, out candidate, out reason))
                {
                    continue;
                }

                result.ScannedBuildable++;
                if (Matches(req, candidate))
                {
                    matches.Add(candidate);
                }
                else if (near.Count < 40 && req.Coastal == true && candidate.OceanNeighbors > 0)
                {
                    near.Add(candidate);
                }
            }

            result.MatchCount = matches.Count;
            result.NearMisses.AddRange(near);
            if (matches.Count == 0)
            {
                result.Failure = "no tile matched " + Describe(req) + " (" + result.ScannedBuildable
                                 + " buildable tiles scanned)";
                return result;
            }

            var ordered = matches
                .OrderByDescending(c => c.CanAutoChoose)
                .ThenByDescending(c => c.Weight)
                .ThenBy(c => c.OceanNeighbors)
                .ThenBy(c => c.TileId)
                .ToList();

            result.Found = true;
            result.Chosen = ordered[0];
            foreach (var candidate in ordered.Skip(1).Take(8))
            {
                result.Alternatives.Add(candidate);
            }

            return result;
        }

        /// <summary>
        /// 描述一个地块；不可用作新殖民地起始点则返回 false（reason 供报告用）。
        /// </summary>
        private static bool TryDescribeTile(int tileId, PlanetLayer layer, out QuickMapCandidate candidate, out string reason)
        {
            candidate = null;
            reason = null;

            if (tileId < 0 || tileId >= layer.TilesCount)
            {
                reason = "out of range";
                return false;
            }

            Tile tile;
            try
            {
                tile = layer[tileId];
            }
            catch (Exception e)
            {
                reason = "layer index threw: " + e.Message;
                return false;
            }

            if (tile == null)
            {
                reason = "null tile";
                return false;
            }

            var biome = tile.PrimaryBiome;
            if (biome == null)
            {
                reason = "no biome";
                return false;
            }

            if (!biome.implemented)
            {
                reason = "biome not implemented";
                return false;
            }

            if (!biome.canBuildBase)
            {
                reason = "biome cannot build base (water/space?)";
                return false;
            }

            if (tile.hilliness == Hilliness.Impassable)
            {
                reason = "impassable mountains";
                return false;
            }

            if (tile.Landmark != null)
            {
                reason = "landmark tile";
                return false;
            }

            var planetTile = new PlanetTile(tileId, layer);
            if (!TileFinder.IsValidTileForNewSettlement(planetTile))
            {
                reason = "not valid for a new settlement (occupied/adjacent/blocked)";
                return false;
            }

            NeighborBuffer.Clear();
            Find.WorldGrid.GetTileNeighbors(planetTile, NeighborBuffer);
            var oceanNeighbors = 0;
            for (var i = 0; i < NeighborBuffer.Count; i++)
            {
                var neighbor = NeighborBuffer[i];
                if (!neighbor.Valid)
                {
                    continue;
                }

                var neighborBiome = neighbor.Tile.PrimaryBiome;
                if (neighborBiome != null && neighborBiome == BiomeDefOf.Ocean)
                {
                    oceanNeighbors++;
                }
            }

            candidate = new QuickMapCandidate
            {
                Tile = planetTile,
                TileId = tileId,
                BiomeDefName = biome.defName ?? "?",
                BiomeLabel = biome.LabelCap.ToString(),
                Hilliness = tile.hilliness,
                Coastal = oceanNeighbors > 0,
                OceanNeighbors = oceanNeighbors,
                LakeAdjacent = Find.World.LakeDirectionAt(planetTile).IsValid,
                CanAutoChoose = biome.canAutoChoose,
                Weight = biome.settlementSelectionWeight,
                Mutators = tile.Mutators == null
                    ? ""
                    : string.Join(",", tile.Mutators.Select(m => m.defName).ToArray())
            };
            return true;
        }

        private static bool Matches(QuickMapRequest req, QuickMapCandidate candidate)
        {
            if (req.Hilliness.HasValue && candidate.Hilliness != req.Hilliness.Value)
            {
                return false;
            }

            if (req.Coastal.HasValue && candidate.Coastal != req.Coastal.Value)
            {
                return false;
            }

            if (req.MinOceanNeighbors >= 0 && candidate.OceanNeighbors < req.MinOceanNeighbors)
            {
                return false;
            }

            if (req.MaxOceanNeighbors >= 0 && candidate.OceanNeighbors > req.MaxOceanNeighbors)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(req.Biome)
                && !string.Equals(candidate.BiomeDefName, req.Biome, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // 2026-12-11：mutator 过滤（逗号分隔，要求全部出现在地块 mutator 列表里）。
            if (!string.IsNullOrEmpty(req.Mutators))
            {
                var have = "," + (candidate.Mutators ?? "") + ",";
                var wanted = req.Mutators.Split(',');
                for (var i = 0; i < wanted.Length; i++)
                {
                    var name = wanted[i].Trim();
                    if (name.Length == 0) continue;
                    if (have.IndexOf("," + name + ",", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        public static string Describe(QuickMapRequest req)
        {
            var parts = new List<string>();
            parts.Add("kind=" + req.Kind);
            if (req.TileId >= 0) parts.Add("tile=" + req.TileId);
            if (req.Hilliness.HasValue) parts.Add("hilliness=" + req.Hilliness.Value);
            if (req.Coastal.HasValue) parts.Add("coastal=" + req.Coastal.Value);
            if (req.MinOceanNeighbors >= 0) parts.Add("minOceanNeighbors=" + req.MinOceanNeighbors);
            if (req.MaxOceanNeighbors >= 0) parts.Add("maxOceanNeighbors=" + req.MaxOceanNeighbors);
            if (!string.IsNullOrEmpty(req.Biome)) parts.Add("biome=" + req.Biome);
            if (!string.IsNullOrEmpty(req.Mutators)) parts.Add("mutators=" + req.Mutators);
            return string.Join(" ", parts.ToArray());
        }
    }
}
