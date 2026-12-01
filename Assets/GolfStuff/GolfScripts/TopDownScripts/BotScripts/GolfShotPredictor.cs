using System.Collections.Generic;
using UnityEngine;

// One shot as the player would play it: the aim, the power the meter gives, and the spin.
public struct GolfShot
{
    public Vector2 Start;
    public Vector2 Direction;
    public float Distance;
    public float LaunchAngle;
    public float TopSpin;
    public float SideSpin;
    public bool IsPutt;
    // Where in its last frame of flight the ball touches down, from 0 to 1. The game takes the rolling speed from
    // that frame's movement, so it lands anywhere from dead to running at full speed; 0.5 is the average.
    public float LastFrameShare;
}

public enum GolfShotEnd { Stopped, Holed, Water, OutOfBounds, HitObstacle }

public struct GolfShotOutcome
{
    public GolfShotEnd End;
    public Vector2 Position;
    public Vector2 Landing;
    public string Ground;
    // Weather favor the shot wins or loses on the way: statues it breaks and the statue ring it stops in.
    public int FavorChange;
    // Whether it breaks a bad-weather statue, which sends a tornado after the player.
    public bool BrokeBadStatue;
}

// Plays a shot forward through GolfBallPhysics without moving anything: the flight with wind and rain, trees in the
// way, the bounces, and the roll over slopes, off mini golf walls and obstacles, into or out of the cup, and through
// mini golf pipes. Statues hit hard enough break and let the ball through; where it stops may be inside a statue's
// ring. It sees what a person sees on screen - the course, the wind arrow, the rain, the statues and their rings - and
// nothing that is decided at random later. Not modelled: other balls, tubes, mines, and a statue's damage from hits
// earlier in the same shot. Runs on the host, for its bots only.
public class GolfShotPredictor
{
    // Conditions the bot reads when it starts thinking. Power-ups that change them (rain, wind, higher, drill,
    // no-bounce) are tried by changing these before predicting.
    public Vector2 WindDirection;
    public float WindPower;
    public bool IsRaining;
    public bool HigherArc;
    public bool IgnoresObstacles;
    public bool NoBounce;
    // How strong the bot believes the slopes are, as a share of how strong they really are.
    public float SlopeReadFactor = 1f;

    const int MaxBounces = 20;
    const float MaxRollSeconds = 30f;
    // Roll steps reuse the ground found at the same spot on an earlier step or shot. Half a pixel apart is far
    // closer than any tile edge matters to the result.
    const float GroundCacheCell = 0.03125f;
    // A ball that lips out pops up and comes down again, and may roll back to the cup, and a pipe can leave it by
    // another; this bounds the chain of lip-outs and pipe trips.
    const int MaxHops = 3;
    // GolfBallTopDown.DelayBeforeBounceOutOfHole: how far a lipped-out ball hops, and at what launch angle.
    const float LipOutSpeedDivisor = 2.5f;
    const float LipOutMinDistance = 0.25f;
    const float LipOutLaunchAngle = 50f;
    // GolfBallTopDown.WillBallRoll's stuck check: a ball that hasn't moved for more than this many steps stops.
    const int StuckSteps = 5;

    readonly GolfPlayerTopDown _player;
    readonly GolfBallTopDown _ball;
    readonly float _rainHitModifier;
    readonly float _rainBounceModifier;
    readonly int _obstacleMask;
    readonly Collider2D[] _groundBuffer = new Collider2D[8];
    readonly RaycastHit2D[] _castBuffer = new RaycastHit2D[16];
    readonly Collider2D[] _overlapBuffer = new Collider2D[16];
    readonly Dictionary<long, GroundSample> _groundCache = new Dictionary<long, GroundSample>();
    readonly Dictionary<Collider2D, EnvironmentObstacleTopDown> _obstacleCache = new Dictionary<Collider2D, EnvironmentObstacleTopDown>();
    readonly List<Vector2> _holes = new List<Vector2>();
    // For each cup: the centre of HoleTopDown's own trigger circle, which is what a rolling ball drops into (the
    // wider rim collider on the hole layer only catches balls landing from the air), how close the ball's centre
    // must come to touch it, and how far past first touching it a fast ball rolls before it lips out.
    readonly List<Vector2> _cupTriggerCentres = new List<Vector2>();
    readonly List<float> _cupTouchDistances = new List<float>();
    readonly List<float> _lipOutReach = new List<float>();
    HashSet<Collider2D> _touching = new HashSet<Collider2D>();
    HashSet<Collider2D> _nowTouching = new HashSet<Collider2D>();
    // Mini golf pipes a rolling ball can drop into, with how close its centre must come to touch each one and how far
    // past that a ball too fast to go in rolls before it pops back out.
    readonly List<PipeMiniGolfScript> _pipes = new List<PipeMiniGolfScript>();
    readonly List<Vector2> _pipeCentres = new List<Vector2>();
    readonly List<float> _pipeTouchDistances = new List<float>();
    readonly List<float> _pipeLipOutReach = new List<float>();
    // What the shot being predicted has done so far.
    readonly HashSet<Statue> _brokenThisShot = new HashSet<Statue>();
    int _favorChange;
    bool _brokeBadStatue;

    struct GroundSample
    {
        public string Material;
        public Vector2 Slope;
        public float SlopeModifier;
        public bool Found;
    }

    public GolfShotPredictor(GolfPlayerTopDown player)
    {
        _player = player;
        _ball = player.MyBall;
        WindDirection = WindManager.instance != null ? WindManager.instance.WindDirection : Vector2.zero;
        WindPower = WindManager.instance != null ? WindManager.instance.WindPower : 0f;
        IsRaining = RainManager.instance != null && RainManager.instance.IsRaining;
        _rainHitModifier = RainManager.instance != null ? RainManager.instance.RainHitModifier : 1f;
        _rainBounceModifier = RainManager.instance != null ? RainManager.instance.RainBounceModifier : 1f;
        _obstacleMask = LayerMask.GetMask("golfEnvironmentObstacles");
        if (GameplayManagerTopDownGolf.instance != null)
        {
            foreach (GameObject hole in GameplayManagerTopDownGolf.instance.HoleHoleObjects)
            {
                if (hole == null)
                    continue;
                _holes.Add(hole.transform.position);
                HoleTopDown cup = hole.GetComponentInChildren<HoleTopDown>();
                CircleCollider2D trigger = cup != null ? cup.GetComponent<CircleCollider2D>() : null;
                if (trigger != null)
                {
                    float scale = Mathf.Max(Mathf.Abs(trigger.transform.lossyScale.x), Mathf.Abs(trigger.transform.lossyScale.y));
                    _cupTriggerCentres.Add(trigger.transform.TransformPoint(trigger.offset));
                    _cupTouchDistances.Add(_ball.MyColliderRadius + trigger.radius * scale);
                }
                else
                {
                    _cupTriggerCentres.Add(hole.transform.position);
                    _cupTouchDistances.Add(_ball.MyColliderRadius);
                }
                float reach = _ball.MyColliderRadius;
                if (cup != null)
                    reach += cup.MyCircleRadius + cup.SpriteRadius;
                _lipOutReach.Add(reach);
            }
        }
        foreach (PipeMiniGolfScript pipe in Object.FindObjectsByType<PipeMiniGolfScript>(FindObjectsSortMode.None))
        {
            if (!pipe.IsEntryPipe || pipe.MyExitPipe == null || pipe.PipeCollider == null)
                continue;
            CircleCollider2D circle = pipe.PipeCollider;
            float scale = Mathf.Max(Mathf.Abs(circle.transform.lossyScale.x), Mathf.Abs(circle.transform.lossyScale.y));
            _pipes.Add(pipe);
            _pipeCentres.Add(circle.bounds.center);
            _pipeTouchDistances.Add(_ball.MyColliderRadius + circle.radius * scale);
            // GolfBallTopDown.TimeBeforeBounce, with the pipe's own radii.
            _pipeLipOutReach.Add(_ball.MyColliderRadius + circle.radius + pipe.SpriteRadius);
        }
    }

    public IReadOnlyList<Vector2> Holes => _holes;
    // The middle of each mini golf pipe's entry.
    public IReadOnlyList<Vector2> PipeEntries => _pipeCentres;

    // How far the longest putt rolls on a flat green.
    public float PuttReach => GolfBallPhysics.MaxPuttDistance * (IsRaining ? _rainHitModifier : 1f);

    public float DistanceToClosestHole(Vector2 position)
    {
        float best = float.MaxValue;
        foreach (Vector2 hole in _holes)
            best = Mathf.Min(best, Vector2.Distance(hole, position));
        return _holes.Count > 0 ? best : 0f;
    }

    public string GroundAt(Vector2 position)
    {
        return Sample(position).Material;
    }

    // Where the flight alone comes down, with wind and rain: cheap, with no physics queries, for aiming.
    public Vector2 CarryLanding(GolfShot shot)
    {
        BuildFlight(shot, out _, out _, out Vector3 p2, out _, out _);
        return p2;
    }

    public GolfShotOutcome Predict(GolfShot shot)
    {
        _brokenThisShot.Clear();
        _favorChange = 0;
        _brokeBadStatue = false;
        return shot.IsPutt ? PredictPutt(shot) : PredictFullShot(shot, 0);
    }

    // The flight as GolfBallTopDown.HitBall and CalculateHitTrajectory build it.
    void BuildFlight(GolfShot shot, out Vector3 p0, out Vector3 p1, out Vector3 p2, out float maxHeight, out float speedFactor)
    {
        Vector2 dir = shot.Direction.normalized;
        float launchDistance = shot.Distance;
        if (IsRaining)
            launchDistance *= _rainHitModifier;

        p0 = shot.Start;
        p2 = shot.Start + dir * launchDistance;
        Vector2 mid = (shot.Start + (Vector2)p2) / 2f;
        float controlZ = GolfBallPhysics.ArcHeight(launchDistance, shot.LaunchAngle);
        if (HigherArc)
            controlZ *= 2f;
        controlZ *= 2;
        p1 = new Vector3(mid.x, mid.y, controlZ);
        if (shot.SideSpin != 0)
        {
            Vector2 curved = GolfBallPhysics.SideSpinControlPoint(shot.SideSpin, _player.TopSpinPositiveModifer, p0, p1, dir);
            p1.x = curved.x;
            p1.y = curved.y;
        }

        maxHeight = p1.z / 2;
        float velocity = GolfBallPhysics.InitialVelocity(shot.LaunchAngle, maxHeight);
        float flightTime = GolfBallPhysics.FlightTime(velocity, shot.LaunchAngle);
        speedFactor = 1 / flightTime;
        p1 = GolfBallPhysics.WindShiftFromFlightTime(p1, WindDirection, WindPower, flightTime, true);
        p2 = GolfBallPhysics.WindShiftFromFlightTime(p2, WindDirection, WindPower, flightTime, false);
    }

    // hops counts the lip-outs and pipe trips that led here.
    GolfShotOutcome PredictFullShot(GolfShot shot, int hops)
    {
        BuildFlight(shot, out Vector3 p0, out Vector3 p1, out Vector3 p2, out float arcHeight, out float speedFactor);
        GolfShotOutcome outcome = new GolfShotOutcome { Landing = p2 };

        if (FlightHitsObstacle(p0, p1, p2, shot.Distance, speedFactor, out Vector2 blockedAt))
            return Finish(outcome, GolfShotEnd.HitObstacle, blockedAt);

        Vector2 pos = p2;
        if (_ball.IsOverHole(pos))
            return Finish(outcome, GolfShotEnd.Holed, pos);

        // GolfBallTopDown.GetBounces, one call per touchdown.
        bool hasBouncedYet = false;
        float twoBounceDistancesAgo = 0f;
        float arcDistance = shot.Distance * (IsRaining ? _rainHitModifier : 1f);
        float arcAngle = shot.LaunchAngle;
        float arcSpin = shot.TopSpin;
        float sideSpin = shot.SideSpin;
        Vector2 arcDir = shot.Direction.normalized;
        Vector2 originalDir = arcDir;
        Vector3 lastP1 = p1;
        Vector3 lastP2 = p2;
        float lastSpeedFactor = speedFactor;
        Vector2 slope = Vector2.zero;
        float slopeModifier = 0f;
        string ground = "fairway";

        for (int bounce = 0; bounce <= MaxBounces; bounce++)
        {
            ground = SampleInto(pos, ref slope, ref slopeModifier);
            if (!hasBouncedYet)
                originalDir = arcDir;
            if (sideSpin != 0)
            {
                Quaternion turn = Quaternion.AngleAxis(GolfBallPhysics.SideSpinBounceTurn(sideSpin, _player.TopSpinPositiveModifer), Vector3.forward);
                originalDir = ((Vector2)(turn * originalDir)).normalized;
                arcDir = originalDir;
                sideSpin = 0f;
            }

            float bounceHeight = GolfBallPhysics.BounceHeight(arcHeight, ground, _ball.defaultBounceHeightModifier, IsRaining ? _rainBounceModifier : 1f);
            bool keepBouncing = !NoBounce && !ground.Contains("trap") && bounceHeight > _ball.minBounceHeight;
            if (!keepBouncing)
                break;

            float spin = hasBouncedYet ? GolfBallPhysics.NextBounceSpin(arcSpin) : arcSpin;
            float bounceDistance = GolfBallPhysics.BounceDistance(arcDistance, spin, ground, bounceHeight, arcHeight, arcDir,
                hasBouncedYet, twoBounceDistancesAgo, _ball.spinBounceDistanceModifier, slope, slopeModifier);
            Vector2 bounceDir = arcDir;
            if (bounceDistance <= 0)
            {
                bounceDistance = Mathf.Abs(bounceDistance);
                if (originalDir == bounceDir)
                    bounceDir = -bounceDir;
            }
            bounceDir += GolfBallPhysics.SlopeBounceShift(slope, slopeModifier);
            float bounceAngle = GolfBallPhysics.BounceAngle(bounceDistance, bounceHeight);

            Vector3 q0 = pos;
            Vector3 q2 = pos + bounceDir.normalized * bounceDistance;
            Vector2 mid = (pos + (Vector2)q2) / 2f;
            Vector3 q1 = new Vector3(mid.x, mid.y, bounceHeight * 2);
            // The real bounce times itself with the previous arc's launch angle.
            float velocity = GolfBallPhysics.InitialVelocity(arcAngle, q1.z / 2);
            float flightTime = GolfBallPhysics.FlightTime(velocity, arcAngle);
            q1 = GolfBallPhysics.WindShiftFromHeight(q1, WindDirection, WindPower, q1.z / 2f, true);
            q2 = GolfBallPhysics.WindShiftFromHeight(q2, WindDirection, WindPower, q1.z / 2f, false);

            if (FlightHitsObstacle(q0, q1, q2, bounceDistance, 1 / flightTime, out blockedAt))
                return Finish(outcome, GolfShotEnd.HitObstacle, blockedAt);

            hasBouncedYet = true;
            twoBounceDistancesAgo = arcDistance;
            arcDistance = bounceDistance;
            arcAngle = bounceAngle;
            arcSpin = spin;
            arcDir = bounceDir.normalized;
            arcHeight = bounceHeight;
            lastP1 = q1;
            lastP2 = q2;
            lastSpeedFactor = 1 / flightTime;
            pos = q2;
            if (_ball.IsOverHole(pos))
                return Finish(outcome, GolfShotEnd.Holed, pos);
        }

        float rollSpeed = LandingSpeed(lastP1, lastP2, lastSpeedFactor, shot.LastFrameShare);
        return Roll(outcome, pos, arcDir, rollSpeed, ground, slope, slopeModifier, hops);
    }

    // The speed the ball's last frame of flight gives it, which is what it starts rolling at. The frame covers a
    // stretch of the curve ending at touchdown; its length depends on where the frame boundary fell.
    static float LandingSpeed(Vector3 p1, Vector3 p2, float speedFactor, float lastFrameShare)
    {
        Vector2 slopeAtEnd = 2f * (Vector2)(p2 - p1);
        return slopeAtEnd.magnitude * speedFactor * Mathf.Clamp01(lastFrameShare);
    }

    GolfShotOutcome PredictPutt(GolfShot shot)
    {
        GolfShotOutcome outcome = new GolfShotOutcome { Landing = shot.Start };
        float distance = Mathf.Min(shot.Distance, GolfBallPhysics.MaxPuttDistance);
        if (IsRaining)
            distance *= _rainHitModifier;
        float speed = GolfBallPhysics.PuttSpeed(distance, _ball.greenRollSpeedModifier);
        Vector2 slope = Vector2.zero;
        float slopeModifier = 0f;
        string ground = SampleInto(shot.Start, ref slope, ref slopeModifier);
        return Roll(outcome, shot.Start, shot.Direction.normalized, speed, ground, slope, slopeModifier, 0);
    }

    // GolfBallTopDown's FixedUpdate roll and WillBallRoll, step by step, with what the ball runs into on the way: walls
    // and obstacles it bounces off, statues it may break, and the cup and the mini golf pipes, which it drops into when
    // slow enough and lips out of when not. Each of those reacts once, when contact begins, as the game's collision and
    // trigger callbacks do.
    GolfShotOutcome Roll(GolfShotOutcome outcome, Vector2 pos, Vector2 dir, float speed, string ground, Vector2 slope, float slopeModifier, int hops)
    {
        float dt = Time.fixedDeltaTime;
        bool hitApexOfHill = false;
        int maxSteps = Mathf.CeilToInt(MaxRollSeconds / dt);
        float noBounceUntil = 0f;
        float lipOutAt = float.MaxValue;
        // What the ball is already touching where it starts rolling reacts to nothing.
        int touchedHole = HoleTouching(pos);
        int touchedPipe = PipeTouching(pos);
        bool inWallContact = TouchesWall(pos);
        _touching.Clear();
        CollectTouchedObstacles(pos, _touching);
        // GolfBallTopDown.WillBallRoll stops a ball that hasn't moved for this many steps in a row.
        int stuckSteps = 0;

        if (!WillRoll(ground, ref speed, ref dir, slope, ref hitApexOfHill))
            return Stop(outcome, pos, ground);

        for (int step = 0; step < maxSteps; step++)
        {
            float time = step * dt;
            dir = GolfBallPhysics.RollDirection(dir, speed, slope, slopeModifier, dt);
            float deceleration = _ball.GetGroundRollSpeedModifier(ground);
            Vector2 next = GolfBallPhysics.RollStep(pos, dir, speed, slope, slopeModifier, dt);
            speed = GolfBallPhysics.SpeedAfterRollStep(pos, next, dir, slope, deceleration, dt, dt);
            Vector2 moved = MoveAgainstWalls(pos, next, ref dir, ref speed, time, ref noBounceUntil, ref inWallContact);
            stuckSteps = moved == pos ? stuckSteps + 1 : 0;
            pos = moved;
            if (stuckSteps > StuckSteps)
                return Stop(outcome, pos, ground);
            BounceOffObstacles(pos, ref dir, ref speed, time, ref noBounceUntil);

            if (time >= lipOutAt)
                return LipOut(outcome, pos, dir, speed, hops);
            int hole = HoleTouching(pos);
            if (hole >= 0 && hole != touchedHole && lipOutAt == float.MaxValue)
            {
                if (speed < GolfBallPhysics.HoleDropSpeed)
                    return Finish(outcome, GolfShotEnd.Holed, pos);
                if (hops < MaxHops && speed > 0f)
                    lipOutAt = time + _lipOutReach[hole] / speed;
            }
            touchedHole = hole;

            int pipe = PipeTouching(pos);
            if (pipe >= 0 && pipe != touchedPipe && lipOutAt == float.MaxValue)
            {
                if (speed <= PipeMiniGolfScript.MaxEntrySpeed)
                    return ThroughPipe(outcome, pipe, pos, dir, speed, hops);
                if (hops < MaxHops)
                    lipOutAt = time + _pipeLipOutReach[pipe] / speed;
            }
            touchedPipe = pipe;

            ground = SampleInto(pos, ref slope, ref slopeModifier);
            if (!WillRoll(ground, ref speed, ref dir, slope, ref hitApexOfHill))
                return Stop(outcome, pos, ground);
        }
        return Stop(outcome, pos, ground);
    }

    bool WillRoll(string ground, ref float speed, ref Vector2 dir, Vector2 slope, ref bool hitApexOfHill)
    {
        if (ground.Contains("water") || ground.Contains("trap") || NoBounce)
            return false;
        if (speed > GolfBallPhysics.GroundStopSpeed)
            return true;
        if (slope == Vector2.zero || hitApexOfHill)
            return false;
        hitApexOfHill = true;
        speed = GolfBallPhysics.RollBackDownSlopeSpeed;
        dir = slope;
        return true;
    }

    // The physics stops a rolling ball where it meets a mini golf wall, and MiniGolfWalls then reflects it off the
    // wall's normal and slows it. That reflection is a collision-enter callback on the walls' one tilemap collider, so
    // it only happens when the ball comes into contact: a ball already touching a wall (resting against it, or
    // during the bounce cooldown) that is pushed into one is simply held there, and the game stops it as stuck.
    Vector2 MoveAgainstWalls(Vector2 from, Vector2 to, ref Vector2 dir, ref float speed, float time, ref float noBounceUntil, ref bool inWallContact)
    {
        Vector2 travel = to - from;
        float length = travel.magnitude;
        if (length <= 0f)
            return to;

        ContactFilter2D filter = WallFilter();
        int hits = Physics2D.CircleCast(from, _ball.MyColliderRadius, travel / length, filter, _castBuffer, length);
        bool found = false;
        RaycastHit2D wall = default;
        for (int h = 0; h < hits; h++)
        {
            RaycastHit2D hit = _castBuffer[h];
            if (!hit.transform.CompareTag("MiniGolfWall"))
                continue;
            // Already in contact and moving away from it.
            if (hit.distance <= 0f && Vector2.Dot(travel, hit.normal) >= 0f)
                continue;
            if (!found || hit.distance < wall.distance)
            {
                wall = hit;
                found = true;
            }
        }
        if (!found)
        {
            inWallContact = false;
            return to;
        }

        if (inWallContact || time < noBounceUntil)
        {
            inWallContact = true;
            return from;
        }
        inWallContact = true;
        dir = Vector2.Reflect(dir, wall.normal).normalized;
        speed *= GolfBallPhysics.RollingBounceSpeedShare;
        noBounceUntil = time + GolfBallPhysics.BounceCooldownSeconds;
        return wall.centroid + wall.normal * Physics2D.defaultContactOffset;
    }

    ContactFilter2D WallFilter()
    {
        ContactFilter2D filter = new ContactFilter2D();
        filter.SetLayerMask(_obstacleMask);
        filter.useTriggers = false;
        return filter;
    }

    // Whether the ball here is already in contact with a mini golf wall, within the physics' contact distance.
    bool TouchesWall(Vector2 pos)
    {
        int count = Physics2D.OverlapCircle(pos, _ball.MyColliderRadius + 2f * Physics2D.defaultContactOffset, WallFilter(), _overlapBuffer);
        for (int i = 0; i < count; i++)
        {
            if (_overlapBuffer[i].CompareTag("MiniGolfWall"))
                return true;
        }
        return false;
    }

    // EnvironmentObstacleTopDown.OnTriggerEnter2D then GolfBallTopDown.BounceOffTheObstacleRolling: reflected off the
    // line from the obstacle's closest point to the ball, slowed by the obstacle's bounce modifier. A statue the ball
    // reaches fast enough to break lets it through instead.
    void BounceOffObstacles(Vector2 pos, ref Vector2 dir, ref float speed, float time, ref float noBounceUntil)
    {
        _nowTouching.Clear();
        CollectTouchedObstacles(pos, _nowTouching);
        foreach (Collider2D collider in _nowTouching)
        {
            if (_touching.Contains(collider))
                continue;
            if (IgnoresObstacles || time < noBounceUntil || !_obstacleCache[collider].BouncesRollingBall)
                continue;
            if (PassesStatue(_obstacleCache[collider].Statue, speed))
                continue;
            Vector2 closest = collider.ClosestPoint(pos);
            dir = Vector2.Reflect(dir.normalized, (pos - closest).normalized);
            speed *= GolfBallPhysics.RollingBounceSpeedShare * _obstacleCache[collider].RollingBounceModifier;
            noBounceUntil = time + GolfBallPhysics.BounceCooldownSeconds;
        }
        HashSet<Collider2D> swap = _touching;
        _touching = _nowTouching;
        _nowTouching = swap;
    }

    void CollectTouchedObstacles(Vector2 pos, HashSet<Collider2D> into)
    {
        ContactFilter2D filter = new ContactFilter2D();
        filter.SetLayerMask(_obstacleMask);
        filter.useTriggers = true;
        int count = Physics2D.OverlapCircle(pos, _ball.MyColliderRadius, filter, _overlapBuffer);
        for (int i = 0; i < count; i++)
        {
            Collider2D collider = _overlapBuffer[i];
            if (!collider.isTrigger)
                continue;
            if (!_obstacleCache.TryGetValue(collider, out EnvironmentObstacleTopDown obstacle))
            {
                obstacle = collider.GetComponent<EnvironmentObstacleTopDown>();
                _obstacleCache[collider] = obstacle;
            }
            if (obstacle != null)
                into.Add(collider);
        }
    }

    // The index of the cup whose trigger the ball's collider overlaps, or -1.
    int HoleTouching(Vector2 pos)
    {
        for (int i = 0; i < _cupTriggerCentres.Count; i++)
        {
            float touch = _cupTouchDistances[i];
            if ((_cupTriggerCentres[i] - pos).sqrMagnitude < touch * touch)
                return i;
        }
        return -1;
    }

    // The index of the mini golf pipe entry the ball's collider overlaps, or -1.
    int PipeTouching(Vector2 pos)
    {
        for (int i = 0; i < _pipeCentres.Count; i++)
        {
            float touch = _pipeTouchDistances[i];
            if ((_pipeCentres[i] - pos).sqrMagnitude < touch * touch)
                return i;
        }
        return -1;
    }

    // PipeMiniGolfScript and GolfBallTopDown.BallExitMiniGolfPipe: the ball comes out at the far end of the pipe,
    // turned from the exit's direction by how far off centre it went in, rolling as far as its speed in plus the
    // pipe's push gives it.
    GolfShotOutcome ThroughPipe(GolfShotOutcome outcome, int index, Vector2 pos, Vector2 dir, float speed, int hops)
    {
        if (hops >= MaxHops)
            return Stop(outcome, pos, GroundAt(pos));
        PipeMiniGolfScript pipe = _pipes[index];
        float entryAngle = pipe.EntryAngle(dir, pipe.PipeCollider.ClosestPoint(pos));
        Vector2 exitDir = pipe.ExitDirectionFor(entryAngle).normalized;
        float rollDistance = GolfBallPhysics.PipeExitRollDistance(pipe.ExitSpeedFor(speed));
        if (IsRaining)
            rollDistance *= _rainHitModifier;
        float exitSpeed = GolfBallPhysics.PuttSpeed(rollDistance, _ball.greenRollSpeedModifier);
        Vector2 exit = pipe.ExitPoint;
        Vector2 slope = Vector2.zero;
        float slopeModifier = 0f;
        string ground = SampleInto(exit, ref slope, ref slopeModifier);
        return Roll(outcome, exit, exitDir, exitSpeed, ground, slope, slopeModifier, hops + 1);
    }

    // EnvironmentObstacleTopDown.StatueCollisionCheck: a statue the ball reaches at least as fast as it has health left
    // breaks, the player's favor changes, and the ball carries on. A broken one is just a short obstacle.
    bool PassesStatue(Statue statue, float ballSpeed)
    {
        if (statue == null)
            return false;
        if (_brokenThisShot.Contains(statue))
            return true;
        if (statue.IsBroken || statue.Health - ballSpeed > 0f)
            return false;
        _brokenThisShot.Add(statue);
        if (statue.StatueType == "good-weather")
            _favorChange += GolfPlayerTopDown.BrokenStatueFavorChange;
        else if (statue.StatueType == "bad-weather")
        {
            _favorChange -= GolfPlayerTopDown.BrokenStatueFavorChange;
            _brokeBadStatue = true;
        }
        return true;
    }

    // GolfBallTopDown.CheckIfInStatueRingRadius, where the ball stops. A statue broken on the way has lost its ring by
    // then: the break animation takes it away within half a second.
    void ScoreStatueRing(Vector2 pos)
    {
        int count = Physics2D.OverlapCircle(pos, _ball.pixelUnit, ContactFilter2D.noFilter, _overlapBuffer);
        for (int i = 0; i < count; i++)
        {
            Collider2D ring = _overlapBuffer[i];
            if (!ring.CompareTag("StatueRingRadius") || ring.transform.parent == null)
                continue;
            Statue statue = ring.transform.parent.GetComponent<Statue>();
            if (statue == null || _brokenThisShot.Contains(statue))
                continue;
            if (statue.StatueType == "good-weather")
                _favorChange += GolfPlayerTopDown.StatueRingFavorChange;
            else if (statue.StatueType == "bad-weather")
                _favorChange -= GolfPlayerTopDown.StatueRingFavorChange;
            return;
        }
    }

    // GolfBallTopDown.DelayBeforeBounceOutOfHole: the ball is hit again from where it got to, a short hop on its way.
    GolfShotOutcome LipOut(GolfShotOutcome outcome, Vector2 pos, Vector2 dir, float speed, int hops)
    {
        GolfShot hop = new GolfShot
        {
            Start = pos,
            Direction = dir,
            Distance = Mathf.Max(LipOutMinDistance, speed / LipOutSpeedDivisor),
            LaunchAngle = LipOutLaunchAngle,
            LastFrameShare = 0.5f,
        };
        GolfShotOutcome after = PredictFullShot(hop, hops + 1);
        after.Landing = outcome.Landing;
        return after;
    }

    GolfShotOutcome Stop(GolfShotOutcome outcome, Vector2 pos, string ground)
    {
        outcome.Ground = ground;
        if (ground.Contains("water"))
            return Finish(outcome, GolfShotEnd.Water, pos);
        if (!_player.IsInCourseBounds(pos))
            return Finish(outcome, GolfShotEnd.OutOfBounds, pos);
        ScoreStatueRing(pos);
        return Finish(outcome, GolfShotEnd.Stopped, pos);
    }

    GolfShotOutcome Finish(GolfShotOutcome outcome, GolfShotEnd end, Vector2 pos)
    {
        outcome.End = end;
        outcome.Position = pos;
        outcome.FavorChange = _favorChange;
        outcome.BrokeBadStatue = _brokeBadStatue;
        return outcome;
    }

    // The trajectory preview's obstacle check (DrawTrajectoryTopDown), run along the real, wind-blown flight. A statue
    // the ball reaches fast enough breaks and is flown through. curveRate is how fast the ball runs along the curve.
    bool FlightHitsObstacle(Vector3 p0, Vector3 p1, Vector3 p2, float distance, float curveRate, out Vector2 blockedAt)
    {
        blockedAt = Vector2.zero;
        if (IgnoresObstacles)
            return false;

        int segments = 10;
        if (distance > 20)
            segments += (int)((distance - 20) / 2);
        float radius = _ball.MyColliderRadius;
        ContactFilter2D filter = new ContactFilter2D();
        filter.SetLayerMask(_obstacleMask);
        filter.useTriggers = true;

        Vector3 prev = p0;
        for (int i = 1; i <= segments; i++)
        {
            Vector3 next = GolfBallPhysics.Bezier(p0, p1, p2, (float)i / segments);
            Vector2 travel = (Vector2)(next - prev);
            float length = travel.magnitude;
            if (length > 0f)
            {
                int hits = Physics2D.CircleCast(prev, radius, travel / length, filter, _castBuffer, length);
                for (int h = 0; h < hits; h++)
                {
                    RaycastHit2D hit = _castBuffer[h];
                    if (hit.transform.CompareTag("MiniGolfWall"))
                        continue;
                    EnvironmentObstacleTopDown obstacle = hit.transform.GetComponent<EnvironmentObstacleTopDown>();
                    if (obstacle == null || !obstacle.BlocksBallInFlight)
                        continue;
                    float share = Vector2.Distance(prev, hit.point) / length;
                    float z = prev.z + (next.z - prev.z) * share;
                    float height = GolfBallPhysics.DrawnHeight(z, _ball.pixelUnit);
                    if (!GolfBallPhysics.HitsObstacle(obstacle.HeightInUnityUnits, height, obstacle.StartHeight))
                        continue;
                    float t = (i - 1 + share) / segments;
                    if (PassesStatue(obstacle.Statue, GolfBallPhysics.FlightGroundSpeed(p0, p1, p2, t, curveRate)))
                        continue;
                    blockedAt = hit.point;
                    return true;
                }
            }
            prev = next;
        }
        return false;
    }

    // The ball keeps the last slope it read while it is off every ground tilemap.
    string SampleInto(Vector2 position, ref Vector2 slope, ref float slopeModifier)
    {
        GroundSample sample = Sample(position);
        if (sample.Found)
        {
            slope = sample.Slope;
            slopeModifier = sample.SlopeModifier * SlopeReadFactor;
        }
        return sample.Material;
    }

    GroundSample Sample(Vector2 position)
    {
        long key = ((long)Mathf.RoundToInt(position.x / GroundCacheCell) << 32) ^ (uint)Mathf.RoundToInt(position.y / GroundCacheCell);
        if (_groundCache.TryGetValue(key, out GroundSample cached))
            return cached;
        GroundSample sample = new GroundSample();
        sample.Material = _ball.GroundMaterialAt(position, _groundBuffer, out sample.Slope, out sample.SlopeModifier, out sample.Found);
        _groundCache[key] = sample;
        return sample;
    }
}
