using FishNet;
using FishNet.Object;
using UnityEngine;
using UnityEngine.SceneManagement;

// Decides when the Golf cowboy comes and goes. Server-side only; sits in the golf gameplay scene.
// Once per match he visits one hole: after that hole's first tee shot he walks in to a spot near the cup, and he
// leaves once every human still playing the hole has seen him. He is removed outright when the hole ends.
public class GolfCowboyDirector : MonoBehaviour
{
    [SerializeField] private NetworkObject _cowboyPrefab;

    [Header("Walking")]
    [SerializeField] private float _walkSpeed = 3.5f;

    [Header("Spot")]
    [Tooltip("Chance he leans on a tree, tube or statue when one is in reach of the cup.")]
    [SerializeField, Range(0f, 1f)] private float _leanChance = 0.5f;
    [SerializeField] private float _ringMin = 3f;
    [SerializeField] private float _ringMax = 16f;
    [Tooltip("Tried when nothing in the normal ring works.")]
    [SerializeField] private float _fallbackRingMax = 24f;

    [Header("Testing")]
    [Tooltip("Always visit the course's first hole instead of a random one.")]
    [SerializeField] private bool _alwaysFirstHole = true;
    [SerializeField] private bool _drawGizmos = true;

    private int _cowboyHoleIndex = -1;
    private bool _cameThisMatch;
    private GolfCowboy _cowboy;
    private GolfCowboyRoute _lastRoute;

    private void OnEnable()
    {
        GameplayManagerTopDownGolf.ServerFirstTeeShotTaken += OnFirstTeeShotTaken;
        GameplayManagerTopDownGolf.ServerTurnPrompting += OnTurnPrompting;
        GameplayManagerTopDownGolf.ServerHoleEnding += OnHoleEnding;
    }

    private void OnDisable()
    {
        GameplayManagerTopDownGolf.ServerFirstTeeShotTaken -= OnFirstTeeShotTaken;
        GameplayManagerTopDownGolf.ServerTurnPrompting -= OnTurnPrompting;
        GameplayManagerTopDownGolf.ServerHoleEnding -= OnHoleEnding;
    }

    private void OnFirstTeeShotTaken()
    {
        if (!InstanceFinder.IsServerStarted || _cameThisMatch || _cowboyPrefab == null)
            return;
        GameplayManagerTopDownGolf manager = GameplayManagerTopDownGolf.instance;
        if (manager == null || manager.IsTeeOffChallenge || MapMakerDropInSession.IsActive)
            return;
        if (manager.CurrentCourse == null || manager.CurrentHoleInCourse == null)
            return;

        if (_cowboyHoleIndex < 0)
        {
            int holeCount = manager.CurrentCourse.HolesInCourse.Length;
            _cowboyHoleIndex = _alwaysFirstHole ? manager.CurrentHoleIndex : Random.Range(manager.CurrentHoleIndex, holeCount);
        }
        if (manager.CurrentHoleIndex != _cowboyHoleIndex)
            return;

        if (TrySpawn(manager))
            _cameThisMatch = true;
        else
            _cowboyHoleIndex++;
    }

    private bool TrySpawn(GameplayManagerTopDownGolf manager)
    {
        GolfCowboyRoute.Settings settings = new GolfCowboyRoute.Settings
        {
            RingMin = _ringMin,
            RingMax = _ringMax,
            FallbackRingMax = _fallbackRingMax,
            LeanChance = _leanChance,
            LayerMask = LayerMask.GetMask("golfEnvironmentObstacles", "walls"),
        };
        if (!GolfCowboyRoute.TryPlan(manager.TileMapMangerObject, manager.CurrentHoleInCourse.IsMiniGolf, manager.HolePositions, settings, out GolfCowboyRoute route))
            return false;

        _lastRoute = route;
        NetworkObject cowboyObject = Instantiate(_cowboyPrefab, route.Path[0], Quaternion.identity);
        // Golf's observers are scene-based, so he has to be in the gameplay scene, not whichever scene is active.
        SceneManager.MoveGameObjectToScene(cowboyObject.gameObject, gameObject.scene);
        _cowboy = cowboyObject.GetComponent<GolfCowboy>();
        _cowboy.ServerSetUp(route, _walkSpeed);
        InstanceFinder.ServerManager.Spawn(cowboyObject);
        return true;
    }

    // Every turn change: once each human still playing the hole has seen him, he goes.
    private void OnTurnPrompting()
    {
        if (_cowboy == null || !_cowboy.IsServerInitialized)
            return;
        GameplayManagerTopDownGolf manager = GameplayManagerTopDownGolf.instance;
        if (manager == null)
            return;

        // Struck by lightning or over the stroke limit takes a golfer out of GolfPlayers for the rest of the hole.
        foreach (GolfPlayerTopDown golfer in manager.GolfPlayers)
        {
            if (golfer == null || !golfer.IsSpawned || golfer.IsBot)
                continue;
            if (golfer.MyBall != null && golfer.MyBall.IsInHole)
                continue;
            if (!_cowboy.ServerHasBeenSeenBy(golfer))
                return;
        }
        _cowboy.ServerRequestLeave();
    }

    private void OnHoleEnding()
    {
        if (_cowboy != null && _cowboy.IsServerInitialized)
            _cowboy.ServerRemoveNow();
        _cowboy = null;
    }

    private void OnDrawGizmos()
    {
        if (!_drawGizmos || !Application.isPlaying)
            return;

        Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.8f);
        foreach (Vector2 spot in GolfCowboyRoute.DebugPlainCandidates)
            Gizmos.DrawWireCube(spot, Vector3.one * 0.5f);
        Gizmos.color = new Color(1f, 0.5f, 0f, 1f);
        foreach (Vector2 spot in GolfCowboyRoute.DebugLeanCandidates)
            Gizmos.DrawWireSphere(spot, 0.4f);

        if (_lastRoute == null || _lastRoute.Path == null)
            return;
        Gizmos.color = Color.yellow;
        for (int i = 1; i < _lastRoute.Path.Count; i++)
            Gizmos.DrawLine(_lastRoute.Path[i - 1], _lastRoute.Path[i]);
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(_lastRoute.Spot, 0.7f);
    }
}
