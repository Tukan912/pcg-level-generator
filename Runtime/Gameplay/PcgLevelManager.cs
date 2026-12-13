using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Plays a list of levels one after another. Each level is either a graph from the Graph Editor,
/// simulated and built when the level starts, or a map exported from the Debug tab. The player is
/// put on the graph's Spawn marker (or one end of the route) and the exit on its Exit marker (or
/// the other end); reaching the exit starts the next level. Scripts can change the level too,
/// with <see cref="NextLevel"/>, <see cref="LoadLevel"/> or <see cref="CompleteLevel"/>.
/// Put it on an empty object in a scene with a camera; everything else is created if missing.
/// </summary>
public class PcgLevelManager : MonoBehaviour
{
    public enum AfterLastLevel
    {
        /// <summary>Start again from the first level.</summary>
        Loop,
        /// <summary>Stay on the last level and raise On All Levels Completed.</summary>
        Stop
    }

    public static PcgLevelManager Instance { get; private set; }

    [Header("Levels")]
    [Tooltip("The levels in the order they are played")]
    public List<PcgLevel> levels = new List<PcgLevel>();

    [Tooltip("Index of the level played first")]
    public int startLevel = 0;

    [Tooltip("What happens after the last level")]
    public AfterLastLevel afterLastLevel = AfterLastLevel.Loop;

    [Header("Generation")]
    [Tooltip("pcg_settings.json from the Assets folder. Needed in a build; in the editor the file is read when this is empty")]
    public TextAsset settings;

    [Tooltip("Tile set used by levels that do not set their own")]
    public SimpleTileSetSO tileSet;

    [Header("Gameplay")]
    [Tooltip("Cell types the player cannot walk on, e.g. River or Cliff Fill. A bridge's walkway is named after its crossing (e.g. Bridge)")]
    public List<string> blockedTypes = new List<string> { "River" };

    [Tooltip("Used when the graph has no Spawn / Exit marker: the player starts at one end of this type's cells and the exit is at the other end. Empty = anywhere walkable")]
    public string routeType = "Path";

    [Tooltip("The player. Empty = a simple one is created. It gets a PcgPlayerController unless it has one")]
    public GameObject player;

    [Tooltip("Give the player a PcgPlayerController when it has none. Turn off to use your own movement script")]
    public bool addPlayerController = true;

    [Tooltip("Key that builds the current level again (a new layout unless it has a seed). None = off")]
    public KeyCode restartKey = KeyCode.R;

    [Tooltip("Shown at the exit. Empty = a simple marker is created")]
    public GameObject exitPrefab;

    [Header("Camera")]
    [Tooltip("Make the main camera follow the player (adds PcgCameraFollow)")]
    public bool cameraFollowsPlayer = true;

    [Tooltip("Top Down: straight down at the map. Isometric: from an angle, with props and the player standing up. The angles are on the camera's PcgCameraFollow")]
    public PcgCameraFollow.View cameraView = PcgCameraFollow.View.TopDown;

    [Tooltip("Half the view height in tiles")]
    public float cameraSize = 6f;

    [Tooltip("Show the level name and keys in the corner")]
    public bool showHud = true;

    [Header("Events")]
    public UnityEvent<int> onLevelLoaded = new UnityEvent<int>();
    public UnityEvent<int> onLevelCompleted = new UnityEvent<int>();
    public UnityEvent onAllLevelsCompleted = new UnityEvent();

    /// <summary>Index of the level being played, -1 before the first one is loaded.</summary>
    public int CurrentLevelIndex { get; private set; } = -1;

    /// <summary>The map of the level being played.</summary>
    public PcgMap CurrentMap { get; private set; }

    public Vector2Int StartCell { get; private set; }
    public Vector2Int ExitCell { get; private set; }

    private GameObject currentMapObject;
    private GameObject exitObject;
    private bool finished;
    private bool createdPlayer;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            PcgLog.Warning(PcgLog.Level, $"More than one PcgLevelManager in the scene - \"{name}\" is disabled.");
            enabled = false;
            return;
        }
        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void Start()
    {
        if (settings != null) SettingsService.LoadFromJson(settings.text, settings.name);
        else if (!Application.isEditor)
            PcgLog.Warning(PcgLog.Level, "No settings assigned: a build cannot read pcg_settings.json from Assets, so the default types are used.");

        if (levels == null || levels.Count == 0)
        {
            PcgLog.Error(PcgLog.Level, "The level list is empty - add graphs or exported maps to PcgLevelManager.");
            return;
        }

        LoadLevel(Mathf.Clamp(startLevel, 0, levels.Count - 1));
    }

    private void Update()
    {
        if (CurrentMap == null) return;

        if (PcgInput.KeyDown(restartKey))
        {
            RestartLevel();
            return;
        }
        if (finished) return;

        if (player != null && CurrentMap.WorldToCell(player.transform.position) == ExitCell) CompleteLevel();
    }

    /// <summary>Ends the current level as completed and starts the next one.</summary>
    public void CompleteLevel()
    {
        int completed = CurrentLevelIndex;
        PcgLog.Info(PcgLog.Level, $"Level {completed + 1} completed.");
        onLevelCompleted.Invoke(completed);
        NextLevel();
    }

    /// <summary>Starts the next level in the list (see <see cref="afterLastLevel"/> after the last one).</summary>
    public void NextLevel()
    {
        int next = CurrentLevelIndex + 1;
        if (next >= levels.Count)
        {
            if (afterLastLevel == AfterLastLevel.Loop)
            {
                next = 0;
            }
            else
            {
                finished = true;
                PcgLog.Info(PcgLog.Level, "All levels completed.");
                onAllLevelsCompleted.Invoke();
                return;
            }
        }
        LoadLevel(next);
    }

    /// <summary>Builds the current level again.</summary>
    public void RestartLevel()
    {
        if (CurrentLevelIndex >= 0) LoadLevel(CurrentLevelIndex);
    }

    /// <summary>Removes the current level and builds level <paramref name="index"/>. False when it could not be built.</summary>
    public bool LoadLevel(int index)
    {
        if (levels == null || index < 0 || index >= levels.Count)
        {
            PcgLog.Error(PcgLog.Level, $"There is no level {index + 1}.");
            return false;
        }

        ClearLevel();
        CurrentLevelIndex = index;
        finished = false;

        PcgLevel level = levels[index];
        PcgLog.Info(PcgLog.Level, $"Loading level {index + 1}/{levels.Count}: {level.DisplayName}");

        // A seed gives the same layout every time; without one, the layout must not follow from an earlier level's seed
        Random.InitState(level.seed != 0 ? level.seed : unchecked((int)System.DateTime.Now.Ticks));

        currentMapObject = BuildMap(level);
        CurrentMap = (currentMapObject != null) ? currentMapObject.GetComponent<PcgMap>() : null;
        if (CurrentMap == null)
        {
            if (currentMapObject != null)
            {
                PcgLog.Error(PcgLog.Level, $"\"{level.DisplayName}\" has no PcgMap: export maps with Export Map in the Debug tab.");
                DestroyNow(currentMapObject);
                currentMapObject = null;
            }
            return false;
        }

        ChooseStartAndExit(level, out Vector2Int start, out Vector2Int exit);
        StartCell = start;
        ExitCell = exit;

        PlacePlayer(CurrentMap.CellToWorld(start));
        PlaceExit(CurrentMap.CellToWorld(exit));
        SetUpCamera();

        onLevelLoaded.Invoke(index);
        return true;
    }

    /// <summary>
    /// The Spawn and Exit markers placed in the Graph Editor when the graph has them (moved to the
    /// nearest walkable cell if they sit on e.g. a river). A missing one is the farthest route cell
    /// from the other; with neither, the two ends of the route farthest apart.
    /// </summary>
    private void ChooseStartAndExit(PcgLevel level, out Vector2Int start, out Vector2Int exit)
    {
        PcgMap map = CurrentMap;
        bool hasSpawn = TryGetWalkableMarker(GraphMarkerRole.Spawn, out start);
        bool hasExit = TryGetWalkableMarker(GraphMarkerRole.Exit, out exit);

        if (hasSpawn && hasExit)
        {
            if (map.WalkDistances(start, blockedTypes)[exit.x, exit.y] < 0)
                PcgLog.Warning(PcgLog.Level, $"\"{level.DisplayName}\": the Exit cannot be reached from the Spawn - check Blocked Types or move the markers.");
            return;
        }
        if (hasSpawn)
        {
            if (!map.FindFarthestFrom(start, routeType, blockedTypes, out exit)) exit = start;
            return;
        }
        if (hasExit)
        {
            if (!map.FindFarthestFrom(exit, routeType, blockedTypes, out start)) start = exit;
            return;
        }

        if (!map.FindStartAndExit(routeType, blockedTypes, out start, out exit))
        {
            PcgLog.Error(PcgLog.Level, $"\"{level.DisplayName}\" has no cell the player can walk on - check Blocked Types.");
            start = exit = new Vector2Int(map.SizeX / 2, map.SizeY / 2);
        }
    }

    private bool TryGetWalkableMarker(GraphMarkerRole role, out Vector2Int cell)
    {
        if (!CurrentMap.TryGetMarker(role, out cell)) return false;
        if (CurrentMap.IsWalkable(cell, blockedTypes)) return true;

        if (CurrentMap.FindNearestWalkable(cell, blockedTypes, out Vector2Int nearest))
        {
            cell = nearest;
            return true;
        }
        return false;
    }

    private GameObject BuildMap(PcgLevel level)
    {
        if (level.mapPrefab != null)
        {
            GameObject map = Instantiate(level.mapPrefab);
            map.name = level.mapPrefab.name;
            return map;
        }

        if (level.graph == null)
        {
            PcgLog.Error(PcgLog.Level, $"Level \"{level.DisplayName}\" has neither a graph nor a map prefab.");
            return null;
        }

        SimpleTileSetSO tiles = (level.tileSet != null) ? level.tileSet : tileSet;
        if (tiles == null)
        {
            PcgLog.Error(PcgLog.Level, $"Level \"{level.DisplayName}\" needs a tile set: assign one to the level or to PcgLevelManager.");
            return null;
        }

        GraphData graph = LevelPipeline.LoadGraph(level.graph.text, level.graph.name);
        if (graph == null) return null;

        try
        {
            LevelPipeline.RunAll(graph, GenerationDefaults.CellSize, tiles.GetSuggestedWidths());
            float spacing = tiles.worldTileSpacing > 0f ? tiles.worldTileSpacing : 1f;
            return SimpleTileGenerator.Generate(graph, tiles, GenerationDefaults.CellSize, spacing);
        }
        catch (System.Exception ex)
        {
            PcgLog.Error(PcgLog.Level, $"Building \"{level.DisplayName}\" failed: {ex}");
            return null;
        }
        finally
        {
            Destroy(graph);
        }
    }

    private void ClearLevel()
    {
        DestroyNow(currentMapObject);
        DestroyNow(exitObject);
        currentMapObject = null;
        exitObject = null;
        CurrentMap = null;
    }

    /// <summary>
    /// Destroy only takes effect at the end of the frame; hidden first, the object is gone at once
    /// for everything else (e.g. the tile builder, which looks for the previous map by name).
    /// </summary>
    private static void DestroyNow(GameObject obj)
    {
        if (obj == null) return;
        obj.SetActive(false);
        Destroy(obj);
    }

    private void PlacePlayer(Vector3 position)
    {
        if (player == null)
        {
            player = CreateMarker("Player", new Color(0.2f, 0.6f, 1f), 0.6f, 10, true);
            createdPlayer = true;
        }

        player.transform.position = position;
        if (createdPlayer)
        {
            float size = 0.6f * CurrentMap.TileSpacing;
            player.transform.localScale = new Vector3(size, size, size);
        }

        PcgPlayerController controller = player.GetComponent<PcgPlayerController>();
        if (controller == null && addPlayerController) controller = player.AddComponent<PcgPlayerController>();
        if (controller != null) controller.Configure(CurrentMap, blockedTypes);

        SortByDepth(player, 5, true);
    }

    /// <summary>Draws the object in front of props below it on the map and behind those above it.</summary>
    private void SortByDepth(GameObject obj, int orderInRow, bool standUp)
    {
        PcgDepthSort depth = obj.GetComponent<PcgDepthSort>();
        if (depth == null)
        {
            depth = obj.AddComponent<PcgDepthSort>();
            depth.orderInRow = orderInRow;
            depth.standUp = standUp;
        }
        depth.map = CurrentMap;
        depth.Apply();
    }

    private void PlaceExit(Vector3 position)
    {
        if (exitPrefab != null)
        {
            exitObject = Instantiate(exitPrefab, position, exitPrefab.transform.rotation);
        }
        else
        {
            exitObject = CreateMarker("Exit", new Color(1f, 0.85f, 0.2f), 0.8f, 9, false);
            exitObject.transform.position = position;
            float size = 0.8f * CurrentMap.TileSpacing;
            exitObject.transform.localScale = new Vector3(size, size, size);
        }
        exitObject.name = "Exit";
        // The exit marks a spot on the ground, so it stays flat
        SortByDepth(exitObject, 1, false);
    }

    private void SetUpCamera()
    {
        if (!cameraFollowsPlayer || player == null) return;

        Camera cam = Camera.main != null ? Camera.main : FindAnyObjectByType<Camera>();
        if (cam == null)
        {
            PcgLog.Warning(PcgLog.Level, "No camera in the scene to follow the player.");
            return;
        }

        PcgCameraFollow follow = cam.GetComponent<PcgCameraFollow>();
        if (follow == null) follow = cam.gameObject.AddComponent<PcgCameraFollow>();
        follow.target = player.transform;
        follow.map = CurrentMap;
        follow.orthographicSize = cameraSize * CurrentMap.TileSpacing;
        follow.view = cameraView;
        follow.Apply();
        follow.SnapToTarget();
    }

    /// <summary>A plain coloured circle or square, for when no player or exit object is given.</summary>
    private static GameObject CreateMarker(string objectName, Color color, float size, int sortingOrder, bool circle)
    {
        const int Resolution = 64;
        Texture2D texture = new Texture2D(Resolution, Resolution, TextureFormat.RGBA32, false);
        texture.filterMode = FilterMode.Bilinear;
        float half = Resolution * 0.5f;
        for (int x = 0; x < Resolution; x++)
        {
            for (int y = 0; y < Resolution; y++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float edge = circle ? Mathf.Sqrt(dx * dx + dy * dy) : Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
                // A darker rim so the marker stands out on any tile
                Color c = edge > 1f ? Color.clear : (edge > 0.8f ? color * 0.5f : color);
                if (edge <= 1f) c.a = 1f;
                texture.SetPixel(x, y, c);
            }
        }
        texture.Apply();

        GameObject marker = new GameObject(objectName);
        SpriteRenderer sr = marker.AddComponent<SpriteRenderer>();
        sr.sprite = Sprite.Create(texture, new Rect(0, 0, Resolution, Resolution), new Vector2(0.5f, 0.5f), Resolution);
        sr.sortingOrder = sortingOrder;
        return marker;
    }

    private void OnGUI()
    {
        if (!showHud || CurrentLevelIndex < 0 || levels == null || CurrentLevelIndex >= levels.Count) return;

        string text = $"Level {CurrentLevelIndex + 1}/{levels.Count}: {levels[CurrentLevelIndex].DisplayName}";
        text += finished ? "\nAll levels completed!" : "\nReach the exit";
        if (restartKey != KeyCode.None) text += $"\n{restartKey}: build the level again";

        GUI.Box(new Rect(10, 10, 300, 70), GUIContent.none);
        GUI.Label(new Rect(18, 14, 290, 64), text);
    }
}
