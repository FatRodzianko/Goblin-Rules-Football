using UnityEngine;

// The ball's flight, bounce and roll rules as pure functions. GolfBallTopDown moves the real ball with them and the
// bots' shot predictor runs them ahead of time, so a change here changes both: there is one set of rules, never two.
// Nothing in here reads or writes game state; every input is a parameter.
public static class GolfBallPhysics
{
    public const float GroundStopSpeed = 0.05f;
    // A ball slower than this drops into a cup it rolls over (HoleTopDown); faster, it lips out.
    public const float HoleDropSpeed = 1.65f;
    // A rolling ball that has stopped on a slope is set rolling back down it once, at this speed.
    public const float RollBackDownSlopeSpeed = 0.1f;
    // The longest putt, whatever the meter says.
    public const float MaxPuttDistance = 20f;
    // A rolling ball's speed is cut to this share when it runs into a wall or an obstacle (times the obstacle's own
    // bounce modifier), and it can't bounce off another for this long afterwards.
    public const float RollingBounceSpeedShare = 0.8f;
    public const float BounceCooldownSeconds = 0.15f;

    // The flight is a quadratic Bezier from p0 through control point p1 to p2.
    public static Vector3 Bezier(Vector3 p0, Vector3 p1, Vector3 p2, float t)
    {
        Vector3 m1 = Vector3.Lerp(p0, p1, t);
        Vector3 m2 = Vector3.Lerp(p1, p2, t);
        return Vector3.Lerp(m1, m2, t);
    }

    // The arc's peak height for a carry of this length at this launch angle: the height of an isosceles triangle on
    // the carry with the launch angle at its base. The control point sits at twice this.
    public static float ArcHeight(float distance, float launchAngle)
    {
        var hitAngleRad = launchAngle * Mathf.Deg2Rad;
        var oppositeHitAngleRad = (90f - launchAngle) * Mathf.Deg2Rad;
        var rightAngle = 90f * Mathf.Deg2Rad;
        return ((distance / 2) * Mathf.Sin(rightAngle) * Mathf.Sin(hitAngleRad)) / Mathf.Sin(oppositeHitAngleRad);
    }

    // Side spin curves the flight by swinging the control point off the straight line. spinScale is the spin that
    // swings it a full 45 degrees.
    public static Vector2 SideSpinControlPoint(float spin, float spinScale, Vector2 start, Vector2 mid, Vector2 dir)
    {
        if (spin == 0f)
            return Vector2.zero;
        float lengthOfAdjacent = Vector2.Distance(mid, start);
        float rotAngle = -45f * (spin / spinScale);
        Quaternion rot = Quaternion.AngleAxis(rotAngle, Vector3.forward);
        Vector2 hypoDir = (rot * dir).normalized;
        float lengthOfHypo = lengthOfAdjacent / Mathf.Cos(rotAngle * Mathf.Deg2Rad);
        return (hypoDir * lengthOfHypo) + start;
    }

    // Side spin's kick on the first bounce, in degrees; the ball turns the other way from its curve in the air.
    public static float SideSpinBounceTurn(float spin, float spinScale)
    {
        return 45f * (spin / spinScale);
    }

    public static float InitialVelocity(float angle, float height)
    {
        float metersPerSecondUpward = Mathf.Sqrt(0 - 2 * (-9.8f) * height);
        if (angle == 90f)
            return metersPerSecondUpward;
        return metersPerSecondUpward / Mathf.Sin(angle * Mathf.Deg2Rad);
    }

    public static float FlightTime(float velocity, float angle)
    {
        return -(2 * velocity * Mathf.Sin(angle * Mathf.Deg2Rad) / Physics2D.gravity.y);
    }

    // The wind's push on a full shot grows with time in the air. The control point moves half as far as the landing.
    public static Vector3 WindShiftFromFlightTime(Vector3 point, Vector2 windDirection, float windPower, float timeInAir, bool isMidPoint, bool forBounce = false)
    {
        if (windDirection == Vector2.zero || windPower == 0)
            return point;
        Vector3 windShift = windDirection.normalized * windPower * (timeInAir / 7.5f);
        if (isMidPoint)
            windShift /= 2f;
        if (forBounce)
            windShift /= 4f;
        windShift += point;
        return windShift;
    }

    // The wind's push on a bounce grows with the bounce's height.
    public static Vector3 WindShiftFromHeight(Vector3 point, Vector2 windDirection, float windPower, float maxHeight, bool isMidPoint)
    {
        if (windDirection == Vector2.zero || windPower == 0)
            return point;
        Vector3 windShift = windDirection.normalized * windPower * (maxHeight / 25) * 0.75f;
        if (isMidPoint)
            windShift /= 2f;
        windShift += point;
        return windShift;
    }

    // rainBounceModifier is 1 when it isn't raining.
    public static float BounceHeight(float previousHeight, string groundMaterial, float defaultBounceHeightModifier, float rainBounceModifier)
    {
        if (groundMaterial.Contains("trap"))
            return 0f;

        float bounceHeightModifier = defaultBounceHeightModifier;
        if (groundMaterial.Equals("green"))
            bounceHeightModifier += 0.05f;
        else if (groundMaterial.Equals("rough"))
            bounceHeightModifier -= 0.15f;
        else if (groundMaterial.Contains("deep rough"))
            bounceHeightModifier -= 0.25f;

        if (bounceHeightModifier < 0.05f)
            bounceHeightModifier = 0.05f;

        return previousHeight * bounceHeightModifier * rainBounceModifier;
    }

    // Negative means the ball bounces back the way it came (heavy backspin).
    public static float BounceDistance(float previousDistance, float spin, string groundMaterial, float bounceHeight, float oldHeight, Vector2 ballDir,
        bool hasBouncedYet, float twoBounceDistancesAgo, float spinBounceDistanceModifier, Vector2 slopeDirection, float slopeSpeedModifier)
    {
        if (groundMaterial.Contains("trap"))
            return 0f;

        float bounceHeightModifer = 0.4f * (bounceHeight / oldHeight);
        float bounceDistance = previousDistance * bounceHeightModifer;

        float spinToUse = spin;
        float bounceDistanceBackSpinAddition = 0f;
        if (hasBouncedYet && spinToUse <= -2.5f)
        {
            spinToUse = -spin;
            bounceDistanceBackSpinAddition = twoBounceDistancesAgo * 0.1f * bounceHeightModifer;
        }
        bounceDistance += bounceDistanceBackSpinAddition;

        float bounceDistanceModifier = bounceDistance * spinBounceDistanceModifier * spinToUse;
        if (bounceDistanceModifier > bounceDistance * 1.5f)
            bounceDistanceModifier = bounceDistance * 1.5f;
        bounceDistance += bounceDistanceModifier;

        if (slopeDirection != Vector2.zero && slopeSpeedModifier != 0f)
        {
            Vector2 bounceVector = ballDir * bounceDistance;
            Vector2 slopeVector = slopeDirection * slopeSpeedModifier * 7.5f * (Mathf.Abs(bounceDistance) + 0.1f);
            Vector2 combinedVectors = bounceVector + slopeVector;
            int distNegOrPos = bounceDistance < 0 ? -1 : 1;
            bounceDistance = combinedVectors.magnitude * distNegOrPos;
        }
        return bounceDistance;
    }

    public static float BounceAngle(float distance, float height)
    {
        if (distance == 0)
            return 90f;
        float adjacentLength = Mathf.Abs(distance / 2);
        return Mathf.Atan(height / adjacentLength) * Mathf.Rad2Deg;
    }

    public static float NextBounceSpin(float spin)
    {
        return spin * 0.5f;
    }

    // A slope pushes a bounce downhill.
    public static Vector2 SlopeBounceShift(Vector2 slopeDirection, float slopeSpeedModifier)
    {
        if (slopeDirection == Vector2.zero || slopeSpeedModifier == 0f)
            return Vector2.zero;
        return slopeDirection * slopeSpeedModifier * 10f;
    }

    public static float RollDeceleration(string groundMaterial, float green, float fairway, float rough, float deepRough)
    {
        if (groundMaterial.Equals("fairway"))
            return fairway;
        if (groundMaterial.Equals("rough"))
            return rough;
        if (groundMaterial.Contains("deep rough"))
            return deepRough;
        return green;
    }

    // A rolling ball's heading bends towards the slope it is on, more the slower it goes.
    public static Vector2 RollDirection(Vector2 rollDirection, float speed, Vector2 slopeDirection, float slopeSpeedModifier, float fixedDeltaTime)
    {
        Vector2 newDir = (rollDirection * speed * fixedDeltaTime) + (slopeDirection * slopeSpeedModifier * fixedDeltaTime);
        return newDir.normalized;
    }

    public static Vector2 RollStep(Vector2 position, Vector2 rollDirection, float speed, Vector2 slopeDirection, float slopeSpeedModifier, float deltaTime)
    {
        return position + ((rollDirection * speed) + (slopeDirection * slopeSpeedModifier * 0.5f)) * deltaTime;
    }

    // The speed a rolling ball carries out of a step: how far it actually went, less the ground's friction.
    public static float SpeedAfterRollStep(Vector2 from, Vector2 to, Vector2 rollDirection, Vector2 slopeDirection, float deceleration, float speedTime, float deltaTime)
    {
        float speed = (Vector2.Distance(from, to) / speedTime) - (deceleration * deltaTime);
        if (slopeDirection != Vector2.zero && rollDirection == slopeDirection && speed < 0.5f && speed > GroundStopSpeed)
            speed += 0.005f;
        return speed;
    }

    // The starting speed that rolls a putt exactly this far on a flat green.
    public static float PuttSpeed(float distance, float greenDeceleration)
    {
        return Mathf.Sqrt(Mathf.Abs(0f - (2f * greenDeceleration * distance)));
    }

    // How far a ball leaving a mini golf pipe at this speed rolls on a flat green, before rain.
    public static float PipeExitRollDistance(float exitSpeed)
    {
        return exitSpeed * exitSpeed;
    }

    // How fast a flying ball moves over the ground at a point of its flight, as GolfBallTopDown measures it frame by
    // frame: the curve's ground-plane speed at t, times how fast the ball runs along the curve.
    public static float FlightGroundSpeed(Vector3 p0, Vector3 p1, Vector3 p2, float t, float curveRate)
    {
        Vector3 tangent = 2f * (1f - t) * (p1 - p0) + 2f * t * (p2 - p1);
        return ((Vector2)tangent).magnitude * curveRate;
    }

    // How far above its shadow the ball is drawn at this height, in whole pixels. Obstacles are compared with this.
    public static float DrawnHeight(float z, float pixelUnit)
    {
        if (z <= pixelUnit)
            return 0f;
        float drawn = z / 4f;
        return drawn - (drawn % pixelUnit);
    }

    public static bool HitsObstacle(float obstacleHeight, float ballHeight, float obstacleStartHeight = 0f)
    {
        return ballHeight < obstacleHeight && ballHeight >= obstacleStartHeight;
    }
}
