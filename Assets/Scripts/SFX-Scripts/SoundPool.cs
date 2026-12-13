using UnityEngine;

// Several takes of one sound. SoundManager plays one of them in place of the plain sound with the same name.
[System.Serializable]
public class SoundPool
{
    public string name;
    public AudioClip[] clips;
    // Linear gain on every clip in the pool, so a group of clips mastered together can sit lower in the mix.
    [Range(0f, 1f)] public float level = 1f;

    [System.NonSerialized] public AudioSource source;
}
