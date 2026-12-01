using UnityEngine;

// How a bot reads the current hole's conditions. A misread is decided once a hole and kept, so a bot that misjudges
// the wind keeps misjudging it the same way, as a person does, and grows with how strong the wind or slope really is.
// Seeing a shot play out puts part of it right: the wind after a shot through the air, the slope after a putt.
public class GolfBotReading
{
    int _holeIndex = -1;
    float _windPowerFactor = 1f;
    float _windAngleOffset;
    float _slopeFactor = 1f;
    bool _forgetsRain;

    // Decides this hole's misreads the first time the bot looks at it.
    public void ReadHole(int holeIndex, GolfBotSkill skill)
    {
        if (holeIndex == _holeIndex)
            return;
        _holeIndex = holeIndex;
        _windPowerFactor = Mathf.Max(0f, 1f + GolfBotController.NextGaussian() * skill.WindPowerMisread);
        _windAngleOffset = GolfBotController.NextGaussian() * skill.WindDirectionMisreadDegrees;
        _slopeFactor = Mathf.Max(0f, 1f + GolfBotController.NextGaussian() * skill.SlopeMisread);
        _forgetsRain = Random.value < skill.ForgetRainChance;
    }

    // Plays the predictor's shots in the conditions as the bot sees them.
    public void ApplyTo(GolfShotPredictor predictor)
    {
        predictor.WindPower *= _windPowerFactor;
        predictor.WindDirection = Quaternion.AngleAxis(_windAngleOffset, Vector3.forward) * predictor.WindDirection;
        predictor.SlopeReadFactor = _slopeFactor;
        if (_forgetsRain)
            predictor.IsRaining = false;
    }

    // After one of the bot's own shots has stopped.
    public void LearnFromShot(bool wasPutt, GolfBotSkill skill)
    {
        float keep = 1f - skill.Correction;
        if (wasPutt)
        {
            _slopeFactor = 1f + (_slopeFactor - 1f) * keep;
            return;
        }
        _windPowerFactor = 1f + (_windPowerFactor - 1f) * keep;
        _windAngleOffset *= keep;
        _forgetsRain = false;
    }
}
