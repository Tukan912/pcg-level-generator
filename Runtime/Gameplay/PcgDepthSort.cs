using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Sorts an object that stands on a built map the way the props are sorted: whatever is lower on
/// the screen is drawn in front. A player walking behind a tree is covered by its crown, and one
/// walking below it is drawn over it. In the isometric view it can also stand up facing the
/// camera, like the props. <see cref="PcgLevelManager"/> adds this to the player and the exit;
/// the object's renderers are sorted as one through a <see cref="SortingGroup"/>.
/// </summary>
[DisallowMultipleComponent]
public class PcgDepthSort : MonoBehaviour
{
    [Range(0, PcgMap.SortingRowStride - 1)]
    [Tooltip("Decides only against props in the same row: higher is in front (props use 2 by default)")]
    public int orderInRow = 5;

    [Tooltip("Stand up facing the camera in the isometric view, like the props (a sprite). Off for things that lie on the ground or turn themselves")]
    public bool standUp = true;

    [Tooltip("The map the object stands on. PcgLevelManager sets it whenever a level is loaded")]
    public PcgMap map;

    private SortingGroup sortingGroup;
    private bool turned;

    private void LateUpdate()
    {
        Apply();
    }

    /// <summary>Updates the sorting order from the object's current row.</summary>
    public void Apply()
    {
        if (map == null) return;
        if (sortingGroup == null)
        {
            sortingGroup = GetComponent<SortingGroup>();
            if (sortingGroup == null) sortingGroup = gameObject.AddComponent<SortingGroup>();
        }
        sortingGroup.sortingOrder = map.SortingOrderAt(transform.position, orderInRow);

        if (standUp && map.StandUp)
        {
            transform.rotation = map.ViewRotation;
            turned = true;
        }
        else if (turned)
        {
            // Back to lying on the map after the view went back to top down
            transform.rotation = Quaternion.identity;
            turned = false;
        }
    }
}
