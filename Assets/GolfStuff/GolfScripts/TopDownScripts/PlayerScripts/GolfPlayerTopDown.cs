using Cinemachine;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Managing;
using FishNet.Object.Synchronizing;
using FishNet;
using TMPro;
using UnityEngine.UI;
using System.Threading;
using UnityEngine.InputSystem;
//using Mirror;

public class GolfPlayerTopDown : NetworkBehaviour
{
    [Header("Player Info")]
    // A bot is owned by the host, so IsOwner alone is true on the host for both the host's own golfer and every
    // bot. Set before Spawn, and declared first so it is in place before any other value's hook runs.
    private readonly SyncVar<bool> _syncIsBot = new SyncVar<bool>();
    public bool IsBot { get => _syncIsBot.Value; set => _syncIsBot.Value = value; }
    // How well a bot plays. Set before Spawn from its lobby player; meaningless for a person.
    private readonly SyncVar<GolfBotDifficulty> _syncBotDifficulty = new SyncVar<GolfBotDifficulty>(GolfBotDifficulty.Medium);
    public GolfBotDifficulty BotDifficulty { get => _syncBotDifficulty.Value; set => _syncBotDifficulty.Value = value; }
    // The golfer a person at this machine controls. Anything machine-wide - the shared controls, this
    // machine's camera, its local-player slot, owner-only UI - belongs to this golfer and never to a bot.
    public bool IsLocalHuman => this.IsOwner && !this.IsBot;
    private readonly SyncVar<string> _syncPlayerName = new SyncVar<string>("Player1");
    public string PlayerName { get => _syncPlayerName.Value; set => _syncPlayerName.Value = value; }
    public GolfPlayerScore PlayerScore;
    [SerializeField] Canvas _playerCanvas;
    [SerializeField] PlayerUIMessage _playerUIMessage;
    private readonly SyncVar<bool> _syncIsGameLeader = new SyncVar<bool>();
    public bool IsGameLeader { get => _syncIsGameLeader.Value; set => _syncIsGameLeader.Value = value; }
    private readonly SyncVar<int> _syncOwnerNetId = new SyncVar<int>();
    public int OwnerNetId { get => _syncOwnerNetId.Value; set => _syncOwnerNetId.Value = value; }
    private readonly SyncVar<int> _syncConnectionId = new SyncVar<int>(-99);
    public int ConnectionId { get => _syncConnectionId.Value; set => _syncConnectionId.Value = value; }
    [SerializeField] TextMeshPro _playerNameText;

    [Header("Favor of the Gods")]
    private readonly SyncVar<int> _syncFavorWeather = new SyncVar<int>();
    public int FavorWeather { get => _syncFavorWeather.Value; set => _syncFavorWeather.Value = value; }
    private readonly SyncVar<int> _syncFavorWind = new SyncVar<int>();
    public int FavorWind { get => _syncFavorWind.Value; set => _syncFavorWind.Value = value; }
    private readonly SyncVar<float> _syncAccuracyFavorModifier = new SyncVar<float>(1.0f);
    public float AccuracyFavorModifier { get => _syncAccuracyFavorModifier.Value; set => _syncAccuracyFavorModifier.Value = value; }
    private readonly SyncVar<float> _syncDistanceFavorModifier = new SyncVar<float>(1.0f);
    public float DistanceFavorModifier { get => _syncDistanceFavorModifier.Value; set => _syncDistanceFavorModifier.Value = value; }


    [Header("Golf Ball Stuff")]
    [SerializeField] GameObject _golfBallPrefab;
    private readonly SyncVar<int> _myBallNetId = new SyncVar<int>();
    [SerializeField] public GolfBallTopDown MyBall;
    private readonly SyncVar<float> _syncDistanceToHole = new SyncVar<float>();
    public float DistanceToHole { get => _syncDistanceToHole.Value; set => _syncDistanceToHole.Value = value; }
    private readonly SyncVar<int> _syncNumberOfBallsSpawnedForClient = new SyncVar<int>();
    public int NumberOfBallsSpawnedForClient { get => _syncNumberOfBallsSpawnedForClient.Value; set => _syncNumberOfBallsSpawnedForClient.Value = value; }
    private readonly SyncVar<Color> _syncBallColor = new SyncVar<Color>();
    public Color BallColor { get => _syncBallColor.Value; set => _syncBallColor.Value = value; }


    [Header("Hit Values")]
    [SerializeField] public Vector2 hitDirection = Vector2.zero;
    [SerializeField] public float hitDistance = 0f; // changes based on type of club used. Clubs will have a "max distance" and the distance hit will be a % of the max distance based on the player submitted distance
    [SerializeField] public float hitAngle = 45f; // changes based on the type of club used? Drivers lower angles. Irons middle angles. Wedges higher angles?
    [SerializeField] [Range(-10f, 5f)] public float hitTopSpin = 0f;
    [SerializeField] [Range(-5f, 5f)] public float hitLeftOrRightspin = 0f;
    public bool IsShanked = false;
    private readonly SyncVar<bool> _syncIsShankedSynced = new SyncVar<bool>();
    public bool IsShankedSynced { get => _syncIsShankedSynced.Value; set => _syncIsShankedSynced.Value = value; }
    Vector2 _previousAimMovement = Vector2.zero;
    [SerializeField] Vector2 _normalizedDirection = new Vector2(1f, 1f).normalized;

    [Header("Trajectory Drawing Stuff")]
    [SerializeField] DrawTrajectoryTopDown drawTrajectoryTopDown;
    [SerializeField] SpriteRenderer _landingTargetSprite;
    [SerializeField] Collider2D _landingTargetCollider;
    public Vector3[] trajectoryPoints = new Vector3[3];
    public Vector2 previousHitDirection;
    public float previousHitDistance;
    public float previousHitAngle;
    public float previousHitTopSpin;
    public float previousHitLeftOrRightSpin;
    Vector3 _previousLandingTargetPosition; // used for tracking the landing sprite position for players who don't own this object
    Vector3 _newLandingTargetPosition;

    // One physics step of the owner's aim, as a viewer receives it.
    struct AimStep
    {
        public float Distance;
        public float Angle;
        public float TopSpin;
        public Vector2 Direction;
        public float SideSpin;
    }
    // A viewer replays the owner's aim steps one per physics step, the owner's own pace, a few steps behind. Applying
    // each on arrival would move the landing target, and the camera that follows it, in network-timed jumps.
    readonly Queue<AimStep> _remoteAimSteps = new Queue<AimStep>();
    bool _isReplayingRemoteAim = false;
    bool _isCatchingUpRemoteAim = false;
    int _remoteAimStepsWaited = 0;
    // Physics steps a fresh run of aim steps waits before replay starts: the buffer that absorbs late packets.
    const int RemoteAimDelaySteps = 5;
    // Past this many queued steps a viewer replays two per physics step until it is back down to the delay.
    const int RemoteAimCatchUpSteps = 10;

    [Header("Line Renderers")]
    [SerializeField] LineRenderer trajectoryLineObject;
    [SerializeField] LineRenderer trajectoryShadowLineObject;

    [Header("Player Input")]
    public float aimLeftRight = 0f;
    public Vector2 perpendicular;
    public float turnRate = 0.5f;
    // Sideways aim moves this many times faster while the camera is zoomed out, where the course is
    // drawn far smaller.
    const float ZoomedOutTurnModifier = 5f;
    float distanceUpDown = 0f;
    [SerializeField] float _changeDistanceRate = 5f;

    [Header("Player Turn")]
    private readonly SyncVar<bool> _syncIsPlayersTurn = new SyncVar<bool>();
    public bool IsPlayersTurn { get => _syncIsPlayersTurn.Value; set => _syncIsPlayersTurn.Value = value; }
    public bool DirectionAndDistanceChosen = false;
    private readonly SyncVar<bool> _syncHasPlayerTeedOff = new SyncVar<bool>();
    public bool HasPlayerTeedOff { get => _syncHasPlayerTeedOff.Value; set => _syncHasPlayerTeedOff.Value = value; }
    public bool PromptedForLightning = false;
    public bool PlayerStruckByLightning = false;
    [SerializeField] int _currentAimPointIndex = 0;


    [Header("Hit Meter Objects")]
    [SerializeField] GameObject _hitMeterObject;
    [SerializeField] GameObject _hitMeterMovingIcon;
    [SerializeField] GameObject _hitMeterPowerSubmissionIcon;
    [SerializeField] GameObject _hitMeterAccuracySubmissionIcon;
    [SerializeField] GameObject _adjustedDistanceIcon;

    [Header("Hit Meter Positions")]
    [SerializeField] float _maxDistancePosition;
    [SerializeField] float _centerAccuracyPosition;
    [SerializeField] float _furthestLeftAccuracyPosition;
    [SerializeField] float _furthestRightAccuracyPosition;
    [SerializeField] float _distancePositionLength;
    [SerializeField] float _accuracyRange;

    [Header("Hit Spin Icon and Stuff")]
    [SerializeField] SpinIcon _spinIcon;
    [SerializeField] public float TopSpinPositiveModifer = 5f;
    [SerializeField] public float TopSpinNegativeModifer = 10f;

    [Header("Hit Meter Direction and Stuff")]
    [SerializeField] float _moveSpeed;
    public bool _moveHitMeterIcon = false;
    bool _moveRight = false;
    public bool _powerSubmitted = false;
    public bool _accuracySubmitted = false;
    public bool HitSequenceStarted = false;
    // What a bot watches to time its presses the way a person watches the meter.
    public bool IsHitMeterMoving => _moveHitMeterIcon;
    public bool IsHitMeterMovingRight => _moveRight;
    public bool IsPowerSubmitted => _powerSubmitted;
    public bool IsAccuracySubmitted => _accuracySubmitted;
    public float HitMeterIconX => _hitMeterMovingIcon.transform.localPosition.x;
    public float HitMeterCenterX => _centerAccuracyPosition;
    // Past this the accuracy press is missed and the swing is a shank.
    public float HitMeterRightEdgeX => _furthestRightAccuracyPosition;
    // How far MoveHitMeterIcon moves the icon this frame.
    public float HitMeterStepThisFrame => _moveSpeed * Time.deltaTime;
    public bool IsSwinging => _golfAnimator.IsSwinging;
    // Open from the server's "start your turn" prompt until the turn is started or skipped.
    public bool IsTurnPromptOpen { get; private set; }
    // Where the ball sat when this turn began, which a mulligan puts it back to.
    public Vector3 ShotStartPosition => _ballStartPosition;
    // The meter's full travel from no power to full power, the window that counts as a perfect press, and how far
    // from the centre an accuracy press can land before it is a shank.
    public float HitMeterLength => _distancePositionLength;
    public float PerfectPressWindow => MyBall.pixelUnit * 2;
    public float AccuracyRange => _accuracyRange;
    public IReadOnlyList<ClubTopDown> Clubs => _myClubs;
    public int CurrentClubIndex => _currentClubIndex;

    [Header("Hit Meter Submissions")]
    public float HitPowerSubmitted;
    public float HitAccuracySubmitted;
    public Vector2 ModifiedHitDirection = Vector2.zero;
    public Vector2 hitTopSpinSubmitted = Vector2.zero;
    bool _perfectPowerSubmission = false;
    bool _perfectAccuracySubmission = false;

    [Header("Player Turn Attributes")]
    public float MaxDistanceFromClub = 100f;
    public float SpinDividerFromClub = 1f;
    public float DefaultLaunchAngleFromClub = 24f;
    public float MinDistance;
    public bool DidPlayerAdjustDistance = false;
    public float TargetDistanceXPosForPlayer = 0f;
    public float MaxTopSpinFromClub;
    public float MaxBackSpinFromClub;
    public float MaxSideSpinFromClub;
    [SerializeField] public float RoughTerrainDistModifer = 0.75f;
    //[SerializeField] public float TrapTerrainDistModifer = 0.5f;

    [Header("Club Info")]
    [SerializeField] ClubTopDown[] _myClubs;
    public ClubTopDown CurrentClub;
    [SerializeField] int _currentClubIndex;

    [Header("Club Selection UI Stuff")]
    [SerializeField] GameObject _clubSelectionHolder;
    [SerializeField] Image _selectedClubTextImage;
    [SerializeField] Image _selectedClubImage;
    [SerializeField] Image _puttDistanceTextImage;
    [SerializeField] ClubSwitchIndicator _clubSwitchIndicator;
    [SerializeField] Sprite _shortPuttTextImage;
    [SerializeField] Sprite _longPuttTextImage;
    // Which putt length is selected. Held here rather than read back off the sprite on screen, so
    // the UI stays a view of this and never the place the answer lives.
    bool _isShortPutt = false;
    public bool IsShortPutt => _isShortPutt;

    [Header("Power Ups")]
    private readonly SyncVar<bool> _syncHasPowerUp = new SyncVar<bool>();
    public bool HasPowerUp { get => _syncHasPowerUp.Value; set => _syncHasPowerUp.Value = value; }
    private readonly SyncVar<string> _syncPlayerPowerUpType = new SyncVar<string>();
    public string PlayerPowerUpType { get => _syncPlayerPowerUpType.Value; set => _syncPlayerPowerUpType.Value = value; }
    string _playerPowerUpText = null;
    PowerUpTopDown _myPowerUp;
    private readonly SyncVar<string> _syncUsedPowerUpType = new SyncVar<string>();
    public string UsedPowerUpType { get => _syncUsedPowerUpType.Value; set => _syncUsedPowerUpType.Value = value; }
    private readonly SyncVar<bool> _syncUsedPowerupThisTurn = new SyncVar<bool>();
    public bool UsedPowerupThisTurn { get => _syncUsedPowerupThisTurn.Value; set => _syncUsedPowerupThisTurn.Value = value; }

    [Header("Power Up Effects")]
    private readonly SyncVar<float> _syncPowerUpDistanceModifier = new SyncVar<float>(1.0f);
    public float PowerUpDistanceModifier { get => _syncPowerUpDistanceModifier.Value; set => _syncPowerUpDistanceModifier.Value = value; }
    private readonly SyncVar<float> _syncPowerUpAccuracyModifier = new SyncVar<float>(1.0f);
    public float PowerUpAccuracyModifier { get => _syncPowerUpAccuracyModifier.Value; set => _syncPowerUpAccuracyModifier.Value = value; }
    Vector2 _rocketMove = Vector2.zero;
    float _rocketBoost = 10f;
    [SerializeField] bool _canUseRocketPower = false;


    [Header("Mulligan Stuff")]
    private readonly SyncVar<bool> _syncPlayerMulligan = new SyncVar<bool>();
    public bool PlayerMulligan { get => _syncPlayerMulligan.Value; set => _syncPlayerMulligan.Value = value; }
    public bool PromptedForMulligan = false;
    [SerializeField] Vector3 _ballStartPosition = Vector3.zero;
    IEnumerator _mulliganRoutine;
    [SerializeField] bool _isMulliganRoutineRunning = false;

    [Header("Statue and Weather Effects")]
    private readonly SyncVar<bool> _syncBrokeGoodWeatherStatue = new SyncVar<bool>();
    public bool BrokeGoodWeatherStatue { get => _syncBrokeGoodWeatherStatue.Value; set => _syncBrokeGoodWeatherStatue.Value = value; }
    private readonly SyncVar<bool> _syncBrokeBadWeatherStatue = new SyncVar<bool>();
    public bool BrokeBadWeatherStatue { get => _syncBrokeBadWeatherStatue.Value; set => _syncBrokeBadWeatherStatue.Value = value; }

    [Header("Wind UI")]
    [SerializeField] GameObject _windUIHolder;

    [Header("Camera")]
    public Camera myCamera;
    [SerializeField] CinemachineVirtualCamera _vCam;
    [SerializeField] CameraViewHole _cameraViewHole;
    public CameraFollowScript cameraFollowScript;
    [SerializeField] PolygonCollider2D _cameraBoundingBox;
    [SerializeField] LayerMask _cameraBoundingBoxMask;

    [Header("Player Sprite")]
    [SerializeField] GolferAnimator _golfAnimator;

    [Header("Start Game UI Stuff")]
    [SerializeField] GameObject _startGameButton;

    [Header("Await Tasks Booleans on server")]
    bool _tellPlayerGroundTheyLandedOn = false;
    bool _tellPlayerHoleEnded = false;
    bool _tellPlayerGameIsOver = false;
    bool _tellPlayerHowFarTheyAreFromHoleForChallenege = false;
    bool _messageSentToPlayer = false;

    [Header("Sound References")]
    [SerializeField] ScriptableBallSounds _ballSounds;

    [Header("controls")]
    [SerializeField] public bool PromptPlayerControls = false;
    [SerializeField] bool _aimingActionsEnabled = false;
    bool _yeehawEnabled = false;
    bool _zoomOutAimEnabled = false;

    private void Awake()
    {
        _syncPlayerName.OnChange += SyncPlayerName;
        _syncIsGameLeader.OnChange += SyncIsGameLeader;
        _syncConnectionId.OnChange += SyncConnectionId;
        _syncFavorWeather.OnChange += SyncFavorWeather;
        _myBallNetId.OnChange += SyncMyBallNetId;
        _syncIsPlayersTurn.OnChange += SyncIsPlayersTurn;
        _syncUsedPowerUpType.OnChange += SyncUsedPowerUpType;
        _syncUsedPowerupThisTurn.OnChange += SyncUsedPowerupThisTurn;
        _syncPowerUpDistanceModifier.OnChange += SyncPowerUpDistanceModifier;
        _syncPlayerMulligan.OnChange += SyncPlayerMulligan;
        //if (!MyBall)
        //    SpawnPlayerBall();
        /*if(!myCamera)
            myCamera = Camera.main;
        if (!_vCam)
            _vCam = GameObject.FindGameObjectWithTag("camera").GetComponent<CinemachineVirtualCamera>();
        if (!cameraFollowScript)
            cameraFollowScript = _vCam.GetComponent<CameraFollowScript>();        
        if (!_cameraViewHole)
            _cameraViewHole = _vCam.GetComponent<CameraViewHole>();*/

        if (_clubSwitchIndicator)
            _clubSwitchIndicator.SwitchRequested += HandleClubSwitchRequested;
    }
    private void OnDestroy()
    {
        if (_clubSwitchIndicator)
            _clubSwitchIndicator.SwitchRequested -= HandleClubSwitchRequested;
    }
    public override void OnStartServer()
    {
        base.OnStartServer();
        Debug.Log("OnStartServer: On GolfPlayerTopDown: is this player object (" + this.name + ") the host from base.IsHost? " + this.IsHostInitialized.ToString() + " and from base.Owner.IsHost? " + base.Owner.IsHost.ToString() + " and an owned client id of: " + base.Owner.ClientId + ":" + OwnerId);
        //this.IsGameLeader = base.Owner.IsHost;
        //this.ConnectionId = this.Owner.ClientId;
        GameplayManagerTopDownGolf.instance.AddGolfPlayer(this);
        this.ConnectionId = this.ObjectId;
        this.SpawnBallOnServer();
    }
    public override void OnStopServer()
    {
        base.OnStopServer();
        // Only when this player leaves a game that keeps running. When the whole server stops, the gameplay manager is
        // shutting down too, and its [Server] methods would only log warnings.
        GameplayManagerTopDownGolf gameplayManager = GameplayManagerTopDownGolf.instance;
        if (IsServerStarted && gameplayManager != null && gameplayManager.IsServerInitialized)
        {
            gameplayManager.CheckIfPlayerWhoLeftHadBallInHole(this);
            gameplayManager.RemoveGolfPlayer(this);
            // After the lists are pruned: if this was the current player's turn, hand the turn to the next player
            // instead of waiting forever on a despawned object.
            gameplayManager.SkipLeaversTurn(this);
            //GameplayManagerTopDownGolf.instance.RemoveOwnerFromHost();
        }
    }

    public override void OnStartClient()
    {
        base.OnStartClient();
        Debug.Log("OnStartClient: for " + this.name);
        if (this.IsLocalHuman)
        {
            gameObject.name = "LocalGolfPlayerTopDown";
            gameObject.tag = "LocalGamePlayer";
            GameplayManagerTopDownGolf.instance.SetLocalGolfPlayer(this);
            Debug.Log("ScriptableBallSound string for tee off: " + _ballSounds.HitTeeOff);
            SubscribeToControls();
            CountBallsSpawnedBeforeLocalPlayer();
        }
        else
        {
            gameObject.tag = "GamePlayer";
        }
        // A bot is played by the host's machine, which owns it, through the same intents a person's controls use.
        if (this.IsBot && this.IsOwner && GetComponent<GolfBotController>() == null)
            gameObject.AddComponent<GolfBotController>();
        Debug.Log("OnStartClient: for playeR: " + this.PlayerName + " with object id of: " + this.ObjectId);
        if (!myCamera)
            myCamera = Camera.main;
        if (!_vCam)
            _vCam = GameObject.FindGameObjectWithTag("camera").GetComponent<CinemachineVirtualCamera>();
        if (!cameraFollowScript)
            cameraFollowScript = _vCam.GetComponent<CameraFollowScript>();
        if (!_cameraViewHole)
            _cameraViewHole = _vCam.GetComponent<CameraViewHole>();

        _normalizedDirection = _normalizedDirection.normalized;

    }
    public override void OnStopClient()
    {
        base.OnStopClient();
        if (this.IsLocalHuman)
        {
            UnsubscribeToControls();
        }
    }
    void SyncIsGameLeader(bool prev, bool next, bool asServer)
    {
        if (asServer)
        {
            Debug.Log("SyncIsGameLeader: as server");
            //this.IsGameLeader = next;
            //if (next)
            //GameplayManagerTopDownGolf.instance.AssignOwnerToHost(base.Owner);
        }
        else
        {
            Debug.Log("SyncIsGameLeader: as client");
            if (!base.IsOwner)
            {
                EnablePlayerMessage(false);
                _startGameButton.SetActive(false);
                return;
            }
            if (next)
            {
                //EnablePlayerMessage(true);
                //_startGameButton.SetActive(true);
            }
            else
            {
                EnablePlayerMessage(false);
                _startGameButton.SetActive(false);
            }
        }
    }
    void SyncConnectionId(int prev, int next, bool asServer)
    {
        if (asServer)
        {
            //this.ConnectionId = next;
        }
        else
        {
            PlayerScoreBoard.instance.AddPlayerToScoreBoard(this, this.PlayerScore);
            if (!base.IsOwner)
                return;
        }
    }
    void SyncPlayerName(string prev, string next, bool asServer)
    {
        if (asServer)
        {
            //PlayerName = next;
        }
        else
        {
            _playerNameText.text = next;
        }
    }
    // Start is called before the first frame update
    void Start()
    {
        //SetPlayerOnBall();


        //AttachUIToNewParent(myCamera.transform);
        StartGameWithDriver();
        // do this after getting the players ball
        //drawTrajectoryTopDown.SetLineWidth(MyBall.pixelUnit * 2f);
        try
        {
            GetCameraBoundingBox();
        }
        catch (Exception e)
        {
            Debug.Log("GolfPlayerTopDown.cs: could not get camera bounding box. Error: " + e);
        }
    }
    //void SpawnPlayerBall()
    //{
    //    GameObject newBall = Instantiate(_golfBallPrefab);
    //    MyBall = newBall.GetComponent<GolfBallTopDown>();
    //    MyBall.MyPlayer = this;
    //}
    [Server]
    void SpawnBallOnServer()
    {
        Debug.Log("SpawnBallOnServer::");
        GameObject newBall = Instantiate(_golfBallPrefab);
        GolfBallTopDown newBallScript = newBall.GetComponent<GolfBallTopDown>();
        InstanceFinder.ServerManager.Spawn(newBall, this.Owner);
        this._myBallNetId.Value = newBallScript.ObjectId;
    }
    void SyncMyBallNetId(int prev, int next, bool asServer)
    {
        if (asServer) // maybe get rid of this to make sure the server always set the MyBall parameter. Otherwise, if there was a server but no host who is a server and a client, the server would never get MyBall Set?
            return;
        if (!MyBall)
        {
            Debug.Log("SyncMyBallNetId: for playeR: " + this.PlayerName + " ball id is: " + next.ToString());
            //if (IsServer)
            //{
            //    MyBall = InstanceFinder.ServerManager.Objects.Spawned[next].GetComponent<GolfBallTopDown>();
            //}
            //else
            //{
            //    MyBall = InstanceFinder.ClientManager.Objects.Spawned[next].GetComponent<GolfBallTopDown>();
            //}
            MyBall = InstanceFinder.ClientManager.Objects.Spawned[next].GetComponent<GolfBallTopDown>();
            MyBall.MyPlayer = this;
            if (this.IsOwner)
            {
                MyBall.transform.position = this.transform.position;
                drawTrajectoryTopDown.SetLineWidth(MyBall.pixelUnit * 2f);
            }
            // Each ball is credited to the person at this machine who saw it spawn. A bot is not a machine, so the
            // host's person counts a bot's ball like any other player's.
            if (this.IsLocalHuman)
            {
                CmdBallSpawnedForPlayer();
            }
            else
            {
                Debug.Log("SyncMyBallNetId: player spawned for someone who isn't the owner of this playeR? " + this.IsOwner.ToString() + " will try and find local game player to track number of balls spawned");
                try
                {
                    GameObject localPlayerObject = GameObject.FindGameObjectWithTag("LocalGamePlayer");
                    if (localPlayerObject)
                        localPlayerObject.GetComponent<GolfPlayerTopDown>().CmdBallSpawnedForPlayer();
                    else
                        Debug.Log("SyncMyBallNetId: local game player has not started yet. It will count this ball when it starts.");
                }
                catch (Exception e)
                {
                    Debug.Log("SyncMyBallNetId: error finding local game player. Error: " + e);
                }
            }
            MyBall.UpdateBallColor(this.BallColor);
        }
    }
    // FishNet 4 can start other players, and sync their ball ids, before the local player starts.
    // SyncMyBallNetId couldn't find the local player for those, so count their balls now.
    void CountBallsSpawnedBeforeLocalPlayer()
    {
        foreach (GolfPlayerTopDown player in FindObjectsByType<GolfPlayerTopDown>(FindObjectsSortMode.None))
        {
            if (player != this && player.MyBall)
                CmdBallSpawnedForPlayer();
        }
    }
    [ServerRpc]
    public void CmdBallSpawnedForPlayer()
    {
        NumberOfBallsSpawnedForClient++;
        GameplayManagerTopDownGolf.instance.CheckIfAllBallsAreSpawned();
    }
    // Update is called once per frame
    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Space))
        {
            Debug.Log("Player pressed space at time: " + Time.time.ToString());
        }
        if (!base.IsOwner)
        {
            // move the hit meter icons for other players
            if (_moveHitMeterIcon)
            {
                if (_powerSubmitted && _accuracySubmitted)
                {
                    _moveHitMeterIcon = false;
                    ActivateMovingIcon(false);
                }
                else
                {
                    MoveHitMeterIcon();
                }
            }

            return;
        }
        if (!MyBall)
            return;
        // Testing a hole from the map maker: placing the ball takes over the frame, so no aiming,
        // no hitting and no turn handling. The resets themselves are DropInControls callbacks,
        // which fire whatever this method does, so they still work mid flight.
        if (MapMakerDropInSession.IsActive && _ballMovementMode)
        {
            PlaceBallAtClick();
            MoveBallBeingPlaced();
            return;
        }
        if (Input.GetKeyDown(KeyCode.Tab))
        {
            //PlayerScoreBoard.instance.OpenScoreBoard();
        }
        if (Input.GetKeyUp(KeyCode.Tab))
        {
            //PlayerScoreBoard.instance.CloseScoreBoard();
        }
        if (MyBall.isHit || MyBall.isBouncing || MyBall.isRolling)
            return;
        if (!IsPlayersTurn)
        {
            //if (GameplayManagerTopDownGolf.instance.CurrentPlayer == this && Input.GetKeyDown(KeyCode.Space) && Time.time >= (GameplayManagerTopDownGolf.instance.TimeSinceLastTurnStart + 0.15f))
            if (Input.GetKeyDown(KeyCode.Space))
            {
                if (GameplayManagerTopDownGolf.instance.CurrentPlayer == this && !this.PlayerMulligan)
                {
                    //Debug.Log("GolfPlayerTopDown: Player: " + this.PlayerName + " will start their turn after pressing space! Time: " + Time.time);
                    //this.EnablePlayerMessage(false);
                    //// Begin old way of starting turn
                    ////GameplayManagerTopDownGolf.instance.StartCurrentPlayersTurn(this);
                    //// End old way of starting turn
                    //CmdStartCurrentPlayersTurnOnServer();
                }
                else if (this.PlayerMulligan && !this.UsedPowerupThisTurn)
                {
                    //SkipMulligan();
                }
            }
            //if (GameplayManagerTopDownGolf.instance.CurrentPlayer == this && Input.GetKeyDown(KeyCode.Space))
            //{
            //    Debug.Log("GolfPlayerTopDown: Player: " + this.PlayerName + " will start their turn after pressing space! Time: " + Time.time);
            //    this.EnablePlayerMessage(false);
            //    // Begin old way of starting turn
            //    //GameplayManagerTopDownGolf.instance.StartCurrentPlayersTurn(this);
            //    // End old way of starting turn
            //    CmdStartCurrentPlayersTurnOnServer();
            //}
            //else if (PromptedForLightning && GameplayManagerTopDownGolf.instance.CurrentPlayer == this && Input.GetKeyDown(KeyCode.Backspace) && Time.time >= (GameplayManagerTopDownGolf.instance.TimeSinceLastSkip + 0.15f))
            else if (PromptedForLightning && GameplayManagerTopDownGolf.instance.CurrentPlayer == this && Input.GetKeyDown(KeyCode.Backspace))
            {
                //Debug.Log("GolfPlayerTopDown: Player: " + this.PlayerName + " is skipping their turn due to lightning. At time of: " + Time.time.ToString() + " and last skip was: " + GameplayManagerTopDownGolf.instance.TimeSinceLastSkip.ToString());
                //this.EnablePlayerMessage(false);
                //PlayerScore.StrokePenalty(1);
                ////GameplayManagerTopDownGolf.instance.StartNextPlayersTurn(MyBall, true);
                //MyBall.CmdTellServerToStartNexPlayersTurn(true);
            }
            else if (Input.GetKeyDown(KeyCode.P) && this.PlayerMulligan)
            {
                //UseMulligan();
            }
            return;
        }

        // actions player can do while it is their "turn" aka after their turn as started and before they hit the ball
        if (Input.GetKeyDown(KeyCode.Space))
        {
            //MyBall.HitBall(hitDistance, hitAngle, hitTopSpin, hitDirection);
            //EnableOrDisableLineObjects(false);
            //if (!IsPlayersTurn && !_moveHitMeterIcon)
            //    StartPlayerTurn();
            Debug.Log("Player (the owner) pressed space");
            if (this.PlayerStruckByLightning)
            {
                //Debug.Log("Player pressed space: this.PlayerStruckByLightning");
                //_golfAnimator.ResetGolfAnimator();
                //EnablePlayerSprite(false);
                //CmdDisableSpriteForLightningStrike();
                //this.EnablePlayerMessage(false);
                //CmdEnablePlayerMessageForOtherClients(false);
                ////this.IsPlayersTurn = false;
                //CmdEndPlayersTurn();

                //previousHitDistance = 0;

                //ActivateHitUIObjects(false);
                //CmdTellPlayersToActivateHitUIObjects(false);
                //AttachUIToNewParent(this.transform);
                //CmdTellPlayersToAttachUIToSelf();
                ////AttachPlayerToCamera(false, myCamera.transform);
                ////UpdateCameraFollowTarget(MyBall.MyBallObject);
                //EnableOrDisableLineObjects(false);
                //CmdTellPlayersToEnableOrDisableLineObjects(false);
                //this.PlayerStruckByLightning = false;
                //Debug.Log("GolfPlayerTopDown: Player: " + this.PlayerName + " has acknowledged they were struck by lightning! Moving on to next turn by calling: GameplayManagerTopDownGolf.instance.PlayerWasStruckByLightning(this). Time: " + Time.time);
                ////GameplayManagerTopDownGolf.instance.PlayerWasStruckByLightning(this);
                //CmdTellServerPlayerWasStruckByLightning();
                return;
            }
            if (!DirectionAndDistanceChosen && !_moveHitMeterIcon)
            {
                //Debug.Log("Player pressed space: !DirectionAndDistanceChosen && !_moveHitMeterIcon");
                //PlayerChooseDirectionAndDistance(true);
                ////EnableAimPositionControls(false);
                //EnableAimingActions(false);
                //if (_cameraViewHole.IsCameraZoomedOut)
                //    _cameraViewHole.ZoomOutCamera();
                //UpdateCameraFollowTarget(MyBall.MyBallObject);
                //CmdSetCameraOnMyBallForOtherPlayers();
                //GameplayManagerTopDownGolf.instance.PowerUpHideInstructions();
                Debug.Log(this.PlayerName + " pressed space with !DirectionAndDistanceChosen && !_moveHitMeterIcon");
                return;
            }
            else if (DirectionAndDistanceChosen && !_moveHitMeterIcon && !_golfAnimator.IsSwinging)
            {
                //StartHitMeterSequence();
            }
                
            else if (_moveHitMeterIcon)
            {
                //if (!_powerSubmitted)
                //{
                //    SetHitPowerValue();
                //}
                //else if (_powerSubmitted && !_accuracySubmitted)
                //{
                //    SetHitAccuracyValue();
                //    // change this to the player sending a command to the server to see if they swing normally or do the "struck by lightning" swing instead
                //    //_golfAnimator.StartSwing();
                //    GetPermissionToStartHitFromServer();
                //}
            }
        }
        if (Input.GetKeyDown(KeyCode.P))
        {
            //Debug.Log("Player pressed \"p\"");
            //if (this.IsPlayersTurn && !DirectionAndDistanceChosen && !_moveHitMeterIcon && !(MyBall.isHit || MyBall.isBouncing || MyBall.isRolling) && !this.PlayerMulligan)
            //{
            //    //Debug.Log("Player pressed \"p\": allowed to use powerup because: !DirectionAndDistanceChosen && !_moveHitMeterIcon && !(MyBall.isHit || MyBall.isBouncing || MyBall.isRolling)");
            //    this.UsePowerUp();
            //}
            //else if (this.PlayerMulligan)
            //{
            //    UseMulligan();
            //}

        }
        //if (Input.GetKeyDown(KeyCode.LeftControl) && !IsPlayersTurn)
        if (Input.GetKeyDown(KeyCode.LeftControl))
        {
            ////MyBall.ResetPosition();
            ////EnableOrDisableLineObjects(true);
            //Debug.Log("LEft Control Pressed");
            //if (DirectionAndDistanceChosen && !_moveHitMeterIcon)
            //{
            //    PlayerChooseDirectionAndDistance(false);
            //    //EnableAimPositionControls(true);
            //    EnableAimingActions(true);
            //    UpdateCameraFollowTarget(_landingTargetSprite.gameObject);
            //    GameplayManagerTopDownGolf.instance.PowerUpShowInstructions(this);
            //}
        }
        //if (Input.GetKeyDown(KeyCode.Tab))
        if (Input.GetKeyDown(KeyCode.Alpha1))
        {
            //MyBall.PuttBall(hitDirection, hitDistance);
            //EnableOrDisableLineObjects(false);
            //if (!_moveHitMeterIcon)
            //{
            //    ChangeCurrentClub();
            //    if (DirectionAndDistanceChosen)
            //    {
            //        PlayerChooseDirectionAndDistance(false);
            //        UpdateCameraFollowTarget(_landingTargetSprite.gameObject);
            //    }
            //}
        }
        if (!_moveHitMeterIcon && CurrentClub.ClubType == "putter" && Input.GetKeyDown(KeyCode.LeftShift))
        {
            //SetPutterDistance(CurrentClub, true);
            //if (DirectionAndDistanceChosen)
            //{
            //    PlayerChooseDirectionAndDistance(false);
            //    UpdateCameraFollowTarget(_landingTargetSprite.gameObject);
            //}
        }
        if (_moveHitMeterIcon)
        {
            if (_powerSubmitted && _accuracySubmitted)
            {
                _moveHitMeterIcon = false;
                ActivateMovingIcon(false);
            }
            else
            {
                MoveHitMeterIcon();
            }

        }
        else if (!DirectionAndDistanceChosen)
        {
            aimLeftRight = Input.GetAxisRaw("Horizontal");
            if (aimLeftRight != 0)
            {
                //ChangeHitDirection(aimLeftRight);
            }
            distanceUpDown = Input.GetAxisRaw("Vertical");
            if (distanceUpDown != 0)
            {
                //ChangeHitDistance(distanceUpDown);
            }
            if (_cameraViewHole.IsCameraZoomedOut)
            {
                //if (Input.GetMouseButtonDown(2))
                //{
                //    Vector3 mouseScreenPos = Input.mousePosition;
                //    //Debug.Log("Player clicked on screen position: " + mouseScreenPos.ToString());
                //    if (mouseScreenPos.x > 0 && mouseScreenPos.y > 0 && mouseScreenPos.y <= Screen.height && mouseScreenPos.x <= Screen.width)
                //    {
                //        //Debug.Log("Player clicked on screen position INSIDE of window");
                //        Vector3 mouseWorldPos = myCamera.ScreenToWorldPoint(mouseScreenPos);
                //        Vector2 mouseDir = (mouseWorldPos - MyBall.transform.position).normalized;
                //        //Debug.Log("Player clicked on screen/world position: " + mouseScreenPos.ToString() + "/" + mouseWorldPos.ToString() + ". Direction to mouse: " + mouseDir.ToString() + " compared to player's current aim position: " + hitDirection.ToString());
                //        if (this.IsOwner)
                //            ChangeDirectionFromMouseClick(mouseDir);
                //        //hitDirection = mouseDir;
                //    }
                //    else
                //        Debug.Log("Player clicked on screen position OUTSIDE of window");

                //}
            }
        }
        //if (Input.GetKeyDown(KeyCode.BackQuote) && !_powerSubmitted && !_accuracySubmitted)
        //{
        //    Debug.Log("GolfPlayer: BackQuote key pressed. _moveHitMeterIcon: " + _moveHitMeterIcon.ToString());
        //    _cameraViewHole.ZoomOutCamera();
        //}



    }
    private void FixedUpdate()
    {
        if (!MyBall)
            return;
        if (this.IsOwner)
        {
            if (!this.DirectionAndDistanceChosen)
            {
                //UpdateAimMovement();
                ChangeHitDirection(_previousAimMovement.x);
                ChangeHitDistance(_previousAimMovement.y);
            }
        }
        else
        {
            ReplayRemoteAimStep();
        }
        RedrawAimIfChanged();
        // allow player to move the ball when they use the rocket power up?
        if (this.IsOwner && this.MyBall.isHit)
        {
            if (!this.UsedPowerupThisTurn || this.UsedPowerUpType != "rocket")
                return;
            if (!this._canUseRocketPower)
            {
                MyBall.SetPlayerUsingRocket(false);
                return;
            }
            //_rocketMove.x = Input.GetAxisRaw("Horizontal");
            //_rocketMove.y = Input.GetAxisRaw("Vertical");
            if (_rocketMove == Vector2.zero)
            {
                MyBall.SetPlayerUsingRocket(false);
                return;
            }
            this.MyBall.MoveBallWithRocketPowerUp(_rocketMove.normalized, _rocketBoost);
        }
    }
    void RedrawAimIfChanged()
    {
        if ((hitDistance != previousHitDistance || hitAngle != previousHitAngle || hitTopSpin != previousHitTopSpin || hitDirection != previousHitDirection || hitLeftOrRightspin != previousHitLeftOrRightSpin) && (!MyBall.isHit && !MyBall.isBouncing && !MyBall.isRolling && IsPlayersTurn))
        {
            // Get the trajaectory line
            if (CurrentClub.ClubType != "putter")
                trajectoryPoints = MyBall.CalculateHitTrajectory(hitDistance, hitAngle, hitTopSpin, hitLeftOrRightspin, hitDirection, Vector3.zero, 0f);
            else
                trajectoryPoints = MyBall.CalculatePutterTrajectoryPoints(hitDistance, hitDirection);
            // Draw the trajectory
            drawTrajectoryTopDown.UpdateTrajectory(trajectoryPoints, MyBall, CurrentClub.ClubType, hitDistance);
            UpdateCameraFollowTarget(_landingTargetSprite.gameObject);



            // Reset the "previous" data
            previousHitDirection = hitDirection;
            previousHitDistance = hitDistance;
            previousHitAngle = hitAngle;
            previousHitTopSpin = hitTopSpin;
            previousHitLeftOrRightSpin = hitLeftOrRightspin;

            // Update the sprite direction
            _golfAnimator.UpdateSpriteDirection(hitDirection.normalized);

            // Update for the other game players?
            if (base.IsOwner)
                CmdUpdateHitValuesForOtherPlayers(hitDistance, hitAngle, hitTopSpin, hitDirection, hitLeftOrRightspin);
        }
    }
    [ServerRpc]
    void CmdUpdateHitValuesForOtherPlayers(float newDist, float newAngle, float newTopSpin, Vector2 newHitDir, float newLeftOrRightSpin)
    {
        RpcUpdateHitValuesForOtherPlayers(newDist, newAngle, newTopSpin, newHitDir, newLeftOrRightSpin);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcUpdateHitValuesForOtherPlayers(float newDist, float newAngle, float newTopSpin, Vector2 newHitDir, float newLeftOrRightSpin)
    {
        // The owner sends at most one of these per physics step, on a reliable ordered channel, so each is one step
        // of its aim, in order. FixedUpdate replays them.
        _remoteAimSteps.Enqueue(new AimStep
        {
            Distance = newDist,
            Angle = newAngle,
            TopSpin = newTopSpin,
            Direction = newHitDir,
            SideSpin = newLeftOrRightSpin
        });
    }
    void ReplayRemoteAimStep()
    {
        if (_remoteAimSteps.Count == 0)
        {
            // Run out: either the owner stopped moving the aim, or packets are late. Either way the next step
            // waits out the delay again, which rebuilds the buffer.
            _isReplayingRemoteAim = false;
            _isCatchingUpRemoteAim = false;
            _remoteAimStepsWaited = 0;
            return;
        }
        if (!_isReplayingRemoteAim)
        {
            _remoteAimStepsWaited++;
            if (_remoteAimStepsWaited < RemoteAimDelaySteps && _remoteAimSteps.Count < RemoteAimDelaySteps)
                return;
            _isReplayingRemoteAim = true;
        }
        ApplyAimStep(_remoteAimSteps.Dequeue());

        if (_remoteAimSteps.Count > RemoteAimCatchUpSteps)
            _isCatchingUpRemoteAim = true;
        else if (_remoteAimSteps.Count <= RemoteAimDelaySteps)
            _isCatchingUpRemoteAim = false;
        if (_isCatchingUpRemoteAim && _remoteAimSteps.Count > 0)
            ApplyAimStep(_remoteAimSteps.Dequeue());
    }
    // Applies and draws every queued aim step at once. Needed before a viewer's camera leaves the landing target:
    // the redraw points the camera at the landing target, so a step replayed after the camera moved would pull it back.
    void FlushRemoteAimSteps()
    {
        while (_remoteAimSteps.Count > 0)
            ApplyAimStep(_remoteAimSteps.Dequeue());
        _isReplayingRemoteAim = false;
        _isCatchingUpRemoteAim = false;
        _remoteAimStepsWaited = 0;
        if (MyBall)
            RedrawAimIfChanged();
    }
    void ApplyAimStep(AimStep step)
    {
        hitDistance = step.Distance;
        hitAngle = step.Angle;
        hitTopSpin = step.TopSpin;
        hitDirection = step.Direction;
        hitLeftOrRightspin = step.SideSpin;
    }
    [ServerRpc]
    void CmdTellPlayersToEnableOrDisableLineObjects(bool enable)
    {
        RpcEnableOrDisableLineObjectsForOtherPlayers(enable);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcEnableOrDisableLineObjectsForOtherPlayers(bool enable)
    {
        EnableOrDisableLineObjects(enable);
    }
    public void EnableOrDisableLineObjects(bool enable)
    {
        Debug.Log("EnableOrDisableLineObjects: " + enable.ToString());
        trajectoryLineObject.enabled = enable;
        trajectoryShadowLineObject.enabled = enable;
        _landingTargetSprite.enabled = enable;
    }
    public void ResetPreviousHitValues()
    {
        //Debug.Log("ResetPreviousHitValues");
        previousHitDistance = 0f;
        previousHitAngle = 0f;
        previousHitTopSpin = 0f;
        previousHitDirection = Vector2.zero;
    }
    void ChangeHitDirection(float direction)
    {
        if (direction == 0)
            return;
        //Vector2 perpendicular = Vector2.Perpendicular(hitDirection);
        perpendicular = Vector2.Perpendicular(hitDirection);
        if (direction > 0)
            perpendicular *= -1f;

        turnRate = 5.5f / (hitDistance + 0.1f);
        // Read from the camera itself: other players' swings zoom this machine's camera back in.
        float zoomModifier = _cameraViewHole != null && _cameraViewHole.IsCameraZoomedOut ? ZoomedOutTurnModifier : 1f;
        Vector2 newDir = hitDirection + perpendicular * Time.deltaTime * turnRate * zoomModifier;
        Vector3 newTargetPos = MyBall.transform.position + (Vector3)(newDir.normalized * hitDistance);

        // check if the new target is within the bounds of the camera bounding box
        GetCameraBoundingBox();
        if (_cameraBoundingBox.OverlapPoint(newTargetPos))
        {
            //Debug.Log("ChangeHitDirection: new point is colliding with the camera bounding box at point: " + newTargetPos.ToString("0.00000"));
            hitDirection = newDir.normalized;
        }
        else
        {
            //Debug.Log("ChangeHitDirection: new point is NOT COLLIDING the camera bounding box at point: " + newTargetPos.ToString("0.00000"));            
        }
        //UpdateSpriteDirectionFromHitDirection(hitDirection);

        // old way?
        //hitDirection += perpendicular * Time.deltaTime * turnRate;

        //hitDirection = hitDirection.normalized;

        //turnRate = 0.5f / (hitDistance + 0.1f);

    }
    void ChangeHitDistance(float changeDirection)
    {
        if (changeDirection == 0)
            return;
        float newDist = hitDistance + (changeDirection * Time.deltaTime * _changeDistanceRate);
        // check if the new distance will be out of bounds
        Vector3 newTargetPos = MyBall.transform.position + (Vector3)(hitDirection.normalized * newDist);

        if (_cameraBoundingBox.OverlapPoint(newTargetPos))
        {
            //Debug.Log("ChangeHitDistance: new point is colliding with the camera bounding box at point: " + newTargetPos.ToString("0.00000"));
            hitDistance = newDist;
        }
        else
        {
            //Debug.Log("ChangeHitDistance: new point is NOT COLLIDING the camera bounding box at point: " + newTargetPos.ToString("0.00000"));
            return;
        }
        // old way
        /*hitDistance += changeDirection * Time.deltaTime * _changeDistanceRate;*/
        if (hitDistance > MaxDistanceFromClub)
            hitDistance = MaxDistanceFromClub;
        if (hitDistance <= MinDistance)
            hitDistance = MinDistance;


        // Adjust the location of the Adjusted Distance Icon
        UpdatePositionOfAdjustedDistanceIcon(hitDistance);
    }
    void ChangeDirectionFromMouseClick(Vector2 newDir)
    {
        Vector3 newTargetPos = MyBall.transform.position + (Vector3)(newDir.normalized * hitDistance);
        GetCameraBoundingBox();
        if (_cameraBoundingBox.OverlapPoint(newTargetPos))
        {
            //Debug.Log("ChangeDirectionFromMouseClick: new point is colliding with the camera bounding box at point: " + newTargetPos.ToString("0.00000"));
            hitDirection = newDir.normalized;
        }
        else
        {
            //Debug.Log("ChangeDirectionFromMouseClick: new point is NOT COLLIDING the camera bounding box at point: " + newTargetPos.ToString("0.00000") + ". Will try and adjust distance to stay in bounds?");            
        }
    }
    void UpdateSpriteDirectionFromHitDirection(Vector2 newDir)
    {
        Debug.Log("UpdateSpriteDirectionFromHitDirection: " + newDir.ToString());
        if (newDir.y >= _normalizedDirection.y)
        {
            this._golfAnimator.SetGolferDirection("up");
        }
        else if (newDir.y <= -_normalizedDirection.y)
        {
            this._golfAnimator.SetGolferDirection("down");
        }
        else
        {
            this._golfAnimator.SetGolferDirection("sideways");
        }
    }
    void UpdateAimMovement()
    {
        if (this.DirectionAndDistanceChosen)
        {
            _previousAimMovement = Vector2.zero;
            return;
        }
        if (_previousAimMovement == Vector2.zero)
            return;

        Vector2 direction = Vector2.ClampMagnitude(_previousAimMovement, 1);
        Vector3 previousAimPont = this.hitDirection * this.hitDistance;
        Vector3 newAimPosition = previousAimPont + (Vector3)(direction * _changeDistanceRate * Time.fixedDeltaTime);

        Debug.Log("UpdateAimMovement: Original position: " + previousAimPont.ToString() + " new aim direction: " + direction.ToString() + " new position: " + newAimPosition.ToString());
        // calculate distance of new position
        float distance = Vector2.Distance(Vector2.zero, newAimPosition); // since the "newAimPosition" is a localPosition, can ue Vector2.zero instead of call to transform.localPosition for the ball as well?
        if (distance > MaxDistanceFromClub)
            return;

        Debug.Log("UpdateAimMovement: set landing sprite to position of: " + _landingTargetSprite.transform.localPosition.ToString());
        this.hitDistance = distance;
        this.hitDirection = newAimPosition.normalized;
        UpdatePositionOfAdjustedDistanceIcon(this.hitDistance);
    }
    [Server]
    public void ServerSetIsPlayersTurn(bool isItTheirTurn)
    {
        this.IsPlayersTurn = isItTheirTurn;
    }
    void SyncIsPlayersTurn(bool prev, bool next, bool asServer)
    {
        if (asServer)
            return;
        if (next)
        {
            Debug.Log("SyncIsPlayersTurn: Is it " + this.PlayerName + "'s turn? " + next.ToString());
            StartPlayerTurn();
            if (this.IsLocalHuman)
            {
                GameplayManagerTopDownGolf.instance.PowerUpShowInstructions(this);
                CanPlayerUsePowerUp();
            }
        }
        else
        {

        }
    }
    public void StartPlayerTurn()
    {
        // IsPlayersTurn will be set by the game manager in a real game. This is just a place holder for now.
        //this.IsPlayersTurn = true; // old way from singleplayer mode
        SetCameraOnPlayer();
        SetPlayerOnBall();
        AttachUIToNewParent(myCamera.transform);
        DeactivateIconsForNewTurn();
        ResetSubmissionValues();
        HitSequenceStarted = false;
        UpdateBallGroundMaterial();

        // Find the closest hole to the player
        Vector3 ballPos = MyBall.transform.position;
        // Save the ball's starting position for if the player uses a mulligan
        this._ballStartPosition = ballPos;

        GameObject closestHole = FindClosestHole(ballPos);
        Vector3 aimTarget = closestHole.transform.position;
        // Check if the player has teed off yet
        if (!HasPlayerTeedOff)
        {
            if (Vector2.Distance(ballPos, GameplayManagerTopDownGolf.instance.TeeOffPosition) > 25f)
            {
                //HasPlayerTeedOff = true;
                CmdPlayerTeedOff(true);
            }
            else
            {
                aimTarget = GameplayManagerTopDownGolf.instance.TeeOffAimPoint;
                SetCurrentAimPoint(0);
            }

        }
        else
        { 
            if(GameplayManagerTopDownGolf.instance.CourseAimPoints.Count > 0)
                SetCurrentAimPoint(GameplayManagerTopDownGolf.instance.CourseAimPoints.Count - 1);
        }
        // Get the distance to the hole
        float distToHole = GetDistanceToHole(closestHole, ballPos);
        float distToAimPoint = Vector2.Distance(aimTarget, ballPos);
        hitDirection = SetInitialDirection(ballPos, aimTarget);
        // Find most appropriate club to start with based on distance to hole
        //_currentClubIndex = FindAppropriateClubToStart(distToHole);
        _currentClubIndex = FindAppropriateClubToStart(distToAimPoint);
        CurrentClub = _myClubs[_currentClubIndex];
        GameplayManagerTopDownGolf.instance.UpdateTerrainPenaltyText(IsThereATerrainFavorPenalty(MyBall.bounceContactGroundMaterial, CurrentClub.ClubType));


        // Update the Club UI stuff
        SetSelectedClubUI(CurrentClub);
        if (this.IsOwner)
        {
            //MyBall.UpdateBallZHeightLocally(0);
            CmdTellClientsSelectedClub(_currentClubIndex);
        }
            
        // update the club stats?
        GetNewClubAttributes(CurrentClub);

        GetHitStatsFromClub();
        SetPutterDistance(CurrentClub, false);
        EnableOrDisableLineObjects(true);
        //_hitMeterObject.SetActive(true);
        ActivateHitUIObjects(true);
        // Set the initial direction of the hit to be in the direction of the hole
        //hitDirection = SetInitialDirection(ballPos, closestHole.transform.position);


        // Check to see if the current club's max distance is greater than distance to the hole. If so, adjust the player's shot so that their initial hit distance is right at the hole
        DidPlayerAdjustDistance = false;
        if (MaxDistanceFromClub > distToAimPoint && distToAimPoint >= distToHole)
        {
            hitDistance = distToHole;
            UpdatePositionOfAdjustedDistanceIcon(distToHole);
        }
        ResethitTopSpinForNewTurn();
        PlayerChooseDirectionAndDistance(false);
        // Before aiming switches change-club back on for changing clubs.
        EnableYeehaw(false);
        //EnableAimPositionControls(true);
        EnableAimingActions(true);
        EnableRocketControls(false);
        UpdateCameraFollowTarget(_landingTargetSprite.gameObject);

        PlayerScoreBoard.instance.UpdatePlayerScoreBoardItemPlayerFavor(this);
    }
    [ObserversRpc]
    public void RpcSetCameraOnPlayer()
    {
        Debug.Log("RpcSetCameraOnPlayer: For player: " + this.PlayerName);
        this.SetCameraOnPlayer();
    }
    public void SetCameraOnPlayer()
    {
        // Update player so they are at the same position of the camera
        UpdateCameraFollowTarget(MyBall.MyBallObject);
        //cameraFollowScript.followTarget = MyBall.MyBallObject;
        //Vector3 cameraPos = myCamera.transform.position;
        //this.transform.position = new Vector3(cameraPos.x, cameraPos.y, 0f);
        //AttachPlayerToCamera(true, myCamera.transform);
    }
    public void SetPlayerOnBall()
    {
        // Only the owner moves their player; everyone else gets the position from the client authoritative NetworkTransform.
        // Moving it on non-owners used the local copy of the ball, which may not have synced yet at the start of a hole.
        if (!this.IsOwner)
            return;
        Debug.Log("SetPlayerOnBall: ");
        this.transform.position = MyBall.transform.position;
    }
    void DeactivateIconsForNewTurn()
    {
        _hitMeterMovingIcon.SetActive(false);
        _hitMeterPowerSubmissionIcon.SetActive(false);
        _hitMeterAccuracySubmissionIcon.SetActive(false);
    }
    [ServerRpc]
    void CmdTellPlayersToActivateHitUIObjects(bool enable)
    {
        RpcTellPlayersToActivateHitUIObjects(enable);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcTellPlayersToActivateHitUIObjects(bool enable)
    {
        ActivateHitUIObjects(enable);
    }
    void ActivateHitUIObjects(bool enable)
    {
        _hitMeterObject.SetActive(enable);
        _clubSelectionHolder.SetActive(enable);

        // Spin is only ever set by the owner, so another machine would show a dot frozen at the
        // centre. Leaving it off also keeps its raycast target from swallowing that player's clicks.
        _spinIcon.gameObject.SetActive(enable && this.IsLocalHuman);

        if (!_clubSwitchIndicator)
            return;

        // Other machines show this player's club, but only the person playing it can switch it.
        bool showIndicator = enable && this.IsLocalHuman;
        _clubSwitchIndicator.gameObject.SetActive(showIndicator);
        if (showIndicator)
            _clubSwitchIndicator.RefreshBinding();
    }
    void GetHitStatsFromClub()
    {
        // code to get the max distance from different club objects here. Right now just a place holder
        // old way
        //hitDistance = MaxDistanceFromClub;

        float newDist = MaxDistanceFromClub;
        Vector3 ballPos = MyBall.transform.position;
        Vector3 newTargetPos = ballPos + (Vector3)(hitDirection.normalized * newDist);
        GetCameraBoundingBox();

        if (!this.HasPlayerTeedOff)
        {
            Debug.Log("GetHitStatsFromClub: player has NOT teed off yet!");
            // Get direction to the aim point
            //bool isAimingAtAimPoint = false;
            //Vector2 dirToAimPoint = (GameplayManagerTopDownGolf.instance.TeeOffAimPoint - ballPos).normalized;
            //if (Vector2.Angle(dirToAimPoint, hitDirection) < 15f)
            //{
            //    Debug.Log("GetHitStatsFromClub: Player aim direction is LESS than 15 degrees away from aim point");
            //    isAimingAtAimPoint = true;
            //}
            //else
            //{
            //    Debug.Log("GetHitStatsFromClub: Player aim direction is MORE than 15 degrees away from aim point");
            //}

            if (IsPlayerAimingAtAimPoint(ballPos, GameplayManagerTopDownGolf.instance.TeeOffAimPoint))
            {
                float distanceToAimPoint = Vector2.Distance(MyBall.transform.position, GameplayManagerTopDownGolf.instance.TeeOffAimPoint);
                if (MaxDistanceFromClub > distanceToAimPoint)
                {
                    newDist = distanceToAimPoint;
                }
            }
            // Get the distance to the tee off point. If the max distance from club is greater than distance to tee off aim point, set the hit distance to distance to tee off aim point
            //float distanceToAimPoint = Vector2.Distance(MyBall.transform.position, GameplayManagerTopDownGolf.instance.TeeOffAimPoint);
            //if (MaxDistanceFromClub > distanceToAimPoint && isAimingAtAimPoint)
            //{
            //    newDist = distanceToAimPoint;
            //}
        }
        else
        {
            Debug.Log("GetHitStatsFromClub: player HAS teed off already!");
            Vector2 dirToHole = (FindClosestHole(ballPos).transform.position - ballPos).normalized;

            if (IsPlayerAimingAtAimPoint(ballPos, FindClosestHole(ballPos).transform.position))
            {
                if (MaxDistanceFromClub > this.DistanceToHole)
                {
                    newDist = this.DistanceToHole;
                }
            }
        }

        if (_cameraBoundingBox.OverlapPoint(newTargetPos))
        {
            Debug.Log("GetHitStatsFromClub: new point is colliding with the camera bounding box at point: " + newTargetPos.ToString("0.00000") + ". No change to hit distance.");
            hitDistance = newDist;
        }
        else
        {

            //Vector3 inBoundsPos = GetNearestPointInBounds(ballPos, newTargetPos, hitDirection);
            //hitDistance = Vector2.Distance(inBoundsPos, ballPos);
            hitDistance = GetInBoundsDistance(newDist, hitDirection, ballPos);
            Debug.Log("GetHitStatsFromClub: new point is NOT COLLIDING the camera bounding box at point: " + newTargetPos.ToString("0.00000") + ". CHANGING hit distance to: " + hitDistance + " from original distance: " + newDist.ToString());
        }

        hitAngle = DefaultLaunchAngleFromClub;
        //SpinDividerFromClub = 1f; // get this from the actual club object later?
        UpdatePositionOfAdjustedDistanceIcon(hitDistance);
        MinDistance = GetMinDistance(hitDistance);
        // maybe also set the icon movement speed based on the club?
    }
    bool IsPlayerAimingAtAimPoint(Vector3 ballPos, Vector3 aimPos)
    {
        Vector2 dirToAimPoint = (aimPos - ballPos).normalized;
        if (Vector2.Angle(dirToAimPoint, hitDirection) < 15f)
        {
            Debug.Log("IsPlayerAimingAtAimPoint: Player aim direction is LESS than 15 degrees away from aim point");
            return true;
        }
        else
        {
            Debug.Log("IsPlayerAimingAtAimPoint: Player aim direction is MORE than 15 degrees away from aim point");
            return false;
        }
    }
    public float GetMinDistance(float distance)
    {
        float minDistPercentage = (_centerAccuracyPosition - (_furthestLeftAccuracyPosition - MyBall.pixelUnit)) / _distancePositionLength;
        float minDistance = distance * minDistPercentage;


        Debug.Log("GetMinDistance: min distance: " + minDistance);
        return minDistance;
    }
    void UpdatePositionOfAdjustedDistanceIcon(float newDistance)
    {
        if (newDistance == MaxDistanceFromClub)
        {
            _adjustedDistanceIcon.SetActive(false);
            //DidPlayerAdjustDistance = false;
        }
        else
        {
            _adjustedDistanceIcon.SetActive(true);
            //DidPlayerAdjustDistance = true;
        }


        // Get the new distance as a percentage of the max distance
        float distancePercentage = newDistance / MaxDistanceFromClub;
        if (distancePercentage > 1.0f)
            distancePercentage = 1.0f;
        float adjustedDistancePosition = _maxDistancePosition + (_distancePositionLength - (_distancePositionLength * distancePercentage));

        // Update the local postion of the adjustedDistanceIcon
        //Vector2 newPos = _adjustedDistanceIcon.transform.localPosition;
        //newPos.x = adjustedDistancePosition;
        //_adjustedDistanceIcon.transform.localPosition = newPos;
        _adjustedDistanceIcon.transform.localPosition = new Vector3(adjustedDistancePosition, 0f, 0f);
        TargetDistanceXPosForPlayer = adjustedDistancePosition;

    }
    void StartHitMeterSequence()
    {
        Debug.Log("StartHitMeterSequence: ");
        // Placeholder until the actual hit meter stuff is added
        //MyBall.HitBall(hitDistance, hitAngle, hitTopSpin, hitDirection);
        ResetIconPositions();
        ResetSubmissionValues();
        ResetPerfectSubmissions();
        BeginMovingHitMeter();

        ZoomCameraBackIn();

        // IsPlayersTurn will be set by the game manager in a real game. This is just a place holder for now.
        //this.IsPlayersTurn = false;
        if (IsOwner)
            CmdStartHitMeterSequence();
    }
    // The camera belongs to this machine, so the zoomed out aiming to switch off with it is this machine's
    // person's, whichever golfer's action asked for it - another player's, or a bot the host owns.
    void ZoomCameraBackIn()
    {
        if (!_cameraViewHole.IsCameraZoomedOut)
            return;

        _cameraViewHole.ZoomOutCamera();
        GolfPlayerTopDown localPlayer = this.IsLocalHuman ? this : GameplayManagerTopDownGolf.instance != null ? GameplayManagerTopDownGolf.instance.LocalGolfPlayer : null;
        if (localPlayer != null)
            localPlayer.ResetEnableZoomOutAim(_cameraViewHole.IsCameraZoomedOut);
    }
    [ServerRpc]
    void CmdStartHitMeterSequence()
    {
        RpcStartHitMeterSequence();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcStartHitMeterSequence()
    {
        ResetIconPositions();
        ResetSubmissionValues();
        BeginMovingHitMeter();

        ZoomCameraBackIn();
    }
    void ResetIconPositions()
    {
        _hitMeterMovingIcon.transform.localPosition = new Vector3(_centerAccuracyPosition, 0f, 0f);
        _hitMeterPowerSubmissionIcon.transform.localPosition = Vector3.zero;
        _hitMeterAccuracySubmissionIcon.transform.localPosition = Vector3.zero;

        //_hitMeterMovingIcon.SetActive(true);
        ActivateMovingIcon(true);
    }
    void ResetSubmissionValues()
    {
        _powerSubmitted = false;
        _accuracySubmitted = false;
        IsShanked = false;
    }
    void BeginMovingHitMeter()
    {
        _moveRight = false;
        _moveHitMeterIcon = true;
        // Stays set for the rest of the turn, and is cleared by StartPlayerTurn. Map maker drop-in
        // reads it to stop the ball being moved once the shot is under way.
        HitSequenceStarted = true;
    }
    void MoveHitMeterIcon()
    {
        Vector3 newPos = _hitMeterMovingIcon.transform.localPosition;
        int moveDirection = -1;
        if (_moveRight)
            moveDirection = 1;

        newPos.x += _moveSpeed * Time.deltaTime * moveDirection;

        if (newPos.x < _maxDistancePosition)
        {
            newPos.x = _maxDistancePosition;
            _moveRight = true;
        }
        else if (_moveRight && !_powerSubmitted && newPos.x > _centerAccuracyPosition)
        {
            Debug.Log("MoveHitMeterIcon: Icon bounced back and is past origin point without player submitting a power value. Shank?");
            _moveHitMeterIcon = false;
            ActivateMovingIcon(false);
            SetShank();
            GetPermissionToStartHitFromServer();
        }
        else if (newPos.x > _furthestRightAccuracyPosition)
        {
            newPos.x = _furthestRightAccuracyPosition;
            _moveHitMeterIcon = false;
            ActivateMovingIcon(false);

            if (!_accuracySubmitted && this.IsOwner)
            {
                Debug.Log("MoveHitMeterIcon: Accuracy meter off the right edge without accuracy submitted by player. SHANKED!!!");
                //IsShanked = true;
                SetShank();
                // change this to the player sending a command to the server to see if they swing normally or do the "struck by lightning" swing instead
                //_golfAnimator.StartSwing();
                GetPermissionToStartHitFromServer();
            }

        }

        _hitMeterMovingIcon.transform.localPosition = newPos;
    }
    void SetHitPowerValue()
    {
        Debug.Log("SetHitPowerValue");
        float iconXPosition = GetMovingIconXPosition();


        // Check if player was close to their target? If they are close enough, give it to them!        
        if (IsCloseEnoughToTargetPosition(TargetDistanceXPosForPlayer, iconXPosition))
        {
            iconXPosition = TargetDistanceXPosForPlayer;
            PerfectPowerSubmission();
        }

        ActivateSubmissionIcon(_hitMeterPowerSubmissionIcon, iconXPosition);
        HitPowerSubmitted = GetHitPowerFromXPosition(iconXPosition, MaxDistanceFromClub);
        _powerSubmitted = true;
        if (IsOwner)
            CmdSetHitPowerValue(iconXPosition);

    }
    [ServerRpc]
    void CmdSetHitPowerValue(float iconPosition)
    {
        RpcSetHitPowerValue(iconPosition);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcSetHitPowerValue(float iconPosition)
    {
        ActivateSubmissionIcon(_hitMeterPowerSubmissionIcon, iconPosition);
        _powerSubmitted = true;
    }
    float GetMovingIconXPosition()
    {
        float xPos = _hitMeterMovingIcon.transform.localPosition.x;
        /*float minXToGetMaxHit = _maxDistancePosition + (MyBall.pixelUnit * 2);
        if (xPos <= minXToGetMaxHit)
        {
            Debug.Log("GetMovingIconXPosition: Got a max hit! Real x position: " + xPos.ToString()); 
            xPos = _maxDistancePosition;
        }*/

        if (xPos <= _maxDistancePosition)
            xPos = _maxDistancePosition;
        if (xPos >= _furthestRightAccuracyPosition)
            xPos = _furthestRightAccuracyPosition;

        Debug.Log("GetMovingIconXPosition: " + xPos.ToString());
        return xPos;
    }
    void ActivateSubmissionIcon(GameObject submissionIcon, float xPos)
    {
        Debug.Log("ActivateSubmissionIcon: for x position: " + xPos);
        submissionIcon.transform.localPosition = new Vector3(xPos, 0f, 0f);
        submissionIcon.SetActive(true);
    }
    float GetHitPowerFromXPosition(float xPos, float maxHitDistance)
    {
        // for testing only
        //return maxHitDistance * 0.94f;
        //return maxHitDistance;


        float hitPowerFromXPosition = 0f;

        float distFromZero = _centerAccuracyPosition - xPos;
        float distPercentage = distFromZero / _distancePositionLength;
        hitPowerFromXPosition = maxHitDistance * distPercentage;
        Debug.Log("GetHitPowerFromXPosition: " + hitPowerFromXPosition.ToString());
        return hitPowerFromXPosition;
    }
    void SetHitAccuracyValue()
    {
        Debug.Log("SetHitAccuracyValue");
        float iconXPosition = GetMovingIconXPosition();


        if (IsCloseEnoughToTargetPosition(_centerAccuracyPosition, iconXPosition))
        {
            iconXPosition = _centerAccuracyPosition;
            PerfectAccuracySubmission();
        }

        ActivateSubmissionIcon(_hitMeterAccuracySubmissionIcon, iconXPosition);

        float accuracyDistance = GetAccuracyDistance(iconXPosition, _centerAccuracyPosition);
        if (!IsShanked)
        {
            ModifiedHitDirection = ModifyHitDirectionFromAccuracy(hitDirection, accuracyDistance);
        }
        _accuracySubmitted = true;
        if (IsOwner)
            CmdSetHitAccuracyValue(iconXPosition);
    }
    [ServerRpc]
    void CmdSetHitAccuracyValue(float iconPosition)
    {
        RpcSetHitAccuracyValue(iconPosition);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcSetHitAccuracyValue(float iconPosition)
    {
        ActivateSubmissionIcon(_hitMeterAccuracySubmissionIcon, iconPosition);
        _accuracySubmitted = true;
    }
    bool IsCloseEnoughToTargetPosition(float targetPosition, float submittedPosition)
    {
        bool isCloseEnoughToTargetPosition = false;

        float diff = Mathf.Abs(targetPosition - submittedPosition);
        if (diff <= (MyBall.pixelUnit * 2))
            isCloseEnoughToTargetPosition = true;

        Debug.Log("IsCloseEnoughToTargetPosition: returning: " + isCloseEnoughToTargetPosition.ToString() + " target position: " + targetPosition.ToString() + " submitted position: " + submittedPosition.ToString());
        return isCloseEnoughToTargetPosition;
    }
    float GetAccuracyDistance(float submittedPosition, float basePosition)
    {
        float accuracyDistance = submittedPosition - basePosition;

        if (accuracyDistance > _accuracyRange)
            accuracyDistance = _accuracyRange;
        if (accuracyDistance < -_accuracyRange)
        {
            Debug.Log("GetAccuracyDistance: Shanked!!! accuracy distance was: " + accuracyDistance.ToString() + " submitted position: " + submittedPosition.ToString() + " base position: " + basePosition.ToString());
            accuracyDistance = -_accuracyRange;
            //IsShanked = true;
            SetShank();
        }



        Debug.Log("GetAccuracyDistance: accuracy distance is: " + accuracyDistance.ToString());
        return accuracyDistance;
    }
    // How many degrees an accuracy press this far from the centre turns a shot with this club. Putts are punished
    // most, then drives after the tee shot; favor and the accuracy power-up scale it.
    public float AccuracyTurnDegrees(ClubTopDown club, float accuracyDistance)
    {
        accuracyDistance *= -2.5f;
        if (club.ClubType == "putter")
            accuracyDistance *= 2.5f;
        if (club.ClubType == "driver")
        {
            if (this.HasPlayerTeedOff)
                accuracyDistance *= 2.5f;
            else
                accuracyDistance *= 1.5f;
        }
        return accuracyDistance * this.AccuracyFavorModifier * this.PowerUpAccuracyModifier;
    }
    Vector2 ModifyHitDirectionFromAccuracy(Vector2 direction, float accuracyDistance)
    {
        //for testing only
        //return direction;
        
        
        Vector2 newDir = Vector2.zero;

        // If the hit is perfectly accurate, don't adjust the direction from where the player aimed
        if (accuracyDistance == 0)
            return direction;
        if (this.UsedPowerupThisTurn && this.UsedPowerUpType == "accuracy")
        {
            Debug.Log("ModifyHitDirectionFromAccuracy: Player used accuracy power up. Return perfect accuracy by returning the original direction?");
            return direction;
        }


        float newAccuracyDistance = AccuracyTurnDegrees(CurrentClub, accuracyDistance);

        // https://www.youtube.com/watch?v=HH6JzH5pTGo
        var rotation = Quaternion.AngleAxis(newAccuracyDistance, Vector3.forward);
        newDir = (rotation * direction).normalized;
        Debug.Log("ModifyHitDirectionFromAccuracy: The new direction is: " + newDir.ToString() + " based on the original direction: " + direction.ToString() + " rotate " + accuracyDistance.ToString() + " degrees from rotation of: " + rotation.ToString());
        return newDir;
    }
    void ActivateMovingIcon(bool enable)
    {
        _hitMeterMovingIcon.SetActive(enable);
    }
    public void SubmitHitToBall()
    {
        if (!this.IsOwner)
            return;
        Debug.Log("SubmitHitToBall: For player: " + this.PlayerName);
        // This will all need to be updated when the network animator is used to make sure only the owner makes certain calls, but that the clients still play sounds and stuff?
        bool playerTeeOffSound = false;
        if (!this.HasPlayerTeedOff)
        {
            //GameplayManagerTopDownGolf.instance.PlayerTeedOff(this); // this needs to be updated on the server
            CmdTellServerPlayerTeedOff();
            CmdPlayerTeedOff(true);
            //this.HasPlayerTeedOff = true;

            playerTeeOffSound = true;

        }
        else
        {
            CheckTerrainFavorPenalty(MyBall.bounceContactGroundMaterial, CurrentClub.ClubType);
        }

        this.PlayerScore.PlayerHitBall();

        // Testing a hole from the map maker: remember where this shot was played from, so it can be
        // walked back. The ball is still on its spot here; it only starts moving in Update.
        if (MapMakerDropInSession.IsActive && MyBall != null)
            _dropInShotPositions.Add(MyBall.transform.position);

        //GameplayManagerTopDownGolf.instance.ResetCurrentPlayer();
        CmdResetCurrentPlayer();
        //GameplayManagerTopDownGolf.instance.LightningAfterPlayerHit();

        // save info for what sound to play to later be sent to the clients
        string soundName = null;
        float soundVolume = 1.0f;

        if (!IsShanked)
        {
            if (CurrentClub.ClubType == "putter")
            {
                MyBall.PuttBall(ModifiedHitDirection, HitPowerSubmitted);
                //MyBall.PuttBall(new Vector2 (1f,0f), 10f);                
                //SoundManager.instance.PlaySound("golfball-hit", 0.8f);
                soundName = _ballSounds.HitOffGround;
                soundVolume = 0.8f;
            }
            else
            {
                MyBall.HitBall(HitPowerSubmitted, hitAngle, hitTopSpin, ModifiedHitDirection, hitLeftOrRightspin);
                //MyBall.HitBall(CurrentClub.MaxHitDistance, hitAngle, hitTopSpin, ModifiedHitDirection, hitLeftOrRightspin);
                if (playerTeeOffSound)
                {
                    //SoundManager.instance.PlaySound("golfball-teeoff", 1f);
                    soundName = _ballSounds.HitTeeOff;
                }
                else
                {
                    //SoundManager.instance.PlaySound("golfball-hit", 1f);
                    soundName = _ballSounds.HitOffGround;
                }

            }
            if (this._canUseRocketPower)
                EnableRocketControls(true);
            else
                EnableRocketControls(false);
        }
        else
        {
            Debug.Log("Was ball shanked? " + IsShanked.ToString());
            DoTheShank();
            SoundManager.instance.PlaySound("golfball-shank", 1f);
            soundName = _ballSounds.HitShank;
            //MyBall.HitBall(100, hitAngle, hitTopSpin, new Vector2(1f, 0f), hitLeftOrRightspin);
        }
        if (!string.IsNullOrEmpty(soundName))
        {
            SoundManager.instance.PlaySound(soundName, soundVolume);
            CmdPlaySoundForClients(soundName, soundVolume);
        }
        //this.IsPlayersTurn = false;
        CmdEndPlayersTurn();
        ActivateHitUIObjects(false);
        CmdTellPlayersToActivateHitUIObjects(false);
        AttachUIToNewParent(this.transform);
        CmdTellPlayersToAttachUIToSelf();
        //AttachPlayerToCamera(false, myCamera.transform);
        UpdateCameraFollowTarget(MyBall.MyBallObject);
        EnableOrDisableLineObjects(false);
        CmdTellPlayersToEnableOrDisableLineObjects(false);

        //SpawnPowerUpObjects();
        CmdRemoveUsedPowerUps();

    }
    [ServerRpc]
    void CmdPlaySoundForClients(string soundName, float soundVolume)
    {
        RpcPlaySoundForClients(soundName, soundVolume);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcPlaySoundForClients(string soundName, float soundVolume)
    {
        if (string.IsNullOrEmpty(soundName))
            return;
        SoundManager.instance.PlaySound(soundName, soundVolume);
    }
    public void UpdateHitSpinForPlayer(Vector2 newSpin)
    {
        if (!base.IsOwner)
            return;
        //hitTopSpinSubmitted = newSpin.normalized;
        hitTopSpinSubmitted = newSpin;
        //Debug.Log("UpdateHitSpinForPlayer: new spin submitted: " + newSpin.ToString() + " hitTopSpinSubmitted will then be: " + hitTopSpinSubmitted.ToString());
        UpdateTopSpin(hitTopSpinSubmitted.y);
        UpdateLeftRightSpin(hitTopSpinSubmitted.x);
        if (DirectionAndDistanceChosen)
            PlayerChooseDirectionAndDistance(false);
    }
    void UpdateTopSpin(float newTopSpin)
    {
        // Instead of using these TopSpinPositiveModifer and TopSpinNegativeModifer values, a range of possible values for top/back spin should be calculated based on the clubs Max top/back spin values
        //Debug.Log("UpdateTopSpin: newTopSpin:" + newTopSpin.ToString());
        if (newTopSpin == 0f)
            hitTopSpin = 0f;

        if (newTopSpin > 0)
            hitTopSpin = MaxTopSpinFromClub * newTopSpin;
        else
            hitTopSpin = MaxBackSpinFromClub * -newTopSpin; // flipping the negative because "MaxBackSpinFromClub" will be a negative value. Maybe change that in the Club script/prefab so MaxBackSpinFromClub positive...(make it the aboslute value of the max back spin) [wait don't do that since elsewhere the negative value is used for the range of back/top spin and other calculations or whatever]

        // Old way that didn't calculate the values based on the max ranges from the club for spins
        /*else if (newTopSpin > 0)
        {
            hitTopSpin = (newTopSpin * TopSpinPositiveModifer) / SpinDividerFromClub;
        }
        else if (newTopSpin < 0)
        {
            hitTopSpin = (newTopSpin * TopSpinNegativeModifer) / SpinDividerFromClub;
        }*/

        AdjustLaunchAngleFromTopSpin(hitTopSpin);
    }
    void UpdateLeftRightSpin(float newLeftOrRightSpin)
    {
        if (newLeftOrRightSpin == 0f)
            hitLeftOrRightspin = 0f;

        hitLeftOrRightspin = MaxSideSpinFromClub * newLeftOrRightSpin;

        // Old way that didn't calculate the values based on the max ranges from the club for spins
        /*else
        {
            hitLeftOrRightspin = (newLeftOrRightSpin * TopSpinPositiveModifer) / SpinDividerFromClub;
        }*/

    }
    void AdjustLaunchAngleFromTopSpin(float spin)
    {
        hitAngle = LaunchAngleForTopSpin(DefaultLaunchAngleFromClub, spin);
    }
    // Topspin flattens the launch and backspin steepens it.
    public static float LaunchAngleForTopSpin(float defaultAngle, float topSpin)
    {
        if (topSpin == 0)
            return defaultAngle;
        if (topSpin > 0)
            return defaultAngle * (1f - ((topSpin * 6f) / 100f));
        return defaultAngle * (1f + ((topSpin * -3f) / 100f));
    }
    // The spin a spin input from -1 to 1 gives with this club: up is topspin, down backspin, sideways side spin.
    public static float TopSpinForInput(ClubTopDown club, float input)
    {
        return input > 0 ? club.MaxTopSpin * input : club.MaxBackSpin * -input;
    }
    void ResethitTopSpinForNewTurn()
    {
        hitTopSpinSubmitted = Vector2.zero;
        _spinIcon.ResetIconPosition();
    }
    void StartGameWithDriver()
    {
        for (int i = 0; i < _myClubs.Length; i++)
        {
            if (_myClubs[i].ClubType == "driver")
            {
                CurrentClub = _myClubs[i];
                _currentClubIndex = i;
                SetSelectedClubUI(CurrentClub);
                if (this.IsOwner)
                    CmdTellClientsSelectedClub(_currentClubIndex);
                break;
            }
        }
    }
    // direction is +1 for the next club in the bag and -1 for the previous one. The key and the down
    // arrow both ask for +1; only the up arrow asks for -1.
    void ChangeCurrentClub(int direction)
    {
        // Make sure the ground material for the ball is up-to-date so you select the right clubS? May only be necessary for testing right now...
        UpdateBallGroundMaterial();

        if (!IsAnotherClubUsable())
        {
            if (_clubSwitchIndicator)
                _clubSwitchIndicator.FlashRefused();
            return;
        }

        int oldIndex = _currentClubIndex;
        _currentClubIndex = NextUsableClubIndex(_currentClubIndex, direction);
        // Play the change club sound if the clubs will be different
        if (CurrentClub != _myClubs[_currentClubIndex])
        {
            SoundManager.instance.PlaySound("golf-change-club", 1f);
        }
        CurrentClub = _myClubs[_currentClubIndex];

        GetNewClubAttributes(CurrentClub);
        GetHitStatsFromClub();

        // Maybe remove this later so the spin isn't always reset when the club is changed, but rather the spin values are updated to accomadate the new club?
        //ResethitTopSpinForNewTurn();

        // Update the Club UI stuff
        SetSelectedClubUI(CurrentClub);
        SetPutterDistance(CurrentClub, false);
        // Update spin values to adjust for new clubs
        if (hitTopSpin > 0)
            UpdateTopSpin(hitTopSpin / _myClubs[oldIndex].MaxTopSpin);
        else
            UpdateTopSpin(hitTopSpin / _myClubs[oldIndex].MaxBackSpin);
        UpdateLeftRightSpin(hitLeftOrRightspin / _myClubs[oldIndex].MaxSideSpin);

        GameplayManagerTopDownGolf.instance.UpdateTerrainPenaltyText(IsThereATerrainFavorPenalty(MyBall.bounceContactGroundMaterial, CurrentClub.ClubType));

        if (this.IsOwner)
            CmdTellClientsSelectedClub(_currentClubIndex);
    }
    void SetSelectedClubUI(ClubTopDown club)
    {
        _selectedClubTextImage.sprite = club.ClubTextSprite;
        _selectedClubImage.sprite = club.ClubImageSprite;

        // An Image with no sprite draws a solid white box, so they stay off until there is art to show.
        _selectedClubTextImage.enabled = _selectedClubTextImage.sprite != null;
        _selectedClubImage.enabled = _selectedClubImage.sprite != null;
    }
    void GetNewClubAttributes(ClubTopDown club)
    {
        MaxDistanceFromClub = GetDistanceFromClub(club);
        DefaultLaunchAngleFromClub = GetLaunchAngleFromClub(club);
        SpinDividerFromClub = GetSpinDividerFromClub(club);
        MaxTopSpinFromClub = GetMaxTopSpinFromClub(club);
        MaxBackSpinFromClub = GetMaxBackSpinFromClub(club);
        MaxSideSpinFromClub = GetMaxSideSpinFromClub(club);
    }
    // The club's full distance for this player from where the ball lies now: favor, power-up and lie included.
    public float GetDistanceFromClub(ClubTopDown club)
    {
        float dist = club.MaxHitDistance;

        // Modify the max distance of the club based on the player's distance favor modifer, but not for putters
        // but do add the distance modifiers if it is minigolf?
        if (club.ClubType != "putter" || GameplayManagerTopDownGolf.instance.CurrentHoleInCourse.IsMiniGolf)
        {
            //dist *= this.DistanceFavorModifier;
            //float newDist = dist * this.DistanceFavorModifier;
            float newDist = dist * this.DistanceFavorModifier * this.PowerUpDistanceModifier;
            Debug.Log("GetDistanceFromClub: New hit distance of: " + newDist.ToString() + " compared to original distance of: " + dist.ToString() + ". Player " + this.PlayerName + " has DistanceFavorModifier of: " + DistanceFavorModifier.ToString() + " based on favor of: " + this.FavorWeather.ToString());
            dist = newDist;
        }

        // code here to adjust hit distance if it is in rough terrain or a trap
        if (MyBall.bounceContactGroundMaterial == "rough")
        {
            dist *= club.RoughTerrainDistModifer;
        }
        if (MyBall.bounceContactGroundMaterial.Contains("deep rough"))
        {
            dist *= club.DeepRoughTerrainDistModifer;
        }
        else if (MyBall.bounceContactGroundMaterial.Contains("trap") && club.ClubType != "wedge")
        {
            dist *= club.TrapTerrainDistModifer;
        }

        return dist;
    }
    float GetLaunchAngleFromClub(ClubTopDown club)
    {
        float angle = club.DefaultLaunchAngle;
        return angle;
    }
    float GetSpinDividerFromClub(ClubTopDown club)
    {
        float spinDiv = club.SpinDivider;
        return spinDiv;
    }
    float GetMaxTopSpinFromClub(ClubTopDown club)
    {
        float topMax = club.MaxTopSpin;
        return topMax;
    }
    float GetMaxBackSpinFromClub(ClubTopDown club)
    {
        float backMax = club.MaxBackSpin;
        return backMax;
    }
    float GetMaxSideSpinFromClub(ClubTopDown club)
    {
        float sideMax = club.MaxSideSpin;
        return sideMax;
    }
    void UpdateBallGroundMaterial()
    {
        MyBall.UpdateGroundMaterial();
    }
    // Whether a switch would actually reach a different club. A sand trap allows only the wedge, mini golf
    // only the putter and a tee off challenge only its own type, so on those the switch has nowhere to go.
    bool IsAnotherClubUsable()
    {
        for (int i = 0; i < _myClubs.Length; i++)
        {
            if (_myClubs[i] == CurrentClub)
                continue;
            if (CanClubBeUsedOnCurrentGround(_myClubs[i]))
                return true;
        }

        return false;
    }
    public bool CanClubBeUsedOnCurrentGround(ClubTopDown club)
    {
        if (GameplayManagerTopDownGolf.instance.CurrentHoleInCourse.IsMiniGolf)
        {
            if (club.ClubType != "putter")
                return false;
        }
        if (GameplayManagerTopDownGolf.instance.IsTeeOffChallenge)
        {
            if (club.ClubType != GameplayManagerTopDownGolf.instance.TeeOffChallengeClubType)
                return false;
        }
        if (MyBall.bounceContactGroundMaterial.Contains("rough"))
        {
            if (club.ClubType == "putter")
                return false;
        }
        if (MyBall.bounceContactGroundMaterial.Contains("trap"))
        {
            /*if (club.ClubType == "putter" || club.ClubType == "driver")
                return false;*/
            if (club.ClubType != "wedge")
                return false;
        }
        return true;
    }
    // Walks the bag the way the player asked until a club suits the ground, so one the ground forbids
    // is stepped over rather than bounced off. Searching from index 0 instead sends every skip to the
    // same club whichever way the player was going, which strands them on it. IsAnotherClubUsable has
    // already established that a usable club exists.
    int NextUsableClubIndex(int fromIndex, int direction)
    {
        int step = direction < 0 ? -1 : 1;
        int index = fromIndex;

        for (int i = 0; i < _myClubs.Length; i++)
        {
            index += step;
            if (index >= _myClubs.Length)
                index = 0;
            else if (index < 0)
                index = _myClubs.Length - 1;

            if (CanClubBeUsedOnCurrentGround(_myClubs[index]))
                return index;
        }

        return fromIndex;
    }
    int GetFirstClubThatCanHitOnThisGround()
    {
        int firstIndex = 0;

        // always return a putter for minigolf
        if (GameplayManagerTopDownGolf.instance.CurrentHoleInCourse.IsMiniGolf)
        {
            return GetClubIndexForTeeOffChallenege("putter");
        }
        if (GameplayManagerTopDownGolf.instance.IsTeeOffChallenge)
        {
            return GetClubIndexForTeeOffChallenege(GameplayManagerTopDownGolf.instance.TeeOffChallengeClubType);
        }


        for (int i = 0; i < _myClubs.Length; i++)
        {
            if (CanClubBeUsedOnCurrentGround(_myClubs[i]))
            {
                return i;
            }
        }

        return firstIndex;
    }
    void SetShank()
    {
        Debug.Log("SetShank: ");
        this.IsShanked = true;
        EnableSubmitHit(false);
    }
    void DoTheShank()
    {
        Debug.Log("DoTheShank");
        HitPowerSubmitted = ShankDistance(MinDistance);
        ModifiedHitDirection = ShankDirection(hitDirection);
        // If this is a putt, there is enough information to complete the shanked putt
        // if it is a normal hit, get spin info as well before hitting
        if (CurrentClub.ClubType == "putter")
        {
            Debug.Log("DoTheShank: Putting with new direction of: " + ModifiedHitDirection.ToString() + " and new power of: " + HitPowerSubmitted.ToString());
            MyBall.PuttBall(ModifiedHitDirection, HitPowerSubmitted);
        }
        else
        {
            float shankAngle = ShankAngle(hitAngle);
            float shankTopSpin = ShankTopSpin(MaxBackSpinFromClub, MaxTopSpinFromClub);
            float shankSideSpin = ShankSideSpin(-MaxSideSpinFromClub, MaxSideSpinFromClub);
            Debug.Log("DoTheShank: Hitting with new direction of: " + ModifiedHitDirection.ToString() + " and new power of: " + HitPowerSubmitted.ToString() + " and new launch angle of: " + shankAngle.ToString() + " and new top spin of: " + shankTopSpin.ToString() + " and new side spin of: " + shankSideSpin.ToString());
            MyBall.HitBall(HitPowerSubmitted, shankAngle, shankTopSpin, ModifiedHitDirection, shankSideSpin);
        }

    }
    float ShankDistance(float dist)
    {
        return UnityEngine.Random.Range((dist * 0.15f), dist);
    }
    Vector2 ShankDirection(Vector2 dir)
    {
        Vector2 shankDir = dir;

        // Get the rotation from the hit direction to shank
        float rotAngle = 90f * (UnityEngine.Random.Range(0.1f, 0.9f));
        // Multiple the rotation by 1 or -1 randomly
        int negOrPos = UnityEngine.Random.Range(0, 2) * 2 - 1;
        rotAngle *= negOrPos;
        // Convert rotation angle value to Quaternion value to be used by unity to rotate along Z axis
        Quaternion rot = Quaternion.AngleAxis(rotAngle, Vector3.forward);

        // Get new direction based on rotation
        shankDir = (rot * dir).normalized;
        Debug.Log("ShankDirection: original direction: " + dir.ToString() + " new shanked direction: " + shankDir.ToString());

        return shankDir;
    }
    float ShankAngle(float angle)
    {
        float shankAngle = angle;
        shankAngle *= (UnityEngine.Random.Range(0.25f, 1.25f));
        return shankAngle;
    }
    float ShankTopSpin(float maxBack, float maxTop)
    {
        return UnityEngine.Random.Range(maxBack, maxTop);
    }
    float ShankSideSpin(float minSideSpin, float maxSideSpin)
    {
        return UnityEngine.Random.Range(minSideSpin, maxSideSpin);
    }
    void UpdateCameraFollowTarget(GameObject objectToFollow)
    {
        cameraFollowScript.followTarget = objectToFollow;
        //cameraFollowScript.UpdateCameraFollow(objectToFollow.transform);
    }
    [ServerRpc]
    void CmdTellPlayersToAttachUIToSelf()
    {
        RpcAttachUIToSelf();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcAttachUIToSelf()
    {
        AttachUIToNewParent(this.transform);
    }
    // Only the world-space pieces move between the camera and the player. The club selection and the
    // spin icon live on the player's canvas and must never be reparented, or they leave the canvas.
    void AttachUIToNewParent(Transform newParent)
    {
        Vector3 localTransformPosition = _hitMeterObject.transform.localPosition;
        _hitMeterObject.transform.parent = newParent;
        _hitMeterObject.transform.localPosition = localTransformPosition;
        localTransformPosition = _windUIHolder.transform.localPosition;
        _windUIHolder.transform.parent = newParent;
        _windUIHolder.transform.localPosition = localTransformPosition;
    }
    void AttachPlayerToCamera(bool attach, Transform newParent)
    {
        //Vector3 localTransform = this.transform.localPosition;
        if (attach)
        {
            this.transform.parent = newParent;
            this.transform.localPosition = Vector3.zero;
        }
        else
        {
            this.transform.parent = null;
            this.transform.localPosition = Vector3.zero;
        }
    }
    void SetPutterDistance(ClubTopDown club, bool fromShift)
    {
        if (club.ClubType != "putter")
        {
            _puttDistanceTextImage.enabled = false;
            return;
        }

        if (!fromShift)
        {
            _isShortPutt = false;
        }
        else
        {
            _isShortPutt = !_isShortPutt;
            if (_isShortPutt)
                MaxDistanceFromClub = GetDistanceFromClub(club) / 4f;
            else
                GetNewClubAttributes(club);

            hitDistance = MaxDistanceFromClub;
            UpdatePositionOfAdjustedDistanceIcon(hitDistance);
            MinDistance = GetMinDistance(hitDistance);
        }

        _puttDistanceTextImage.sprite = _isShortPutt ? _shortPuttTextImage : _longPuttTextImage;
        _puttDistanceTextImage.enabled = true;
    }
    Vector2 SetInitialDirection(Vector3 ballPos, Vector3 aimPoint)
    {
        // Find the flag hole objects
        /*GameObject[] flagHoles = GameObject.FindGameObjectsWithTag("golfHole");

        if (flagHoles.Length > 0)
        {
            int closestHoleIndex = 0;
            float closestDist = 0f;
            for (int i = 0; i < flagHoles.Length; i++)
            {
                float holeDist = Vector2.Distance(flagHoles[i].transform.position, ballPos);
                if (i == 0)
                {
                    closestDist = holeDist;
                    closestHoleIndex = i;
                    continue;
                }
                if (holeDist < closestDist)
                {
                    closestDist = holeDist;
                    closestHoleIndex = i;
                }
            }

            Vector2 newDir = (flagHoles[closestHoleIndex].transform.position - ballPos).normalized;
            hitDirection = newDir;
        }*/
        Vector2 newDir = (aimPoint - ballPos).normalized;
        return newDir;

    }
    void PlayerChooseDirectionAndDistance(bool enable)
    {
        Debug.Log("PlayerChooseDirectionAndDistance: setting to: " + enable.ToString());
        DirectionAndDistanceChosen = enable;
    }
    // Search through available clubs and select the one that has a max hit distance closest to the hole
    int FindAppropriateClubToStart(float distToHole)
    {
        // Get distance to the hole
        //float distanceToHole = GetDistanceToHole();
        UpdateBallGroundMaterial();
        float bestDifferenceFromHoleDistance = 0f;
        int bestClubIndex = 0;
        bool firstCheckDone = false;

        if (GameplayManagerTopDownGolf.instance.IsTeeOffChallenge)
        {
            return GetClubIndexForTeeOffChallenege(GameplayManagerTopDownGolf.instance.TeeOffChallengeClubType);
        }


        for (int i = 0; i < _myClubs.Length; i++)
        {
            if (CanClubBeUsedOnCurrentGround(_myClubs[i]))
            {
                float clubDist = _myClubs[i].MaxHitDistance;
                // Make checks based on how terrain modifies hit distance
                if (MyBall.bounceContactGroundMaterial == "rough")
                {
                    clubDist *= _myClubs[i].RoughTerrainDistModifer;
                }
                if (MyBall.bounceContactGroundMaterial.Contains("deep rough"))
                {
                    clubDist *= _myClubs[i].DeepRoughTerrainDistModifer;
                }
                else if (MyBall.bounceContactGroundMaterial.Contains("trap") && _myClubs[i].ClubType != "wedge")
                {
                    clubDist *= _myClubs[i].TrapTerrainDistModifer;
                }

                float distDifference = Mathf.Abs(clubDist - distToHole);

                // only default to the putter if the player is on the green
                if (MyBall.bounceContactGroundMaterial != "green" && _myClubs[i].ClubType == "putter")
                    continue;

                if (!firstCheckDone)
                {
                    bestDifferenceFromHoleDistance = distDifference;
                    bestClubIndex = i;
                    firstCheckDone = true;
                    continue;
                }

                if (distDifference < bestDifferenceFromHoleDistance)
                {
                    bestDifferenceFromHoleDistance = distDifference;
                    bestClubIndex = i;
                }
                else if (distDifference == bestDifferenceFromHoleDistance && clubDist > distToHole) // default to the club that has a distance greater than distance to hole if the difference in distances is the same?
                {
                    bestDifferenceFromHoleDistance = distDifference;
                    bestClubIndex = i;
                }
            }
        }
        Debug.Log("FindAppropriateClubToStart: Returning club index of: " + bestClubIndex.ToString() + " which maps to: " + _myClubs[bestClubIndex].ClubName);
        return bestClubIndex;
    }
    int GetClubIndexForTeeOffChallenege(string clubType)
    {
        Debug.Log("GetClubIndexForTeeOffChallenege: for type: " + clubType);
        for (int i = 0; i < _myClubs.Length; i++)
        {
            if (_myClubs[i].ClubType == clubType)
                return i;
        }
        return 0;
    }
    // Get distance from the ball to the hole
    // How far a position is from the nearest hole, or -1 when the hole isn't known yet.
    public float DistanceToClosestHole(Vector3 position)
    {
        if (GameplayManagerTopDownGolf.instance == null || GameplayManagerTopDownGolf.instance.HoleHoleObjects.Count == 0)
            return -1f;
        GameObject closestHole = FindClosestHole(position);
        return closestHole != null ? GetDistanceToHole(closestHole, position) : -1f;
    }
    float GetDistanceToHole(GameObject closestHole, Vector3 ballPos)
    {
        float dist = Vector2.Distance(closestHole.transform.position, ballPos);
        return dist;
    }
    GameObject FindClosestHole(Vector3 ballPos)
    {
        // Find the flag hole objects
        //GameObject[] flagHoles = GameObject.FindGameObjectsWithTag("golfHole");
        GameObject[] flagHoles = GameplayManagerTopDownGolf.instance.HoleHoleObjects.ToArray();
        GameObject closestHole = null;
        if (flagHoles.Length > 0)
        {
            int closestHoleIndex = 0;
            float closestDist = 0f;
            for (int i = 0; i < flagHoles.Length; i++)
            {
                float holeDist = Vector2.Distance(flagHoles[i].transform.position, ballPos);
                if (i == 0)
                {
                    closestDist = holeDist;
                    closestHoleIndex = i;
                    closestHole = flagHoles[i];
                    continue;
                }
                if (holeDist < closestDist)
                {
                    closestDist = holeDist;
                    closestHoleIndex = i;
                    closestHole = flagHoles[i];
                }
            }

            //Vector2 newDir = (flagHoles[closestHoleIndex].transform.position - ballPos).normalized;
            //hitDirection = newDir;
        }
        return closestHole;
    }
    [ServerRpc]
    void CmdEnablePlayerMessageForOtherClients(bool enable)
    {
        RpcEnablePlayerMessageForOtherClients(enable);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcEnablePlayerMessageForOtherClients(bool enable)
    {
        EnablePlayerMessage(enable);
    }
    [ObserversRpc]
    public void RpcEnablePlayerMessageForNewTurn(bool enable)
    {
        if (!this.IsLocalHuman)
        {
            EnablePlayerMessage(false);
            return;
        }
        EnablePlayerMessage(enable);
    }
    // The canvas itself stays on. It carries the club and spin UI, which has its own visibility
    // rules, so only the prompt text follows this.
    public void EnablePlayerMessage(bool enable)
    {
        if (!_playerUIMessage)
            return;

        _playerUIMessage.gameObject.SetActive(enable);
    }
    [TargetRpc]
    public void RpcPlayerUIMessage(NetworkConnection conn, string message)
    {
        //Debug.Log("RpcPlayerUIMessage: for player: " + this.PlayerName + " message: " + message);
        if (!this.IsOwner)
            return;
        // The turn prompts ask the person at this machine for a key press, and other players never see them. A
        // bot keeps what they say without showing them on the host's screen.
        if (this.IsBot && IsTurnPrompt(message))
        {
            RememberPromptState(message);
            return;
        }
        this.EnablePlayerMessage(true);
        PlayerUIMessage(message);
    }
    static bool IsTurnPrompt(string message)
    {
        return message == "start turn" || message == "lightning";
    }
    public void PlayerUIMessage(string message)
    {
        //Debug.Log("PlayerUIMessage: for player: " + this.PlayerName + " message: " + message);
        RememberPromptState(message);
        _playerUIMessage.UpdatePlayerMessageText(message);
        if (this.IsOwner && (!message.StartsWith("mulligan")))
            CmdTellClientsUpdatePlayerMessageText(message);
    }
    void RememberPromptState(string message)
    {
        if (message == "lightning")
            PromptedForLightning = true;
        else if (message == "start turn")
            PromptedForLightning = false;
        else if (message == "mulligan")
            PromptedForMulligan = true;
    }
    [ServerRpc]
    void CmdTellClientsUpdatePlayerMessageText(string newMessage)
    {
        //Debug.Log("CmdTellClientsUpdatePlayerMessageText: for player: " + this.PlayerName + " message: " + newMessage);
        if (newMessage == "lightning" || newMessage == "start turn")
            return;
        RpcTellClientsUpdatePlayerMessageText(newMessage);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcTellClientsUpdatePlayerMessageText(string newMessage)
    {
        //Debug.Log("RpcTellClientsUpdatePlayerMessageText: with message: " + newMessage);
        this.EnablePlayerMessage(true);
        _playerUIMessage.UpdatePlayerMessageText(newMessage);
    }
    [Server]
    public async Task ServerAskPlayerIfTheyWantToMulligan(int duration)
    {

        Debug.Log("ServerAskPlayerIfTheyWantToMulligan: for player: " + this.PlayerName + " started at time: " + Time.time.ToString());
        this.PlayerMulligan = true;
        this.RpcPromptPlayerForMulligan(duration);
        //StartCoroutine(MulliganPromptCountDown(duration));
        while (PlayerMulligan)
        {
            await Task.Yield();
        }
        //this.HasPowerUp = false;
        //this.PlayerPowerUpType = "";
        Debug.Log("ServerAskPlayerIfTheyWantToMulligan: for player: " + this.PlayerName + " ended at time: " + Time.time.ToString());
        //GameplayManagerTopDownGolf.instance.StartNextPlayersTurn(this.MyBall);

    }
    IEnumerator MulliganPromptCountDown(int timeRemaining)
    {
        Debug.Log("MulliganPromptCountDown: starting...");
        _isMulliganRoutineRunning = true;
        EnableUsePowerUp(true);
        EnableSkipMulligan(true);
        while (timeRemaining > 0 && PlayerMulligan)
        {
            //RpcMulliganCountdown(this.Owner, timeRemaining);
            PlayerUIMessage("mulligan " + timeRemaining.ToString());
            yield return new WaitForSeconds(1.0f);
            timeRemaining--;

        }
        _isMulliganRoutineRunning = false;
        EnableUsePowerUp(false);
        EnableSkipMulligan(false);
        this.SkipMulligan();
        yield break;
    }
    [ObserversRpc]
    void RpcPromptPlayerForMulligan(int duration)
    {
        PlayerUIMessage("mulligan " + duration.ToString());
        EnablePlayerMessage(true);

    }
    [Server]
    public async Task ServerTellPlayerGroundTheyLandedOn(float duration)
    {
        _tellPlayerGroundTheyLandedOn = true;
        float end = Time.time + (duration * 2);
        RpcTellPlayerGroundTheyLandedOn(duration);
        Debug.Log("ServerTellPlayerGroundTheyLandedOn: Start time is: " + Time.time.ToString());
        while (_tellPlayerGroundTheyLandedOn)
        {
            //Debug.Log("ServerTellPlayerGroundTheyLandedOn: Task.Yield time is: " + Time.time.ToString());
            await Task.Yield();
            if (Time.time >= end)
                _tellPlayerGroundTheyLandedOn = false;
        }
        Debug.Log("ServerTellPlayerGroundTheyLandedOn: End time is: " + Time.time.ToString());
    }
    [ObserversRpc]
    public void RpcTellPlayerGroundTheyLandedOn(float duration)
    {
        StartTellPlayerGroundTheyLandedOn(duration);
    }
    async void StartTellPlayerGroundTheyLandedOn(float duration)
    {
        await TellPlayerGroundTheyLandedOn(duration);
    }
    public async Task TellPlayerGroundTheyLandedOn(float duration)
    {
        Debug.Log("TellPlayerGroundTheyLandedOn: on game player: " + this.PlayerName);
        if (!this.IsOwner)
        {
            return;
        }

        float end = Time.time + duration;
        GetCameraBoundingBox();
        bool isInBounds = true;
        if (_cameraBoundingBox)
        {
            if (!_cameraBoundingBox.OverlapPoint(MyBall.transform.position))
            {
                Debug.Log("TellPlayerGroundTheyLandedOn: Ball is NOT in bounds. Moving the ball for the ball");
                isInBounds = false;
                MyBall.OutOfBounds();
                //ball.OutOfBounds();
                //await ball.MyPlayer.TellPlayerBallIsOutOfBounds(3);
                //return;
            }
        }
        if (isInBounds && !(MyBall.IsInHole || MyBall.LocalIsInHole))
        {
            MyBall.TellPlayerGroundTypeTheyLandedOn();
            //MyBall.CheckIfInStatueRingRadius();
        }
        else if (isInBounds && (MyBall.IsInHole || MyBall.LocalIsInHole))
        {
            Debug.Log("TellPlayerGroundTheyLandedOn: on game player: " + this.PlayerName + " ball is in hole!");
            MyBall.TellPlayerBallIsInHole();
            end += 1f;
        }
        while (Time.time < end)
        {
            await Task.Yield();
        }
        this.EnablePlayerMessage(false);
        if (this.IsOwner)
            CmdTellServerPlayerGroundTheyLandedOnCompleted();
    }
    [ServerRpc]
    void CmdTellServerPlayerGroundTheyLandedOnCompleted()
    {
        _tellPlayerGroundTheyLandedOn = false;
        RpcTellServerPlayerGroundTheyLandedOnCompleted();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcTellServerPlayerGroundTheyLandedOnCompleted()
    {
        this.EnablePlayerMessage(false);
    }
    public async Task TellPlayerBallIsOutOfBounds(float duration)
    {
        Debug.Log("TellPlayerBallIsOutOfBounds: on game player");
        float end = Time.time + duration;
        MyBall.OutOfBounds();
        while (Time.time < end)
        {
            await Task.Yield();
        }
        this.EnablePlayerMessage(false);
    }
    [Server]
    public async Task ServerTellPlayerHoleEnded(float duration)
    {
        _tellPlayerHoleEnded = true;
        float end = Time.time + (duration * 2);
        //RpcTellPlayerGroundTheyLandedOn(duration);
        RpcTellPlayerHoleEnded(this.Owner, duration);
        Debug.Log("ServerTellPlayerHoleEnded: Start time is: " + Time.time.ToString());
        while (_tellPlayerHoleEnded)
        {
            //Debug.Log("ServerTellPlayerGroundTheyLandedOn: Task.Yield time is: " + Time.time.ToString());
            await Task.Yield();
            if (Time.time >= end)
                _tellPlayerHoleEnded = false;
        }
        Debug.Log("ServerTellPlayerHoleEnded: End time is: " + Time.time.ToString());
    }
    [TargetRpc]
    void RpcTellPlayerHoleEnded(NetworkConnection conn, float duration)
    {
        StartTellPlayerHoleEnded(duration);
    }
    async void StartTellPlayerHoleEnded(float duration)
    {
        await TellPlayerHoleEnded(duration);
    }

    public async Task TellPlayerHoleEnded(float duration)
    {
        Debug.Log("TellPlayerHoleEnded: on game player: " + this.PlayerName);
        float end = Time.time + duration;
        this.PlayerUIMessage("hole ended");
        this.EnablePlayerMessage(true);
        while (Time.time < end)
        {
            await Task.Yield();
        }
        this.EnablePlayerMessage(false);
        if (this.IsOwner)
            CmdTellServerPlayerHoleEndedCompleted();
    }
    [ServerRpc]
    void CmdTellServerPlayerHoleEndedCompleted()
    {
        _tellPlayerHoleEnded = false;
        RpcTellServerPlayerHoleEndedCompleted();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcTellServerPlayerHoleEndedCompleted()
    {
        this.EnablePlayerMessage(false);
    }
    [Server]
    public async Task ServerTellPlayerGameIsOver(float duration)
    {
        _tellPlayerGameIsOver = true;
        float end = Time.time + (duration * 2);
        //RpcTellPlayerGroundTheyLandedOn(duration);
        RpcTellPlayerGameIsOver(this.Owner, duration);
        Debug.Log("ServerTellPlayerGameIsOver: Start time is: " + Time.time.ToString());
        while (_tellPlayerGameIsOver)
        {
            //Debug.Log("ServerTellPlayerGroundTheyLandedOn: Task.Yield time is: " + Time.time.ToString());
            await Task.Yield();
            if (Time.time >= end)
                _tellPlayerGameIsOver = false;
        }
        Debug.Log("ServerTellPlayerGameIsOver: End time is: " + Time.time.ToString());
    }
    [TargetRpc]
    void RpcTellPlayerGameIsOver(NetworkConnection conn, float duration)
    {
        StartTellPlayerGameIsOver(duration);
    }
    public async void StartTellPlayerGameIsOver(float duration)
    {
        await TellPlayerGameIsOver(duration);
    }
    public async Task TellPlayerGameIsOver(float duration)
    {
        Debug.Log("TellPlayerGameIsOver: on game player: " + this.PlayerName);
        float end = Time.time + duration;
        this.PlayerUIMessage("game over");
        this.EnablePlayerMessage(true);
        while (Time.time < end)
        {
            await Task.Yield();
        }
        this.EnablePlayerMessage(false);
        if (this.IsOwner)
            CmdTellServerPlayerGameIsOverCompleted();
    }
    [ServerRpc]
    void CmdTellServerPlayerGameIsOverCompleted()
    {
        _tellPlayerGameIsOver = false;
        RpcTellServerPlayerGameIsOverCompleted();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcTellServerPlayerGameIsOverCompleted()
    {
        this.EnablePlayerMessage(false);
    }
    // A ball that stops outside the course's bounding box is out of bounds. With no box loaded yet, nothing is.
    public bool IsInCourseBounds(Vector2 position)
    {
        GetCameraBoundingBox();
        return _cameraBoundingBox == null || _cameraBoundingBox.OverlapPoint(position);
    }
    public void GetCameraBoundingBox(bool forceUpdate = false)
    {
        if (_cameraBoundingBox && !forceUpdate)
            return;
        // The player can start before the course scene that holds the box has loaded. The box is fetched again later
        // (each hole's setup forces it, and turns ask for it), so a miss here only means "not yet".
        GameObject boundingBox = GameObject.FindGameObjectWithTag("CameraBoundingBox");
        if (boundingBox != null)
            _cameraBoundingBox = boundingBox.GetComponent<PolygonCollider2D>();
    }
    [TargetRpc]
    public void RpcGetCameraBoundingBox(NetworkConnection conn)
    {
        if (!this.IsOwner)
            return;
        GetCameraBoundingBox();
    }
    public Vector3 GetNearestPointInBounds(Vector3 startPos, Vector3 endPos, Vector2 dir)
    {
        float distToPlayer = Vector2.Distance(endPos, startPos);
        RaycastHit2D hit = Physics2D.Raycast(endPos, -dir, distToPlayer, _cameraBoundingBoxMask);
        if (hit)
        {
            Vector3 newPos = hit.point;
            newPos += (Vector3)(-dir * MyBall.MyColliderRadius * 2f);
            return newPos;
        }
        else
            return endPos;
    }
    float GetInBoundsDistance(float attemptedDist, Vector2 dir, Vector3 startPos)
    {
        float inBoundsDistance = 0f;

        Vector3 newTargetPos = startPos + (Vector3)(dir.normalized * attemptedDist);
        if (_cameraBoundingBox.OverlapPoint(newTargetPos))
        {
            Debug.Log("GetInBoundsDistance: new point is colliding with the camera bounding box at point: " + newTargetPos.ToString("0.00000"));
            return attemptedDist;
        }
        else
        {
            Debug.Log("GetInBoundsDistance: new point is NOT COLLIDING the camera bounding box at point: " + newTargetPos.ToString("0.00000") + ". Calculating inbounds distance...");

            Vector3 inboundsPos = GetNearestPointInBounds(startPos, newTargetPos, dir);
            inBoundsDistance = Vector2.Distance(inboundsPos, startPos);

            return inBoundsDistance;
        }
    }
    public string GetTerrainTypeFromBall()
    {
        UpdateBallGroundMaterial();
        string ground = MyBall.bounceContactGroundMaterial;
        if (ground.Contains("deep rough"))
            ground = "deep rough";
        return ground;
    }
    [TargetRpc]
    public void RpcResetForNewHole(NetworkConnection conn, int holeIndex)
    {
        if (!this.IsOwner)
            return;
        ZoomCameraBackIn();
        ResetForNewHole(holeIndex);
    }
    public void ResetForNewHole(int holeIndex)
    {
        // Reset player score for the current hole
        PlayerScore.SaveScoreAtEndOfHole(holeIndex);
        //PlayerScore.ResetScoreForNewHole();
        PlayerScore.CmdResetScoreForNewHole();
        // Reset whether the player has teed off
        //this.HasPlayerTeedOff = false;
        CmdPlayerTeedOff(false);
        // reset the ball being in the hole
        //MyBall.IsInHole = false;
        MyBall.LocalIsInHole = false;
        MyBall.CmdSetBallInHoleOnServer(false);

        PlayerStruckByLightning = false;
    }
    public void LightningOnTurn()
    {
        PromptedForLightning = true;
    }
    // Measured on the spot rather than read from the DistanceToHole SyncVar, which is only refreshed when
    // a ball comes to rest and so can lag a turn start. Returns -1 when there is no ball or hole yet.
    public float GetDistanceFromBallToHole()
    {
        if (!MyBall)
            return -1f;

        Vector3 ballPos = MyBall.transform.position;
        GameObject closestHole = FindClosestHole(ballPos);
        if (!closestHole)
            return -1f;

        return GetDistanceToHole(closestHole, ballPos);
    }
    public void SetDistanceToHoleForPlayer()
    {
        Vector3 ballPos = MyBall.transform.position;
        CmdSetDistanceToHoleForPlayer(ballPos);
        //GameObject closestHole = FindClosestHole(ballPos);
        //DistanceToHole = GetDistanceToHole(closestHole, ballPos);
    }
    [Server]
    public void ServerSetDistanceToHoleForPlayer()
    {
        Vector3 ballPos = MyBall.transform.position;
        GameObject closestHole = FindClosestHole(ballPos);
        DistanceToHole = GetDistanceToHole(closestHole, ballPos);
    }
    [ServerRpc]
    void CmdSetDistanceToHoleForPlayer(Vector3 ballPos)
    {
        GameObject closestHole = FindClosestHole(ballPos);
        DistanceToHole = GetDistanceToHole(closestHole, ballPos);
    }
    [ObserversRpc]
    public void RpcEnablePlayerSprite(bool enable)
    {
        EnablePlayerSprite(enable);
    }
    [ServerRpc]
    void CmdDisableSpriteForLightningStrike()
    {
        RpcEnablePlayerSprite(false);
    }
    public void EnablePlayerSprite(bool enable)
    {
        Debug.Log("EnablePlayerSprite: " + enable.ToString() + " for player: " + this.PlayerName);
        _playerNameText.gameObject.SetActive(enable);
        _golfAnimator.EnablePlayerSprite(enable);
    }
    public void StruckByLightning()
    {
        if (!this.IsOwner)
        {
            //_golfAnimator.PlayerStruckByLightningForClients();
            return;
        }

        PlayerStruckByLightning = true;
        _golfAnimator.PlayerStruckByLightning();
        //PlayerUIMessage("struck by lightning");
        //EnablePlayerMessage(true);
        PlayerScore.StrokePenalty(10);
        EnableAcknowledgePlayerLightningStrike(true);
    }
    public void StruckByLightningOver()
    {
        if (!this.IsOwner)
            return;
        _golfAnimator.StartDeathFromLightning();
        //PlayerUIMessage("struck by lightning");
        //EnablePlayerMessage(true);
        //EnablePlayerSprite(false);
    }
    public void LightningFlashForPlayerStruck(bool enableStruckSprite)
    {
        if (!this.IsOwner)
            return;
        Debug.Log("LightningFlashForPlayerStruck: " + enableStruckSprite.ToString() + " for player: " + this.PlayerName);
        _golfAnimator.ChangeToStruckByLightningSprite(enableStruckSprite);
    }
    [TargetRpc]
    public void MovePlayerToPosition(NetworkConnection conn, Vector2 newPos, bool moveBall = false)
    {
        if (!this.IsOwner)
            return;
        Debug.Log("MovePlayerToPosition: new position is: " + newPos.ToString() + " and move the ball too? " + moveBall.ToString());
        this.transform.position = newPos;
        if (moveBall && MyBall)
            this.MyBall.transform.position = newPos;
    }
    [ServerRpc]
    void CmdStartCurrentPlayersTurnOnServer()
    {
        GameplayManagerTopDownGolf.instance.StartCurrentPlayersTurn(this);
    }
    // Testing a hole from the map maker: where each shot was played from, oldest first, so shots
    // can be walked back one at a time. Emptied by a reset to the tee.
    readonly List<Vector3> _dropInShotPositions = new List<Vector3>();

    // Back to the tee, whatever the ball is doing - in the air, rolling, already sunk - with the
    // stroke count and the shot history cleared, as though the hole had just begun.
    public void DropInResetBallToTeeOff()
    {
        if (!this.IsOwner || !MapMakerDropInSession.IsActive)
            return;
        if (GameplayManagerTopDownGolf.instance == null)
            return;

        Vector3 teeOffPosition = GameplayManagerTopDownGolf.instance.TeeOffPosition;
        Debug.Log("DropInResetBallToTeeOff: back to the tee at " + teeOffPosition.ToString());

        _dropInShotPositions.Clear();
        DropInResetBallTo(teeOffPosition, true, true);
    }
    // Undoes the last shot: back to where it was played from, with that stroke taken off. Does
    // nothing once every shot has been walked back and the ball is at the tee again.
    public void DropInUndoLastShot()
    {
        if (!this.IsOwner || !MapMakerDropInSession.IsActive)
            return;
        if (GameplayManagerTopDownGolf.instance == null)
            return;

        if (_dropInShotPositions.Count == 0)
        {
            Debug.Log("DropInUndoLastShot: no shots to walk back; the ball is where the hole started.");
            return;
        }

        int lastShot = _dropInShotPositions.Count - 1;
        Vector3 playedFrom = _dropInShotPositions[lastShot];
        _dropInShotPositions.RemoveAt(lastShot);

        Debug.Log("DropInUndoLastShot: back to " + playedFrom.ToString() + ", with " + _dropInShotPositions.Count.ToString() + " shot(s) left to walk back.");
        // Walking back the first shot of the hole puts the ball on the tee again
        DropInResetBallTo(playedFrom, false, _dropInShotPositions.Count == 0);
    }
    // A drop-in is one player who is also the host, so the owner and the server are the same
    // machine and the ball can be stopped here before the server is told where it ended up.
    void DropInResetBallTo(Vector3 position, bool startTheHoleAgain, bool backAtTheTeeOff)
    {
        if (MyBall != null)
            MyBall.ResetPosition(position);
        this.transform.position = position;

        ResetPreviousHitValues();
        CmdDropInResetBallTo(position, startTheHoleAgain, backAtTheTeeOff);
    }
    [ServerRpc]
    void CmdDropInResetBallTo(Vector3 position, bool startTheHoleAgain, bool backAtTheTeeOff)
    {
        if (MyBall != null)
            MyBall.ResetPosition(position);
        this.transform.position = position;

        if (startTheHoleAgain)
            PlayerScore.ResetScoreForNewHole();
        else
            PlayerScore.RemoveStroke();

        // Teeing off is a one way switch in a normal round, and the turn setup reads it: a player
        // who has teed off aims at the last aim point, one who has not aims down the tee off
        // aim point. Back on the tee, they have not.
        if (backAtTheTeeOff)
            HasPlayerTeedOff = false;

        GameplayManagerTopDownGolf.instance.DropInRestartTurnForPlayer(this);
    }
    // Testing a hole from the map maker: placing the ball by hand. The ball leaves the physics
    // simulation while it is being moved, so it passes through everything, and is pushed back out of
    // obstacles and off water once the mode ends. The ball's NetworkTransform is client
    // authoritative, so the owner moving it is already the authority and no RPC is needed.
    bool _ballMovementMode = false;
    Vector2 _ballMovementInput = Vector2.zero;
    Vector3 _ballPositionBeforePlacing = Vector3.zero;
    bool _wasZoomedOutBeforePlacing = false;
    const float BallPlacementSpeed = 10f;
    const float BallPlacementFineSpeed = 2.5f;

    // Subscribed only in a drop-in, and only by the owner: Controls is a single shared instance, so
    // every player that subscribed would answer the same key press.
    void EnableDropInControls(bool enable)
    {
        if (!this.IsLocalHuman)
            return;

        if (enable)
        {
            InputManagerGolf.Controls.DropInControls.ResetToTee.Enable();
            InputManagerGolf.Controls.DropInControls.ResetToTee.performed += ResetToTeePressed;
            InputManagerGolf.Controls.DropInControls.UndoShot.Enable();
            InputManagerGolf.Controls.DropInControls.UndoShot.performed += UndoShotPressed;
            InputManagerGolf.Controls.DropInControls.ToggleBallPlacement.Enable();
            InputManagerGolf.Controls.DropInControls.ToggleBallPlacement.performed += ToggleBallPlacementPressed;
        }
        else
        {
            InputManagerGolf.Controls.DropInControls.ResetToTee.Disable();
            InputManagerGolf.Controls.DropInControls.ResetToTee.performed -= ResetToTeePressed;
            InputManagerGolf.Controls.DropInControls.UndoShot.Disable();
            InputManagerGolf.Controls.DropInControls.UndoShot.performed -= UndoShotPressed;
            InputManagerGolf.Controls.DropInControls.ToggleBallPlacement.Disable();
            InputManagerGolf.Controls.DropInControls.ToggleBallPlacement.performed -= ToggleBallPlacementPressed;
        }
    }
    void ResetToTeePressed(InputAction.CallbackContext context)
    {
        DropInResetBallToTeeOff();
    }
    void UndoShotPressed(InputAction.CallbackContext context)
    {
        DropInUndoLastShot();
    }
    void ToggleBallPlacementPressed(InputAction.CallbackContext context)
    {
        ToggleBallMovementMode();
    }
    void ToggleBallMovementMode()
    {
        if (_ballMovementMode)
        {
            ExitBallMovementMode();
            return;
        }

        if (!CanEnterBallMovementMode())
            return;

        EnterBallMovementMode();
    }
    // Only while the ball is sitting still, waiting to be hit. Deliberately not gated on whose turn
    // it is, nor on having teed off, so the ball can be placed at the tee.
    bool CanEnterBallMovementMode()
    {
        if (!MapMakerDropInSession.IsActive || !this.IsOwner || MyBall == null)
            return false;
        if (GolfEscMenuManager.instance != null && GolfEscMenuManager.instance.IsMenuOpen)
            return false;
        if (MyBall.isHit || MyBall.isBouncing || MyBall.isRolling)
            return false;
        if (MyBall.IsHitByTornado || MyBall.BallInTube || MyBall.PlayerUsingRocket || MyBall.IsInHole)
            return false;
        // Aiming, or aim confirmed but the hit meter not started yet. Once the meter runs the shot
        // is under way, and the ball stays put until the next turn begins and aiming comes back.
        if (HitSequenceStarted)
            return false;

        return true;
    }
    void EnterBallMovementMode()
    {
        _ballMovementMode = true;
        _ballMovementInput = Vector2.zero;
        _ballPositionBeforePlacing = MyBall.transform.position;
        _wasZoomedOutBeforePlacing = _cameraViewHole != null && _cameraViewHole.IsCameraZoomedOut;

        MyBall.SetHeldForPlacement(true);
        EnableBallPlacementActions(true);
        // The camera is on the landing target while aiming, which would leave it sitting where the
        // old shot pointed instead of on the ball being moved.
        SetCameraOnPlayer();
        // Click to aim is enabled separately from the rest of aiming - zooming out turns it on - so
        // switching aiming off does not cover it. Left on, a click re-aims while placing and hands
        // the camera to the landing target, which it then keeps when zooming back in.
        EnableZoomOutAim(false);
        MapMakerDropInBanner.Show("MOVING BALL POSITION\nWASD move  -  Shift fine  -  Click to place  -  ` zoom out  -  F7 done");
    }
    void ExitBallMovementMode()
    {
        _ballMovementMode = false;
        _ballMovementInput = Vector2.zero;

        EnableBallPlacementActions(false);
        MapMakerDropInBanner.Hide();

        if (MyBall == null)
            return;

        MyBall.SetHeldForPlacement(false);
        MyBall.MoveOutOfObstaclesForDropIn();
        // Where the ball started stands in for the flight line a hazard drop would normally trace
        // back along, since nothing was actually played here.
        MyBall.DropOutOfWaterForDropIn(_ballPositionBeforePlacing);

        // Put the view back the way placement found it. Zooming is locked once the aim has been
        // confirmed, so a zoom out done while placing cannot be undone afterwards without cancelling
        // the shot - placement must not leave the camera somewhere the player is stuck with.
        if (_cameraViewHole != null && _cameraViewHole.IsCameraZoomedOut != _wasZoomedOutBeforePlacing)
            _cameraViewHole.ZoomOutCamera();

        // Hand click to aim back, matching whether the view is still zoomed out.
        EnableZoomOutAim(_cameraViewHole.IsCameraZoomedOut);

        // The golfer, the camera, the aim, the trajectory and the club were all worked out from
        // where the ball used to be. Starting the turn again recomputes every one of them from
        // where it is now; without it the golfer swings from the old spot and the ball leaves from
        // the new one.
        //
        // This always drops back to aiming, even when the aim had already been confirmed. An aim
        // confirmed before the ball moved was taken from the old position and means nothing now, so
        // the shot is set up again rather than left pointing somewhere the ball no longer is.
        if (IsPlayersTurn)
        {
            StartPlayerTurn();
            return;
        }

        SetPlayerOnBall();
        SetDistanceToHoleForPlayer();
    }
    // Clicking drops the ball straight onto the cursor and stays in the mode, so it can be put
    // roughly in place from the zoomed out view and then nudged with WASD. Zooming out is the
    // existing key: it is enabled once when the player starts and is never gated on aiming.
    void PlaceBallAtClick()
    {
        if (!Input.GetMouseButtonDown(0))
            return;
        if (MyBall == null || myCamera == null)
            return;
        if (GolfEscMenuManager.instance != null && GolfEscMenuManager.instance.IsMenuOpen)
            return;

        // Don't also fling the ball across the hole when the click was meant for a button
        UnityEngine.EventSystems.EventSystem eventSystem = UnityEngine.EventSystems.EventSystem.current;
        if (eventSystem != null && eventSystem.IsPointerOverGameObject())
            return;

        Vector3 mouseScreenPos = Input.mousePosition;
        if (mouseScreenPos.x < 0f || mouseScreenPos.y < 0f || mouseScreenPos.x > Screen.width || mouseScreenPos.y > Screen.height)
            return;

        // Keep the ball's own z: it carries the height, and placing must not change it.
        Vector3 mouseWorldPos = myCamera.ScreenToWorldPoint(mouseScreenPos);
        MyBall.transform.position = new Vector3(mouseWorldPos.x, mouseWorldPos.y, MyBall.transform.position.z);
    }
    void MoveBallBeingPlaced()
    {
        if (MyBall == null)
        {
            ExitBallMovementMode();
            return;
        }
        if (_ballMovementInput == Vector2.zero)
            return;

        bool fineControl = InputManagerGolf.Controls.AimingActions.ShortPutt.IsPressed();
        float speed = fineControl ? BallPlacementFineSpeed : BallPlacementSpeed;
        MyBall.transform.position += (Vector3)(_ballMovementInput.normalized * speed * Time.deltaTime);
    }
    // Borrows the aiming stick/WASD and the short putt key while aiming is switched off, so the
    // player's own rebinds still apply and no new bindings are needed.
    void EnableBallPlacementActions(bool enable)
    {
        if (!this.IsLocalHuman)
            return;

        if (enable)
        {
            EnableAimingActions(false);
            InputManagerGolf.Add("HittingActions");

            InputManagerGolf.Controls.AimingActions.AimPosition.Enable();
            InputManagerGolf.Controls.AimingActions.AimPosition.performed += BallPlacementMoved;
            InputManagerGolf.Controls.AimingActions.AimPosition.canceled += BallPlacementMoveStopped;
            InputManagerGolf.Controls.AimingActions.ShortPutt.Enable();
        }
        else
        {
            InputManagerGolf.Controls.AimingActions.AimPosition.Disable();
            InputManagerGolf.Controls.AimingActions.AimPosition.performed -= BallPlacementMoved;
            InputManagerGolf.Controls.AimingActions.AimPosition.canceled -= BallPlacementMoveStopped;
            InputManagerGolf.Controls.AimingActions.ShortPutt.Disable();

            InputManagerGolf.Remove("HittingActions");

            // Aiming is deliberately not switched back on here. ExitBallMovementMode starts the
            // turn again, and that enables it; doing it here as well would subscribe every aiming
            // callback twice and handle each input twice. Outside the player's own turn the turn is
            // not restarted, and aiming correctly stays off.
        }
    }
    void BallPlacementMoved(InputAction.CallbackContext context)
    {
        _ballMovementInput = context.ReadValue<Vector2>();
    }
    void BallPlacementMoveStopped(InputAction.CallbackContext context)
    {
        _ballMovementInput = Vector2.zero;
    }
    [ServerRpc]
    void CmdSetCameraOnMyBallForOtherPlayers()
    {
        RpcSetCameraOnMyBallForOtherPlayers();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcSetCameraOnMyBallForOtherPlayers()
    {
        // The owner has finished aiming, and its last aim steps arrived before this on the same ordered channel.
        FlushRemoteAimSteps();
        UpdateCameraFollowTarget(MyBall.MyBallObject);
    }
    [ObserversRpc]
    public void RpcResetBallSpriteForNewHole()
    {
        if (!MyBall)
            return;
        MyBall.ResetBallSpriteForNewHole();
    }
    [ServerRpc]
    void CmdEndPlayersTurn()
    {
        this.IsPlayersTurn = false;
    }
    [ServerRpc]
    void CmdPlayerTeedOff(bool teedOff)
    {
        this.HasPlayerTeedOff = teedOff;
    }
    [ServerRpc]
    void CmdTellServerPlayerTeedOff()
    {
        GameplayManagerTopDownGolf.instance.PlayerTeedOff(this);
    }
    [ServerRpc]
    void CmdResetCurrentPlayer()
    {
        GameplayManagerTopDownGolf.instance.ResetCurrentPlayer();
    }
    [ServerRpc]
    void CmdTellClientsSelectedClub(int newClubIndex)
    {
        RpcTellClientsSelectedClub(newClubIndex);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcTellClientsSelectedClub(int newClubIndex)
    {
        if (this.IsOwner)
            return;
        _currentClubIndex = newClubIndex;
        CurrentClub = _myClubs[_currentClubIndex];
        SetSelectedClubUI(CurrentClub);
    }
    [ServerRpc]
    void CmdTellServerPlayerWasStruckByLightning()
    {
        GameplayManagerTopDownGolf.instance.PlayerWasStruckByLightning(this);
    }
    // Weather favor gained (good-weather statue) or lost (bad-weather) by stopping in a statue's ring, and by breaking one.
    public const int StatueRingFavorChange = 1;
    public const int BrokenStatueFavorChange = 5;
    public const int MaxWeatherFavor = 10;
    public void StatueEffectFromBallLanding(string effect)
    {
        if (!this.IsOwner)
            return;
        CmdStatueEffectFromBallLanding(effect);
    }
    [ServerRpc]
    void CmdStatueEffectFromBallLanding(string effect)
    {
        int newWeatherFavor = FavorWeather;
        int newWindFavor = FavorWind;

        if (effect == "good")
        {
            newWeatherFavor += StatueRingFavorChange;
        }
        else if (effect == "bad")
        {
            newWeatherFavor -= StatueRingFavorChange;
        }
        else if (effect == "wind") // probably need to think of a way to make player be able to improve wind favor?
        {
            newWindFavor--;
        }

        if (newWeatherFavor != FavorWeather)
            FavorWeather = CapWeatherFavor(newWeatherFavor);
        if (newWindFavor != FavorWind)
            FavorWind = CapWeatherFavor(newWindFavor);

    }
    public void BrokenStatuePenalty(string statueType)
    {
        CmdBrokenStatuePenalty(statueType);
    }
    [ServerRpc]
    void CmdBrokenStatuePenalty(string statueType)
    {
        int newFavor = FavorWeather;
        if (statueType == "good-weather")
            newFavor += BrokenStatueFavorChange;
        else if (statueType == "bad-weather")
            newFavor -= BrokenStatueFavorChange;

        this.SetPlayerBrokenStatueEffect(statueType);
        GameplayManagerTopDownGolf.instance.BrokenStatueWeatherEffects(statueType, this);

        FavorWeather = CapWeatherFavor(newFavor);
    }
    [Server]
    void SetPlayerBrokenStatueEffect(string statueType)
    {
        if (statueType == "good-weather")
        {
            this.BrokeGoodWeatherStatue = true;
            if (this.BrokeBadWeatherStatue)
            {
                ResetBrokenBadStatueEffect();
            }
        }
        else if (statueType == "bad-weather")
        {
            this.BrokeBadWeatherStatue = true;
            if (this.BrokeGoodWeatherStatue)
            {
                ResetBrokenGoodStatueEffect();
            }
        }
    }
    [Server]
    public void ResetBrokenGoodStatueEffect()
    {
        this.BrokeGoodWeatherStatue = false;
    }
    [Server]
    public void ResetBrokenBadStatueEffect()
    {
        this.BrokeBadWeatherStatue = false;
    }
    void CheckTerrainFavorPenalty(string terrainType, string clubType)
    {
        Debug.Log("CheckTerrainFavorPenalty: club: " + clubType + " on terrain: " + terrainType);
        CmdCheckTerrainFavorPenalty(terrainType, clubType);
    }
    [ServerRpc]
    void CmdCheckTerrainFavorPenalty(string terrainType, string clubType)
    {
        Debug.Log("CmdCheckTerrainFavorPenalty: on server: club: " + clubType + " on terrain: " + terrainType);
        if (IsThereATerrainFavorPenalty(terrainType, clubType))
        {
            this.FavorWeather = CapWeatherFavor(FavorWeather - 1);
        }
    }
    public bool IsThereATerrainFavorPenalty(string terrainType, string clubType)
    {
        if (!this.HasPlayerTeedOff)
            return false;
        if (terrainType == "green" && clubType != "putter")
        {
            Debug.Log("IsThereATerrainFavorPenalty: not putter on green");
            return true;
        }
        if (terrainType == "fairway" && clubType == "driver")
        {
            Debug.Log("IsThereATerrainFavorPenalty: driver on fairway");
            return true;
        }

        return false;
    }
    [Server]
    int CapWeatherFavor(int newFavor)
    {
        if (newFavor > MaxWeatherFavor)
            newFavor = MaxWeatherFavor;
        if (newFavor < -MaxWeatherFavor)
            newFavor = -MaxWeatherFavor;

        return newFavor;
    }
    [Server]
    public void ResetFavorWeatherForNewGame()
    {
        this.FavorWeather = 0;
    }
    void SyncFavorWeather(int prev, int next, bool asServer)
    {
        if (asServer)
        {
            Debug.Log("SyncFavorWeather: as server? " + asServer.ToString());
            SetAccuracyFavorModifier(next);
            SetDistanceFavorModifier(next);
            return;
        }
        PlayerScoreBoard.instance.UpdatePlayerScoreBoardItemPlayerFavor(this);
    }
    [Server]
    void SetAccuracyFavorModifier(int newPlayerFavor)
    {
        float newFavorModifier = (float)newPlayerFavor / 100f;
        if (newPlayerFavor > 0)
            newFavorModifier *= 2f;
        this.AccuracyFavorModifier = 1.0f - newFavorModifier;
        Debug.Log("SetAccuracyFavorModifier: new accuracy modifier for player " + this.PlayerName + " will be: " + AccuracyFavorModifier.ToString() + " based on their weather favor of: " + newPlayerFavor.ToString());
    }
    [Server]
    void SetDistanceFavorModifier(int newPlayerFavor)
    {
        float newFavorModifier = (float)newPlayerFavor / 50f;
        if (newFavorModifier > 0)
            newFavorModifier /= 2f;

        this.DistanceFavorModifier = 1.0f + newFavorModifier;
        Debug.Log("SetDistanceFavorModifier: new distance modifier for player " + this.PlayerName + " will be: " + DistanceFavorModifier.ToString() + " based on their weather favor of: " + newPlayerFavor.ToString());
    }
    [Server]
    public void NewPowerUpForPlayer(string newPowerUpType, string newPowerUpText)
    {
        Debug.Log("NewPowerUpForPlayer: " + this.PlayerName + " " + newPowerUpType);
        this.HasPowerUp = true;
        this.PlayerPowerUpType = newPowerUpType;
        this.RpcPlayerGotNewPowerUp(newPowerUpType, newPowerUpText);
    }
    [ObserversRpc(BufferLast = true)]
    void RpcPlayerGotNewPowerUp(string newPowerUpType, string newPowerUpText)
    {
        Debug.Log("RpcPlayerGotNewPowerUp: new power up for player of type: " + newPowerUpType);
        this._playerPowerUpText = newPowerUpText;
        GameplayManagerTopDownGolf.instance.PlayerGotNewPowerUp(newPowerUpType, newPowerUpText);
        //StartCoroutine(NewPowerUpMessage(newPowerUpText));
    }
    //IEnumerator NewPowerUpMessage(string newPowerUpText)
    //{
    //    bool wasPowerUpCanvasEnabled = _powerUpCanvas.gameObject.activeInHierarchy;
    //    _powerUpMessageText.text = "New Power Up! " + newPowerUpText;
    //    _powerUpCanvas.gameObject.SetActive(true);
    //    yield return new WaitForSeconds(5.0f);
    //    _powerUpMessageText.text = "";
    //    if (!wasPowerUpCanvasEnabled)
    //        _powerUpCanvas.gameObject.SetActive(false);
    //}
    //public void UpdatePlayerPowerUpSprite(Sprite newPowerUpSprite)
    //{
    //    this._powerUpImage.texture = newPowerUpSprite.texture;
    //}
    public void NewPowerUpObject(PowerUpTopDown newPowerUp, bool removePowerUp = false)
    {
        if (removePowerUp && this._myPowerUp == newPowerUp)
        {
            this._myPowerUp = null;
            return;
        }
        this._myPowerUp = newPowerUp;
    }
    void UsePowerUp()
    {
        if (!this.IsOwner)
            return;
        if (!this.HasPowerUp)
            return;
        if (this.UsedPowerupThisTurn)
        {
            // future functionality to cancel power up usage? Or maybe just have it so if you use it, it's gone forever. Sorry.
            return;
        }
        Debug.Log("UsePowerUp: for player: " + this.PlayerName + " and their power up of type: " + this.PlayerPowerUpType);
        CmdUsePowerUp();
    }
    [ServerRpc]
    void CmdUsePowerUp()
    {
        if (!this.HasPowerUp)
            return;
        if (this.UsedPowerupThisTurn)
            return;
        Debug.Log("CmdUsePowerUp: for player: " + this.PlayerName + " and their power up of type: " + this.PlayerPowerUpType);
        PowerUpManagerTopDownGolf.instance.PlayerIsUsingPowerUp(this.ObjectId);
    }
    void SyncUsedPowerUpType(string prev, string next, bool asServer)
    {
        if (asServer)
        {
            return;
        }
        if (!this.IsOwner)
        {
            return;
            
        }
        if (next == "higher")
        {
            this.previousHitDistance = 0f;
        }
        Debug.Log("SyncUsedPowerUpType: " + next + " on player: " + this.PlayerName);
    }
    void SyncUsedPowerupThisTurn(bool prev, bool next, bool asServer)
    {
        if (asServer)
            return;
        GameplayManagerTopDownGolf.instance.SetInstructionsText(next);
    }
    [Server]
    public void SetUsedPowerUpType(string usedType)
    {
        Debug.Log("SetUsedPowerUpType: " + usedType + " on player: " + this.PlayerName);
        this.UsedPowerUpType = usedType;
        this.UsedPowerupThisTurn = true;
        PlayerUsedPowerUp(usedType);
        GetPowerUpEffect(usedType);
    }
    [Server]
    public void PlayerUsedPowerUp(string usedPowerUpType)
    {
        Debug.Log("PlayerUsedPowerUp: " + this.PlayerName + " " + usedPowerUpType);
        this.HasPowerUp = false;
        this.PlayerPowerUpType = null;
        // replace with RPC that just says the player used the power up? Should alert all clients?
        //this.RpcPlayerGotNewPowerUp(newPowerUpType, newPowerUpText);
    }
    [Server]
    void GetPowerUpEffect(string usedPowerUpType)
    {
        if (string.IsNullOrEmpty(usedPowerUpType))
            return;
        Debug.Log("GetPowerUpEffect: " + usedPowerUpType);
        switch (usedPowerUpType)
        {
            case "power":
                PowerPowerUpEffect();
                break;
            case "accuracy":
                AccuracyPowerUpEffect();
                break;
            case "rain":
                RainPowerUpEffect();
                break;
            case "wind":
                WindPowerUpEffect();
                break;
            case "rocket":
                RpcRocketPowerUpEffect(this.Owner, true);
                break;
        }
    }
    [Server]
    void PowerPowerUpEffect()
    {
        this.PowerUpDistanceModifier = 1.5f;
    }
    void SyncPowerUpDistanceModifier(float prev, float next, bool asServer)
    {
        if (asServer)
            return;
        if (!this.IsOwner)
            return;
        if (next != 1.0f)
        {
            Debug.Log("SyncPowerUpDistanceModifier: Player " + this.PlayerName + "'s PowerUpDistanceModifier is not 1.0f. Forcing a recalculation of trajectory to increase max distance?");
            GetNewClubAttributes(CurrentClub);
            GetHitStatsFromClub();
        }
    }
    [Server]
    void AccuracyPowerUpEffect()
    {
        this.PowerUpAccuracyModifier = 0.5f;
    }
    [Server]
    void RainPowerUpEffect()
    {
        RainManager.instance.RainPowerUpUsed(this);
    }
    [Server]
    void WindPowerUpEffect()
    {
        WindManager.instance.WindPowerUpUsed(this);
    }
    [TargetRpc]
    void RpcRocketPowerUpEffect(NetworkConnection conn, bool enable)
    {
        this._canUseRocketPower = enable;
        if (!enable)
            EnableRocketControls(false);
    }
    public void SetCanUseRocket(bool enable)
    {
        this._canUseRocketPower = enable;
        if (!enable)
            EnableRocketControls(false);
    }
    [ServerRpc]
    void CmdRemoveUsedPowerUps()
    {
        PowerUpManagerTopDownGolf.instance.RemoveUsedPowerupsFromPlayer(this.ObjectId);
    }
    [Server]
    public void ResetPlayersUsedPowerUpEffects()
    {
        if (this.UsedPowerUpType == "rocket")
            RpcRocketPowerUpEffect(this.Owner, false);
        this.UsedPowerUpType = "";
        this.UsedPowerupThisTurn = false;
        this.PowerUpAccuracyModifier = 1.0f;
        this.PowerUpDistanceModifier = 1.0f;
    }
    void SyncPlayerMulligan(bool prev, bool next, bool asServer)
    {
        if (asServer)
            return;
        if (this.IsOwner)
        {
            if (next)
            {
                //StartCoroutine(MulliganPromptCountDown(duration));
                _mulliganRoutine = MulliganPromptCountDown(10);
                StartCoroutine(_mulliganRoutine);
            }
        }
    }
    void UseMulligan()
    {
        if (!this.IsOwner)
            return;
        if (!this.PlayerMulligan)
            return;
        Debug.Log("UseMulligan: for player: " + this.PlayerName);
        if (_isMulliganRoutineRunning)
        {
            StopCoroutine(_mulliganRoutine);
            _isMulliganRoutineRunning = false;
        }
        PlayerUIMessage("UsingMulligan");
        this.MyBall.transform.position = _ballStartPosition;
        SetDistanceToHoleForPlayer();
        CmdUseMulligan();
    }
    [ServerRpc]
    void CmdUseMulligan()
    {
        if (!this.PlayerMulligan)
            return;
        StartCoroutine(DelayForUsedMulligan(5));
        PowerUpManagerTopDownGolf.instance.PlayerIsUsingPowerUp(this.ObjectId);
        this.PlayerScore.RemoveStroke();
        
        if (this.HasPlayerTeedOff && this.PlayerScore.StrokesForCurrentHole == 0)
        {
            Debug.Log("CmdUseMulligan: Player is mulliganing their tee off hit. Reseting HasPlayerTeedOff to false");
            this.HasPlayerTeedOff = false;
        }
    }
    IEnumerator DelayForUsedMulligan(int delay)
    {
        yield return new WaitForSeconds(delay);
        GameplayManagerTopDownGolf.instance.PlayerUsedMulligan(this);
        this.ServerSetIsPlayersTurn(true);
        this.RpcPlayerUIMessage(this.Owner, "");
    }
    void SkipMulligan()
    {
        if (!this.IsOwner)
            return;
        if (!this.PlayerMulligan)
            return;
        if (this.UsedPowerupThisTurn)
            return;
        Debug.Log("SkipMulligan: for player: " + this.PlayerName);
        if (_isMulliganRoutineRunning)
        {
            StopCoroutine(_mulliganRoutine);
            _isMulliganRoutineRunning = false;
        }
        CmdSkipMulligan();
    }
    [ServerRpc]
    void CmdSkipMulligan()
    {
        if (!this.PlayerMulligan)
            return;
        if (this.UsedPowerupThisTurn)
            return;
        Debug.Log("CmdSkipMulligan: for player: " + this.PlayerName);
        this.PlayerMulligan = false;
    }
    [Server]
    public void RemovePlayerMulligan()
    {
        this.PlayerMulligan = false;
    }
    public void SpawnRockFromPowerUp()
    {
        if (!this.UsedPowerupThisTurn)
            return;
        if (this.UsedPowerUpType != "rock")
            return;
        
        CmdSpawnRockFromPowerUp(this._ballStartPosition);
        
    }
    public void SpawnTNTFromPowerUp()
    {
        CmdSpawnTNTFromPowerUp(MyBall.transform.position);
    }
    [ServerRpc]
    void CmdSpawnRockFromPowerUp(Vector3 rockPosition)
    {
        PowerUpManagerTopDownGolf.instance.SpawnRockFromPowerUp(rockPosition);
    }
    [ServerRpc]
    void CmdSpawnTNTFromPowerUp(Vector3 ballPos)
    {
        PowerUpManagerTopDownGolf.instance.SpawnTNTFromPowerUp(ballPos, this);
    }
    void GetPermissionToStartHitFromServer()
    {
        if (!this.IsOwner)
            return;
        CmdCanPlayerHitBall();
    }
    [ServerRpc]
    void CmdCanPlayerHitBall()
    {
        // Check to see if the player will be struck by lightning or not. If they will be, tell player to play the "struck by lightning animation. If not, normal animation
        bool willPlayerBeStruck = GameplayManagerTopDownGolf.instance.WillPlayerBeStruckByLightning(this);
        Debug.Log("CmdCanPlayerHitBall: Will the player be struck by lightning? " + willPlayerBeStruck.ToString());
        if (willPlayerBeStruck)
        {
            //this.RpcTellPlayerTheyWereStruckByLightning(this.Owner);
            this.SetUpLightningStrikeForPlayer();
            return;
        }

        this.RpcTellPlayerToHitBallNormally(this.Owner);
    }
    [Server]
    void SetUpLightningStrikeForPlayer()
    {
        this.RpcTellPlayerTheyWereStruckByLightning(this.Owner);
    }
    [TargetRpc]
    void RpcTellPlayerToHitBallNormally(NetworkConnection conn)
    {
        Debug.Log("RpcTellPlayerToHitBallNormally: " + this.PlayerName);
        _golfAnimator.StartSwing();
    }
    [TargetRpc]
    void RpcTellPlayerTheyWereStruckByLightning(NetworkConnection conn)
    {
        Debug.Log("RpcTellPlayerTheyWereStruckByLightning: " + this.PlayerName);
        // code for the lightning strike animation
        //_golfAnimator.PlayerStruckByLightning();
        this.StruckByLightning();
    }
    void PerfectPowerSubmission()
    {
        if (!this.IsOwner)
            return;
        CmdPerfectPowerSubmission();
        SoundManager.instance.PlaySound("player-perfect-power-submission", 1f);
        _perfectPowerSubmission = true;
    }
    [ServerRpc]
    void CmdPerfectPowerSubmission()
    {
        Debug.Log("CmdPerfectPowerSubmission: Perfect power submission from player: " + this.PlayerName);
        this.FavorWeather = CapWeatherFavor(FavorWeather + 1);
        this.RpcPerfectPowerSubmission();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcPerfectPowerSubmission()
    {
        SoundManager.instance.PlaySound("player-perfect-power-submission", 1f);
    }
    void PerfectAccuracySubmission()
    {
        if (!this.IsOwner)
            return;
        CmdPerfectAccuracySubmission();
        SoundManager.instance.PlaySound("player-perfect-accuracy-submission", 1f);
        _perfectAccuracySubmission = true;

        if (_perfectPowerSubmission)
            StartCoroutine(BothSubmissionPerfect());
    }
    [ServerRpc]
    void CmdPerfectAccuracySubmission()
    {
        Debug.Log("CmdPerfectAccuracySubmission: Perfect Accuracy submission from player: " + this.PlayerName);
        this.FavorWeather = CapWeatherFavor(FavorWeather + 1);
        this.RpcPerfectAccuracySubmission();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcPerfectAccuracySubmission()
    {
        SoundManager.instance.PlaySound("player-perfect-accuracy-submission", 1f);
    }
    IEnumerator BothSubmissionPerfect()
    {
        Debug.Log("BothSubmissionPerfect: ");
        yield return new WaitForSeconds(SoundManager.instance.GetClipLength("player-perfect-accuracy-submission"));
        SoundManager.instance.PlaySound("player-both-perfect-submissions", 1f);
        CmdBothSubmissionPerfect();
    }
    [ServerRpc]
    void CmdBothSubmissionPerfect()
    {
        Debug.Log("CmdBothSubmissionPerfect: ");
        RpcBothSubmissionPerfect();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcBothSubmissionPerfect()
    {
        Debug.Log("RpcBothSubmissionPerfect: ");
        SoundManager.instance.PlaySound("player-both-perfect-submissions", 1f);
    }
    void ResetPerfectSubmissions()
    {
        _perfectPowerSubmission = false;
        _perfectAccuracySubmission = false;
    }
    public void BallThroughHoop()
    {
        if (!this.IsOwner)
            return;

        CmdBallThroughHoop();
    }
    [ServerRpc]
    void CmdBallThroughHoop()
    {
        this.PlayerScore.RemoveStroke();
    }
    public bool IsBallInBounds()
    {
        bool isInBounds = true;
        if (_cameraBoundingBox)
        {
            if (!_cameraBoundingBox.OverlapPoint(MyBall.transform.position))
            {
                Debug.Log("IsBallInBounds: Ball is NOT in bounds. Moving the ball for the ball");
                isInBounds = false;
                //MyBall.OutOfBounds();
                //ball.OutOfBounds();
                //await ball.MyPlayer.TellPlayerBallIsOutOfBounds(3);
                //return;
            }
        }
        return isInBounds;
    }
    void PrevOrNextAimPoint(bool next)
    {
        Debug.Log("PrevOrNextAimPoint: Current index: " + this._currentAimPointIndex.ToString() + " next aim point? " + next.ToString() + " how many course aimpoints?: " + GameplayManagerTopDownGolf.instance.CourseAimPoints.Count.ToString());
        if (GameplayManagerTopDownGolf.instance.CourseAimPoints.Count <= 0)
            return;
        if (next)
            this._currentAimPointIndex++;
        else
            this._currentAimPointIndex--;

        if (this._currentAimPointIndex >= GameplayManagerTopDownGolf.instance.CourseAimPoints.Count)
        {
            this._currentAimPointIndex = 0;
        }
        else if (this._currentAimPointIndex < 0)
        {
            this._currentAimPointIndex = GameplayManagerTopDownGolf.instance.CourseAimPoints.Count - 1;
        }
        ChangeAimToNewIndex(this._currentAimPointIndex);
    }
    void ChangeAimToNewIndex(int newIndex)
    {
        Debug.Log("ChangeAimToNewIndex: " + newIndex.ToString());
        if (GameplayManagerTopDownGolf.instance.CourseAimPoints.Count <= 0)
        {
            return;
        }

        if (newIndex >= GameplayManagerTopDownGolf.instance.CourseAimPoints.Count)
        {
            newIndex = GameplayManagerTopDownGolf.instance.CourseAimPoints.Count - 1;
        }
        else if (newIndex < 0)
        {
            newIndex = 0;
        }

        //if (this._currentAimPointIndex != newIndex)
        //    SetCurrentAimPoint(newIndex);
        SetCurrentAimPoint(newIndex);
        Vector3 currentBallPosition = this.MyBall.transform.position;

        // Get direction to Aim Index
        Vector2 directionToAimIndex = (GameplayManagerTopDownGolf.instance.CourseAimPoints[newIndex] - currentBallPosition).normalized;
        float inboundsDistance = GetDistanceToStayInBounds(currentBallPosition, directionToAimIndex, this.hitDistance);

        // Get distance to Aim Index
        float distanceToAimIndex = Vector2.Distance(GameplayManagerTopDownGolf.instance.CourseAimPoints[newIndex], currentBallPosition);
        if (distanceToAimIndex < this.hitDistance)
        {
            this.hitDistance = distanceToAimIndex;
        }
        else if (distanceToAimIndex > this.hitDistance)
        {
            if (distanceToAimIndex > MaxDistanceFromClub)
                this.hitDistance = MaxDistanceFromClub;
            else
                this.hitDistance = distanceToAimIndex;
        }
        //this.hitDistance = inboundsDistance;
        this.hitDirection = directionToAimIndex;
        UpdatePositionOfAdjustedDistanceIcon(hitDistance);
    }
    float GetDistanceToStayInBounds(Vector3 currentPosition, Vector2 direction, float distance)
    {
        Debug.Log("GetDistanceToStayInBounds: currentPosition: " + currentPosition.ToString() + " direction: " + direction.ToString() + " is in bounds! distance: " + distance.ToString());
        if (!_cameraBoundingBox)
            GetCameraBoundingBox();
        Vector3 newAimPosition = currentPosition + (Vector3)(direction * distance);
        if (_cameraBoundingBox.OverlapPoint(newAimPosition))
        {
            Debug.Log("GetDistanceToStayInBounds: New aim position of: " + newAimPosition.ToString() + " is in bounds! returning distance of: " + distance.ToString());
            return distance;
        }
        Vector3 inboundsPos =  GetNearestPointInBounds(currentPosition, newAimPosition, direction);
        float newDistance = Vector2.Distance(currentPosition, inboundsPos);
        Debug.Log("GetDistanceToStayInBounds: New aim position of: " + newAimPosition.ToString() + " is NOT bounds! returning distance of: " + newDistance.ToString());
        return newDistance;

    }
    public void GivePlayerParFavorPenalty(int parScoreDifference)
    {
        if (!this.IsOwner)
            return;
        CmdGivePlayerParFavorPenalty(parScoreDifference);
    }
    [ServerRpc]
    void CmdGivePlayerParFavorPenalty(int parScoreDifference)
    {
        if (!GameplayManagerTopDownGolf.instance.ParFavorPenalty)
            return;

        this.FavorWeather = CapWeatherFavor(this.FavorWeather + parScoreDifference);
    }
    #region Tee Off Challenge
    [Server]
    public async Task ServerTellPlayerHowFarTheyAreFromHoleForChallenege(float duration, float distance)
    {
        _tellPlayerHowFarTheyAreFromHoleForChallenege = true;
        float end = Time.time + (duration * 2);
        RpcTellPlayerHowFarTheyAreFromHoleForChallenege(duration, distance);
        Debug.Log("ServerTellPlayerHowFarTheyAreFromHoleForChallenege: Start time is: " + Time.time.ToString());
        while (_tellPlayerHowFarTheyAreFromHoleForChallenege)
        {
            //Debug.Log("ServerTellPlayerGroundTheyLandedOn: Task.Yield time is: " + Time.time.ToString());
            await Task.Yield();
            if (Time.time >= end)
                _tellPlayerHowFarTheyAreFromHoleForChallenege = false;
        }
        Debug.Log("ServerTellPlayerHowFarTheyAreFromHoleForChallenege: End time is: " + Time.time.ToString());
    }
    [ObserversRpc]
    public void RpcTellPlayerHowFarTheyAreFromHoleForChallenege(float duration, float distance)
    {
        StartTellPlayerHowFarTheyAreFromHoleForChallenege(duration, distance);
    }
    async void StartTellPlayerHowFarTheyAreFromHoleForChallenege(float duration, float distance)
    {
        await TellPlayerHowFarTheyAreFromHoleForChallenege(duration, distance);
    }
    public async Task TellPlayerHowFarTheyAreFromHoleForChallenege(float duration, float distance)
    {
        Debug.Log("TellPlayerHowFarTheyAreFromHoleForChallenege: on game player: " + this.PlayerName);
        if (!this.IsOwner)
        {
            return;
        }

        float end = Time.time + duration;
        if (MyBall.IsInHole || MyBall.LocalIsInHole)
        {
            Debug.Log("TellPlayerHowFarTheyAreFromHoleForChallenege: on game player: " + this.PlayerName + " ball is in hole!");
            this.PlayerUIMessage("challenege:hole");
            this.EnablePlayerMessage(true);
            end += 1f;
        }
        else
        {
            this.PlayerUIMessage("challenege:" + distance.ToString("0.00"));
            this.EnablePlayerMessage(true);
        }
        while (Time.time < end)
        {
            await Task.Yield();
        }

        this.EnablePlayerMessage(false);
        if (this.IsOwner)
            CmdTellPlayerHowFarTheyAreFromHoleForChallenegeCompleted();
    }
    [ServerRpc]
    void CmdTellPlayerHowFarTheyAreFromHoleForChallenegeCompleted()
    {
        _tellPlayerHowFarTheyAreFromHoleForChallenege = false;
        RpcTellPlayerHowFarTheyAreFromHoleForChallenegeCompleted();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcTellPlayerHowFarTheyAreFromHoleForChallenegeCompleted()
    {
        this.EnablePlayerMessage(false);
    }
    [Server]
    public void RewardPlayerForWinningChallenege()
    {
        this.FavorWeather = CapWeatherFavor(1);
    }
    #endregion
    #region Server Messages To Players
    [Server]
    public async Task ServerSendMessagetoPlayer(float duration, string messageType, CancellationToken token, float distance = 0f)
    {
        _messageSentToPlayer = true;
        float end = Time.time + (duration * 2);

        RpcSelectMessageToSend(this.Owner, duration, messageType, distance);

        Debug.Log("ServerTellPlayerHowFarTheyAreFromHoleForChallenege: Start time is: " + Time.time.ToString());
        while (_messageSentToPlayer)
        {
            //Debug.Log("ServerTellPlayerGroundTheyLandedOn: Task.Yield time is: " + Time.time.ToString());

            // check if the cancellation token was cancelled
            if (token.IsCancellationRequested)
                return;
            await Task.Yield();
            if (Time.time >= end)
                _messageSentToPlayer = false;
        }
        Debug.Log("ServerSendMessagetoPlayer: End time is: " + Time.time.ToString());
    }
    [TargetRpc]
    void RpcSelectMessageToSend(NetworkConnection conn, float duration, string messageType, float distance = 0f)
    {
        StartTellPlayerMessageFromServer(duration, messageType, distance);
    }
    async void StartTellPlayerMessageFromServer(float duration, string messageType, float distance = 0f)
    {
        float end = Time.time + duration;

        // select message function to call based on message type
        switch (messageType)
        {
            default:
            case "PlayerClosest":
                TellPlayerWhoWasClosestOnChallenege();
                break;
            case "DistanceFromHoleOnChallenege":
                TellPlayerHowFarTheyWereFromHole(distance);
                break;
            case "stroke limit":
                TellPlayerTheyHitTheStrokeLimit();
                break;
        }

        while (Time.time < end)
        {
            await Task.Yield();
        }
        this.EnablePlayerMessage(false);
        CmdServerSendMessagetoPlayerCompleted();
    }
    void TellPlayerWhoWasClosestOnChallenege()
    {
        this.PlayerUIMessage("PlayerClosest");
        this.EnablePlayerMessage(true);
    }
    void TellPlayerHowFarTheyWereFromHole(float distance)
    {
        if (MyBall.IsInHole || MyBall.LocalIsInHole)
        {
            Debug.Log("TellPlayerHowFarTheyWereFromHole: on game player: " + this.PlayerName + " ball is in hole!");
            this.PlayerUIMessage("challenege:hole");
            this.EnablePlayerMessage(true);
        }
        else
        {
            this.PlayerUIMessage("challenege:" + distance.ToString("0.00"));
            this.EnablePlayerMessage(true);
        }
    }
    void TellPlayerTheyHitTheStrokeLimit()
    {
        this.PlayerUIMessage("stroke limit");
        this.EnablePlayerMessage(true);
    }
    [ServerRpc]
    void CmdServerSendMessagetoPlayerCompleted()
    {
        _messageSentToPlayer = false;
        RpcServerSendMessagetoPlayerCompleted();
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcServerSendMessagetoPlayerCompleted()
    {
        this.EnablePlayerMessage(false);
    }
    #endregion
    #region Ball In Tube
    public void LaunchBallOutOfTube(bool enteredPrimaryTube)
    {
        Vector3 ballPos = MyBall.transform.position;
        GameObject nearestHole = FindClosestHole(ballPos);
        Vector3 holePos = nearestHole.transform.position;
        Vector2 dir = (holePos - ballPos).normalized;
        float dist = 7.5f;

        if (enteredPrimaryTube)
        {
            dist = Vector2.Distance(holePos, ballPos) * 0.5f;
        }
        else
        {
            dir = -dir;
        }
        
        MyBall.LaunchBallOutOfTube(dist, dir);
    }
    #endregion
    #region Aim Point Stuff
    void SetCurrentAimPoint(int aimPointIndex)
    {
        this._currentAimPointIndex = aimPointIndex;
        // code to update the UI for which aimpoint is selected?
        if (this.IsOwner)
        {
            GameplayManagerTopDownGolf.instance.UpdateCurrentAimPointUI(aimPointIndex);
            this.CmdSetCurrentAimPoint(aimPointIndex);
        }
    }
    [ServerRpc]
    void CmdSetCurrentAimPoint(int aimPointIndex)
    {
        this.RpcSetCurrentAimPoint(aimPointIndex);
    }
    [ObserversRpc(ExcludeOwner = true)]
    void RpcSetCurrentAimPoint(int aimPointIndex)
    {
        GameplayManagerTopDownGolf.instance.UpdateCurrentAimPointUI(aimPointIndex);
    }
    #endregion
    #region Controls / InputManager stuff
    void SubscribeToControls()
    {
        Debug.Log("SubscribeToControls: For: " + this.PlayerName);
        // Prompt Player Controls
        //InputManagerGolf.Controls.PromptPlayer.Continue.performed += _ => PromptPlayerContinue();
        //InputManagerGolf.Controls.PromptPlayer.Skip.performed += _ => PromptPlayerSkip();
        EnableViewScoreBoard(true);
        EnableZoomOut(true);
        EnableEscapeMenu(true);
        // Only while testing a hole from the map maker. In a normal game these stay disabled, so
        // the keys are free and nothing has to be filtered out at the handler.
        if (MapMakerDropInSession.IsActive)
            EnableDropInControls(true);
    }
    void UnsubscribeToControls()
    {
        EnableViewScoreBoard(false);
        EnableZoomOut(false);
        EnableEscapeMenu(false);
        EnableDropInControls(false);
    }
    #region Start Player Turn
    [TargetRpc]
    public void RpcEnablePromptPlayerToStartTurn(NetworkConnection conn, bool enable)
    {
        Debug.Log("RpcEnablePromptPlayerToStartTurn: player: " + this.PlayerName + ":" + enable.ToString());

        IsTurnPromptOpen = enable;
        EnablePromptPlayerToStartTurn(enable);
        // Only for the person whose turn it is; other machines keep whatever view they chose.
        if (this.IsLocalHuman)
            ZoomCameraBackIn();
    }
    void EnablePromptPlayerToStartTurn(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnablePromptPlayerToStartTurn: player: " + this.PlayerName + ":" + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.PromptPlayer.Continue.Enable();
            InputManagerGolf.Controls.PromptPlayer.Continue.performed += PlayerStartTurn;
        }
        else
        {
            InputManagerGolf.Controls.PromptPlayer.Continue.Disable();
            InputManagerGolf.Controls.PromptPlayer.Continue.performed -= PlayerStartTurn;
        }
    }
    void PlayerStartTurn(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        RequestStartTurn();
    }
    // The intents below are what the controls do, so a bot can do exactly the same through them. The input
    // callbacks keep only what is about the person and their keyboard, such as the Esc menu being open.
    public void RequestStartTurn()
    {
        if (!this.IsOwner)
            return;
        if (GameplayManagerTopDownGolf.instance.CurrentPlayer != this)
            return;

        Debug.Log("PlayerStartTurn: Player: " + this.PlayerName + " will start their turn after pressing space! Time: " + Time.time);
        this.EnablePlayerMessage(false);
        // Begin old way of starting turn
        //GameplayManagerTopDownGolf.instance.StartCurrentPlayersTurn(this);
        // End old way of starting turn
        CmdStartCurrentPlayersTurnOnServer();
        IsTurnPromptOpen = false;

        // disable prompt controls?
        EnablePromptPlayerToStartTurn(false);
        EnablePromptPlayerSkipForLightning(false);
    }
    void EnableAcknowledgePlayerLightningStrike(bool enable)
    {
        if (!this.IsLocalHuman)
            return;

        Debug.Log("EnableAcknowledgePlayerLightningStrike: player: " + this.PlayerName + ":" + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.PromptPlayer.Continue.Enable();
            InputManagerGolf.Controls.PromptPlayer.Continue.performed += AcknowledgePlayerLightningStrike;
        }
        else 
        {
            InputManagerGolf.Controls.PromptPlayer.Continue.Disable();
            InputManagerGolf.Controls.PromptPlayer.Continue.performed -= AcknowledgePlayerLightningStrike;
        }
    }
    void AcknowledgePlayerLightningStrike(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        AcknowledgeLightningStrike();
    }
    public void AcknowledgeLightningStrike()
    {
        if (!this.IsOwner)
            return;
        if (!this.PlayerStruckByLightning)
            return;
        Debug.Log("AcknowledgePlayerLightningStrike: PlayerStruckByLightning: " + this.PlayerStruckByLightning.ToString());
        _golfAnimator.ResetGolfAnimator();
        EnablePlayerSprite(false);
        CmdDisableSpriteForLightningStrike();
        this.EnablePlayerMessage(false);
        CmdEnablePlayerMessageForOtherClients(false);
        //this.IsPlayersTurn = false;
        CmdEndPlayersTurn();

        previousHitDistance = 0;

        ActivateHitUIObjects(false);
        CmdTellPlayersToActivateHitUIObjects(false);
        AttachUIToNewParent(this.transform);
        CmdTellPlayersToAttachUIToSelf();
        //AttachPlayerToCamera(false, myCamera.transform);
        //UpdateCameraFollowTarget(MyBall.MyBallObject);
        EnableOrDisableLineObjects(false);
        CmdTellPlayersToEnableOrDisableLineObjects(false);
        this.PlayerStruckByLightning = false;
        Debug.Log("GolfPlayerTopDown: AcknowledgePlayerLightningStrike: Player: " + this.PlayerName + " has acknowledged they were struck by lightning! Moving on to next turn by calling: GameplayManagerTopDownGolf.instance.PlayerWasStruckByLightning(this). Time: " + Time.time);
        //GameplayManagerTopDownGolf.instance.PlayerWasStruckByLightning(this);
        CmdTellServerPlayerWasStruckByLightning();
        EnableAcknowledgePlayerLightningStrike(false);
        return;
    }
    #endregion
    #region Skip For Lightning
    [TargetRpc]
    public void RpcEnablePromptPlayerSkipForLightning(NetworkConnection conn, bool enable)
    {
        Debug.Log("RpcEnablePromptPlayerSkipForLightning: player: " + this.PlayerName + ":" + enable.ToString());
        EnablePromptPlayerSkipForLightning(enable);
    }
    void EnablePromptPlayerSkipForLightning(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnablePromptPlayerSkipForLightning: player: " + this.PlayerName + ":" + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.PromptPlayer.Skip.Enable();
            InputManagerGolf.Controls.PromptPlayer.Skip.performed += PlayerSkipForLightning;
        }
        else
        {
            InputManagerGolf.Controls.PromptPlayer.Skip.Disable();
            InputManagerGolf.Controls.PromptPlayer.Skip.performed -= PlayerSkipForLightning;
        }
    }
    void PlayerSkipForLightning(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        SkipTurnForLightning();
    }
    public void SkipTurnForLightning()
    {
        if (!this.IsOwner)
            return;
        if (GameplayManagerTopDownGolf.instance.CurrentPlayer != this)
            return;
        Debug.Log("PlayerSkipForLightning: Player: " + this.PlayerName + " is skipping their turn due to lightning. At time of: " + Time.time.ToString() + " and last skip was: " + GameplayManagerTopDownGolf.instance.TimeSinceLastSkip.ToString());
        this.EnablePlayerMessage(false);
        PlayerScore.StrokePenalty(1);
        //GameplayManagerTopDownGolf.instance.StartNextPlayersTurn(MyBall, true);
        MyBall.CmdTellServerToStartNexPlayersTurn(true);
        IsTurnPromptOpen = false;

        // disable prompt controls?
        EnablePromptPlayerToStartTurn(false);
        EnablePromptPlayerSkipForLightning(false);

    }
    #endregion
    #region Aiming Actions
    void EnableAimingActions(bool enable)
    {
        if (!this.IsOwner)
            return;
        // Aim input left held over would carry into the next time aiming is on, a bot's as much as a person's.
        if (!enable)
            _previousAimMovement = Vector2.zero;
        if (this.IsBot)
            return;
        Debug.Log("EnableAimingActions: player: " + this.PlayerName + ":" + enable.ToString());
        // Every handler below is added with +=, so enabling again while enabled would make each press
        // act twice.
        if (enable && _aimingActionsEnabled)
            return;
        _aimingActionsEnabled = enable;
        if (enable)
        {
            // disable UI controls?
            //if(!GolfEscMenuManager.instance.IsMenuOpen)
            //    InputManagerGolf.Controls.UI.Disable();

            //InputManagerGolf.Controls.AimingActions.Enable();
            //AimPosition
            InputManagerGolf.Controls.AimingActions.AimPosition.Enable();
            InputManagerGolf.Controls.AimingActions.AimPosition.performed += ChangeAimPosition;
            InputManagerGolf.Controls.AimingActions.AimPosition.canceled += ResetAimMovement;
            //SpinPosition
            InputManagerGolf.Controls.AimingActions.SpinPosition.Enable();
            InputManagerGolf.Controls.AimingActions.SpinPosition.performed += ChangeSpinMovement;
            InputManagerGolf.Controls.AimingActions.SpinPosition.canceled += ResetSpinMovement;
            //ResetSpin
            InputManagerGolf.Controls.AimingActions.ResetSpin.Enable();
            InputManagerGolf.Controls.AimingActions.ResetSpin.performed += ResetSpinPressed;
            //ChangeClub
            InputManagerGolf.Controls.AimingActions.ChangeClub.Enable();
            InputManagerGolf.Controls.AimingActions.ChangeClub.performed += ChangeClubButtonPressed;
            //ZoomOut
            //InputManagerGolf.Controls.AimingActions.ZoomOut.Enable();
            //InputManagerGolf.Controls.AimingActions.ZoomOut.performed += ZoomOutPressed;
            //ZoomOutAim ? maybe only enable/disable that when toggling between the zoom outs?
            //ShortPutt
            InputManagerGolf.Controls.AimingActions.ShortPutt.Enable();
            InputManagerGolf.Controls.AimingActions.ShortPutt.performed += ShortPuttButtonPressed;
            //SubmitAim
            InputManagerGolf.Controls.AimingActions.SubmitAim.Enable();
            InputManagerGolf.Controls.AimingActions.SubmitAim.performed += SubmitAim;

            // Aim Point controls
            InputManagerGolf.Controls.AimingActions.PreviousAimPoint.Enable();
            InputManagerGolf.Controls.AimingActions.PreviousAimPoint.performed += PreviousAimPointPressed;
            InputManagerGolf.Controls.AimingActions.NextAimPoint.Enable();
            InputManagerGolf.Controls.AimingActions.NextAimPoint.performed += NextAimPointPressed;
            // aim point shortcuts
            InputManagerGolf.Controls.AimingActions.AimPoint1.Enable();
            InputManagerGolf.Controls.AimingActions.AimPoint1.performed += AimPointShortCutPressed;
            InputManagerGolf.Controls.AimingActions.AimPoint2.Enable();
            InputManagerGolf.Controls.AimingActions.AimPoint2.performed += AimPointShortCutPressed;
            InputManagerGolf.Controls.AimingActions.AimPoint3.Enable();
            InputManagerGolf.Controls.AimingActions.AimPoint3.performed += AimPointShortCutPressed;
            InputManagerGolf.Controls.AimingActions.AimPoint4.Enable();
            InputManagerGolf.Controls.AimingActions.AimPoint4.performed += AimPointShortCutPressed;
            InputManagerGolf.Controls.AimingActions.AimPoint5.Enable();
            InputManagerGolf.Controls.AimingActions.AimPoint5.performed += AimPointShortCutPressed;
        }
        else
        {
            //InputManagerGolf.Controls.AimingActions.Disable();
            //AimPosition
            InputManagerGolf.Controls.AimingActions.AimPosition.Disable();
            InputManagerGolf.Controls.AimingActions.AimPosition.performed -= ChangeAimPosition;
            InputManagerGolf.Controls.AimingActions.AimPosition.canceled -= ResetAimMovement;
            _previousAimMovement = Vector2.zero;
            //SpinPosition
            InputManagerGolf.Controls.AimingActions.SpinPosition.Disable();
            InputManagerGolf.Controls.AimingActions.SpinPosition.performed -= ChangeSpinMovement;
            InputManagerGolf.Controls.AimingActions.SpinPosition.canceled -= ResetSpinMovement;
            _spinIcon.ResetSpinDirection(); // make sure the sping icon doesn't keep moving?
            //ResetSpin
            InputManagerGolf.Controls.AimingActions.ResetSpin.Disable();
            InputManagerGolf.Controls.AimingActions.ResetSpin.performed -= ResetSpinPressed;
            //ChangeClub
            InputManagerGolf.Controls.AimingActions.ChangeClub.Disable();
            InputManagerGolf.Controls.AimingActions.ChangeClub.performed -= ChangeClubButtonPressed;
            //ZoomOut
            //InputManagerGolf.Controls.AimingActions.ZoomOut.Disable();
            //InputManagerGolf.Controls.AimingActions.ZoomOut.performed -= ZoomOutPressed;
            //ZoomOutAim ? maybe only enable/disable that when toggling between the zoom outs?
            //ShortPutt
            InputManagerGolf.Controls.AimingActions.ShortPutt.Disable();
            InputManagerGolf.Controls.AimingActions.ShortPutt.performed -= ShortPuttButtonPressed;
            //SubmitAim
            InputManagerGolf.Controls.AimingActions.SubmitAim.Disable();
            InputManagerGolf.Controls.AimingActions.SubmitAim.performed -= SubmitAim;
            // Aim Point controls
            InputManagerGolf.Controls.AimingActions.PreviousAimPoint.Disable();
            InputManagerGolf.Controls.AimingActions.PreviousAimPoint.performed -= PreviousAimPointPressed;
            InputManagerGolf.Controls.AimingActions.NextAimPoint.Disable();
            InputManagerGolf.Controls.AimingActions.NextAimPoint.performed -= NextAimPointPressed;
            // aim point shortcuts
            InputManagerGolf.Controls.AimingActions.AimPoint1.Disable();
            InputManagerGolf.Controls.AimingActions.AimPoint1.performed -= AimPointShortCutPressed;
            InputManagerGolf.Controls.AimingActions.AimPoint2.Disable();
            InputManagerGolf.Controls.AimingActions.AimPoint2.performed -= AimPointShortCutPressed;
            InputManagerGolf.Controls.AimingActions.AimPoint3.Disable();
            InputManagerGolf.Controls.AimingActions.AimPoint3.performed -= AimPointShortCutPressed;
            InputManagerGolf.Controls.AimingActions.AimPoint4.Disable();
            InputManagerGolf.Controls.AimingActions.AimPoint4.performed -= AimPointShortCutPressed;
            InputManagerGolf.Controls.AimingActions.AimPoint5.Disable();
            InputManagerGolf.Controls.AimingActions.AimPoint5.performed -= AimPointShortCutPressed;
        }
    }
    void ChangeAimPosition(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("ChangeAimPosition: EscMenuOpen. Do not take action!");
            return;
        }
        SetAimInput(context.ReadValue<Vector2>());
    }
    void ResetAimMovement(InputAction.CallbackContext context)
    {
        SetAimInput(Vector2.zero);
    }
    // Moves the aim the way a held stick does: x turns it, y changes the distance, and FixedUpdate applies it
    // at the same speed for everyone. Zero lets go.
    // The bot's version of clicking where to aim while zoomed out: turns the aim to face this way, unless the aim
    // point would leave the course box.
    public void RequestAimDirection(Vector2 direction)
    {
        if (!this.IsOwner)
            return;
        if (DirectionAndDistanceChosen || _moveHitMeterIcon)
            return;
        if (GameplayManagerTopDownGolf.instance.CurrentPlayer != this)
            return;
        ChangeDirectionFromMouseClick(direction);
    }
    // Where on the meter a power press gives this distance with the current club.
    public float MeterXForDistance(float distance)
    {
        return _centerAccuracyPosition - (distance / MaxDistanceFromClub) * _distancePositionLength;
    }
    public void SetAimInput(Vector2 input)
    {
        if (!this.IsOwner)
            return;
        if (input != Vector2.zero && GameplayManagerTopDownGolf.instance.CurrentPlayer != this)
            return;
        _previousAimMovement = input;
    }
    void SubmitAim(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        ConfirmAim();
    }
    public void ConfirmAim()
    {
        if (!this.IsOwner)
            return;
        Debug.Log("Player pressed space: DirectionAndDistanceChosen: " + DirectionAndDistanceChosen .ToString() + " && _moveHitMeterIcon: " + _moveHitMeterIcon.ToString());
        if (DirectionAndDistanceChosen)
            return;
        if (_moveHitMeterIcon)
            return;

        PlayerChooseDirectionAndDistance(true);
        //EnableAimPositionControls(false);
        // disable aiming controls
        EnableAimingActions(false);

        // Other players' machines only follow the ball here, so the host leaves its own zoom alone for a bot.
        if (this.IsLocalHuman)
            ZoomCameraBackIn();
        UpdateCameraFollowTarget(MyBall.MyBallObject);
        CmdSetCameraOnMyBallForOtherPlayers();
        if (this.IsLocalHuman)
            GameplayManagerTopDownGolf.instance.PowerUpHideInstructions();

        // enable the CancelHit and StartHit controls
        EnableCancelHit(true);
        EnableStartHit(true);
        EnableUsePowerUp(false);
        EnableYeehaw(true);

    }
    void ChangeClubButtonPressed(InputAction.CallbackContext context)
    {
        HandleClubSwitchRequested(1);
    }
    // From confirming the aim until the swing, the golfer is looking out from their ball: when the Golf cowboy counts
    // as seen. DirectionAndDistanceChosen alone stays set through the shot and into the next turn's setup.
    // Local human only.
    public bool IsHoldingConfirmedAim => DirectionAndDistanceChosen && (_yeehawEnabled || _moveHitMeterIcon);
    // Whether the change-club press would greet the Golf cowboy right now: aim confirmed, meter not started.
    // Local human only.
    public bool CanYeehaw => _yeehawEnabled && DirectionAndDistanceChosen && !_moveHitMeterIcon;
    // Pulses the change-club prompt while a yeehaw is possible.
    public void ShowYeehawReady(bool ready)
    {
        if (!this.IsLocalHuman || !_clubSwitchIndicator)
            return;
        _clubSwitchIndicator.SetYeehawReady(ready);
    }
    // With the aim confirmed the club can't change, so the change-club press greets the Golf cowboy instead.
    void EnableYeehaw(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        InputAction changeClub = InputManagerGolf.Controls.AimingActions.ChangeClub;
        if (enable)
        {
            changeClub.Enable();
            // Added with +=, so a second enable would send every press twice.
            if (!_yeehawEnabled)
                changeClub.performed += YeehawPressed;
            _yeehawEnabled = true;
        }
        else
        {
            if (!_yeehawEnabled)
                return;
            changeClub.performed -= YeehawPressed;
            _yeehawEnabled = false;
            // Aiming uses the same action for changing clubs; leave it on if aiming has it.
            if (!_aimingActionsEnabled)
                changeClub.Disable();
        }
    }
    void YeehawPressed(InputAction.CallbackContext context)
    {
        if (!this.IsLocalHuman)
            return;
        if (GolfEscMenuManager.instance.IsMenuOpen)
            return;
        // Shares the change-club action, which is also live while aiming.
        if (!CanYeehaw)
            return;
        if (GolfCowboy.Current != null)
            GolfCowboy.Current.LocalTryYeehaw(this);
    }
    // Clicking an arrow is just another way of asking for the next club, so it passes the same gates
    // the key does.
    void HandleClubSwitchRequested(int direction)
    {
        if (!this.IsLocalHuman)
            return;
        if (GolfEscMenuManager.instance.IsMenuOpen)
            return;

        RequestClubChange(direction);
    }
    // direction is +1 for the next club in the bag and -1 for the previous one.
    public void RequestClubChange(int direction)
    {
        if (!this.IsOwner)
            return;
        if (DirectionAndDistanceChosen)
            return;
        if (_moveHitMeterIcon)
            return;

        ChangeCurrentClub(direction);
    }
    void ZoomOutPressed(InputAction.CallbackContext context)
    {
        if (!this.IsOwner)
            return;
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        Debug.Log("ZoomOutPressed: ");

        // Placing the ball is exempt: the aim is confirmed for a shot that has not started, and the
        // zoomed out view is how the ball gets put somewhere far away.
        if (DirectionAndDistanceChosen && this.IsPlayersTurn && !_ballMovementMode)
            return;

        _cameraViewHole.ZoomOutCamera();
        // Aiming stays off for the whole of placement, zoomed out or not.
        EnableZoomOutAim(_cameraViewHole.IsCameraZoomedOut && !_ballMovementMode);

        // Keep the camera on the ball being placed, rather than on the last landing target.
        if (_ballMovementMode)
            SetCameraOnPlayer();
    }
    public void ResetEnableZoomOutAim(bool enable)
    {
        EnableZoomOutAim(enable);
    }
    void EnableZoomOutAim(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnableZoomOutAim: " + enable.ToString());
        if (enable)
        {
            // Subscribed with +=, so enabling twice would handle every click twice.
            if (_zoomOutAimEnabled)
                return;
            InputManagerGolf.Controls.AimingActions.ZoomOutAim.Enable();
            InputManagerGolf.Controls.AimingActions.ZoomOutAim.performed += ZoomOutAim;
        }
        else
        {
            InputManagerGolf.Controls.AimingActions.ZoomOutAim.Disable();
            InputManagerGolf.Controls.AimingActions.ZoomOutAim.performed -= ZoomOutAim;
        }
        _zoomOutAimEnabled = enable;
    }
    void ZoomOutAim(InputAction.CallbackContext context)
    {
        if (!this.IsOwner)
            return;
        if (!_cameraViewHole.IsCameraZoomedOut)
            return;
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        Debug.Log("ZoomOutAim: ");

        Vector3 mouseScreenPos = Input.mousePosition;
        //Debug.Log("Player clicked on screen position: " + mouseScreenPos.ToString());
        if (mouseScreenPos.x > 0 && mouseScreenPos.y > 0 && mouseScreenPos.y <= Screen.height && mouseScreenPos.x <= Screen.width)
        {
            //Debug.Log("Player clicked on screen position INSIDE of window");
            Vector3 mouseWorldPos = myCamera.ScreenToWorldPoint(mouseScreenPos);
            Vector2 mouseDir = (mouseWorldPos - MyBall.transform.position).normalized;
            //Debug.Log("Player clicked on screen/world position: " + mouseScreenPos.ToString() + "/" + mouseWorldPos.ToString() + ". Direction to mouse: " + mouseDir.ToString() + " compared to player's current aim position: " + hitDirection.ToString());
            if (this.IsOwner)
                ChangeDirectionFromMouseClick(mouseDir);
            //hitDirection = mouseDir;
        }
        else
            Debug.Log("Player clicked on screen position OUTSIDE of window");
    }
    void ResetSpinPressed(InputAction.CallbackContext context)
    {
        if (!this.IsOwner)
            return;
        if (DirectionAndDistanceChosen)
            return;
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        Debug.Log("ResetSpinPressed: ");
        _spinIcon.ResetIconPosition();
    }
    void ChangeSpinMovement(InputAction.CallbackContext context)
    {
        if (!this.IsOwner)
            return;
        if (DirectionAndDistanceChosen)
            return;
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        //Debug.Log("ChangeSpinMovement: ");
        //Debug.Log("ChangeSpinMovement: Player: " + this.PlayerName + " and move aim in direction of: " + context.ReadValue<Vector2>().ToString());
        _spinIcon.UpdateSpinDirection(context.ReadValue<Vector2>());
    }
    void ResetSpinMovement(InputAction.CallbackContext context)
    {
        if (!this.IsOwner)
            return;
        //Debug.Log("ResetSpinMovement: ");
        _spinIcon.ResetSpinDirection();
    }
    void ShortPuttButtonPressed(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        RequestShortPuttToggle();
    }
    public void RequestShortPuttToggle()
    {
        if (!this.IsOwner)
            return;
        if (DirectionAndDistanceChosen)
            return;
        Debug.Log("ShortPuttButtonPressed: ");

        SetPutterDistance(CurrentClub, true);
    }
    void PreviousAimPointPressed(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        RequestNextAimPoint(false);
    }
    void NextAimPointPressed(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        RequestNextAimPoint(true);
    }
    // Steps to the next course aim point, or the previous one, wrapping round.
    public void RequestNextAimPoint(bool next)
    {
        if (!this.IsOwner)
            return;
        if (DirectionAndDistanceChosen)
            return;
        PrevOrNextAimPoint(next);
    }
    void AimPointShortCutPressed(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        Debug.Log("AimPointShortCutPressed: " + context.action.name);
        int indexValue = Int32.Parse(context.action.name[context.action.name.Length - 1].ToString());
        indexValue--;
        RequestAimPoint(indexValue);
    }
    // aimPointIndex counts from 0; the shortcut keys are 1 to 5.
    public void RequestAimPoint(int aimPointIndex)
    {
        if (!this.IsOwner)
            return;
        if (DirectionAndDistanceChosen)
            return;
        ChangeAimToNewIndex(aimPointIndex);
    }
    #endregion
    #region Hitting Actions
    void EnableCancelHit(bool enable)
    {
        if (!this.IsLocalHuman)
            return;

        Debug.Log("EnableCancelHit: " + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.HittingActions.CancelHit.Enable();
            InputManagerGolf.Controls.HittingActions.CancelHit.performed += CancelHit;
        }
        else
        {
            InputManagerGolf.Controls.HittingActions.CancelHit.Disable();
            InputManagerGolf.Controls.HittingActions.CancelHit.performed -= CancelHit;
        }
    }
    void CancelHit(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        CancelAim();
    }
    // Back to aiming from a confirmed aim, before the meter has started.
    public void CancelAim()
    {
        if (!this.IsOwner)
            return;
        Debug.Log("CancelHit: ");
        if (_moveHitMeterIcon)
            return;
        if (!DirectionAndDistanceChosen)
            return;

        PlayerChooseDirectionAndDistance(false);
        // Before aiming switches change-club back on for changing clubs.
        EnableYeehaw(false);
        //EnableAimPositionControls(true);
        EnableAimingActions(true);
        EnableRocketControls(false);
        UpdateCameraFollowTarget(_landingTargetSprite.gameObject);
        if (this.IsLocalHuman)
            GameplayManagerTopDownGolf.instance.PowerUpShowInstructions(this);

        // Disable CancelHit and ESPECIALLY StartHit controls
        EnableCancelHit(false);
        EnableStartHit(false);

        CanPlayerUsePowerUp();
    }
    void EnableStartHit(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnableStartHit: " + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.HittingActions.StartHit.Enable();
            InputManagerGolf.Controls.HittingActions.StartHit.performed += StartHitButtonPerformed;
        }
        else
        {
            InputManagerGolf.Controls.HittingActions.StartHit.Disable();
            InputManagerGolf.Controls.HittingActions.StartHit.performed -= StartHitButtonPerformed;
        }
    }
    void StartHitButtonPerformed(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        StartHitMeter();
    }
    // Starts the hit meter once the aim is confirmed. PressHitMeter then sets the power, and again the accuracy.
    public void StartHitMeter()
    {
        if (!this.IsOwner)
            return;
        Debug.Log("StartHitButtonPerformed: ");
        //DirectionAndDistanceChosen && !_moveHitMeterIcon && !_golfAnimator.IsSwinging
        if (!DirectionAndDistanceChosen)
            return;
        if (_moveHitMeterIcon)
            return;
        if (_golfAnimator.IsSwinging)
            return;

        //Disable CancelHit and StartHit controls
        EnableStartHit(false);
        EnableCancelHit(false);
        EnableYeehaw(false);


        StartHitMeterSequence();
        EnableSubmitHit(true);
    }
    void EnableSubmitHit(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnableSubmitHit: " + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.HittingActions.SubmitHit.Enable();
            InputManagerGolf.Controls.HittingActions.SubmitHit.performed += SubmitHitPressed;
        }
        else
        {
            InputManagerGolf.Controls.HittingActions.SubmitHit.Disable();
            InputManagerGolf.Controls.HittingActions.SubmitHit.performed -= SubmitHitPressed;
        }
    }
    void SubmitHitPressed(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        PressHitMeter();
    }
    // The meter's button: the first press while the icon moves sets the power, the second the accuracy.
    public void PressHitMeter()
    {
        if (!this.IsOwner)
            return;
        if (!_moveHitMeterIcon)
            return;
        if (_accuracySubmitted)
            return;

        if (!_powerSubmitted)
        {
            Debug.Log("SubmitHitPower: ");
            SetHitPowerValue();
            return;
        }

        Debug.Log("SubmitHitAccuracy: ");
        SetHitAccuracyValue();
        GetPermissionToStartHitFromServer();
        EnableSubmitHit(false);
    }
    #endregion
    #region Power Ups
    void CanPlayerUsePowerUp()
    {
        if (!this.IsLocalHuman)
            return;
        if (this.HasPowerUp && !this.UsedPowerupThisTurn && this.PlayerPowerUpType != "mulligan")
            EnableUsePowerUp(true);
        else
            EnableUsePowerUp(false);
    }
    void EnableUsePowerUp(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnableUsePower: player: " + this.PlayerName + ":" + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.PowerUps.UsePowerUp.Enable();
            InputManagerGolf.Controls.PowerUps.UsePowerUp.performed += UsePowerUpButtonPressed;
        }
        else
        {
            InputManagerGolf.Controls.PowerUps.UsePowerUp.Disable();
            InputManagerGolf.Controls.PowerUps.UsePowerUp.performed -= UsePowerUpButtonPressed;
        }
    }
    void UsePowerUpButtonPressed(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        RequestUsePowerUp();
    }
    // Uses the held power up: a mulligan while one is being offered, otherwise any other power up while aiming.
    public void RequestUsePowerUp()
    {
        if (!this.IsOwner)
            return;
        if (!this.HasPowerUp)
            return;
        if (this.UsedPowerupThisTurn)
            return;

        if (this.PlayerMulligan)
        {
            Debug.Log("UsePowerUpButtonPressed: player mulligan? " + this.PlayerMulligan.ToString());
            UseMulligan();
            EnableUsePowerUp(false);
        }
        else
        {
            if (!this.IsPlayersTurn)
                return;
            if (DirectionAndDistanceChosen)
                return;
            if ((MyBall.isHit || MyBall.isBouncing || MyBall.isRolling))
                return;

            Debug.Log("UsePowerUpButtonPressed: player mulligan? " + this.PlayerMulligan.ToString());

            this.UsePowerUp();
            EnableUsePowerUp(false);
        }

    }
    void EnableSkipMulligan(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnableSkipMulligan: " + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.PromptPlayer.Continue.Enable();
            InputManagerGolf.Controls.PromptPlayer.Continue.performed += SkipMulliganPressed;
        }
        else
        {
            InputManagerGolf.Controls.PromptPlayer.Continue.Disable();
            InputManagerGolf.Controls.PromptPlayer.Continue.performed -= SkipMulliganPressed;
        }
    }
    void SkipMulliganPressed(InputAction.CallbackContext context)
    {
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        RequestSkipMulligan();
    }
    // Turns down an offered mulligan, keeping the shot as it landed.
    public void RequestSkipMulligan()
    {
        if (!this.IsOwner)
            return;
        if (!this.HasPowerUp)
            return;
        if (this.UsedPowerupThisTurn)
            return;
        if (this.PlayerPowerUpType != "mulligan")
            return;


        Debug.Log("SkipMulliganPressed: ");
        this.SkipMulligan();
        EnableSkipMulligan(false);
    }
    #endregion
    #region Misc Actions
    void EnableViewScoreBoard(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnableViewScores: " + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.Misc.ViewScoreBoard.Enable();
            InputManagerGolf.Controls.Misc.ViewScoreBoard.performed += OpenScoreBoard;
            InputManagerGolf.Controls.Misc.ViewScoreBoard.canceled += CloseScoreBoard;
        }
        else
        {
            InputManagerGolf.Controls.Misc.ViewScoreBoard.Disable();
            InputManagerGolf.Controls.Misc.ViewScoreBoard.performed -= OpenScoreBoard;
            InputManagerGolf.Controls.Misc.ViewScoreBoard.canceled -= CloseScoreBoard;
        }
    }
    void OpenScoreBoard(InputAction.CallbackContext context)
    {
        PlayerScoreBoard.instance.OpenScoreBoard();
    }
    void CloseScoreBoard(InputAction.CallbackContext context)
    {
        PlayerScoreBoard.instance.CloseScoreBoard();
    }
    void EnableZoomOut(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnableZoomOut: " + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.AimingActions.ZoomOut.Enable();
            InputManagerGolf.Controls.AimingActions.ZoomOut.performed += ZoomOutPressed;
        }
        else
        {
            InputManagerGolf.Controls.AimingActions.ZoomOut.Disable();
            InputManagerGolf.Controls.AimingActions.ZoomOut.performed -= ZoomOutPressed;
        }
    }
    void EnableEscapeMenu(bool enable)
    {
        if (!this.IsLocalHuman)
            return;
        Debug.Log("EnableEscapeMenu: " + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.Misc.EscMenu.Enable();
            InputManagerGolf.Controls.Misc.EscMenu.performed += OpenEscMenu;
;
        }
        else
        {
            InputManagerGolf.Controls.Misc.EscMenu.Disable();
            InputManagerGolf.Controls.Misc.EscMenu.performed -= OpenEscMenu;
        }
    }
    void OpenEscMenu(InputAction.CallbackContext context)
    {
        if (!this.IsOwner)
            return;
        Debug.Log("OpenEscMenu: ");
        GolfEscMenuManager.instance.OpenOrCloseEscMenu();
    }
    #endregion
    #region Rocket Controls
    void EnableRocketControls(bool enable)
    {
        if (!this.IsOwner)
            return;
        if (!enable)
            _rocketMove = Vector2.zero;
        if (this.IsBot)
            return;
        Debug.Log("EnableRocketControls: " + enable.ToString());
        if (enable)
        {
            InputManagerGolf.Controls.AimingActions.AimPosition.Enable();
            InputManagerGolf.Controls.AimingActions.AimPosition.performed += ChangeRocketMove;
            InputManagerGolf.Controls.AimingActions.AimPosition.canceled += ResetRocketMove;
        }
        else
        {
            if(!_aimingActionsEnabled)
                InputManagerGolf.Controls.AimingActions.AimPosition.Disable();
            InputManagerGolf.Controls.AimingActions.AimPosition.performed -= ChangeRocketMove;
            InputManagerGolf.Controls.AimingActions.AimPosition.canceled -= ResetRocketMove;
            _rocketMove = Vector2.zero;
        }
    }
    void ChangeRocketMove(InputAction.CallbackContext context)
    {
        if (!this.IsOwner)
            return;
        if (GolfEscMenuManager.instance.IsMenuOpen)
        {
            Debug.Log("EscMenuOpen. Do not take action!");
            return;
        }
        if (!this.UsedPowerupThisTurn || this.UsedPowerUpType != "rocket")
        {
            return;
        }   
        if (!this._canUseRocketPower)
        {
            return;
        }

        _rocketMove = context.ReadValue<Vector2>();

        //Debug.Log("ChangeAimPosition: Player: " + this.PlayerName + " and move aim in direction of: " + _previousAimMovement.ToString());

    }
    void ResetRocketMove(InputAction.CallbackContext context)
    {
        if (!this.IsOwner)
            return;
        _rocketMove = Vector2.zero;
    }
    #endregion
    #endregion
}