using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

// What a bot has decided to do with its shot, in the terms of the player's own controls.
public class GolfShotPlan
{
    public int ClubIndex;
    public Vector2 Direction;
    public float Distance;
    // As the spin control takes it: x is side spin, y is topspin (up) or backspin (down), each from -1 to 1.
    public Vector2 SpinInput;
    // A power-up to use before aiming, or null.
    public string PowerUp;
    // The putter's short-putt mode: a quarter of the reach on the same meter, so four times finer.
    public bool ShortPutt;
    public float ExpectedStrokes;
    // How much the bot's nerves widen its meter errors on this shot (1 for none).
    public float Pressure = 1f;
    // A different line the bot also weighed, which it may look along before settling on Direction.
    public bool HasAlternative;
    public Vector2 AlternativeDirection;
}

// Chooses a bot's shot. Every usable club is tried against a spread of targets - the cup, the course's aim points,
// and a fan of spots towards the cup - with no spin, topspin and backspin, and side spin where a straight shot is
// blocked. For each, the aim is walked until the predicted carry, wind and rain included, comes down on the target;
// that is what aiming off into the wind and clubbing up in the rain look like from outside. The best of them are
// then replayed with the bot's own meter errors, and the shot that leaves the fewest strokes on average is played.
// A power-up the bot holds is tried as a second round of planning and used only if it clearly helps.
// Everything is seen through the bot's GolfBotReading (its misjudged wind, slope and rain) and replayed with its
// GolfBotSkill's meter errors, widened by pressure on short putts and shots over water.
// On mini golf, putts are also tried in every direction and into every pipe, so banks off the walls and trips through
// the pipes are found, and the best few are fine-tuned; where a putt stops is judged by the distance round the walls
// (and through the pipes) to the cup, not straight through them.
// Statues count for what they do to the player's weather favor: breaking a good-weather one or stopping in its ring
// is worth something, a bad-weather one costs, and breaking that also sends a tornado after the player.
// Runs a few milliseconds per frame, inside the bot's thinking pause, so the host never hitches.
public class GolfShotPlanner
{
    const float FrameBudgetMs = 3f;

    // The worst accuracy error a press can have, in meter units. A shank is one this bad.
    public const float MaxAccuracyError = 1.0f;
    // A putt from this close that could drop, or a shot carried over water, is played under pressure.
    const float PressurePuttRange = 4f;
    const float WaterCheckStep = 1f;
    const int MaxWaterChecks = 300;
    // A line counts as a different one to look along when it is at least this far round from the chosen one.
    const float AlternativeMinDegrees = 8f;

    static readonly float[] FanAngles = { -24f, -12f, 0f, 12f, 24f };
    static readonly float[] FanShares = { 0.55f, 0.7f, 0.85f, 1f };
    static readonly float[] PuttAngles = { -10f, -6f, -3f, -1.5f, 0f, 1.5f, 3f, 6f, 10f };
    static readonly float[] PuttExtra = { 0f, 0.5f, 1f, 2f };
    static readonly float[] PipeExtra = { 0f, 0.25f, 0.5f, 1f, 1.5f, 2f, 3f };
    static readonly float[] PuttShares = { 0.9f, 1.2f, 1.5f };
    // Mini golf: putts all the way round, at these shares of the putter's reach, then the best few nudged.
    const float RingStepDegrees = 10f;
    static readonly float[] RingShares = { 0.25f, 0.45f, 0.65f, 0.85f, 1f };
    const int RefinedPutts = 6;
    static readonly float[] RefineAngles = { -3f, -1.5f, -0.75f, 0f, 0.75f, 1.5f, 3f };
    static readonly float[] RefineShares = { 0.92f, 1f, 1.08f };
    // The putter's short-putt mode divides its reach by this.
    const float ShortPuttDivisor = 4f;
    const int AimIterations = 4;
    const int Finalists = 6;
    const int SamplesPerFinalist = 10;
    // A power-up has to save at least this much, on average, to be worth spending.
    const float PowerUpWorthStrokes = 0.2f;
    // Power-ups that help whatever the shot, so they are used as soon as the bot has one.
    static readonly HashSet<string> UseRightAway = new HashSet<string> { "landmine", "tnt" };

    // Rough strokes still to play from where a ball stops. A green costs one putt, up to two from the edge of the
    // putter's range. Anywhere else costs a shot onto the green and putts: a little more the further out, up to an
    // iron's reach, then another stroke for every long shot needed to get within it, plus the lie.
    const float LongPuttDistance = 12f;
    const float ApproachRange = 100f;
    const float LongShotDistance = 180f;
    const float SandCost = 0.35f;
    const float RoughCost = 0.15f;
    const float DeepRoughCost = 0.3f;
    // A point of weather favor, which moves the player's distance, wind, rain and lightning for the rest of the game.
    // A terrain favor penalty is one point.
    const float FavorPointStrokes = 0.1f;
    const float FavorPenaltyCost = FavorPointStrokes;
    // A tornado chasing the player's ball, which may blow it anywhere.
    const float TornadoCost = 0.5f;
    const float HitObstacleCost = 0.6f;

    readonly GolfPlayerTopDown _player;
    readonly GolfBotSkill _skill;
    readonly GolfBotReading _reading;
    readonly Stopwatch _clock = new Stopwatch();
    bool _isMiniGolf;
    // Mini golf only: the distance to the cup round the walls.
    GolfCourseDistanceField _field;
    Candidate _picked;
    float _pickedCost;
    float _pickedPressure;

    struct Candidate
    {
        public int ClubIndex;
        public GolfShot Shot;
        public Vector2 SpinInput;
        public bool ShortPutt;
        public float Cost;
    }

    public GolfShotPlan Result { get; private set; }

    public GolfShotPlanner(GolfPlayerTopDown player, GolfBotSkill skill, GolfBotReading reading)
    {
        _player = player;
        _skill = skill;
        _reading = reading;
    }

    // Step it once per frame until it returns false; Result is then set.
    public IEnumerator Plan()
    {
        _clock.Restart();
        GolfShotPredictor predictor = new GolfShotPredictor(_player);
        _reading.ApplyTo(predictor);
        _isMiniGolf = GameplayManagerTopDownGolf.instance.CurrentHoleInCourse.IsMiniGolf;
        _field = null;
        if (_isMiniGolf)
        {
            Vector2 cup = ClosestHole(predictor, _player.MyBall.transform.position);
            IEnumerator prepare = GolfCourseDistanceField.Prepare(cup, _player.MyBall.MyColliderRadius, OutOfTime);
            while (prepare.MoveNext())
            {
                yield return null;
                _clock.Restart();
            }
            _field = GolfCourseDistanceField.Find(cup);
        }
        List<Candidate> plain = new List<Candidate>();
        IEnumerator search = Search(predictor, plain, 1f, false);
        while (search.MoveNext())
            yield return null;
        IEnumerator pick = PickBest(predictor, plain, false);
        while (pick.MoveNext())
            yield return null;
        Candidate best = _picked;
        float bestCost = _pickedCost;
        float bestPressure = _pickedPressure;
        string powerUp = null;

        string held = _player.HasPowerUp && !_player.UsedPowerupThisTurn ? _player.PlayerPowerUpType : null;
        if (held != null && UseRightAway.Contains(held) && !best.Shot.IsPutt)
            powerUp = held;
        else if (held != null && ConfigureForPowerUp(predictor, held, out float distanceScale, out bool perfectAccuracy))
        {
            List<Candidate> boosted = new List<Candidate>();
            search = Search(predictor, boosted, distanceScale, perfectAccuracy);
            while (search.MoveNext())
                yield return null;
            pick = PickBest(predictor, boosted, perfectAccuracy);
            while (pick.MoveNext())
                yield return null;
            if (boosted.Count > 0 && _pickedCost < bestCost - PowerUpWorthStrokes)
            {
                best = _picked;
                bestCost = _pickedCost;
                bestPressure = _pickedPressure;
                powerUp = held;
            }
        }

        if (plain.Count == 0)
        {
            Result = null;
            yield break;
        }
        Result = new GolfShotPlan
        {
            ClubIndex = best.ClubIndex,
            Direction = best.Shot.Direction,
            Distance = best.Shot.Distance,
            SpinInput = best.SpinInput,
            ShortPutt = best.ShortPutt,
            PowerUp = powerUp,
            ExpectedStrokes = bestCost,
            Pressure = bestPressure,
        };
        // The cheapest of the lines it weighed that runs clearly apart from the one it chose. PickBest left the list
        // sorted by cost.
        foreach (Candidate other in plain)
        {
            if (Vector2.Angle(other.Shot.Direction, best.Shot.Direction) < AlternativeMinDegrees)
                continue;
            Result.HasAlternative = true;
            Result.AlternativeDirection = other.Shot.Direction;
            break;
        }
    }

    // Sets the predictor up as if the power-up were in use. False for one that planning can't weigh.
    static bool ConfigureForPowerUp(GolfShotPredictor predictor, string powerUp, out float distanceScale, out bool perfectAccuracy)
    {
        distanceScale = 1f;
        perfectAccuracy = false;
        switch (powerUp)
        {
            case "power":
                distanceScale = 1.5f;
                return true;
            case "accuracy":
                perfectAccuracy = true;
                return true;
            case "higher":
                predictor.HigherArc = true;
                return true;
            case "drill":
                predictor.IgnoresObstacles = true;
                return true;
            case "no-bounce":
                predictor.NoBounce = true;
                return true;
            case "rain":
                if (!predictor.IsRaining)
                    return false;
                predictor.IsRaining = false;
                return true;
            case "wind":
                if (predictor.WindPower == 0f)
                    return false;
                predictor.WindPower = 0f;
                return true;
            default:
                return false;
        }
    }

    IEnumerator Search(GolfShotPredictor predictor, List<Candidate> found, float distanceScale, bool perfectAccuracy)
    {
        Vector2 start = _player.MyBall.transform.position;
        Vector2 hole = ClosestHole(predictor, start);
        IReadOnlyList<ClubTopDown> clubs = _player.Clubs;
        bool isMiniGolf = GameplayManagerTopDownGolf.instance.CurrentHoleInCourse.IsMiniGolf;
        string lie = _player.MyBall.bounceContactGroundMaterial;

        for (int c = 0; c < clubs.Count; c++)
        {
            ClubTopDown club = clubs[c];
            if (!_player.CanClubBeUsedOnCurrentGround(club))
                continue;
            bool isPutter = club.ClubType == "putter";
            // A person only putts from the green (or anywhere on a mini golf hole); a putter from the fairway is legal
            // but never the better shot, and leaving it out halves the work.
            if (isPutter && lie != "green" && !isMiniGolf)
                continue;
            float scale = isPutter && !isMiniGolf ? 1f : distanceScale;
            float maxDistance = _player.GetDistanceFromClub(club) * scale;
            float minDistance = _player.GetMinDistance(maxDistance);
            float penalty = _player.IsThereATerrainFavorPenalty(lie, club.ClubType) ? FavorPenaltyCost : 0f;

            if (isPutter)
            {
                PuttRange range = new PuttRange
                {
                    ClubIndex = c,
                    Start = start,
                    Reach = maxDistance,
                    Min = _player.GetMinDistance(maxDistance / ShortPuttDivisor),
                    Max = Mathf.Min(maxDistance, GolfBallPhysics.MaxPuttDistance),
                    Penalty = penalty,
                };
                List<Candidate> putts = new List<Candidate>();
                foreach (Vector2 target in PuttTargets(start, hole))
                {
                    Vector2 toTarget = target - start;
                    ConsiderPutt(predictor, putts, range, toTarget, toTarget.magnitude);
                    if (OutOfTime())
                    {
                        yield return null;
                        _clock.Restart();
                    }
                }
                if (_isMiniGolf)
                {
                    // Straight at each pipe, just hard enough to reach it slowly enough to drop in.
                    foreach (Vector2 entry in predictor.PipeEntries)
                    {
                        Vector2 toEntry = entry - start;
                        foreach (float extra in PipeExtra)
                            ConsiderPutt(predictor, putts, range, toEntry, toEntry.magnitude + extra);
                        if (OutOfTime())
                        {
                            yield return null;
                            _clock.Restart();
                        }
                    }

                    for (float angle = 0f; angle < 360f; angle += RingStepDegrees)
                    {
                        Vector2 dir = Quaternion.AngleAxis(angle, Vector3.forward) * Vector2.right;
                        foreach (float share in RingShares)
                        {
                            ConsiderPutt(predictor, putts, range, dir, range.Max * share);
                            if (OutOfTime())
                            {
                                yield return null;
                                _clock.Restart();
                            }
                        }
                    }

                    // A bank that nearly drops wants a degree or two, not ten.
                    putts.Sort((a, b) => a.Cost.CompareTo(b.Cost));
                    int seedCount = Mathf.Min(RefinedPutts, putts.Count);
                    GolfShot[] seeds = new GolfShot[seedCount];
                    for (int i = 0; i < seedCount; i++)
                        seeds[i] = putts[i].Shot;
                    foreach (GolfShot seed in seeds)
                    {
                        foreach (float angle in RefineAngles)
                        {
                            foreach (float share in RefineShares)
                            {
                                if (angle == 0f && share == 1f)
                                    continue;
                                Vector2 dir = Quaternion.AngleAxis(angle, Vector3.forward) * seed.Direction;
                                ConsiderPutt(predictor, putts, range, dir, seed.Distance * share);
                                if (OutOfTime())
                                {
                                    yield return null;
                                    _clock.Restart();
                                }
                            }
                        }
                    }
                }
                found.AddRange(putts);
                continue;
            }

            foreach (Vector2 target in FullShotTargets(start, hole, maxDistance))
            {
                bool straightBlocked = false;
                for (int s = 0; s < 3; s++)
                {
                    Vector2 spinInput = s == 0 ? Vector2.zero : (s == 1 ? Vector2.up : Vector2.down);
                    if (TryAim(predictor, club, start, target, spinInput, minDistance, maxDistance, out GolfShot shot))
                    {
                        GolfShotEnd end = Consider(predictor, found, c, shot, spinInput, penalty, start);
                        if (s == 0 && end == GolfShotEnd.HitObstacle)
                            straightBlocked = true;
                    }
                }
                // Curving round what is in the way: only worth trying when the straight shot hits it.
                if (straightBlocked)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector2 spinInput = new Vector2(side, 0f);
                        if (TryAim(predictor, club, start, target, spinInput, minDistance, maxDistance, out GolfShot shot))
                            Consider(predictor, found, c, shot, spinInput, penalty, start);
                    }
                }
                if (OutOfTime())
                {
                    yield return null;
                    _clock.Restart();
                }
            }
        }
    }

    bool OutOfTime()
    {
        return _clock.Elapsed.TotalMilliseconds > FrameBudgetMs;
    }

    static Vector2 ClosestHole(GolfShotPredictor predictor, Vector2 from)
    {
        Vector2 best = from;
        float bestDistance = float.MaxValue;
        foreach (Vector2 hole in predictor.Holes)
        {
            float d = Vector2.Distance(hole, from);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = hole;
            }
        }
        return best;
    }

    IEnumerable<Vector2> FullShotTargets(Vector2 start, Vector2 hole, float maxDistance)
    {
        Vector2 toHole = hole - start;
        float holeDistance = toHole.magnitude;
        Vector2 holeDir = holeDistance > 0f ? toHole / holeDistance : Vector2.up;

        if (holeDistance <= maxDistance)
            yield return hole;

        GameplayManagerTopDownGolf manager = GameplayManagerTopDownGolf.instance;
        if (!_player.HasPlayerTeedOff)
            yield return manager.TeeOffAimPoint;
        foreach (Vector3 aimPoint in manager.CourseAimPoints)
        {
            // Only aim points that move the ball on towards the cup.
            if (Vector2.Distance(aimPoint, hole) < holeDistance)
                yield return aimPoint;
        }

        foreach (float angle in FanAngles)
        {
            Vector2 dir = Quaternion.AngleAxis(angle, Vector3.forward) * holeDir;
            foreach (float share in FanShares)
            {
                float distance = maxDistance * share;
                if (distance > holeDistance * 1.15f)
                    continue;
                yield return start + dir * distance;
            }
        }
    }

    static IEnumerable<Vector2> PuttTargets(Vector2 start, Vector2 hole)
    {
        Vector2 toHole = hole - start;
        float holeDistance = toHole.magnitude;
        Vector2 holeDir = holeDistance > 0f ? toHole / holeDistance : Vector2.up;
        foreach (float angle in PuttAngles)
        {
            Vector2 dir = Quaternion.AngleAxis(angle, Vector3.forward) * holeDir;
            foreach (float extra in PuttExtra)
                yield return start + dir * (holeDistance + extra);
            foreach (float share in PuttShares)
                yield return start + dir * (holeDistance * share);
        }
    }

    // Walks the aim until the predicted carry lands on the target. False if the aim would leave the course box.
    bool TryAim(GolfShotPredictor predictor, ClubTopDown club, Vector2 start, Vector2 target, Vector2 spinInput, float minDistance, float maxDistance, out GolfShot shot)
    {
        float topSpin = GolfPlayerTopDown.TopSpinForInput(club, spinInput.y);
        shot = new GolfShot
        {
            Start = start,
            LaunchAngle = GolfPlayerTopDown.LaunchAngleForTopSpin(club.DefaultLaunchAngle, topSpin),
            TopSpin = topSpin,
            SideSpin = club.MaxSideSpin * spinInput.x,
            LastFrameShare = 0.5f,
        };
        Vector2 aim = target;
        for (int i = 0; i < AimIterations; i++)
        {
            Vector2 toAim = aim - start;
            shot.Distance = Mathf.Clamp(toAim.magnitude, minDistance, maxDistance);
            shot.Direction = toAim.sqrMagnitude > 0f ? toAim.normalized : Vector2.up;
            Vector2 landing = predictor.CarryLanding(shot);
            Vector2 miss = target - landing;
            if (miss.sqrMagnitude < 0.0025f)
                break;
            aim = start + shot.Direction * shot.Distance + miss;
        }
        return _player.IsInCourseBounds(start + shot.Direction * shot.Distance);
    }

    struct PuttRange
    {
        public int ClubIndex;
        public Vector2 Start;
        // The putter's full reach on the meter; a putt within a quarter of it is played in short-putt mode.
        public float Reach;
        public float Min;
        public float Max;
        public float Penalty;
    }

    void ConsiderPutt(GolfShotPredictor predictor, List<Candidate> putts, PuttRange range, Vector2 direction, float distance)
    {
        if (direction.sqrMagnitude <= 0f)
            return;
        direction = direction.normalized;
        distance = Mathf.Clamp(distance, range.Min, range.Max);
        if (!_player.IsInCourseBounds(range.Start + direction * distance))
            return;
        GolfShot shot = new GolfShot { Start = range.Start, Direction = direction, Distance = distance, IsPutt = true };
        GolfShotOutcome outcome = predictor.Predict(shot);
        putts.Add(new Candidate
        {
            ClubIndex = range.ClubIndex,
            Shot = shot,
            SpinInput = Vector2.zero,
            ShortPutt = distance <= range.Reach / ShortPuttDivisor,
            Cost = StrokesLeft(predictor, outcome, range.Start) + range.Penalty,
        });
    }

    GolfShotEnd Consider(GolfShotPredictor predictor, List<Candidate> found, int clubIndex, GolfShot shot, Vector2 spinInput, float penalty, Vector2 start)
    {
        GolfShotOutcome outcome = predictor.Predict(shot);
        found.Add(new Candidate
        {
            ClubIndex = clubIndex,
            Shot = shot,
            SpinInput = spinInput,
            Cost = StrokesLeft(predictor, outcome, start) + penalty,
        });
        return outcome.End;
    }

    // Replays the cheapest few with the bot's own meter errors and keeps the one that does best on average, in
    // _picked and _pickedCost.
    IEnumerator PickBest(GolfShotPredictor predictor, List<Candidate> found, bool perfectAccuracy)
    {
        _picked = default;
        _pickedCost = float.MaxValue;
        _pickedPressure = 1f;
        if (found.Count == 0)
            yield break;
        found.Sort((a, b) => a.Cost.CompareTo(b.Cost));
        _picked = found[0];
        int finalists = Mathf.Min(Finalists, found.Count);
        Vector2 start = found[0].Shot.Start;
        IReadOnlyList<ClubTopDown> clubs = _player.Clubs;

        for (int f = 0; f < finalists; f++)
        {
            Candidate candidate = found[f];
            ClubTopDown club = clubs[candidate.ClubIndex];
            float penalty = _player.IsThereATerrainFavorPenalty(_player.MyBall.bounceContactGroundMaterial, club.ClubType) ? FavorPenaltyCost : 0f;
            float meterReach = _player.GetDistanceFromClub(club) / (candidate.ShortPutt ? ShortPuttDivisor : 1f);
            float maxDistance = Mathf.Max(candidate.Shot.Distance, meterReach);
            float pressure = PressureOn(predictor, candidate.Shot);
            float total = 0f;
            for (int s = 0; s < SamplesPerFinalist; s++)
            {
                GolfShot shot = WithMeterError(candidate.Shot, club, maxDistance, perfectAccuracy, pressure);
                total += StrokesLeft(predictor, predictor.Predict(shot), start) + penalty;
                if (OutOfTime())
                {
                    yield return null;
                    _clock.Restart();
                }
            }
            float average = total / SamplesPerFinalist;
            if (average < _pickedCost)
            {
                _pickedCost = average;
                _picked = candidate;
                _pickedPressure = pressure;
            }
        }
    }

    // How much wider the bot's meter errors are on this shot: a putt close enough to drop, or a carry over water.
    float PressureOn(GolfShotPredictor predictor, GolfShot shot)
    {
        if (shot.IsPutt)
            return predictor.DistanceToClosestHole(shot.Start) <= PressurePuttRange ? _skill.Pressure : 1f;

        Vector2 landing = predictor.CarryLanding(shot);
        float carry = Vector2.Distance(shot.Start, landing);
        int checks = Mathf.Min(MaxWaterChecks, Mathf.FloorToInt(carry / WaterCheckStep));
        for (int i = 1; i <= checks; i++)
        {
            Vector2 below = Vector2.Lerp(shot.Start, landing, i * WaterCheckStep / carry);
            if (predictor.GroundAt(below).Contains("water"))
                return _skill.Pressure;
        }
        return 1f;
    }

    // The bot's own presses, as GolfBotController makes them: both errors drawn from the skill's spread, widened by
    // pressure, and now and then a shank.
    public static void DrawMeterErrors(GolfBotSkill skill, float pressure, out float powerError, out float accuracyError)
    {
        powerError = GolfBotController.NextGaussian() * skill.PowerErrorSigma * pressure;
        if (Random.value < skill.ShankChance)
            accuracyError = (Random.value < 0.5f ? -1f : 1f) * MaxAccuracyError;
        else
            accuracyError = Mathf.Clamp(GolfBotController.NextGaussian() * skill.AccuracyErrorSigma * pressure, -MaxAccuracyError, MaxAccuracyError);
    }

    GolfShot WithMeterError(GolfShot shot, ClubTopDown club, float maxDistance, bool perfectAccuracy, float pressure)
    {
        float window = _player.PerfectPressWindow;
        DrawMeterErrors(_skill, pressure, out float powerError, out float accuracyError);
        if (Mathf.Abs(powerError) > window)
            shot.Distance = Mathf.Max(0f, shot.Distance - powerError * maxDistance / _player.HitMeterLength);

        if (!perfectAccuracy && Mathf.Abs(accuracyError) > window)
        {
            float turn = _player.AccuracyTurnDegrees(club, Mathf.Clamp(accuracyError, -_player.AccuracyRange, _player.AccuracyRange));
            shot.Direction = Quaternion.AngleAxis(turn, Vector3.forward) * shot.Direction;
        }
        shot.LastFrameShare = Random.value;
        return shot;
    }

    float StrokesLeft(GolfShotPredictor predictor, GolfShotOutcome outcome, Vector2 start)
    {
        return StrokesAfter(predictor, outcome, start) + FavorCost(outcome);
    }

    // The statues' part: favor won or lost, within the game's limits, and a tornado.
    float FavorCost(GolfShotOutcome outcome)
    {
        float cost = outcome.BrokeBadStatue ? TornadoCost : 0f;
        if (outcome.FavorChange == 0)
            return cost;
        int favor = _player.FavorWeather;
        int after = Mathf.Clamp(favor + outcome.FavorChange, -GolfPlayerTopDown.MaxWeatherFavor, GolfPlayerTopDown.MaxWeatherFavor);
        return cost - (after - favor) * FavorPointStrokes;
    }

    float StrokesAfter(GolfShotPredictor predictor, GolfShotOutcome outcome, Vector2 start)
    {
        switch (outcome.End)
        {
            case GolfShotEnd.Holed:
                return 0f;
            case GolfShotEnd.Water:
                // A stroke's penalty, dropped near where it went in.
                return 1f + StrokesFrom(predictor, outcome.Position, "rough");
            case GolfShotEnd.OutOfBounds:
                return 1f + StrokesFrom(predictor, start, "rough");
            case GolfShotEnd.HitObstacle:
                return HitObstacleCost + StrokesFrom(predictor, start, "rough");
            default:
                return StrokesFrom(predictor, outcome.Position, outcome.Ground ?? "fairway");
        }
    }

    float StrokesFrom(GolfShotPredictor predictor, Vector2 position, string ground)
    {
        float distance = predictor.DistanceToClosestHole(position);
        if (_field != null)
        {
            // Mini golf is all putting: one putt, a second from further out, and another for every putter's reach
            // still to go round the walls.
            float rolling = _field.DistanceFrom(position);
            if (float.IsInfinity(rolling))
                rolling = distance * 2f + predictor.PuttReach;
            return 1f + Mathf.Min(1f, rolling / LongPuttDistance) + Mathf.Max(0f, rolling - LongPuttDistance) / predictor.PuttReach;
        }
        if (ground == "green")
            return 1f + Mathf.Min(1f, distance / LongPuttDistance);

        float cost = 2f + 0.4f * Mathf.Min(1f, distance / ApproachRange) + Mathf.Max(0f, distance - ApproachRange) / LongShotDistance;
        if (ground.Contains("trap"))
            cost += SandCost;
        else if (ground.Contains("deep rough"))
            cost += DeepRoughCost;
        else if (ground.Contains("rough"))
            cost += RoughCost;
        return cost;
    }
}
