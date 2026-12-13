using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A basic top-down player for maps built by the tool: moves with WASD / arrow keys / left stick
/// over the map's plane and cannot enter cells the level manager marks as blocked (e.g. rivers,
/// or props that block movement). Uses no physics, so it needs no colliders on the tiles.
/// </summary>
public class PcgPlayerController : MonoBehaviour
{
    [Tooltip("Speed in tiles per second")]
    public float speed = 4f;

    [Range(0.05f, 0.49f)]
    [Tooltip("Half the player's size in tiles, used to keep it out of blocked cells")]
    public float radius = 0.3f;

    private PcgMap map;
    private ICollection<string> blockedTypes;

    /// <summary>Called by <see cref="PcgLevelManager"/> whenever a level is loaded.</summary>
    public void Configure(PcgMap levelMap, ICollection<string> blocked)
    {
        map = levelMap;
        blockedTypes = blocked;
    }

    private void Update()
    {
        Move(PcgInput.Move(), Time.deltaTime);
    }

    /// <summary>
    /// Moves the player by <paramref name="input"/> (at most 1 long) for <paramref name="deltaTime"/>
    /// seconds, staying out of blocked cells. Called every frame with the keyboard / gamepad input;
    /// other scripts (AI, on-screen controls) can call it too.
    /// </summary>
    public void Move(Vector2 input, float deltaTime)
    {
        input = Vector2.ClampMagnitude(input, 1f);
        if (input == Vector2.zero || deltaTime <= 0f) return;

        float spacing = (map != null) ? map.TileSpacing : 1f;
        // Up on the keyboard is up on the screen: in the isometric view that is a diagonal of the map
        Vector3 direction = new Vector3(input.x, input.y, 0f);
        if (map != null) direction = Quaternion.Euler(0f, 0f, map.ViewYaw) * direction;
        Vector3 step = direction * (speed * spacing * deltaTime);

        // Move along each axis on its own, so the player slides along a blocked edge instead of sticking to it
        Vector3 position = transform.position;
        Vector3 alongX = position + new Vector3(step.x, 0f, 0f);
        if (CanStand(alongX, position)) position = alongX;
        Vector3 alongY = position + new Vector3(0f, step.y, 0f);
        if (CanStand(alongY, position)) position = alongY;

        transform.position = position;
    }

    /// <summary>
    /// True when every corner of the player's square at <paramref name="target"/> lies on a walkable
    /// cell. A player already standing somewhere blocked may move freely, so it never gets stuck.
    /// </summary>
    private bool CanStand(Vector3 target, Vector3 current)
    {
        if (map == null) return true;
        if (!Fits(current)) return true;
        return Fits(target);
    }

    private bool Fits(Vector3 position)
    {
        float r = radius * map.TileSpacing;
        for (int sx = -1; sx <= 1; sx += 2)
        {
            for (int sy = -1; sy <= 1; sy += 2)
            {
                Vector2Int cell = map.WorldToCell(position + new Vector3(sx * r, sy * r, 0f));
                if (!map.IsWalkable(cell, blockedTypes)) return false;
            }
        }
        return true;
    }
}
