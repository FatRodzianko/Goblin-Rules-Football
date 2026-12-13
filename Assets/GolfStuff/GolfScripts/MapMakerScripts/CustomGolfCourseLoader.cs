using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Linq;
using UnityEngine.Tilemaps;
using UnityEngine.SceneManagement;
using System.IO;

public class CustomGolfCourseLoader : SingletonInstance<CustomGolfCourseLoader>
{
    [SerializeField] SteamWorkshopCourseDownloader _steamWorkshopCourseDownloader;
    [Header("Default/Builtin Courses")]
    [SerializeField] AvailableCourses _builtinCourses;

    [Header("Custom Courses")]
    [SerializeField] bool _haveCustomCoursesBeenLoaded = false;
    [SerializeField] List<ScriptableCourse> _customCourses = new List<ScriptableCourse>();

    [Header("All Available Courses")]
    [SerializeField] AvailableCourses _allAvailableCourses;

    CourseDataConverter _courseDataConverter;

    public bool HaveCustomCoursesBeenLoaded
    {
        get
        {
            return _haveCustomCoursesBeenLoaded;
        }
    }
    public List<ScriptableCourse> CustomCourses
    {
        get
        {
            return _customCourses;
        }
    }
    public AvailableCourses AllAvailableCourses
    {
        get {
            return _allAvailableCourses;
        }
    }
    protected override void Awake()
    {
        base.Awake();
        _courseDataConverter = new CourseDataConverter();
    }
    private void Start()
    {
        SceneManager.activeSceneChanged += ChangedActiveScene;

    }
    private void OnDisable()
    {
        SceneManager.activeSceneChanged -= ChangedActiveScene;
    }
    private void ChangedActiveScene(Scene current, Scene next)
    {
        Debug.Log("CustomGolfCourseLoader: ChangedActiveScene: " + current.name + " to " + next.name);
        if (TitleScene.Is(next.name))
        {
            GetAllAvailableCourses(true);
        }
    }
    public void GetAllAvailableCourses(bool forceRecheck = false)
    {
        Debug.Log("GetAllAvailableCourses: forceRecheck: " + forceRecheck);
        if (!_haveCustomCoursesBeenLoaded || forceRecheck)
        {
            InitializeAllAvailableCourses();
            _steamWorkshopCourseDownloader.SyncSubscribedToCourses();
            AddBuiltinCourses();

            if (forceRecheck)
                _customCourses.Clear();

            LoadAllCustomCourses();
            
            AddCustomCourses();
            _haveCustomCoursesBeenLoaded = true;
        }        
        
    }
    void InitializeAllAvailableCourses()
    {
        //_allAvailableCourses = new AvailableCourses();
        _allAvailableCourses = ScriptableObject.CreateInstance<AvailableCourses>();
    }
    void AddBuiltinCourses()
    {
        if (_builtinCourses == null)
            return;
        if (_builtinCourses.Courses.Count <= 0)
            return;
        _allAvailableCourses.Courses.AddRange(_builtinCourses.Courses);
    }
    void AddCustomCourses()
    {
        if (_customCourses == null)
            return;
        if (_customCourses.Count <= 0)
            return;

        //_allAvailableCourses.Courses.AddRange(_customCourses);
        foreach (ScriptableCourse course in _customCourses)
        {
            if (_allAvailableCourses.Courses.Any(x => x.id == course.id))
            {
                Debug.Log("AddCustomCourses: Course with ID of: " + course.id + " is already in list of available courses. Skipping...");
                continue;
            }

            if (course.HolesInCourse.Length <= 0)
            {
                Debug.Log("UpdateCustomCourses: Custom Course with ID of: " + course.id + " does not have any holes. Skipping...");
                continue;
            }
            _allAvailableCourses.Courses.Add(course);
        }

    }

    public void LoadAllCustomCourses()
    {
        Debug.Log("LoadAllCustomCourses: ");
        GetAllCustomCourseFilePaths();        
    }

    void GetAllCustomCourseFilePaths()
    {
        List<string> filePathsForCourses = FileHandler.FindAllCustomCourses();
        Debug.Log("GetAllCustomCourse: " + filePathsForCourses.Count.ToString() + " course found in " + Application.persistentDataPath.ToString());
        LoadCoursesFromFilePath(filePathsForCourses);
    }
    void LoadCoursesFromFilePath(List<string> filePathsForCourses)
    {
        if (filePathsForCourses.Count <= 0)
            return;

        List<CourseData> coursesToLoad = new List<CourseData>();
        foreach (string filepath in filePathsForCourses)
        {
            Debug.Log("LoadCoursesFromFilePath: course found at: " + filepath);
            try
            {
                CourseData courseToLoad = FileHandler.ReadFromJSONFile<CourseData>(filepath, false);
                //courseNames.Add(courseToLoad.CourseName);
                if (courseToLoad != null)
                {
                    coursesToLoad.Add(courseToLoad);
                }
            }
            catch (Exception e)
            {
                Debug.Log("LoadCoursesFromFilePath: could not read file at: " + filepath + ". Error: " + e);
            }
        }
        AddValidCoursesToCustomCourseList(coursesToLoad);
    }
    void AddValidCoursesToCustomCourseList(List<CourseData> courses)
    {
        if (courses.Count <= 0)
            return;

        foreach (CourseData course in courses)
        {
            if (course.HolesInCourse.Count <= 0)
                continue;
            if (course.HolesInCourse.Count > CustomCourseLimits.MaxHolesPerCourse)
            {
                Debug.LogWarning("AddValidCoursesToCustomCourseList: course " + course.CourseId + " claims " + course.HolesInCourse.Count + " holes, past the limit of " + CustomCourseLimits.MaxHolesPerCourse + ". Skipping it.");
                continue;
            }
            if (course.HolesInCourse.Any(x => x.IsHoleCompleted == true))
            {
                Debug.Log("AddValidCoursesToCustomCourseList: Course with  with ID of: " + course.CourseId + " named: " + course.CourseName + " and has " + course.HolesInCourse.Count + " number of holes.");
                ScriptableCourse newCustomCourse = ScriptableObject.CreateInstance<ScriptableCourse>();
                newCustomCourse.id = course.CourseId;
                // don't add a course that has already been added?

                if (_allAvailableCourses.Courses.Any(x => x.id == newCustomCourse.id))
                {
                    Debug.Log("AddValidCoursesToCustomCourseList: Course with  with ID of: " + course.CourseId + " is already in _allAvailableCourses. Skipping...");
                    continue;
                }
                    
                if (_customCourses.Any(x => x.id == newCustomCourse.id))
                {
                    Debug.Log("AddValidCoursesToCustomCourseList: Course with  with ID of: " + course.CourseId + " is already in _customCourses. Skipping...");
                    continue;
                }

                // Drawn with TextMeshPro, and this one came out of somebody else's file
                newCustomCourse.CourseName = CustomCourseLimits.SanitizeCourseName(course.CourseName);

                newCustomCourse.HolesInCourse = _courseDataConverter.ConvertCompletedHoles(course).ToArray();
                newCustomCourse.IsCustomCourse = true;
                newCustomCourse.WorkshopID = course.WorkshopPublishedItemID;
                _customCourses.Add(newCustomCourse);
            }
        }
    }
    // Drop-in play. Builds a one hole course from the hole currently open in the map maker and makes
    // it available to a golf session like any other course, by the id the session asks for. Nothing
    // is written to disk, and the IsHoleCompleted filter that LoadAllCustomCourses applies is
    // deliberately skipped: the point is to test a hole that is not finished.
    public ScriptableCourse RegisterTemporaryCourse(HoleData hole, string courseName, string courseId)
    {
        if (hole == null || string.IsNullOrEmpty(courseId))
            return null;

        RemoveTemporaryCourse(courseId);

        if (_allAvailableCourses == null)
            GetAllAvailableCourses();

        ScriptableCourse tempCourse = ScriptableObject.CreateInstance<ScriptableCourse>();
        tempCourse.id = courseId;
        tempCourse.CourseName = courseName;
        tempCourse.IsCustomCourse = true;
        tempCourse.WorkshopID = 0;
        tempCourse.HolesInCourse = new ScriptableHole[] { _courseDataConverter.ConvertHole(hole, courseName) };

        _allAvailableCourses.Courses.Add(tempCourse);
        Debug.Log("RegisterTemporaryCourse: added temporary course " + courseName + " with id: " + courseId);
        return tempCourse;
    }
    public void RemoveTemporaryCourse(string courseId)
    {
        if (string.IsNullOrEmpty(courseId) || _allAvailableCourses == null)
            return;

        _allAvailableCourses.Courses.RemoveAll(x => x != null && x.id == courseId);
        _customCourses.RemoveAll(x => x != null && x.id == courseId);
    }
    public void DownloadNewCourse(ulong courseWorkshopID)
    {
        Debug.Log("DownloadNewCourse: " + courseWorkshopID);
        this._steamWorkshopCourseDownloader.DownloadNewCourse(courseWorkshopID);
    }
    public void LoadNewCustomCourse(string filePath)
    {
        if (!File.Exists(Application.persistentDataPath + "/" + filePath))
            return;
        Debug.Log("LoadNewCustomCourse: " + filePath);
        List<string> courseToLoad = new List<string> { filePath };
        LoadCoursesFromFilePath(courseToLoad);
        AddCustomCourses();
        GameObject.FindGameObjectWithTag("LocalNetworkPlayer").GetComponent<NetworkPlayer>().CustomCourseAdded();
    }
    public void NewCustomCourseFinishedDownloading()
    {   
        Debug.Log("NewCustomCourseFinishedDownloading: ");
        LoadAllCustomCourses();
        AddCustomCourses();
    }

}
