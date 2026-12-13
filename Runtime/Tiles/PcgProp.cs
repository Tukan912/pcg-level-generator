using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Added to every prop by the prop placer. Remembers how the prop lies on the map and where its
/// foot is, so the map can sort it for the current view and, in the isometric view, stand it up
/// facing the camera (and lay it flat again for the top-down view).
/// </summary>
[DisallowMultipleComponent]
public class PcgProp : MonoBehaviour
{
    [Tooltip("The middle of the prop's bottom row, in cells")]
    public Vector2 footCell;

    [Tooltip("Decides only against objects in the same row (the group's Order In Row)")]
    public int orderInRow;

    [Tooltip("Stands up facing the camera in the isometric view (the group's Stand Up In Isometric)")]
    public bool standUp = true;

    // The pose lying flat on the map, and the foot (bottom middle) in the prop's own space
    [SerializeField] private Vector3 flatLocalPosition;
    [SerializeField] private Quaternion flatLocalRotation = Quaternion.identity;
    [SerializeField] private Vector3 localFoot;

    /// <summary>Called by the prop placer once the prop is in place, lying flat.</summary>
    public void Initialise(Vector2 foot, int order, bool standsUp, Vector3 footWorld)
    {
        footCell = foot;
        orderInRow = order;
        standUp = standsUp;
        flatLocalPosition = transform.localPosition;
        flatLocalRotation = transform.localRotation;
        localFoot = transform.InverseTransformPoint(footWorld);
    }

    /// <summary>Lays the prop flat or stands it up for the map's view, and sorts it.</summary>
    public void Apply(PcgMap map)
    {
        transform.localPosition = flatLocalPosition;
        transform.localRotation = flatLocalRotation;

        if (map.StandUp && standUp)
        {
            // Turn to face the camera about the foot, so it keeps standing on the same spot
            Vector3 foot = transform.TransformPoint(localFoot);
            transform.rotation = map.ViewRotation;
            transform.position += foot - transform.TransformPoint(localFoot);
        }

        SetSortingOrder(map.SortingOrderForCell(footCell, orderInRow));
    }

    /// <summary>A single sprite gets the order directly; a prefab is sorted as one through a SortingGroup.</summary>
    public void SetSortingOrder(int order)
    {
        SpriteRenderer single = GetComponent<SpriteRenderer>();
        if (single != null && transform.childCount == 0)
        {
            single.sortingOrder = order;
            return;
        }

        SortingGroup sorting = GetComponent<SortingGroup>();
        if (sorting == null) sorting = gameObject.AddComponent<SortingGroup>();
        sorting.sortingOrder = order;
    }
}
