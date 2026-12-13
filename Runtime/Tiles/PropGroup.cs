using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A group of decorative objects (trees, wells, barrels, ...) scattered over empty ground after
/// the tiles are built. A prop covers as many cells as its sprite is big and no two props share a
/// cell. <see cref="density"/> is the chance that an empty cell starts a prop of this group, so
/// "Trees 0.25, Barrels 0.02" gives many trees and a few barrels.
/// </summary>
[System.Serializable]
public class PropGroup
{
    [Tooltip("Name of the group, used for the spawned objects' names")]
    public string name = "Props";

    [Tooltip("Off: the group is skipped without losing its settings")]
    public bool enabled = true;

    [Tooltip("Prefabs or sprites of this group. One of them is picked at random for every prop")]
    public List<Object> variants = new List<Object>();

    [Range(0f, 1f)]
    [Tooltip("Share of empty ground cells that get a prop of this group (0.2 = every fifth empty cell). " +
             "When the groups add up to more than 1, they are scaled down to share the cells")]
    public float density = 0.1f;

    [Min(0)]
    [Tooltip("Empty cells kept between a prop and any path, river, bridge or other edge tile. 0 = props may stand right next to them")]
    public int minDistanceFromEdges = 1;

    [Tooltip("Mirror about half of the props left to right, so the same sprite does not repeat exactly")]
    public bool randomFlipX = true;

    [Tooltip("Mirror about half of the props upside down. Leave off for anything that stands on the ground (trees, wells)")]
    public bool randomFlipY = false;

    [Range(0f, 0.5f)]
    [Tooltip("Random shift from the centre of the cell, as a fraction of a tile")]
    public float positionJitter = 0.2f;

    [Min(0.01f)]
    [Tooltip("Smallest random scale")]
    public float minScale = 1f;

    [Min(0.01f)]
    [Tooltip("Largest random scale")]
    public float maxScale = 1f;

    [Tooltip("Cells the prop covers, width x height. 0 = worked out from the sprite's size (a 16x32 sprite at 16 pixels per unit covers 1x2). " +
             "No two props share a cell, and every covered cell must be empty ground. Set it smaller than the sprite for a denser look: " +
             "e.g. 1x1 for a 1x2 tree stands it on one cell with its crown over the tree behind it")]
    public Vector2Int footprint = Vector2Int.zero;

    [Range(0, PcgMap.SortingRowStride - 1)]
    [Tooltip("Props lower on the map are always drawn in front of those higher up. This only decides between objects in the same row: " +
             "higher is in front (the player uses 5)")]
    public int sortingOrder = 2;

    [Tooltip("In the isometric view, stand these props up facing the camera (trees, wells, barrels). Off for things lying on the ground (flowers, rugs, puddles)")]
    public bool standUpInIsometric = true;

    [Tooltip("The player cannot walk through the bottom row of this group's props (the trunk), but can walk behind them (PcgLevelManager)")]
    public bool blocksMovement = false;

    public bool HasVariants
    {
        get
        {
            if (variants == null) return false;
            foreach (var v in variants)
                if (v != null) return true;
            return false;
        }
    }
}
