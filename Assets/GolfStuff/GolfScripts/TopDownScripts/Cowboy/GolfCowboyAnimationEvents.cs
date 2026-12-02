using UnityEngine;

// Sits next to the cowboy's Animator, which is where animation events are delivered, and hands the two events
// his clips fire to GolfCowboy on the root.
public class GolfCowboyAnimationEvents : MonoBehaviour
{
    [SerializeField] private GolfCowboy _cowboy;

    public void ExhaleSmoke()
    {
        if (_cowboy != null)
            _cowboy.OnExhaleSmoke();
    }

    public void EndOfOneWait()
    {
        if (_cowboy != null)
            _cowboy.OnEndOfOneWait();
    }
}
