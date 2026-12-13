using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using UnityEngine;

// The Golf cowboy. The server walks him in along a planned route, lets him smoke (standing, or leaning on a tree,
// tube or statue), and walks him back out once every human still playing the hole has seen him. Clients only
// draw him, report when their own golfer sees him, and send yeehaws.
// The root is his feet, so he sorts against trees and statues by where he stands; the sprite and animator sit
// on a child.
public class GolfCowboy : NetworkBehaviour
{
    [Header("Body")]
    [SerializeField] private Animator _animator;
    [SerializeField] private SpriteRenderer _renderer;
    [SerializeField] private Transform _cigaretteSmoke;
    [SerializeField] private ParticleSystem _exhaleSmoke;

    [Header("Smoking")]
    [Tooltip("After each exhale he holds still for a random time in this range before the next drag.")]
    [SerializeField] private float _minPuffPause = 10f;
    [SerializeField] private float _maxPuffPause = 15f;

    [Header("Yeehaw")]
    [SerializeField] private GameObject _yeehawText;
    [SerializeField] private TouchDownTextGradient _yeehawGradient;

    // The cowboy in the scene on this machine, or null.
    public static GolfCowboy Current { get; private set; }

    private readonly SyncVar<bool> _syncFacingLeft = new SyncVar<bool>(false);
    public bool FacingLeft { get => _syncFacingLeft.Value; private set => _syncFacingLeft.Value = value; }

    private static readonly int IsWalkingHash = Animator.StringToHash("isWalking");
    private static readonly int IsSmokingHash = Animator.StringToHash("isSmoking");
    private static readonly int IsLeaningHash = Animator.StringToHash("isLeaning");

    private const float ArriveDistance = 0.02f;
    private const float FacingDeadZone = 0.05f;
    private const float ViewportMargin = 0.02f;
    // A generous zoomed-in screen around the golfer's ball. The client checks the real camera view; the server
    // only rules out a claim from somewhere nobody could see him.
    private const float SeenHalfWidth = 34f;
    private const float SeenHalfHeight = 16f;
    private const float SeenReportInterval = 1f;

    private enum Phase { WalkingIn, Smoking, WalkingOut }

    // Server state.
    private Phase _phase;
    private List<Vector2> _path;
    private int _pathIndex;
    private float _walkSpeed;
    private bool _leans;
    private bool _facesLeftAtSpot;
    private Statue _leanStatue;
    private bool _leaveRequested;
    private bool _despawnRequested;
    // When the current pause after an exhale ends, or negative when he isn't pausing. The animator's speed syncs
    // to clients, so holding it at zero here holds him on every machine.
    private float _puffPauseEndsAt = -1f;
    private readonly HashSet<int> _seenBy = new HashSet<int>();
    private readonly HashSet<int> _yeehawedBy = new HashSet<int>();

    // Client state, for this machine's own golfer.
    private Camera _camera;
    private bool _seenAcknowledged;
    private float _lastSeenReportTime = float.NegativeInfinity;
    private bool _yeehawSent;
    private bool _yeehawReadyShown;

    private void Awake()
    {
        _syncFacingLeft.OnChange += OnFacingLeftChanged;
    }

    // Called on the server before Spawn, so the first position and facing arrive with the spawn.
    public void ServerSetUp(GolfCowboyRoute route, float walkSpeed)
    {
        _path = new List<Vector2>(route.Path);
        _pathIndex = 1;
        _walkSpeed = walkSpeed;
        _leans = route.Leans;
        _facesLeftAtSpot = route.FacesLeft;
        _leanStatue = route.LeanStatue;
        _phase = Phase.WalkingIn;
        transform.position = _path[0];
        if (_path.Count > 1)
            FacingLeft = _path[1].x < _path[0].x;
    }

    public override void OnStartServer()
    {
        base.OnStartServer();
        _animator.SetBool(IsWalkingHash, true);
    }

    public override void OnStartClient()
    {
        base.OnStartClient();
        Current = this;
        ApplyFacing(FacingLeft);
    }

    public override void OnStopClient()
    {
        base.OnStopClient();
        ShowYeehawReady(false);
        if (Current == this)
            Current = null;
    }

    private void Update()
    {
        if (IsServerInitialized)
            ServerUpdate();
        if (IsClientInitialized)
            ClientUpdate();
    }

    #region Server: walking and smoking
    private void ServerUpdate()
    {
        if (_despawnRequested)
            return;

        switch (_phase)
        {
            case Phase.WalkingIn:
                if (IsLeanStatueSmashed())
                {
                    StartLeaving();
                    return;
                }
                if (WalkAlongPath(1))
                    ArriveAtSpot();
                break;
            case Phase.Smoking:
                // The one thing that sends him off before everyone has seen him.
                if (IsLeanStatueSmashed())
                {
                    StartLeaving();
                    return;
                }
                // He has just exhaled, so a pause is as good a moment to go as the end of a drag.
                if (_puffPauseEndsAt >= 0f && (_leaveRequested || Time.time >= _puffPauseEndsAt))
                {
                    EndPuffPause();
                    if (_leaveRequested)
                        StartLeaving();
                }
                break;
            case Phase.WalkingOut:
                if (WalkAlongPath(-1))
                {
                    _despawnRequested = true;
                    ServerManager.Despawn(gameObject);
                }
                break;
        }
    }

    // Moves toward the next point in the given direction along the path. True once the last point is reached.
    private bool WalkAlongPath(int direction)
    {
        float step = _walkSpeed * Time.deltaTime;
        while (_pathIndex >= 0 && _pathIndex < _path.Count)
        {
            Vector2 position = transform.position;
            Vector2 target = _path[_pathIndex];
            Vector2 toTarget = target - position;
            if (Mathf.Abs(toTarget.x) > FacingDeadZone)
                FacingLeft = toTarget.x < 0f;

            float distance = toTarget.magnitude;
            if (distance > Mathf.Max(step, ArriveDistance))
            {
                transform.position = position + toTarget / distance * step;
                return false;
            }

            transform.position = target;
            step -= distance;
            _pathIndex += direction;
        }
        return true;
    }

    private void ArriveAtSpot()
    {
        _phase = Phase.Smoking;
        FacingLeft = _facesLeftAtSpot;
        _animator.SetBool(IsWalkingHash, false);
        _animator.SetBool(IsSmokingHash, true);
        _animator.SetBool(IsLeaningHash, _leans);
    }

    private bool IsLeanStatueSmashed()
    {
        return _leans && _leanStatue != null && _leanStatue.IsDestroyed;
    }

    // Asks him to go once he has finished the current puff. While still walking in, he smokes one puff first.
    [Server]
    public void ServerRequestLeave()
    {
        _leaveRequested = true;
    }

    // Takes him out of the scene at once, wherever he is. Used when the hole ends.
    [Server]
    public void ServerRemoveNow()
    {
        if (_despawnRequested)
            return;
        _despawnRequested = true;
        ServerManager.Despawn(gameObject);
    }

    private void EndPuffPause()
    {
        _puffPauseEndsAt = -1f;
        _animator.speed = 1f;
    }

    private void StartLeaving()
    {
        EndPuffPause();
        // Back the way he came: from the spot, the point before it; part way in, the point he last passed.
        _pathIndex = _phase == Phase.WalkingIn ? _pathIndex - 1 : _path.Count - 2;
        _phase = Phase.WalkingOut;
        // Any State holds him in the lean while this is set, so it goes first.
        _animator.SetBool(IsLeaningHash, false);
        _animator.SetBool(IsSmokingHash, false);
        _animator.SetBool(IsWalkingHash, true);
    }

    // Animation event, relayed from the body, at the end of each smoking loop.
    public void OnEndOfOneWait()
    {
        if (!IsServerInitialized || _phase != Phase.Smoking)
            return;
        if (_leaveRequested)
            StartLeaving();
    }

    // Animation event, relayed from the body. The particles play on every machine; the server then holds him on
    // the exhale for a while, so he doesn't smoke without a break.
    public void OnExhaleSmoke()
    {
        if (_exhaleSmoke != null)
            _exhaleSmoke.Play();

        if (!IsServerInitialized || _phase != Phase.Smoking || _leaveRequested)
            return;
        _puffPauseEndsAt = Time.time + Random.Range(_minPuffPause, _maxPuffPause);
        _animator.speed = 0f;
    }
    #endregion

    #region Server: who has seen him
    public bool ServerHasBeenSeenBy(GolfPlayerTopDown golfer)
    {
        return golfer != null && _seenBy.Contains(golfer.ObjectId);
    }

    // Whether a claim from this golfer can count: a human, in their own turn, with the cowboy near their ball.
    private bool ServerCanGolferSeeMe(GolfPlayerTopDown golfer)
    {
        if (golfer == null || golfer.IsBot || !golfer.IsPlayersTurn || golfer.MyBall == null)
            return false;

        Vector2 offset = (Vector2)transform.position - (Vector2)golfer.MyBall.transform.position;
        return Mathf.Abs(offset.x) <= SeenHalfWidth && Mathf.Abs(offset.y) <= SeenHalfHeight;
    }

    [ServerRpc(RequireOwnership = false)]
    private void CmdGolferSawMe(GolfPlayerTopDown golfer, NetworkConnection sender = null)
    {
        if (golfer == null || golfer.Owner != sender)
            return;
        if (!ServerCanGolferSeeMe(golfer))
            return;

        _seenBy.Add(golfer.ObjectId);
        TargetSeenAcknowledged(sender);
    }

    [TargetRpc]
    private void TargetSeenAcknowledged(NetworkConnection connection)
    {
        _seenAcknowledged = true;
    }

    [ServerRpc(RequireOwnership = false)]
    private void CmdYeehaw(GolfPlayerTopDown golfer, NetworkConnection sender = null)
    {
        if (golfer == null || golfer.Owner != sender)
            return;
        if (!ServerCanGolferSeeMe(golfer))
            return;
        if (!_yeehawedBy.Add(golfer.ObjectId))
            return;

        _seenBy.Add(golfer.ObjectId);
        RpcYeehaw(SoundManager.instance != null ? SoundManager.instance.PickRandomClipIndex("yeehaw") : 0);
        TargetYeehawGiven(sender);
    }
    #endregion

    #region Clients
    private void ClientUpdate()
    {
        GolfPlayerTopDown golfer = LocalGolfer();
        bool canSee = CanLocalGolferSeeMe(golfer);
        ShowYeehawReady(canSee && !_yeehawSent && golfer.CanYeehaw);

        if (_seenAcknowledged || !canSee)
            return;
        if (Time.time < _lastSeenReportTime + SeenReportInterval)
            return;

        _lastSeenReportTime = Time.time;
        CmdGolferSawMe(golfer);
    }

    // Pulses this machine's change-club prompt while a yeehaw would land.
    private void ShowYeehawReady(bool ready)
    {
        if (ready == _yeehawReadyShown)
            return;
        GolfPlayerTopDown golfer = LocalGolfer();
        if (golfer == null)
            return;
        _yeehawReadyShown = ready;
        golfer.ShowYeehawReady(ready);
    }

    private static GolfPlayerTopDown LocalGolfer()
    {
        GameplayManagerTopDownGolf manager = GameplayManagerTopDownGolf.instance;
        return manager != null ? manager.LocalGolfPlayer : null;
    }

    // This machine's human golfer, in their turn, with the aim confirmed, and the cowboy on their screen.
    private bool CanLocalGolferSeeMe(GolfPlayerTopDown golfer)
    {
        if (golfer == null || !golfer.IsLocalHuman || !golfer.IsPlayersTurn || !golfer.IsHoldingConfirmedAim)
            return false;
        return IsOnScreen();
    }

    private bool IsOnScreen()
    {
        if (_camera == null)
            _camera = Camera.main;
        if (_camera == null || _renderer == null)
            return false;

        Vector3 viewport = _camera.WorldToViewportPoint(_renderer.bounds.center);
        return viewport.x > ViewportMargin && viewport.x < 1f - ViewportMargin
            && viewport.y > ViewportMargin && viewport.y < 1f - ViewportMargin;
    }

    // The yeehaw press from this machine's golfer. Does nothing unless he is on their screen.
    public void LocalTryYeehaw(GolfPlayerTopDown golfer)
    {
        if (!IsClientInitialized || _yeehawSent)
            return;
        if (!CanLocalGolferSeeMe(golfer))
            return;

        _yeehawSent = true;
        ShowYeehawReady(false);
        CmdYeehaw(golfer);
    }

    [ObserversRpc]
    private void RpcYeehaw(int yeehawClip)
    {
        if (_yeehawText != null && !_yeehawText.activeInHierarchy)
        {
            _yeehawText.SetActive(true);
            if (_yeehawGradient != null)
                _yeehawGradient.ActivateYeehawGradient();
        }
        if (SoundManager.instance != null)
            SoundManager.instance.PlaySound("yeehaw", yeehawClip, 1.0f);
    }

    [TargetRpc]
    private void TargetYeehawGiven(NetworkConnection connection)
    {
        if (SteamAchievementManager.instance != null)
            SteamAchievementManager.instance.YeehawGiven();
    }
    #endregion

    #region Facing
    // Runs before OnStartClient for the value set before Spawn, so it touches nothing but his own parts.
    private void OnFacingLeftChanged(bool previous, bool next, bool asServer)
    {
        ApplyFacing(next);
    }

    private void ApplyFacing(bool faceLeft)
    {
        if (_renderer != null)
            _renderer.flipX = faceLeft;

        Vector3 smokeScale = new Vector3(faceLeft ? -1f : 1f, 1f, 1f);
        if (_cigaretteSmoke != null)
            _cigaretteSmoke.localScale = smokeScale;
        if (_exhaleSmoke != null)
            _exhaleSmoke.transform.localScale = smokeScale;
    }
    #endregion
}
