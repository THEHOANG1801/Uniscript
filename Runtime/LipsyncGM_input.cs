using UnityEngine;

[DisallowMultipleComponent]
public class LipsyncGM_input : MonoBehaviour
{
    [SerializeField] LipsyncGM target;
    [SerializeField] AudioSource outputAudioSource;

    public LipsyncGM Target { get { return target; } }
    public string LastError { get; private set; }

    void Awake()
    {
        ResolveTarget();
        ResolveAudioSource();
    }

    public void SetTarget(LipsyncGM value)
    {
        target = value;
        ResolveAudioSource();
    }

    public bool FeedVoice(string spokenText, AudioClip voiceClip)
    {
        LastError = string.Empty;
        ResolveTarget();

        if (target == null)
        {
            LastError = "No LipsyncGM component is assigned or available in the scene.";
            return false;
        }

        if (voiceClip == null)
        {
            LastError = "The input voice clip is empty.";
            return false;
        }

        ResolveAudioSource();
        string text = string.IsNullOrWhiteSpace(spokenText) ? target.text : spokenText.Trim();
        target.Speak(text, voiceClip);
        return true;
    }

    public bool FeedVoice(AudioClip voiceClip)
    {
        return FeedVoice(target != null ? target.text : string.Empty, voiceClip);
    }

    public void StopVoice()
    {
        if (target != null)
            target.Stop();
    }

    void ResolveTarget()
    {
        if (target == null)
            target = GetComponent<LipsyncGM>();
        if (target == null)
            target = FindAnyObjectByType<LipsyncGM>();
    }

    void ResolveAudioSource()
    {
        if (target == null)
            return;

        if (outputAudioSource == null)
            outputAudioSource = target.audioSource;
        if (outputAudioSource == null)
            outputAudioSource = target.GetComponent<AudioSource>();
        if (outputAudioSource == null)
            outputAudioSource = target.gameObject.AddComponent<AudioSource>();

        target.audioSource = outputAudioSource;
    }
}
