using UnityEngine;

/// <summary>
/// Orthographic camera that follows a target over a built map, either straight down at it (top
/// down) or from an angle (isometric). In the isometric view the props and the player stand up
/// facing the camera and are sorted by how far down the screen they are.
/// </summary>
[RequireComponent(typeof(Camera))]
public class PcgCameraFollow : MonoBehaviour
{
    public enum View
    {
        /// <summary>Straight down at the map; it stops at the map's edges.</summary>
        TopDown,
        /// <summary>From an angle, turned about the map; props and the player stand up.</summary>
        Isometric
    }

    public Transform target;

    [Tooltip("Top Down: straight down at the map. Isometric: from an angle, with props and the player standing up")]
    public View view = View.TopDown;

    [Tooltip("How fast the camera catches up with the target. 0 = no smoothing")]
    public float smoothSpeed = 8f;

    [Tooltip("Half the view height in world units (tiles, with a tile spacing of 1)")]
    public float orthographicSize = 6f;

    [Tooltip("Keep the view inside the map (top down), or keep the point it looks at inside the map (isometric)")]
    public bool clampToMap = true;

    [Header("Isometric")]
    [Range(0f, 360f)]
    [Tooltip("Turn of the view about the map, in degrees. 45 shows the map as a diamond")]
    public float isometricRotation = 45f;

    [Range(10f, 80f)]
    [Tooltip("Angle between the view and the ground, in degrees. 30 is the classic 2:1 isometric look; 90 would be top down")]
    public float isometricElevation = 30f;

    [Tooltip("Stand props up facing the camera. Off: they stay flat on the ground")]
    public bool standUpProps = true;

    [Min(1f)]
    [Tooltip("How far the camera stays from the point it looks at. Far enough that no part of the map is cut off by the camera's near plane")]
    public float isometricDistance = 50f;

    [HideInInspector] public PcgMap map;

    private Camera cam;

    private void Awake()
    {
        cam = GetComponent<Camera>();
        Apply();
    }

    /// <summary>The camera's rotation for the current view.</summary>
    public Quaternion ViewRotation => view == View.TopDown
        ? Quaternion.identity
        // Turned about the map (whose ground faces -Z), then tilted back so it looks at the
        // ground from the south at the given elevation
        : Quaternion.Euler(0f, 0f, isometricRotation) * Quaternion.Euler(-(90f - isometricElevation), 0f, 0f);

    /// <summary>Applies the camera settings and tells the map about the view; call after changing them from code.</summary>
    public void Apply()
    {
        if (cam == null) cam = GetComponent<Camera>();
        cam.orthographic = true;
        cam.orthographicSize = orthographicSize;
        transform.rotation = ViewRotation;

        if (view == View.Isometric)
        {
            // The whole visible part of the map must lie between the clip planes
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = Mathf.Max(cam.farClipPlane, isometricDistance * 2f + 100f);
        }

        if (map != null)
        {
            bool iso = view == View.Isometric;
            map.SetView(ViewRotation, iso ? isometricRotation : 0f, iso && standUpProps);
        }
    }

    /// <summary>Puts the camera on the target at once, without smoothing (e.g. when a level starts).</summary>
    public void SnapToTarget()
    {
        if (target == null) return;
        transform.position = Desired();
    }

    private void LateUpdate()
    {
        if (target == null) return;

        Vector3 desired = Desired();
        transform.position = (smoothSpeed > 0f)
            ? Vector3.Lerp(transform.position, desired, 1f - Mathf.Exp(-smoothSpeed * Time.deltaTime))
            : desired;
    }

    private Vector3 Desired()
    {
        Vector3 p = target.position;

        if (view == View.Isometric)
        {
            if (clampToMap && map != null)
            {
                Bounds bounds = map.WorldBounds();
                p.x = Mathf.Clamp(p.x, bounds.min.x, bounds.max.x);
                p.y = Mathf.Clamp(p.y, bounds.min.y, bounds.max.y);
            }
            return p - transform.forward * isometricDistance;
        }

        p = new Vector3(p.x, p.y, transform.position.z < 0f ? transform.position.z : -10f);
        return ClampTopDown(p);
    }

    private Vector3 ClampTopDown(Vector3 p)
    {
        if (!clampToMap || map == null || cam == null) return p;

        Bounds bounds = map.WorldBounds();
        float halfHeight = cam.orthographicSize;
        float halfWidth = halfHeight * cam.aspect;

        // A map smaller than the view stays centred
        p.x = (bounds.size.x <= halfWidth * 2f) ? bounds.center.x : Mathf.Clamp(p.x, bounds.min.x + halfWidth, bounds.max.x - halfWidth);
        p.y = (bounds.size.y <= halfHeight * 2f) ? bounds.center.y : Mathf.Clamp(p.y, bounds.min.y + halfHeight, bounds.max.y - halfHeight);
        return p;
    }
}
