using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

// Turns map maker course data (CourseData / HoleData, as saved to JSON) into the ScriptableCourse and
// ScriptableHole objects the golf game plays. This is the only place that conversion happens: custom
// courses, drop-in play and the editor importer for official courses all go through it, so a hole
// plays the same whichever way it reached the game.
//
// Holds no Unity object of its own and touches no scene, so it runs in the editor as well as in play.
// Construct it from Awake or later, never from a field initializer: it loads from Resources.
public class CourseDataConverter
{
    const string GroundTileScriptablesPath = "MapMakerGolf/GroundTileScriptables";

    // The map maker's camera zoom is not saved per hole yet
    const float DefaultCameraZoom = 11f;

    readonly Dictionary<TileBase, MapMakerGroundTileBase> _tileBaseToMapMakerObject = new Dictionary<TileBase, MapMakerGroundTileBase>();
    readonly Dictionary<string, TileBase> _guidToTileBase = new Dictionary<string, TileBase>();

    public CourseDataConverter()
    {
        MapMakerGroundTileBase[] mapMakerTiles = Resources.LoadAll<MapMakerGroundTileBase>(GroundTileScriptablesPath);
        foreach (MapMakerGroundTileBase tile in mapMakerTiles)
        {
            if (_tileBaseToMapMakerObject.ContainsKey(tile.TileBase))
            {
                Debug.LogError("CourseDataConverter: Tilebase: " + tile.TileBase.name + " is already in use by: " + _tileBaseToMapMakerObject[tile.TileBase].name);
                continue;
            }
            _tileBaseToMapMakerObject.Add(tile.TileBase, tile);
            _guidToTileBase.Add(tile.Guid, tile.TileBase);
        }
    }

    // The holes a player can actually play: a hole the map maker has not marked complete lacks
    // the flag, the tee or the tee markers.
    public List<ScriptableHole> ConvertCompletedHoles(CourseData course)
    {
        List<ScriptableHole> holes = new List<ScriptableHole>();
        foreach (HoleData holeData in course.HolesInCourse)
        {
            if (!holeData.IsHoleCompleted)
                continue;

            holes.Add(ConvertHole(holeData, course.CourseName));
        }
        return holes;
    }

    public ScriptableHole ConvertHole(HoleData holeData, string courseName)
    {
        ScriptableHole newHole = ScriptableObject.CreateInstance<ScriptableHole>();

        newHole.HoleIndex = holeData.HoleIndex;
        newHole.CourseName = courseName;
        newHole.HolePar = holeData.HolePar;
        newHole.HolePositions = ShiftListOfPositions(new List<Vector3> { holeData.HolePosition });
        newHole.TeeOffLocation = ShiftSinglePosition(holeData.TeeOffLocation);
        newHole.TeeMarkerPositions = ShiftListOfPositions(holeData.TeeOffMarkerPositions);
        newHole.PolygonPoints = holeData.PolygonPoints;
        newHole.ZoomedOutPos = holeData.ZoomOutPosition;
        newHole.CameraZoomValue = DefaultCameraZoom;

        newHole.CourseAimPoints = GetCourseAimPoints(holeData.CourseAimPoints, holeData.HolePosition).ToArray();
        newHole.TeeOffAimPoint = newHole.CourseAimPoints[0];

        newHole.Tubes = new List<SavedTube>();
        newHole.MiniGolfPipes = new List<SavedMiniGolfPipe>();

        newHole.IsTeeOffChallenge = false;
        newHole.ClubToUse = "";
        newHole.IsMiniGolf = holeData.IsMiniGolf;

        newHole.CameraBoundingBoxPos = Vector3.zero;

        InitializeHoleSavedTileLists(newHole);
        ParseTileMapDataToSavedTilesAndSavedStuff(newHole, holeData.HoleTileMapData);
        return newHole;
    }

    // A saved marker is a cell coordinate; the game wants the middle of that cell.
    static List<Vector3> ShiftListOfPositions(List<Vector3> markerPositions)
    {
        List<Vector3> shiftedPositions = new List<Vector3>();
        foreach (Vector3 pos in markerPositions)
        {
            shiftedPositions.Add(ShiftSinglePosition(pos));
        }
        return shiftedPositions;
    }

    static Vector3 ShiftSinglePosition(Vector3 position)
    {
        return new Vector3(position.x + 0.5f, position.y + 0.5f, 0f);
    }

    static List<Vector3> GetCourseAimPoints(Vector3[] aimPoints, Vector3 holePosition)
    {
        List<Vector3> newAimpoints = new List<Vector3>();

        // A hole with no aim points has a null array, not an empty one, when it is handed over in
        // memory (drop-in). JsonUtility reads a saved one back as an empty array.
        if (aimPoints != null && aimPoints.Length > 0)
        {
            for (int i = 0; i < aimPoints.Length; i++)
            {
                // Cell centre, like the tee, the tee markers and the hole: without the shift an aim
                // lands on the corner where four tiles meet instead of on the object standing there.
                Vector3 shiftedAimPoint = ShiftSinglePosition(aimPoints[i]);
                if (newAimpoints.Contains(shiftedAimPoint))
                    continue;

                newAimpoints.Add(shiftedAimPoint);
            }
        }

        // The hole is always the last aim point, and guarantees there is at least one
        Vector3 shiftedHolePosition = ShiftSinglePosition(holePosition);
        if (!newAimpoints.Contains(shiftedHolePosition))
        {
            newAimpoints.Add(shiftedHolePosition);
        }

        return newAimpoints;
    }

    static void InitializeHoleSavedTileLists(ScriptableHole hole)
    {
        hole.GreenTiles = new List<SavedTile>();
        hole.FairwayTiles = new List<SavedTile>();
        hole.RoughTiles = new List<SavedTile>();
        hole.DeepRoughTiles = new List<SavedTile>();
        hole.SandTrapTiles = new List<SavedTile>();
        hole.WaterTrapTiles = new List<SavedTile>();
        hole.EdgesTiles = new List<SavedTile>();
        hole.DirectionTiles = new List<SavedTile>();
        hole.MiniGolfWallTiles = new List<SavedTile>();

        // Only filled in when the hole has something on its Object tilemap, but the game walks all
        // three whether it does or not, so a hole with no objects must still get empty lists.
        hole.SavedObstacles = new List<SavedObstacle>();
        hole.Statues = new List<SavedStatue>();
        hole.BalloonPowerUps = new List<SavedBalloonPowerUp>();
    }

    void ParseTileMapDataToSavedTilesAndSavedStuff(ScriptableHole hole, List<TilemapData> tileMapData)
    {
        foreach (TilemapData mapData in tileMapData)
        {
            if (mapData.tiles == null || mapData.tiles.Count <= 0)
                continue;

            // Every tilemap in TileMapReferenceHolder.AllMaps is saved, but only the ones named here
            // reach play: a new map maker tilemap needs its own branch.
            switch (mapData.key)
            {
                case "Green":
                    hole.GreenTiles = ConvertTileInfoToSavedTile(mapData.tiles);
                    break;
                case "Fairway":
                    hole.FairwayTiles = ConvertTileInfoToSavedTile(mapData.tiles);
                    break;
                case "Rough":
                    hole.RoughTiles = ConvertTileInfoToSavedTile(mapData.tiles);
                    break;
                case "Sand":
                    hole.SandTrapTiles = ConvertTileInfoToSavedTile(mapData.tiles);
                    break;
                case "Water":
                    hole.WaterTrapTiles = ConvertTileInfoToSavedTile(mapData.tiles);
                    break;
                case "DirectionTiles":
                    hole.DirectionTiles = ConvertTileInfoToSavedTile(mapData.tiles);
                    break;
                case "MiniGolfWalls":
                    hole.MiniGolfWallTiles = ConvertTileInfoToSavedTile(mapData.tiles);
                    break;
                case "Object":
                    GetObstaclesAndOthersFromTileInfo(hole, mapData.tiles);
                    break;
            }
        }
    }

    List<SavedTile> ConvertTileInfoToSavedTile(List<TileInfo> tiles)
    {
        List<SavedTile> newSavedTiles = new List<SavedTile>();

        int skippedTiles = 0;
        int outOfRangeTiles = 0;

        foreach (TileInfo tile in tiles)
        {
            // A course can name a tile this build doesn't have: an older save, or a workshop course
            // from a different version. Skip that tile rather than throw, which would abandon the
            // whole list of custom courses.
            if (!_guidToTileBase.ContainsKey(tile.GuidForTile))
            {
                skippedTiles++;
                continue;
            }

            // A tile far outside the playable area makes the tilemap allocate storage covering the
            // whole distance to it, which hangs the game on a file from anybody else.
            if (!CustomCourseLimits.IsTilePositionInRange(tile.position))
            {
                outOfRangeTiles++;
                continue;
            }

            SavedTile newTile = new SavedTile();
            newTile.TilePos = tile.position;
            newTile.MyTile = _guidToTileBase[tile.GuidForTile];
            newSavedTiles.Add(newTile);

            if (newSavedTiles.Count >= CustomCourseLimits.MaxTilesPerTileMap)
            {
                Debug.LogWarning("ConvertTileInfoToSavedTile: stopping at the limit of " + CustomCourseLimits.MaxTilesPerTileMap + " tiles for one tilemap.");
                break;
            }
        }

        if (skippedTiles > 0)
            Debug.LogWarning("ConvertTileInfoToSavedTile: skipped " + skippedTiles + " tile(s) whose guid is not in this build.");
        if (outOfRangeTiles > 0)
            Debug.LogWarning("ConvertTileInfoToSavedTile: skipped " + outOfRangeTiles + " tile(s) placed outside the allowed cell range.");

        return newSavedTiles;
    }

    void GetObstaclesAndOthersFromTileInfo(ScriptableHole hole, List<TileInfo> tiles)
    {
        List<SavedObstacle> obstacles = new List<SavedObstacle>();
        List<SavedStatue> statues = new List<SavedStatue>();
        List<SavedBalloonPowerUp> balloonPowerUps = new List<SavedBalloonPowerUp>();

        foreach (TileInfo tile in tiles)
        {
            if (!_guidToTileBase.TryGetValue(tile.GuidForTile, out TileBase tileBase))
                continue;
            if (!_tileBaseToMapMakerObject.TryGetValue(tileBase, out MapMakerGroundTileBase mapMakerGroundTileBase))
                continue;
            if (mapMakerGroundTileBase.GetType() != typeof(MapMakerObstacle))
                continue;

            MapMakerObstacle mapMakerObstacle = (MapMakerObstacle)mapMakerGroundTileBase;
            Vector3 position = ShiftSinglePosition(tile.position);

            switch (mapMakerObstacle.ObstacleType)
            {
                case ObstacleType.StatueGoodWeather:
                    statues.Add(new SavedStatue
                    {
                        StatuePosition = position,
                        StatueType = "good-weather",
                        StatueScriptableObstacle = mapMakerObstacle.ScriptableObstacle
                    });
                    break;
                case ObstacleType.StatueBadWeather:
                    statues.Add(new SavedStatue
                    {
                        StatuePosition = position,
                        StatueType = "bad-weather",
                        StatueScriptableObstacle = mapMakerObstacle.ScriptableObstacle
                    });
                    break;
                case ObstacleType.BalloonPowerUp:
                    // A blank height is picked at random when the balloon spawns
                    balloonPowerUps.Add(new SavedBalloonPowerUp
                    {
                        BalloonPosition = position,
                        BalloonHeight = "",
                        BalloonScriptableObstacle = mapMakerObstacle.ScriptableObstacle
                    });
                    break;
                case ObstacleType.Tree:
                    obstacles.Add(new SavedObstacle
                    {
                        ObstaclePos = position,
                        ObstacleScriptableObject = mapMakerObstacle.ScriptableObstacle
                    });
                    break;
            }
        }

        hole.SavedObstacles = obstacles;
        hole.Statues = statues;
        hole.BalloonPowerUps = balloonPowerUps;
    }
}
