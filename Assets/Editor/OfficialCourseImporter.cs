#if UNITY_EDITOR

using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

// Turns a course saved by the map maker into an official course: a ScriptableCourse plus one
// ScriptableHole per finished hole, saved as assets the same way Forest and MiniGolf are, and
// listed in the built-in AvailableCourses.
//
// The map maker JSON stays the master copy. Re-importing the same file updates the existing assets
// in place, so their GUIDs - and with them the course id lobbies sync - never change. A re-import
// overwrites only what the map maker makes and keeps what can only be added in the editor (see
// MergeMapMakerFields), so tubes, pipes, deep rough and the like survive it.
public static class OfficialCourseImporter
{
    // Where the old TileMapManager Load Map / Save Map buttons read and write holes, named
    // <course>_<hole index>, so imported holes can be opened there to add editor-only features.
    public const string HolesFolder = "Assets/Resources/Holes";
    public const string CoursesFolder = "Assets/GolfStuff/GolfCourses";
    public const string AvailableCoursesPath = CoursesFolder + "/AvailableCourses.asset";

    const string MapMakerTilesPath = "MapMakerGolf/GroundTileScriptables";

    public class HoleEntry
    {
        public string AssetPath;
        public ScriptableHole ExistingHole;
        public ScriptableHole ConvertedHole;
    }

    public class ImportPlan
    {
        public string SourcePath;
        public string SourceCourseId;
        public string CourseName;
        public string FileSafeName;
        public string CourseAssetPath;
        public ScriptableCourse ExistingCourse;
        public readonly List<HoleEntry> Holes = new List<HoleEntry>();
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Notes = new List<string>();

        public bool CanImport => Errors.Count == 0;
    }

    [MenuItem("Tools/Golf/Import Map Maker Course as Official...")]
    static void ImportFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorUtility.DisplayDialog("Import course", "Stop play mode before importing a course.", "OK");
            return;
        }

        string jsonPath = EditorUtility.OpenFilePanel("Map maker course to import", Application.persistentDataPath, "json");
        if (string.IsNullOrEmpty(jsonPath))
            return;

        ImportPlan plan = PlanImport(jsonPath);
        if (!plan.CanImport)
        {
            DestroyConvertedHoles(plan);
            EditorUtility.DisplayDialog("Import course", "Nothing was imported.\n\n" + string.Join("\n", plan.Errors), "OK");
            return;
        }

        bool alreadyListed = plan.ExistingCourse != null && IsInAvailableCourses(plan.ExistingCourse);
        string question = (plan.ExistingCourse != null ? "Update" : "Create") + " the official course '" + plan.CourseName + "' with "
            + plan.Holes.Count + " hole(s)?\n\n" + DescribePlan(plan);
        if (!EditorUtility.DisplayDialog("Import course", question, plan.ExistingCourse != null ? "Update" : "Create", "Cancel"))
        {
            DestroyConvertedHoles(plan);
            return;
        }

        bool addToList = !alreadyListed && EditorUtility.DisplayDialog("Import course",
            "Add '" + plan.CourseName + "' to the end of the built-in course list, so it shows up in the game?", "Add", "Not now");

        ScriptableCourse course = WriteImport(plan, addToList);
        Selection.activeObject = course;
        EditorGUIUtility.PingObject(course);
        Debug.Log("OfficialCourseImporter: imported '" + plan.CourseName + "' from " + plan.SourcePath + "\n" + DescribePlan(plan));
    }

    // Reads and converts the file and works out every asset it would touch, writing nothing. The
    // converted holes are unsaved instances: WriteImport consumes them, anything else must pass the
    // plan to DestroyConvertedHoles.
    public static ImportPlan PlanImport(string jsonPath)
    {
        ImportPlan plan = new ImportPlan();
        plan.SourcePath = jsonPath;

        CourseData courseData = null;
        try
        {
            courseData = FileHandler.ReadFromJSONFile<CourseData>(jsonPath, false);
        }
        catch (System.Exception e)
        {
            plan.Errors.Add("Could not read the file: " + e.Message);
            return plan;
        }
        if (courseData == null || courseData.HolesInCourse == null)
        {
            plan.Errors.Add("The file is empty, too large, or not a map maker course.");
            return plan;
        }
        if (string.IsNullOrEmpty(courseData.CourseId))
        {
            plan.Errors.Add("The course has no CourseId, so a later re-import could not find it again.");
            return plan;
        }

        plan.SourceCourseId = courseData.CourseId;
        plan.CourseName = CustomCourseLimits.SanitizeCourseName(courseData.CourseName);
        plan.FileSafeName = MakeFileSafe(plan.CourseName);
        if (string.IsNullOrEmpty(plan.FileSafeName))
        {
            plan.Errors.Add("The course name '" + courseData.CourseName + "' has no letters or digits to name its files with.");
            return plan;
        }

        plan.CourseAssetPath = CoursesFolder + "/" + plan.FileSafeName + ".asset";
        if (AssetExists(plan.CourseAssetPath))
        {
            ScriptableCourse existing = AssetDatabase.LoadAssetAtPath<ScriptableCourse>(plan.CourseAssetPath);
            if (existing == null || existing.ImportedFromCourseId != courseData.CourseId)
            {
                plan.Errors.Add(plan.CourseAssetPath + " already exists and was not imported from this map maker course. Rename the course in the map maker.");
                return plan;
            }
            plan.ExistingCourse = existing;
        }

        int incompleteHoles = 0;
        foreach (HoleData holeData in courseData.HolesInCourse)
        {
            if (!holeData.IsHoleCompleted)
                incompleteHoles++;
        }
        if (incompleteHoles > 0)
            plan.Notes.Add(incompleteHoles + " unfinished hole(s) skipped: the map maker has not marked them complete.");

        CourseDataConverter converter = new CourseDataConverter();
        List<ScriptableHole> convertedHoles = converter.ConvertCompletedHoles(courseData);
        if (convertedHoles.Count == 0)
        {
            plan.Errors.Add("The course has no finished holes.");
            return plan;
        }

        HashSet<int> seenHoleIndexes = new HashSet<int>();
        foreach (ScriptableHole converted in convertedHoles)
        {
            converted.CourseName = plan.CourseName;
            string holePath = HolesFolder + "/" + plan.FileSafeName + "_" + converted.HoleIndex + ".asset";
            HoleEntry entry = new HoleEntry { AssetPath = holePath, ConvertedHole = converted };
            plan.Holes.Add(entry);

            if (!seenHoleIndexes.Add(converted.HoleIndex))
            {
                plan.Errors.Add("Two finished holes share hole index " + converted.HoleIndex + ", so they would share " + holePath + ".");
                continue;
            }

            if (AssetExists(holePath))
            {
                ScriptableHole existingHole = AssetDatabase.LoadAssetAtPath<ScriptableHole>(holePath);
                if (existingHole == null || !CourseContains(plan.ExistingCourse, existingHole))
                {
                    plan.Errors.Add(holePath + " already exists and does not belong to this imported course.");
                    continue;
                }
                entry.ExistingHole = existingHole;
            }
        }

        if (plan.ExistingCourse != null && plan.ExistingCourse.HolesInCourse != null)
        {
            foreach (ScriptableHole oldHole in plan.ExistingCourse.HolesInCourse)
            {
                if (oldHole == null)
                    continue;
                string oldPath = AssetDatabase.GetAssetPath(oldHole);
                if (!plan.Holes.Exists(h => h.AssetPath == oldPath))
                    plan.Notes.Add(oldPath + " is no longer in the course and was left on disk. Delete it if it is not needed: everything in Resources ships.");
            }
        }

        return plan;
    }

    public static ScriptableCourse WriteImport(ImportPlan plan, bool addToAvailableCourses)
    {
        HashSet<ScriptableObstacle> mapMakerObstacles = LoadMapMakerTreeObstacles();
        List<ScriptableHole> holesInCourse = new List<ScriptableHole>();

        foreach (HoleEntry entry in plan.Holes)
        {
            if (entry.ExistingHole != null)
            {
                MergeMapMakerFields(entry.ExistingHole, entry.ConvertedHole, mapMakerObstacles);
                EditorUtility.SetDirty(entry.ExistingHole);
                Object.DestroyImmediate(entry.ConvertedHole);
                entry.ConvertedHole = null;
                holesInCourse.Add(entry.ExistingHole);
            }
            else
            {
                entry.ConvertedHole.name = Path.GetFileNameWithoutExtension(entry.AssetPath);
                AssetDatabase.CreateAsset(entry.ConvertedHole, entry.AssetPath);
                holesInCourse.Add(entry.ConvertedHole);
            }
        }

        ScriptableCourse course = plan.ExistingCourse;
        if (course == null)
        {
            course = ScriptableObject.CreateInstance<ScriptableCourse>();
            course.name = plan.FileSafeName;
            AssetDatabase.CreateAsset(course, plan.CourseAssetPath);
        }

        // The id lobbies sync is the course asset's GUID, the same as Forest's. ScriptableObjectId's
        // inspector drawer would rewrite any other value the first time the asset is selected.
        course.id = AssetDatabase.AssetPathToGUID(plan.CourseAssetPath);
        course.CourseName = plan.CourseName;
        course.HolesInCourse = holesInCourse.ToArray();
        course.AddressablePath = "";
        course.IsCustomCourse = false;
        course.WorkshopID = 0;
        course.SetImportedFromCourseId(plan.SourceCourseId);
        EditorUtility.SetDirty(course);

        if (addToAvailableCourses)
            AddToAvailableCourses(course);

        AssetDatabase.SaveAssets();
        return course;
    }

    // Copies onto an imported hole everything the map maker owns, and leaves alone what only the
    // editor can add: deep rough and edge tiles, tubes, mini golf pipes, obstacles the map maker
    // cannot place (hoops and the like), camera zoom and box position, and the tee-off challenge
    // settings. A balloon keeps a height set in the editor while it stays on the same spot.
    public static void MergeMapMakerFields(ScriptableHole target, ScriptableHole converted, HashSet<ScriptableObstacle> mapMakerObstacles)
    {
        target.HoleIndex = converted.HoleIndex;
        target.CourseName = converted.CourseName;
        target.HolePar = converted.HolePar;
        target.IsMiniGolf = converted.IsMiniGolf;

        target.HolePositions = converted.HolePositions;
        target.TeeOffLocation = converted.TeeOffLocation;
        target.TeeMarkerPositions = converted.TeeMarkerPositions;
        target.TeeOffAimPoint = converted.TeeOffAimPoint;
        target.CourseAimPoints = converted.CourseAimPoints;
        target.PolygonPoints = converted.PolygonPoints;
        target.ZoomedOutPos = converted.ZoomedOutPos;

        target.GreenTiles = converted.GreenTiles;
        target.FairwayTiles = converted.FairwayTiles;
        target.RoughTiles = converted.RoughTiles;
        target.SandTrapTiles = converted.SandTrapTiles;
        target.WaterTrapTiles = converted.WaterTrapTiles;
        target.DirectionTiles = converted.DirectionTiles;
        target.MiniGolfWallTiles = converted.MiniGolfWallTiles;

        target.Statues = converted.Statues;
        target.BalloonPowerUps = KeepBalloonHeights(target.BalloonPowerUps, converted.BalloonPowerUps);

        List<SavedObstacle> obstacles = new List<SavedObstacle>(converted.SavedObstacles);
        if (target.SavedObstacles != null)
        {
            foreach (SavedObstacle obstacle in target.SavedObstacles)
            {
                if (obstacle.ObstacleScriptableObject != null && !mapMakerObstacles.Contains(obstacle.ObstacleScriptableObject))
                    obstacles.Add(obstacle);
            }
        }
        target.SavedObstacles = obstacles;
    }

    static List<SavedBalloonPowerUp> KeepBalloonHeights(List<SavedBalloonPowerUp> oldBalloons, List<SavedBalloonPowerUp> newBalloons)
    {
        if (oldBalloons == null)
            return newBalloons;

        foreach (SavedBalloonPowerUp balloon in newBalloons)
        {
            SavedBalloonPowerUp old = oldBalloons.Find(b => b.BalloonPosition == balloon.BalloonPosition);
            if (old != null && !string.IsNullOrEmpty(old.BalloonHeight))
                balloon.BalloonHeight = old.BalloonHeight;
        }
        return newBalloons;
    }

    // The obstacles a map maker course can hold in SavedObstacles. Statues and balloons have their
    // own lists, so only trees end up here.
    public static HashSet<ScriptableObstacle> LoadMapMakerTreeObstacles()
    {
        HashSet<ScriptableObstacle> obstacles = new HashSet<ScriptableObstacle>();
        foreach (MapMakerObstacle mapMakerObstacle in Resources.LoadAll<MapMakerObstacle>(MapMakerTilesPath))
        {
            if (mapMakerObstacle.ObstacleType == ObstacleType.Tree && mapMakerObstacle.ScriptableObstacle != null)
                obstacles.Add(mapMakerObstacle.ScriptableObstacle);
        }
        return obstacles;
    }

    public static void DestroyConvertedHoles(ImportPlan plan)
    {
        foreach (HoleEntry entry in plan.Holes)
        {
            if (entry.ConvertedHole != null && !AssetDatabase.Contains(entry.ConvertedHole))
                Object.DestroyImmediate(entry.ConvertedHole);
            entry.ConvertedHole = null;
        }
    }

    public static string DescribePlan(ImportPlan plan)
    {
        StringBuilder text = new StringBuilder();
        text.AppendLine("Course: " + plan.CourseAssetPath + (plan.ExistingCourse != null ? " (update)" : " (new)"));
        foreach (HoleEntry entry in plan.Holes)
            text.AppendLine("Hole: " + entry.AssetPath + (entry.ExistingHole != null ? " (update)" : " (new)"));
        foreach (string note in plan.Notes)
            text.AppendLine(note);
        foreach (string error in plan.Errors)
            text.AppendLine("Error: " + error);
        return text.ToString();
    }

    static void AddToAvailableCourses(ScriptableCourse course)
    {
        AvailableCourses list = AssetDatabase.LoadAssetAtPath<AvailableCourses>(AvailableCoursesPath);
        if (list == null)
        {
            Debug.LogWarning("OfficialCourseImporter: no AvailableCourses at " + AvailableCoursesPath + ". Add the course to the list by hand.");
            return;
        }
        if (list.Courses.Contains(course))
            return;

        SerializedObject serializedList = new SerializedObject(list);
        SerializedProperty courses = serializedList.FindProperty("_availableCourses");
        courses.arraySize++;
        courses.GetArrayElementAtIndex(courses.arraySize - 1).objectReferenceValue = course;
        serializedList.ApplyModifiedPropertiesWithoutUndo();
    }

    static bool IsInAvailableCourses(ScriptableCourse course)
    {
        AvailableCourses list = AssetDatabase.LoadAssetAtPath<AvailableCourses>(AvailableCoursesPath);
        return list != null && list.Courses.Contains(course);
    }

    static bool CourseContains(ScriptableCourse course, ScriptableHole hole)
    {
        return course != null && course.HolesInCourse != null && System.Array.IndexOf(course.HolesInCourse, hole) >= 0;
    }

    static bool AssetExists(string assetPath)
    {
        return !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(assetPath, AssetPathToGUIDOptions.OnlyExistingAssets));
    }

    // Matches the style of the built-in names (Forest_1, MiniGolf_3): no spaces, nothing a file or a
    // Resources.Load path would trip over.
    static string MakeFileSafe(string courseName)
    {
        return Regex.Replace(courseName ?? "", "[^A-Za-z0-9_-]", "");
    }
}

#endif
