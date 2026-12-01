using System.Collections.Generic;
using UnityEngine;

// How one difficulty of golf bot plays: how it paces its turn, how well it reads the conditions, how cleanly it
// presses the meter, and what it decides when given a choice. One asset per GolfBotDifficulty, loaded by name from
// Resources/GolfBotSkills.
[CreateAssetMenu(fileName = "GolfBotSkill", menuName = "Golf/Bot Skill")]
public class GolfBotSkill : ScriptableObject
{
    const string ResourceFolder = "GolfBotSkills/";

    [Header("Pace")]
    [Tooltip("Seconds spent looking before the first action of a shot, picked between x and y.")]
    [SerializeField] private Vector2 _thinkSeconds = new Vector2(1f, 2.5f);
    [Tooltip("Fastest the aim line sweeps round, in degrees a second. It slows as it closes in.")]
    [SerializeField] private float _aimSweepDegreesPerSecond = 60f;
    [Tooltip("Seconds between finishing the aim and confirming it, picked between x and y.")]
    [SerializeField] private Vector2 _confirmSeconds = new Vector2(0.4f, 1f);
    [Tooltip("Chance of looking at another line first before aiming where it means to.")]
    [Range(0f, 1f)] [SerializeField] private float _browseChance = 0.3f;
    [Tooltip("Chance of confirming the aim, then cancelling it to adjust once more.")]
    [Range(0f, 1f)] [SerializeField] private float _reAimChance = 0.1f;

    [Header("Reading")]
    [Tooltip("Spread of the misjudged wind strength, as a share of the real strength. Decided once a hole.")]
    [SerializeField] private float _windPowerMisread = 0.1f;
    [Tooltip("Spread of the misjudged wind direction, in degrees. Decided once a hole.")]
    [SerializeField] private float _windDirectionMisreadDegrees = 6f;
    [Tooltip("Spread of the misjudged slope strength, as a share of the real slope. Decided once a hole.")]
    [SerializeField] private float _slopeMisread = 0.15f;
    [Tooltip("Chance of playing a hole's first shot as if it were not raining.")]
    [Range(0f, 1f)] [SerializeField] private float _forgetRainChance = 0f;
    [Tooltip("How much of a misread is put right after seeing a shot play out: 0 learns nothing, 1 reads it perfectly from then on.")]
    [Range(0f, 1f)] [SerializeField] private float _correction = 0.5f;

    [Header("Execution")]
    [Tooltip("Spread of the power press, in meter units. The icon moves 15 units a second, so 0.35 is about 23 ms.")]
    [SerializeField] private float _powerErrorSigma = 0.35f;
    [Tooltip("Spread of the accuracy press, in meter units.")]
    [SerializeField] private float _accuracyErrorSigma = 0.3f;
    [Tooltip("How much wider both spreads get on a short putt that could drop, or a shot carried over water.")]
    [SerializeField] private float _pressure = 1.3f;
    [Tooltip("Chance of a badly late accuracy press: a real shank.")]
    [Range(0f, 1f)] [SerializeField] private float _shankChance = 0.01f;

    [Header("Decisions")]
    [Tooltip("Chance of skipping a turn, at a stroke's cost, rather than playing on when lightning threatens.")]
    [Range(0f, 1f)] [SerializeField] private float _lightningSkipChance = 0.5f;
    [Tooltip("A mulligan is taken when the shot left the ball no closer to the cup than this share of where it started.")]
    [Range(0f, 1f)] [SerializeField] private float _mulliganIfDistanceKeptAbove = 0.85f;

    static readonly Dictionary<GolfBotDifficulty, GolfBotSkill> _loaded = new Dictionary<GolfBotDifficulty, GolfBotSkill>();

    public float ThinkSeconds => Random.Range(_thinkSeconds.x, _thinkSeconds.y);
    public float AimSweepDegreesPerSecond => _aimSweepDegreesPerSecond;
    public float ConfirmSeconds => Random.Range(_confirmSeconds.x, _confirmSeconds.y);
    public float BrowseChance => _browseChance;
    public float ReAimChance => _reAimChance;
    public float WindPowerMisread => _windPowerMisread;
    public float WindDirectionMisreadDegrees => _windDirectionMisreadDegrees;
    public float SlopeMisread => _slopeMisread;
    public float ForgetRainChance => _forgetRainChance;
    public float Correction => _correction;
    public float PowerErrorSigma => _powerErrorSigma;
    public float AccuracyErrorSigma => _accuracyErrorSigma;
    public float Pressure => _pressure;
    public float ShankChance => _shankChance;
    public float LightningSkipChance => _lightningSkipChance;
    public float MulliganIfDistanceKeptAbove => _mulliganIfDistanceKeptAbove;

    // The asset for a difficulty. A missing asset falls back to this class's defaults, which play like Medium.
    public static GolfBotSkill For(GolfBotDifficulty difficulty)
    {
        if (_loaded.TryGetValue(difficulty, out GolfBotSkill skill) && skill != null)
            return skill;
        skill = Resources.Load<GolfBotSkill>(ResourceFolder + difficulty);
        if (skill == null)
        {
            Debug.LogWarning("GolfBotSkill: no asset at Resources/" + ResourceFolder + difficulty + ", so that bot plays with the default skill.");
            skill = CreateInstance<GolfBotSkill>();
        }
        _loaded[difficulty] = skill;
        return skill;
    }
}
