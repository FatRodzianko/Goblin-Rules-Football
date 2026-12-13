using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using System;

public class SoundManager : MonoBehaviour
{
    public static SoundManager instance;
    public AudioMixer audioMixer;
    public AudioMixerGroup mixerGroup;
    public Sound[] sounds;
    [SerializeField] string _titleMusicClip;
    // A pool holds several clips of one sound and takes the place of the entry in sounds with the same name.
    [SerializeField] private SoundPool[] _soundPools;
    private readonly Dictionary<string, SoundPool> _poolsByName = new Dictionary<string, SoundPool>();
    //[SerializeField] AudioSource audioSource;
    private void Awake()
    {
        DontDestroyOnLoad(this.gameObject);
        MakeInstance();

        foreach (Sound s in sounds)
        {
            s.source = gameObject.AddComponent<AudioSource>();
            s.source.clip = s.clip;
            s.source.outputAudioMixerGroup = mixerGroup;
            //s.source.volume = s.volume;
            s.source.pitch = s.pitch;
            s.source.playOnAwake = false;
            s.source.loop = s.isLooping;

        }
        foreach (SoundPool pool in _soundPools)
        {
            if (pool.clips == null || pool.clips.Length == 0)
                continue;
            pool.source = gameObject.AddComponent<AudioSource>();
            pool.source.outputAudioMixerGroup = mixerGroup;
            pool.source.playOnAwake = false;
            _poolsByName[pool.name] = pool;
        }
    }
    void MakeInstance()
    {
        if (instance == null)
            instance = this;
        else
            Destroy(gameObject);
    }
    // A pooled sound plays a random take.
    public void PlaySound(string name, float volume)
    {
        if (_poolsByName.TryGetValue(name, out SoundPool pool))
        {
            PlayPoolClip(pool, UnityEngine.Random.Range(0, pool.clips.Length), volume);
            return;
        }
        //Debug.Log("PlaySound: " + name + ":" + volume.ToString());
        Sound s = Array.Find(sounds, sound => sound.name == name);
        if (s == null)
            return;
        //Debug.Log("PlaySound: " + name);
        // The AudioSources live on this object and are destroyed with the scene, while instance still points here. A
        // despawn sound played from a FishNet stop callback during teardown would throw on a destroyed source, and an
        // exception in OnStopClient drops the rest of that batch (PowerUpThrownObject did this).
        if (s.source == null)
            return;
        if (!s.source.enabled)
            s.source.enabled = true;
        s.source.volume = volume;
        if(s.isLooping)
            s.source.Play();
        else
            s.source.PlayOneShot(s.clip, volume);
    }
    // Plays take clipIndex of a pooled sound, wrapped to the pool's size, so every machine given the same index plays the
    // same take. A sound with no pool plays as usual.
    public void PlaySound(string name, int clipIndex, float volume)
    {
        if (!_poolsByName.TryGetValue(name, out SoundPool pool))
        {
            PlaySound(name, volume);
            return;
        }
        PlayPoolClip(pool, clipIndex, volume);
    }
    // A random take of a pooled sound, for the server to pick once and send to every client. 0 when name has no pool.
    public int PickRandomClipIndex(string name)
    {
        if (!_poolsByName.TryGetValue(name, out SoundPool pool))
            return 0;
        return UnityEngine.Random.Range(0, pool.clips.Length);
    }
    private void PlayPoolClip(SoundPool pool, int clipIndex, float volume)
    {
        // Same teardown case as for a plain sound in PlaySound.
        if (pool.source == null)
            return;
        if (!pool.source.enabled)
            pool.source.enabled = true;
        int count = pool.clips.Length;
        AudioClip clip = pool.clips[((clipIndex % count) + count) % count];
        // Matches a plain non-looping sound, whose source volume is set as well as the one-shot's scale.
        pool.source.volume = volume;
        pool.source.PlayOneShot(clip, volume * pool.level);
    }
    public void StopSound(string name)
    {
        if (_poolsByName.TryGetValue(name, out SoundPool pool) && pool.source != null)
        {
            pool.source.Stop();
            pool.source.enabled = false;
        }
        Sound s = Array.Find(sounds, sound => sound.name == name);
        if (s == null)
            return;
        //Debug.Log("StopSound: " + name + " " + s.source.isPlaying.ToString());
        //s.source.mute = true;
        // Same teardown case as PlaySound: this is also called from despawn paths.
        if (s.source == null)
            return;
        s.source.Stop();
        s.source.enabled = false;
        
        //Debug.Log("StopSound: " + name + " is still playing? " + s.source.isPlaying.ToString());
    }
    public float GetClipLength(string name)
    {
        Sound s = Array.Find(sounds, sound => sound.name == name);
        if (s == null)
            return 0f;
        return s.clip.length;
    }
    public void TurnMusicOff()
    {
        StopSound(_titleMusicClip);
    }
    public void TurnMusicOn()
    {
        PlaySound(_titleMusicClip, 0.75f);
    }
    public bool IsMusicPlaying()
    {
        Sound s = Array.Find(sounds, sound => sound.name == _titleMusicClip);
        if (s == null)
            return false;
        Debug.Log("IsMusicPlaying: " + _titleMusicClip + " " + s.source.isPlaying.ToString());
        return s.source.isPlaying;
    }
}
