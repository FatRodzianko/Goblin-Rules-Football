using System.Collections;
using UnityEngine;

// Plays a bot's golfer on the host, which owns it. It never touches the ball, the meter or the server directly: it
// watches the same state a person watches and calls the same intents a person's keys call, after a human-looking
// pause, so every other machine sees an ordinary turn. How it paces, reads and presses comes from the GolfBotSkill
// for its difficulty. Added at runtime by GolfPlayerTopDown.OnStartClient, on the host only.
// It runs before GolfPlayerTopDown so that it sees the meter before this frame's move, which it times its presses by.
[DefaultExecutionOrder(-10)]
public class GolfBotController : MonoBehaviour
{
    // Pauses before each step, in seconds (random within the range). Thinking and confirming come from the skill.
    const float StartTurnDelayMin = 0.8f;
    const float StartTurnDelayMax = 1.6f;
    const float AfterPowerUpDelay = 0.6f;
    const float PowerUpTimeout = 3f;
    const float ClubStepDelayMin = 0.25f;
    const float ClubStepDelayMax = 0.5f;
    const float SpinDelayMin = 0.3f;
    const float SpinDelayMax = 0.7f;
    // Looking along another line: how long the bot holds it there before swinging round to the one it chose.
    const float LookHoldMin = 0.4f;
    const float LookHoldMax = 0.9f;
    // A look that can't get round (the aim stops at the course's edge) gives up after this long.
    const float LookTimeout = 3f;
    // A re-aim nudges the line off by this much, then brings it back.
    const float ReAimNudgeMinDegrees = 2f;
    const float ReAimNudgeMaxDegrees = 6f;
    const float CancelAimDelayMin = 0.5f;
    const float CancelAimDelayMax = 1.0f;
    // The aim is close enough once the distance is this near. An axis that stops moving for AimStallSeconds (the
    // course box, or the club's range) is as close as it can get.
    const float AimDistanceTolerance = 0.03f;
    const float AimAngleTolerance = 0.05f;
    // The aim line's sweep slows as it closes in, never slower than the minimum. Its top speed is the skill's.
    const float AimSweepEasing = 3f;
    const float AimSweepMinDegreesPerSecond = 2f;
    // How long the bot holds the distance stick before settling for pressing the meter short.
    const float DistanceStickSeconds = 2.5f;
    const float AimStallSeconds = 0.5f;
    const float AimTimeout = 8f;
    // The ball moved further than this since the bot started preparing (a mulligan put it back): start again.
    const float ReplanIfBallMoved = 0.05f;
    const float StartMeterDelayMin = 0.5f;
    const float StartMeterDelayMax = 1.2f;
    const float MulliganDelayMin = 1.5f;
    const float MulliganDelayMax = 3.0f;
    const float LightningAckDelayMin = 2.0f;
    const float LightningAckDelayMax = 3.0f;

    // Timing error on the hit meter is drawn by GolfShotPlanner.DrawMeterErrors, so the planner expects the misses the
    // bot makes. Positive power error presses early (less distance); positive accuracy error presses late.

    enum BotStep { None, StartTurn, SkipForLightning, ConfirmAim, CancelAim, StartMeter, AcknowledgeStrike, UseMulligan, SkipMulligan }
    // Getting a shot ready, in the order a person does it: look, use a power-up, pick the club, pick a long or short
    // putt, set spin, perhaps look along another line, aim.
    enum Prep { Idle, Thinking, UsingPowerUp, ChangingClubs, SettingPuttLength, SettingSpin, Browsing, Aiming, Ready }
    // Short-putt presses before giving up on getting the mode it wants (each press flips it).
    const int MaxPuttLengthPresses = 3;

    GolfPlayerTopDown _player;
    GolfBotSkill _skill;
    readonly GolfBotReading _reading = new GolfBotReading();
    BotStep _pendingStep = BotStep.None;
    float _stepAt;
    float _powerError;
    float _accuracyError;
    // A lightning prompt's choice is made once, when the prompt opens, so it doesn't change frame to frame.
    bool _hasLightningChoice;
    bool _skipForLightning;
    // The server clears the mulligan offer a few seconds after it is answered; answering again meanwhile would
    // take a second stroke off.
    bool _answeredMulligan;

    Prep _prep = Prep.Idle;
    float _nextPrepAt;
    float _thinkUntil;
    GolfShotPlanner _planner;
    IEnumerator _planning;
    GolfShotPlan _plan;
    Vector2 _preparedFrom;
    float _prepDeadline;
    int _clubSteps;
    bool _turnDone;
    bool _distanceDone;
    float _distanceStickUntil;
    float _aimRemaining;
    float _aimStalledSince;
    // Where on the meter the power press goes: the planned distance's spot, which is the notch unless the aim line
    // was left longer than the shot.
    float _powerPressX;
    // Looking along a line other than the planned one, before aiming for real.
    Vector2 _lookDirection;
    bool _lookReached;
    float _lookHoldUntil;
    // Whether this shot's one chance to cancel and re-aim has been decided, and taken.
    bool _reAimDecided;
    bool _wantsReAim;
    // The bot's own shot in play, so it can learn from how it went once it stops.
    bool _shotMoving;
    bool _lastShotWasPutt;

    GolfBotSkill Skill
    {
        get
        {
            if (_skill == null)
                _skill = GolfBotSkill.For(_player.BotDifficulty);
            return _skill;
        }
    }

    void Awake()
    {
        _player = GetComponent<GolfPlayerTopDown>();
    }

    void Update()
    {
        if (_player == null || !_player.IsOwner || !_player.IsBot || GameplayManagerTopDownGolf.instance == null || _player.MyBall == null)
            return;

        WatchOwnShot();
        if (_player.IsHitMeterMoving)
        {
            WatchHitMeter();
            return;
        }

        BotStep wanted = DecideStep();
        if (wanted != _pendingStep)
        {
            _pendingStep = wanted;
            _stepAt = Time.time + DelayFor(wanted);
            return;
        }
        if (wanted == BotStep.None || Time.time < _stepAt)
            return;

        TakeStep(wanted);
        _pendingStep = BotStep.None;
    }

    BotStep DecideStep()
    {
        if (_player.PlayerStruckByLightning)
            return BotStep.AcknowledgeStrike;

        // PlayerMulligan stays set through the replayed shot after a mulligan is used, so it only means an open
        // offer until the offer has been answered.
        if (_player.PlayerMulligan && !_answeredMulligan && !_player.UsedPowerupThisTurn)
        {
            if (!_player.HasPowerUp || _player.PlayerPowerUpType != "mulligan")
                return BotStep.None;
            return WantsMulligan() ? BotStep.UseMulligan : BotStep.SkipMulligan;
        }
        if (!_player.PlayerMulligan)
            _answeredMulligan = false;

        GolfBallTopDown ball = _player.MyBall;
        if (ball.isHit || ball.isBouncing || ball.isRolling)
            return BotStep.None;

        if (GameplayManagerTopDownGolf.instance.CurrentPlayer == _player && !_player.IsPlayersTurn && _player.IsTurnPromptOpen)
        {
            if (!_player.PromptedForLightning)
                return BotStep.StartTurn;
            if (!_hasLightningChoice)
            {
                _hasLightningChoice = true;
                _skipForLightning = Random.value < Skill.LightningSkipChance;
            }
            return _skipForLightning ? BotStep.SkipForLightning : BotStep.StartTurn;
        }
        _hasLightningChoice = false;

        if (!_player.IsPlayersTurn || _player.HitSequenceStarted)
        {
            if (!_player.IsPlayersTurn)
                ResetPrep();
            return BotStep.None;
        }
        if (!_player.DirectionAndDistanceChosen)
            return PrepareShot() ? BotStep.ConfirmAim : BotStep.None;
        if (_player.IsSwinging)
            return BotStep.None;
        // Once a shot, a bot may have second thoughts after confirming, like a person backing off the ball.
        if (!_reAimDecided)
        {
            _reAimDecided = true;
            _wantsReAim = _plan != null && Random.value < Skill.ReAimChance;
        }
        return _wantsReAim ? BotStep.CancelAim : BotStep.StartMeter;
    }

    float DelayFor(BotStep step)
    {
        switch (step)
        {
            case BotStep.StartTurn:
            case BotStep.SkipForLightning:
                return Random.Range(StartTurnDelayMin, StartTurnDelayMax);
            case BotStep.ConfirmAim:
                return Skill.ConfirmSeconds;
            case BotStep.CancelAim:
                return Random.Range(CancelAimDelayMin, CancelAimDelayMax);
            case BotStep.StartMeter:
                return Random.Range(StartMeterDelayMin, StartMeterDelayMax);
            case BotStep.UseMulligan:
            case BotStep.SkipMulligan:
                return Random.Range(MulliganDelayMin, MulliganDelayMax);
            case BotStep.AcknowledgeStrike:
                return Random.Range(LightningAckDelayMin, LightningAckDelayMax);
            default:
                return 0f;
        }
    }

    void TakeStep(BotStep step)
    {
        switch (step)
        {
            case BotStep.StartTurn:
                _player.RequestStartTurn();
                break;
            case BotStep.SkipForLightning:
                _player.SkipTurnForLightning();
                break;
            case BotStep.ConfirmAim:
                _player.SetAimInput(Vector2.zero);
                _player.ConfirmAim();
                break;
            case BotStep.CancelAim:
                _wantsReAim = false;
                _player.CancelAim();
                float nudge = Random.Range(ReAimNudgeMinDegrees, ReAimNudgeMaxDegrees) * (Random.value < 0.5f ? -1f : 1f);
                BeginLook(Quaternion.AngleAxis(nudge, Vector3.forward) * _plan.Direction);
                break;
            case BotStep.StartMeter:
                GolfShotPlanner.DrawMeterErrors(Skill, _plan != null ? _plan.Pressure : 1f, out _powerError, out _accuracyError);
                _powerPressX = _plan != null ? _player.MeterXForDistance(_plan.Distance) : _player.TargetDistanceXPosForPlayer;
                _lastShotWasPutt = _player.Clubs[_player.CurrentClubIndex].ClubType == "putter";
                _player.StartHitMeter();
                break;
            case BotStep.AcknowledgeStrike:
                _player.AcknowledgeLightningStrike();
                break;
            case BotStep.UseMulligan:
                _answeredMulligan = true;
                _player.RequestUsePowerUp();
                break;
            case BotStep.SkipMulligan:
                _answeredMulligan = true;
                _player.RequestSkipMulligan();
                break;
        }
    }

    // The icon starts at the centre and moves left towards full power, then turns back right through the accuracy
    // zone. Power is pressed at the planned power (or at the turn, if that is full power); accuracy at the centre on
    // the way back. A long frame can carry the icon across a whole window, so each press goes on whichever frame
    // lands nearer its mark, and accuracy is always pressed before the icon would leave the meter.
    void WatchHitMeter()
    {
        float iconX = _player.HitMeterIconX;
        float step = _player.HitMeterStepThisFrame;
        if (!_player.IsPowerSubmitted)
        {
            float fullPower = _player.HitMeterCenterX - _player.HitMeterLength;
            if (_player.IsHitMeterMovingRight || IsNearerNow(iconX, Mathf.Max(iconX - step, fullPower), _powerPressX + _powerError))
                _player.PressHitMeter();
            return;
        }
        if (_player.IsAccuracySubmitted || !_player.IsHitMeterMovingRight)
            return;
        float next = iconX + step;
        if (next > _player.HitMeterRightEdgeX || IsNearerNow(iconX, next, _player.HitMeterCenterX + _accuracyError))
            _player.PressHitMeter();
    }

    static bool IsNearerNow(float now, float next, float mark)
    {
        return Mathf.Abs(now - mark) <= Mathf.Abs(next - mark);
    }

    // Take the mulligan when the shot gained little or went backwards: water, out of bounds, a bad bounce.
    bool WantsMulligan()
    {
        GolfBallTopDown ball = _player.MyBall;
        if (ball.IsInHole || ball.LocalIsInHole)
            return false;
        float before = _player.DistanceToClosestHole(_player.ShotStartPosition);
        float now = _player.DistanceToClosestHole(ball.transform.position);
        if (before <= 0f || now < 0f)
            return false;
        return now > before * Skill.MulliganIfDistanceKeptAbove;
    }

    // Once the bot's own shot stops, it has seen how the wind or the green took it.
    void WatchOwnShot()
    {
        GolfBallTopDown ball = _player.MyBall;
        // A ball inside a mini golf pipe is still on its way.
        bool moving = ball.isHit || ball.isBouncing || ball.isRolling || ball.BallInTube;
        if (moving)
        {
            _shotMoving = true;
            return;
        }
        if (!_shotMoving)
            return;
        _shotMoving = false;
        _reading.LearnFromShot(_lastShotWasPutt, Skill);
    }

    void ResetPrep()
    {
        if (_prep == Prep.Aiming)
            _player.SetAimInput(Vector2.zero);
        _prep = Prep.Idle;
        _planner = null;
        _planning = null;
        _plan = null;
        _reAimDecided = false;
        _wantsReAim = false;
    }

    // Steps through getting the shot ready, one visible action at a time. True once the shot is ready to confirm.
    bool PrepareShot()
    {
        Vector2 ballPos = _player.MyBall.transform.position;
        if (_prep != Prep.Idle && Vector2.Distance(ballPos, _preparedFrom) > ReplanIfBallMoved)
            ResetPrep();

        if (_prep == Prep.Idle)
        {
            _prep = Prep.Thinking;
            _preparedFrom = ballPos;
            _reAimDecided = false;
            _wantsReAim = false;
            _thinkUntil = Time.time + Skill.ThinkSeconds;
            _reading.ReadHole(GameplayManagerTopDownGolf.instance.CurrentHoleIndex, Skill);
            _planner = new GolfShotPlanner(_player, Skill, _reading);
            _planning = _planner.Plan();
            return false;
        }

        // The planner works a few milliseconds a frame, whatever else is waiting.
        if (_planning != null && !_planning.MoveNext())
        {
            _planning = null;
            _plan = _planner.Result;
        }
        if (Time.time < _nextPrepAt)
            return false;

        switch (_prep)
        {
            case Prep.Thinking:
                if (_planning != null || Time.time < _thinkUntil)
                    return false;
                if (_plan == null)
                {
                    _prep = Prep.Ready;
                    return true;
                }
                _prep = _plan.PowerUp != null ? Prep.UsingPowerUp : Prep.ChangingClubs;
                _prepDeadline = Time.time + PowerUpTimeout;
                _clubSteps = 0;
                return false;

            case Prep.UsingPowerUp:
                if (!_player.UsedPowerupThisTurn && _player.HasPowerUp && _player.PlayerPowerUpType == _plan.PowerUp && Time.time < _prepDeadline)
                {
                    _player.RequestUsePowerUp();
                    _nextPrepAt = Time.time + 1f;
                    return false;
                }
                // A power-up that changes the club's reach resets the aim when it lands, so clubs and aim wait for it.
                _prep = Prep.ChangingClubs;
                _nextPrepAt = Time.time + AfterPowerUpDelay;
                return false;

            case Prep.ChangingClubs:
                if (_player.CurrentClubIndex == _plan.ClubIndex || _clubSteps > _player.Clubs.Count * 2)
                {
                    _prep = Prep.SettingPuttLength;
                    _clubSteps = 0;
                    _nextPrepAt = Time.time + Random.Range(SpinDelayMin, SpinDelayMax);
                    return false;
                }
                _player.RequestClubChange(ClubStepDirection(_plan.ClubIndex));
                _clubSteps++;
                _nextPrepAt = Time.time + Random.Range(ClubStepDelayMin, ClubStepDelayMax);
                return false;

            case Prep.SettingPuttLength:
                bool holdingPutter = _player.Clubs[_player.CurrentClubIndex].ClubType == "putter";
                if (!holdingPutter || _player.IsShortPutt == _plan.ShortPutt || _clubSteps >= MaxPuttLengthPresses)
                {
                    _prep = Prep.SettingSpin;
                    return false;
                }
                _player.RequestShortPuttToggle();
                _clubSteps++;
                _nextPrepAt = Time.time + Random.Range(SpinDelayMin, SpinDelayMax);
                return false;

            case Prep.SettingSpin:
                if (_plan.SpinInput != Vector2.zero)
                    _player.UpdateHitSpinForPlayer(_plan.SpinInput);
                _nextPrepAt = Time.time + Random.Range(SpinDelayMin, SpinDelayMax);
                if (_plan.HasAlternative && Random.value < Skill.BrowseChance)
                    BeginLook(_plan.AlternativeDirection);
                else
                    StartAiming(_nextPrepAt);
                return false;

            case Prep.Browsing:
                if (!_lookReached)
                {
                    if (TurnAimTowards(_lookDirection) || Time.time > _prepDeadline)
                    {
                        _lookReached = true;
                        _lookHoldUntil = Time.time + Random.Range(LookHoldMin, LookHoldMax);
                    }
                    return false;
                }
                if (Time.time < _lookHoldUntil)
                    return false;
                StartAiming(Time.time);
                return false;

            case Prep.Aiming:
                if (!SteerAim())
                    return false;
                _player.SetAimInput(Vector2.zero);
                _prep = Prep.Ready;
                return true;

            default:
                return true;
        }
    }

    // Which way round the bag reaches the club in fewer presses, counting only clubs the lie allows.
    int ClubStepDirection(int target)
    {
        return UsableStepsTo(target, -1) < UsableStepsTo(target, 1) ? -1 : 1;
    }

    int UsableStepsTo(int target, int direction)
    {
        int count = _player.Clubs.Count;
        int index = _player.CurrentClubIndex;
        int steps = 0;
        for (int i = 0; i < count; i++)
        {
            index = (index + direction + count) % count;
            if (!_player.CanClubBeUsedOnCurrentGround(_player.Clubs[index]))
                continue;
            steps++;
            if (index == target)
                return steps;
        }
        return int.MaxValue;
    }

    void StartAiming(float startAt)
    {
        _prep = Prep.Aiming;
        _turnDone = false;
        _distanceDone = false;
        _distanceStickUntil = startAt + DistanceStickSeconds;
        _aimRemaining = float.MaxValue;
        _aimStalledSince = startAt;
        _prepDeadline = startAt + AimTimeout;
    }

    // Aims the way a person with a mouse and keys does. The line sweeps round to the planned direction like a
    // zoomed-out click being dragged, fast at first and easing in. The distance is pushed in or out with the stick,
    // which is slow, so only for a few seconds: like a person, the bot then simply presses the meter short of the
    // notch for the power it wants. True when it is done, or when the aim has stopped moving (the course edge) and
    // can get no closer.
    bool SteerAim()
    {
        float angle = Vector2.SignedAngle(_player.hitDirection, _plan.Direction);
        if (!_turnDone && TurnAimTowards(_plan.Direction))
            _turnDone = true;

        float distanceLeft = _plan.Distance - _player.hitDistance;
        float y = 0f;
        if (!_distanceDone)
        {
            if (Mathf.Abs(distanceLeft) <= AimDistanceTolerance || Time.time > _distanceStickUntil)
                _distanceDone = true;
            else
                y = Mathf.Clamp(distanceLeft / 0.2f, -1f, 1f);
        }

        float remaining = (_turnDone ? 0f : Mathf.Abs(angle)) + (_distanceDone ? 0f : Mathf.Abs(distanceLeft));
        if (remaining < _aimRemaining - 0.001f)
        {
            _aimRemaining = remaining;
            _aimStalledSince = Time.time;
        }
        bool stalled = Time.time - _aimStalledSince > AimStallSeconds;
        if ((_turnDone && _distanceDone) || stalled || Time.time > _prepDeadline)
        {
            _player.SetAimInput(Vector2.zero);
            return true;
        }

        _player.SetAimInput(new Vector2(0f, y));
        return false;
    }

    // Swings the aim line one frame's worth towards a direction. True once it is there.
    bool TurnAimTowards(Vector2 direction)
    {
        float angle = Vector2.SignedAngle(_player.hitDirection, direction);
        if (Mathf.Abs(angle) <= AimAngleTolerance)
            return true;
        float step = Mathf.Min(Skill.AimSweepDegreesPerSecond, Mathf.Abs(angle) * AimSweepEasing + AimSweepMinDegreesPerSecond) * Time.deltaTime;
        float turn = Mathf.Sign(angle) * Mathf.Min(step, Mathf.Abs(angle));
        _player.RequestAimDirection(Quaternion.AngleAxis(turn, Vector3.forward) * _player.hitDirection);
        return false;
    }

    // Looks along a line for a moment before aiming where the plan says.
    void BeginLook(Vector2 direction)
    {
        _prep = Prep.Browsing;
        _lookDirection = direction;
        _lookReached = false;
        _prepDeadline = Time.time + LookTimeout;
    }

    // Box-Muller: a normally distributed value with mean 0 and standard deviation 1.
    public static float NextGaussian()
    {
        float u1 = 1f - Random.value;
        float u2 = Random.value;
        return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Sin(2f * Mathf.PI * u2);
    }
}
