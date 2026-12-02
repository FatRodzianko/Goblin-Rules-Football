using UnityEngine;

// Where a character can stand to lean against this object, one spot on either side. Having this component is what
// makes an obstacle leanable. Spots are feet positions relative to this object; a spot above the object's pivot
// sorts the character behind it.
public class LeanSpots : MonoBehaviour
{
    [Tooltip("Feet position with this object on the character's right. The character faces left there.")]
    [SerializeField] private Vector2 _left = new Vector2(-1f, -0.125f);
    [Tooltip("Feet position with this object on the character's left. The character faces right there.")]
    [SerializeField] private Vector2 _right = new Vector2(1f, -0.125f);

    public Vector2 Left => (Vector2)transform.position + _left;
    public Vector2 Right => (Vector2)transform.position + _right;

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.5f, 0f, 1f);
        Gizmos.DrawWireSphere(Left, 0.1f);
        Gizmos.DrawWireSphere(Right, 0.1f);
    }
}
