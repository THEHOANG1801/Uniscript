using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using System.Reflection;
#endif

[Serializable]
public class LipsyncTimeFileData
{
    public int version = 1;
    public string sourceText = "";
    public string sourceAudio = "";
    public float duration;
    public List<LipsyncTimePose> poses = new List<LipsyncTimePose>();
    public List<LipsyncTimeEmotion> emotions = new List<LipsyncTimeEmotion>();
}

[Serializable]
public class LipsyncTimePose
{
    public float time;
    public string pose;
    public float amplitude = 1f;
    public float importance = 1f;
}

[Serializable]
public class LipsyncTimeEmotion
{
    public float time;
    public float happy;
    public float sad;
}

[DisallowMultipleComponent]
public partial class LipsyncGM : MonoBehaviour
{
#if UNITY_EDITOR
    static readonly Dictionary<int, int> autoPresetAttempts = new Dictionary<int, int>();
    static readonly Dictionary<int, float> nextAutoPresetRetry = new Dictionary<int, float>();

    [InitializeOnLoadMethod]
    static void RegisterSpawnPresetWatcher()
    {
        EditorApplication.update -= ScanSpawnedPrefabPresets;
        EditorApplication.update += ScanSpawnedPrefabPresets;
        EditorApplication.playModeStateChanged -= ResetSpawnPresetAttempts;
        EditorApplication.playModeStateChanged += ResetSpawnPresetAttempts;
    }

    static void ResetSpawnPresetAttempts(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode)
        {
            autoPresetAttempts.Clear();
            nextAutoPresetRetry.Clear();
        }
    }

    static void ScanSpawnedPrefabPresets()
    {
        if (!EditorApplication.isPlaying) return;
        foreach (LipsyncGM target in Resources.FindObjectsOfTypeAll<LipsyncGM>())
        {
            if (target == null || EditorUtility.IsPersistent(target) || !target.gameObject.scene.IsValid()) continue;
            int componentId = target.GetInstanceID();
            foreach (Animator animator in target.GetComponentsInChildren<Animator>(true))
            {
                if (animator == null || animator.transform == target.transform) continue;
                GameObject spawnedRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(animator.gameObject);
                if (spawnedRoot == null || spawnedRoot.transform == target.transform) spawnedRoot = animator.gameObject;
                int rootId = spawnedRoot.GetInstanceID();
                int attemptedRoot;
                if (autoPresetAttempts.TryGetValue(componentId, out attemptedRoot) && attemptedRoot == rootId) break;
                float retryAt;
                if (nextAutoPresetRetry.TryGetValue(componentId, out retryAt) && Time.realtimeSinceStartup < retryAt) break;

                GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(spawnedRoot);
                if (source == null) source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(spawnedRoot);
                if (source != null && !EditorUtility.IsPersistent(source)) source = null;
                nextAutoPresetRetry[componentId] = Time.realtimeSinceStartup + 1f;

                Type presetType = null;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    presetType = assembly.GetType("LipsyncGMPreset");
                    if (presetType != null) break;
                }
                MethodInfo loader = presetType != null
                    ? presetType.GetMethod("TryLoadForSpawnedPrefab", BindingFlags.Public | BindingFlags.Static)
                    : null;
                if (loader == null)
                {
                    Debug.LogError("LipsyncGM: preset loader API was not found in the Editor assembly.", target);
                    break;
                }

                object[] args = { target, spawnedRoot, source, null };
                try
                {
                    bool loaded = (bool)loader.Invoke(null, args);
                    if (loaded)
                    {
                        autoPresetAttempts[componentId] = rootId;
                        Debug.Log("LipsyncGM auto-load: " + args[3], target);
                    }
                    else Debug.LogWarning("LipsyncGM auto-load failed: " + (args[3] as string ?? "Loader returned no details."), target);
                }
                catch (Exception e) { Debug.LogException(e, target); }
                break;
            }
        }
    }
#endif

    [Serializable]
    public class VisemeSlot
    {
        public string name;
        public string keys;
        public AnimationClip clip;
        public float sampleTime = 0f;

        [HideInInspector] public Vector3[] pos;
        [HideInInspector] public Quaternion[] rot;
        [HideInInspector] public Vector3[] scl;

        public bool IsBaked(int n)
        {
            return pos != null && rot != null && scl != null &&
                   pos.Length == n && rot.Length == n && scl.Length == n;
        }
    }

    [Serializable]
    public class PoseEntry
    {
        public string path;
        public Vector3 pos;
        public Quaternion rot;
        public Vector3 scl;
    }

    public enum MouthRole { Auto = 0, Jaw = 1, Chin = 2, UpperLip = 3, LowerLip = 4, Corner = 5, Tongue = 6, TongueBase = 10, TongueTip = 11, TeethLower = 7, TeethUpper = 8, Ignore = 9 }

    [Serializable]
    public class MouthBone
    {
        public Transform bone;
        public MouthRole role = MouthRole.Auto;
    }

    [Serializable]
    public class SuggestSettings
    {
        [Tooltip("Character facing direction in sampleRoot local space (usually Z+).")]
        public Vector3 faceForward = new Vector3(0f, 0f, 1f);
        [Tooltip("Maximum jaw opening angle in degrees for the A viseme.")]
        public float maxJawAngle = 18f;
        [Tooltip("Maximum tongue bend angle in degrees for the D/T/N/L viseme.")]
        public float tongueAngle = 25f;
        [Range(0.2f, 2f)] public float amplitude = 1f;
        [Tooltip("Folder for generated .anim files. Leave empty to use Animations/Lipsync beside the rig or prefab.")]
        public string outputFolder = "";
    }

    [Serializable]
    public class PoseParams
    {
        public string name;
        public float jaw, wide, round, press, fv, smile, tUp, tBack, tTip;
    }

    public enum Emotion { Neutral, Happy, Sad }
    struct EmoMark { public int wordIndex; public Emotion emo; public float intensity; }
    struct EmoKey { public float time; public float happy; public float sad; }

    struct Key { public float time; public string slot; public float imp; public float amp; }
    struct Tok { public string slot; public float w; public float imp; public bool vowel; public int rank; }
    class TTok { public float time; public string slot; public float imp; public int seg; public bool dropped; }
    class Word { public float start; public string text; public List<Tok> toks; public int syl; public bool pauseAfter; public float pauseLen; }

    [Header("Character")]
    [Tooltip("Object whose hierarchy matches the animation clip paths. Leave empty to use the Animator object or this object.")]
    public GameObject sampleRoot;
    [Tooltip("Optional: only use bones under this transform.")]
    public Transform mouthRoot;
    [Tooltip("Manually selected mouth bones. Leave empty to use Mouth Root or filter bones by name.")]
    public List<MouthBone> mouthBones = new List<MouthBone>();
    public SuggestSettings suggest = new SuggestSettings();
    [HideInInspector] public List<PoseParams> poseParams = new List<PoseParams>();
    [HideInInspector] public List<Transform> lipRing = new List<Transform>();

    [Header("Viseme")]
    public List<VisemeSlot> slots = new List<VisemeSlot>();

    [Header("Prebuilt Timeline")]
    [HideInInspector] public TextAsset presetFile;
    [Tooltip("When assigned, LipsyncGM reads this pose timeline instead of analyzing Text and Audio Clip. Audio can still play through Audio Source.")]
    public TextAsset timeFile;

    [Header("Text")]
    [TextArea(2, 6)] public string text = "Hello everyone";
    [Tooltip("Speaking rate in syllables per second when no audio is assigned. Uses the audio timing when audio is available.")]
    [Range(1f, 12f)] public float speed = 4.5f;
    [Range(0f, 1.5f)] public float intensity = 1f;
    [Tooltip("Short pause between words in seconds. Only used when no audio is assigned.")]
    [Range(0f, 0.2f)] public float wordGap = 0.02f;
    public bool loop = false;
    public bool playOnStart = false;

    [Header("Emotion (Happy / Sad)")]
    [Tooltip("Base emotion. Change it within the text using tags, for example: [happy] hello [sad] I feel sad [neutral].")]
    public Emotion emotion = Emotion.Neutral;
    [Range(0f, 1f)] public float emotionIntensity = 0.7f;
    [Tooltip("Transition time between emotions in seconds.")]
    [Range(0.05f, 1.5f)] public float emotionBlendTime = 0.35f;
    [Tooltip("Keep the base mouth expression while not speaking.")]
    public bool applyEmotionWhenIdle = true;

    [Header("Audio Sync")]
    [Tooltip("Audio clip to analyze. Leave empty to use the AudioSource clip. Set the clip import Load Type to Decompress On Load.")]
    public AudioClip audioClip;
    public AudioSource audioSource;
    [Tooltip("Silence threshold in dB relative to the audio peak. Move closer to 0 if lipsync continues during silence.")]
    [Range(-60f, -15f)] public float silenceDb = -38f;
    [Tooltip("Silence shorter than this duration in seconds is treated as continuous speech.")]
    [Range(0.05f, 0.6f)] public float minSilence = 0.14f;
    [Tooltip("How much mouth opening follows audio loudness. 0 disables this effect.")]
    [Range(0f, 1f)] public float loudnessInfluence = 0.5f;
    [Tooltip("Advance mouth movement slightly ahead of the audio in seconds for closer visual sync.")]
    [Range(-0.1f, 0.2f)] public float audioOffset = 0.03f;

    [Header("Smoothing / Fast Speech")]
    [Tooltip("Speaking rate in syllables per second where viseme reduction begins.")]
    public float fastRate = 5.5f;
    [Tooltip("Speaking rate in syllables per second where only the minimum keep ratio remains.")]
    public float veryFastRate = 8.5f;
    [Range(0.3f, 1f)] public float minKeepRatio = 0.5f;
    [Tooltip("Minimum time in seconds between consecutive poses. Increase this value if movement still jitters.")]
    [Range(0.04f, 0.3f)] public float minKeyInterval = 0.08f;
    [Tooltip("Pose strength during fast speech. 1 keeps the original strength.")]
    [Range(0.4f, 1f)] public float fastAmplitude = 0.8f;

    [HideInInspector] public Transform[] bones;
    [HideInInspector] public Vector3[] restPos;
    [HideInInspector] public Quaternion[] restRot;
    [HideInInspector] public Vector3[] restScl;

    [HideInInspector] public List<PoseEntry> defaultPose = new List<PoseEntry>();

    readonly List<Key> keys = new List<Key>();
    readonly Dictionary<string, VisemeSlot> resolveCache = new Dictionary<string, VisemeSlot>();
    float duration;
    float time;
    bool playing;
    bool useAudioTime;
    bool audioStarted;
    float audioWait;
    AudioClip observedSourceClip;
    bool observedSourcePlaying;

    readonly List<EmoKey> emoKeys = new List<EmoKey>();
    float idleH, idleS;
    bool idleApplied;

    AudioClip cachedClip;
    float[] cachedEnv;
    float cachedHop;
    float envRef;
    bool envLoaded;

    readonly List<Vector2> debugSegments = new List<Vector2>();
    public List<Vector2> DebugSegments { get { return debugSegments; } }
    public float[] DebugEnvelope { get; private set; }
    public float DebugEnvHop { get; private set; }
    public float DebugEnvRef { get; private set; }
    public float DebugRate { get; private set; }
    public string DebugInfo { get; private set; }

    public int EmotionKeyCount { get { return emoKeys.Count; } }
    public float EmotionKeyTime(int i) { return emoKeys[i].time; }
    public float EmotionKeyHappy(int i) { return emoKeys[i].happy; }
    public float EmotionKeySad(int i) { return emoKeys[i].sad; }

    public int KeyCount { get { return keys.Count; } }
    public float KeyTime(int i) { return keys[i].time; }
    public string KeySlot(int i) { return keys[i].slot; }

    public PoseParams FindParams(string n)
    {
        if (poseParams == null) return null;
        return poseParams.Find(x => x.name == n);
    }

    public bool HasDefaultPose { get { return defaultPose != null && defaultPose.Count > 0; } }

    public GameObject GetSampleRoot()
    {
        if (sampleRoot != null) return sampleRoot;
        Animator anim = GetComponentInParent<Animator>();
        if (anim != null) return anim.gameObject;

        // LipsyncGM may live on a controller while the animated prefab is spawned
        // below it (for example PixieCharacterController/ToyContainer/Character).
        // Prefer the descendant Animator so clip paths resolve against the rig.
        anim = GetComponentInChildren<Animator>(true);
        if (anim != null) return anim.gameObject;

        return gameObject;
    }

    static string RelPath(Transform t, Transform root)
    {
        string p = t.name;
        for (Transform c = t.parent; c != null && c != root; c = c.parent) p = c.name + "/" + p;
        return p;
    }

    public void CaptureDefaultPose()
    {
        Transform root = GetSampleRoot().transform;
        if (defaultPose == null) defaultPose = new List<PoseEntry>();
        defaultPose.Clear();
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == root) continue;
            defaultPose.Add(new PoseEntry
            {
                path = RelPath(t, root),
                pos = t.localPosition,
                rot = t.localRotation,
                scl = t.localScale
            });
        }
}

    public int RestoreDefaultPose()
    {
        if (!HasDefaultPose) return 0;
        Transform root = GetSampleRoot().transform;
        int n = 0;
        foreach (var e in defaultPose)
        {
            Transform t = root.Find(e.path);
            if (t == null) continue;
            t.localPosition = e.pos;
            t.localRotation = e.rot;
            t.localScale = e.scl;
            n++;
        }
        return n;
    }

    public float Duration { get { return duration; } }
    public bool IsPlaying { get { return playing; } }
    public bool HasBakedData { get { return bones != null && bones.Length > 0 && restPos != null && restPos.Length == bones.Length; } }

    public AudioClip GetAudioClip()
    {
        if (audioSource != null && audioSource.clip != null) return audioSource.clip;
        return audioClip;
    }

    public bool LoadTimeFileForAudio(AudioClip clip)
    {
        if (clip == null) return false;
#if UNITY_EDITOR
        string[] guids = AssetDatabase.FindAssets("t:TextAsset");
        string wanted = clip.name + ".lstime";
        string bestPath = null;
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.Equals(System.IO.Path.GetFileName(path), wanted, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(audioSource != null && audioSource.clip == clip ? AssetDatabase.GetAssetPath(clip) : null))
            {
                string audioPath = AssetDatabase.GetAssetPath(clip).Replace('\\', '/');
                string timePath = path.Replace('\\', '/');
                if (timePath.StartsWith(System.IO.Path.GetDirectoryName(audioPath).Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase))
                    bestPath = path;
            }
            if (bestPath == null) bestPath = path;
        }

        if (string.IsNullOrEmpty(bestPath)) return false;
        TextAsset match = AssetDatabase.LoadAssetAtPath<TextAsset>(bestPath);
        if (match == null) return false;
        timeFile = match;
        ClearTimelineState();
        return true;
#else
        return false;
#endif
    }

    public void ClearAudioCache()
    {
        cachedClip = null;
        cachedEnv = null;
    }

    static readonly Dictionary<string, string> Fallback = new Dictionary<string, string>
    {
        {"U", "O"}, {"O", "A"}, {"E", "A"}, {"I", "E"},
        {"FV", "BMP"}, {"DTNL", "E"}, {"Other", "DTNL"}
    };


    void Reset() { CreateDefaultSlots(); }

    static readonly string[][] DefaultSlotDefs =
    {
        new[] { "Rest",  "rest,neutral,idle,sil" },
        new[] { "A",     "a" },
        new[] { "E",     "e" },
        new[] { "I",     "i" },
        new[] { "O",     "o" },
        new[] { "U",     "u" },
        new[] { "BMP",   "bmp,b,m,p" },
        new[] { "FV",    "fv,f,v" },
        new[] { "DTNL",  "dtnl,d,t,n,l" },
        new[] { "Other", "other,ch,s,cg,x" },
        new[] { "Happy", "happy,smile,vui" },
        new[] { "Sad",   "sad,cry,buon" },
    };

    public void EnsureDefaultSlots()
    {
        if (slots == null) slots = new List<VisemeSlot>();
        foreach (var d in DefaultSlotDefs)
        {
            string nm = d[0];
            if (!slots.Exists(x => x.name == nm))
                slots.Add(new VisemeSlot { name = nm, keys = d[1] });
        }
    }

    public void CreateDefaultSlots()
    {
        slots = new List<VisemeSlot>();
        EnsureDefaultSlots();
    }

    public void SetEmotion(Emotion e, float intensityValue = -1f)
    {
        emotion = e;
        if (intensityValue >= 0f) emotionIntensity = Mathf.Clamp01(intensityValue);
    }


    void Start()
    {
        if (playOnStart || timeFile != null)
            Speak();
    }

    public void Speak()
    {
        BuildTimeline();
        if (duration <= 0f)
        {
            Debug.LogWarning("LipsyncGM: no usable timeline is available. " + DebugInfo, this);
            return;
        }
        if (!HasBakedData)
        {
            Debug.LogWarning("LipsyncGM: no baked pose data. Bake Poses in the Editor first.");
            return;
        }

        time = 0f;
        playing = true;
        audioStarted = false;
        audioWait = 0f;
        useAudioTime = false;

        AudioClip clip = GetAudioClip();
        if (audioSource != null && clip != null)
        {
            if (audioSource.clip != clip) audioSource.clip = clip;
            audioSource.Play();
            useAudioTime = true;
        }
    }

    public void Speak(string newText, float newSpeed)
    {
        text = newText;
        speed = newSpeed;
        Speak();
    }

    public void Speak(string newText, AudioClip clip)
    {
        text = newText;
        audioClip = clip;
        Speak();
    }

    public void Stop()
    {
        playing = false;
        if (audioSource != null && useAudioTime && audioSource.isPlaying) audioSource.Stop();
        useAudioTime = false;
        ResetPose();
    }

    void LateUpdate()
    {
        if (audioSource != null)
        {
            AudioClip sourceClip = audioSource.clip;
            bool sourceStarted = audioSource.isPlaying && !observedSourcePlaying;
            bool sourceClipChanged = sourceClip != observedSourceClip;
            observedSourceClip = sourceClip;
            observedSourcePlaying = audioSource.isPlaying;

            if (sourceClip != null)
            {
                audioClip = sourceClip;
                if (sourceClipChanged) ClearAudioCache();
                if (audioSource.isPlaying && (sourceStarted || sourceClipChanged))
                {
                    if (!LoadTimeFileForAudio(sourceClip))
                    {
                        playing = false;
                        useAudioTime = false;
                        ResetPose();
                        Debug.LogWarning("LipsyncGM: no matching .lstime found for AudioSource clip '" +
                                         sourceClip.name + "'. Lipsync was not started.", this);
                        return;
                    }
                    BuildTimeline();
                    if (duration > 0f && HasBakedData)
                    {
                        time = audioSource.time + audioOffset;
                        playing = true;
                        useAudioTime = true;
                        audioStarted = true;
                        audioWait = 0f;
                    }
                }
            }
        }

        if (!playing) { IdleEmotion(); return; }

        if (useAudioTime && audioSource != null)
        {
            if (audioSource.isPlaying)
            {
                audioStarted = true;
                time = audioSource.time + audioOffset;
            }
            else if (audioStarted) { EndOrLoop(); return; }
            else
            {
                audioWait += Time.deltaTime;
                if (audioWait > 0.5f) useAudioTime = false;
                return;
            }
        }
        else time += Time.deltaTime;

        if (time >= duration) { EndOrLoop(); return; }
        Evaluate(time);
    }

    void EndOrLoop()
    {
        if (loop)
        {
            time = 0f;
            audioStarted = false;
            audioWait = 0f;
            if (useAudioTime && audioSource != null) audioSource.Play();
            return;
        }
        Stop();
    }

    public void ResetPose()
    {
        if (!HasBakedData) return;
        for (int k = 0; k < bones.Length; k++)
        {
            if (bones[k] == null) continue;
            bones[k].localPosition = restPos[k];
            bones[k].localRotation = restRot[k];
            bones[k].localScale = restScl[k];
        }
    }

    public void Evaluate(float t)
    {
        if (!HasBakedData || keys.Count == 0) return;

        int n = keys.Count;
        Key a, b;
        float u = 0f;
        if (t <= keys[0].time) { a = b = keys[0]; }
        else if (t >= keys[n - 1].time) { a = b = keys[n - 1]; }
        else
        {
            int i = 0;
            while (i < n - 2 && keys[i + 1].time <= t) i++;
            a = keys[i]; b = keys[i + 1];
            u = Mathf.InverseLerp(a.time, b.time, t);
            u = u * u * (3f - 2f * u);
        }

        VisemeSlot sa = Resolve(a.slot);
        VisemeSlot sb = Resolve(b.slot);

        float wH, wS;
        EmotionAt(t, out wH, out wS);
        VisemeSlot hs = FindSlot("Happy");
        VisemeSlot ss = FindSlot("Sad");

        for (int k = 0; k < bones.Length; k++)
        {
            Transform bn = bones[k];
            if (bn == null) continue;

            Vector3 p0 = sa != null ? Vector3.LerpUnclamped(restPos[k], sa.pos[k], a.amp) : restPos[k];
            Vector3 p1 = sb != null ? Vector3.LerpUnclamped(restPos[k], sb.pos[k], b.amp) : restPos[k];
            Quaternion r0 = sa != null ? Quaternion.SlerpUnclamped(restRot[k], sa.rot[k], a.amp) : restRot[k];
            Quaternion r1 = sb != null ? Quaternion.SlerpUnclamped(restRot[k], sb.rot[k], b.amp) : restRot[k];
            Vector3 s0 = sa != null ? Vector3.LerpUnclamped(restScl[k], sa.scl[k], a.amp) : restScl[k];
            Vector3 s1 = sb != null ? Vector3.LerpUnclamped(restScl[k], sb.scl[k], b.amp) : restScl[k];

            Vector3 p = Vector3.Lerp(p0, p1, u);
            Quaternion r = Quaternion.Slerp(r0, r1, u);
            Vector3 s = Vector3.Lerp(s0, s1, u);

            bn.localPosition = Vector3.LerpUnclamped(restPos[k], p, intensity);
            bn.localRotation = Quaternion.SlerpUnclamped(restRot[k], r, intensity);
            bn.localScale = Vector3.LerpUnclamped(restScl[k], s, intensity);

            AddEmotion(k, bn, hs, wH);
            AddEmotion(k, bn, ss, wS);
        }
    }


    VisemeSlot FindSlot(string name)
    {
        if (!HasBakedData) return null;
        return slots.Find(x => x.name == name && x.clip != null && x.IsBaked(bones.Length));
    }

    void AddEmotion(int k, Transform bn, VisemeSlot es, float w)
    {
        if (es == null || w <= 0.0001f) return;
        bn.localPosition += (es.pos[k] - restPos[k]) * w;
        Quaternion delta = Quaternion.Inverse(restRot[k]) * es.rot[k];
        bn.localRotation = bn.localRotation * Quaternion.SlerpUnclamped(Quaternion.identity, delta, w);
        bn.localScale += (es.scl[k] - restScl[k]) * w;
    }

    void BaseWeights(out float h, out float sd)
    {
        h = emotion == Emotion.Happy ? emotionIntensity : 0f;
        sd = emotion == Emotion.Sad ? emotionIntensity : 0f;
    }

    void EmotionAt(float t, out float wH, out float wS)
    {
        float ph, ps;
        BaseWeights(out ph, out ps);
        for (int i = 0; i < emoKeys.Count; i++)
        {
            EmoKey e = emoKeys[i];
            if (t < e.time) break;
            float u = Mathf.Clamp01((t - e.time) / Mathf.Max(0.01f, emotionBlendTime));
            u = u * u * (3f - 2f * u);
            if (u >= 1f) { ph = e.happy; ps = e.sad; continue; }
            ph = Mathf.Lerp(ph, e.happy, u);
            ps = Mathf.Lerp(ps, e.sad, u);
            break;
        }
        wH = ph;
        wS = ps;
    }

    void IdleEmotion()
    {
        if (!applyEmotionWhenIdle || !HasBakedData) return;

        float th, ts;
        BaseWeights(out th, out ts);
        float k = 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.02f, emotionBlendTime * 0.4f));
        idleH = Mathf.Lerp(idleH, th, k);
        idleS = Mathf.Lerp(idleS, ts, k);

        bool active = idleH > 0.002f || idleS > 0.002f;
        if (!active && !idleApplied) return;

        ResetPose();
        VisemeSlot hs = FindSlot("Happy");
        VisemeSlot ss = FindSlot("Sad");
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] == null) continue;
            AddEmotion(i, bones[i], hs, idleH);
            AddEmotion(i, bones[i], ss, idleS);
        }
        idleApplied = active;
    }

    VisemeSlot Resolve(string name)
    {
        if (!HasBakedData) return null;
        VisemeSlot found;
        if (resolveCache.TryGetValue(name, out found)) return found;

        string cur = name;
        VisemeSlot result = null;
        for (int guard = 0; guard < 8 && cur != null; guard++)
        {
            if (cur == "Rest") break;
            string c = cur;
            VisemeSlot s = slots.Find(x => x.name == c && x.clip != null && x.IsBaked(bones.Length));
            if (s != null) { result = s; break; }
            string next;
            cur = Fallback.TryGetValue(cur, out next) ? next : null;
        }
        resolveCache[name] = result;
        return result;
    }


    float[] GetEnvelope(AudioClip clip)
    {
        if (cachedClip == clip && cachedEnv != null) return cachedEnv;
        try
        {
            if (clip.loadType == AudioClipLoadType.Streaming) return null;
            if (clip.loadState != AudioDataLoadState.Loaded) clip.LoadAudioData();

            int ch = clip.channels;
            int len = clip.samples;
            var data = new float[len * ch];
            if (!clip.GetData(data, 0)) return null;

            int hopS = Mathf.Max(1, Mathf.RoundToInt(clip.frequency * 0.01f));
            int n = len / hopS;
            if (n < 3) return null;

            var env = new float[n];
            for (int i = 0; i < n; i++)
            {
                double sum = 0.0;
                int s0 = i * hopS;
                for (int j = 0; j < hopS; j++)
                {
                    float m = 0f;
                    int idx = (s0 + j) * ch;
                    for (int c = 0; c < ch; c++) m += data[idx + c];
                    m /= ch;
                    sum += m * m;
                }
                env[i] = (float)Math.Sqrt(sum / hopS);
            }

            var sm = new float[n];
            for (int i = 0; i < n; i++)
            {
                float a = env[Mathf.Max(0, i - 1)];
                float b = env[i];
                float c = env[Mathf.Min(n - 1, i + 1)];
                sm[i] = (a + 2f * b + c) * 0.25f;
            }

            cachedClip = clip;
            cachedEnv = sm;
            cachedHop = hopS / (float)clip.frequency;
            return sm;
        }
        catch (Exception e)
        {
            Debug.LogWarning("LipsyncGM: could not read audio - " + e.Message);
            return null;
        }
    }

    static float Percentile(float[] arr, float p)
    {
        if (arr == null || arr.Length == 0) return 0f;
        var c = (float[])arr.Clone();
        Array.Sort(c);
        int i = Mathf.Clamp(Mathf.RoundToInt(p * (c.Length - 1)), 0, c.Length - 1);
        return c[i];
    }

    float EnvAt(float t)
    {
        if (cachedEnv == null || cachedHop <= 0f) return 0f;
        int c = (int)(t / cachedHop);
        int w = Mathf.Max(1, (int)(0.04f / cachedHop));
        float m = 0f;
        for (int i = c - w; i <= c + w; i++)
            if (i >= 0 && i < cachedEnv.Length && cachedEnv[i] > m) m = cachedEnv[i];
        return m;
    }

    List<Vector2> AnalyzeSpeech(AudioClip clip)
    {
        envLoaded = false;
        float[] env = GetEnvelope(clip);
        if (env == null)
        {
            DebugInfo = "Could not read audio data. Set the clip Load Type to Decompress On Load (not Streaming). Using a fixed speaking rate for lipsync.";
            return null;
        }

        float hop = cachedHop;
        float peak = 0f;
        foreach (float v in env) if (v > peak) peak = v;
        if (peak < 1e-5f)
        {
            DebugInfo = "Audio is nearly silent.";
            return null;
        }

        float thr = peak * Mathf.Pow(10f, silenceDb / 20f);
        float floorV = Percentile(env, 0.1f);
        if (floorV > 0f) thr = Mathf.Max(thr, floorV * 2.5f);
        thr = Mathf.Min(thr, peak * 0.3f);

        var raw = new List<Vector2>();
        int n = env.Length;
        int idx = 0;
        while (idx < n)
        {
            if (env[idx] > thr)
            {
                int j = idx;
                while (j < n && env[j] > thr) j++;
                raw.Add(new Vector2(idx * hop, j * hop));
                idx = j;
            }
            else idx++;
        }

        var merged = new List<Vector2>();
        foreach (var s in raw)
        {
            if (merged.Count > 0 && s.x - merged[merged.Count - 1].y < minSilence)
            {
                var l = merged[merged.Count - 1];
                l.y = s.y;
                merged[merged.Count - 1] = l;
            }
            else merged.Add(s);
        }

        var segs = new List<Vector2>();
        foreach (var s in merged) if (s.y - s.x >= 0.08f) segs.Add(s);
        if (segs.Count == 0)
        {
            DebugInfo = "No speech segments detected. Try lowering the silence threshold to a more negative dB value.";
            return null;
        }

        var vals = new List<float>();
        foreach (var s in segs)
        {
            int i0 = Mathf.Max(0, (int)(s.x / hop));
            int i1 = Mathf.Min(n - 1, (int)(s.y / hop));
            for (int i = i0; i <= i1; i++) vals.Add(env[i]);
        }
        envRef = Mathf.Max(1e-5f, Percentile(vals.ToArray(), 0.85f));
        envLoaded = true;

        DebugEnvelope = env;
        DebugEnvHop = hop;
        DebugEnvRef = envRef;
        debugSegments.AddRange(segs);
        return segs;
    }


    public void BuildTimeline()
    {
        AudioClip currentClip = GetAudioClip();
        if (timeFile == null && currentClip != null)
            LoadTimeFileForAudio(currentClip);
        if (timeFile != null)
        {
            BuildTimelineFromFile();
            return;
        }

        BuildTimelineFromInputs(text, currentClip);
    }

    public LipsyncTimeFileData GenerateTimeFileData(string inputText, AudioClip inputAudio)
    {
        BuildTimelineFromInputs(inputText, inputAudio);

        var data = new LipsyncTimeFileData
        {
            sourceText = inputText ?? "",
            sourceAudio = inputAudio != null ? inputAudio.name : "",
            duration = duration
        };
        foreach (var key in keys)
        {
            data.poses.Add(new LipsyncTimePose
            {
                time = key.time,
                pose = key.slot,
                amplitude = key.amp,
                importance = key.imp
            });
        }
        foreach (var emotionKey in emoKeys)
        {
            data.emotions.Add(new LipsyncTimeEmotion
            {
                time = emotionKey.time,
                happy = emotionKey.happy,
                sad = emotionKey.sad
            });
        }
        return data;
    }

    void BuildTimelineFromInputs(string inputText, AudioClip clip)
    {
        ClearTimelineState();

        List<EmoMark> marks;
        List<Word> words = ParseWords(inputText ?? "", emotionIntensity, out marks);
        if (words.Count == 0) return;

        var toks = new List<TTok>();
        var segRates = new List<float>();
        var gaps = new List<Vector2>();
        float restEnd, total;
        bool audioMode = false;

        List<Vector2> segs = clip != null ? AnalyzeSpeech(clip) : null;

        if (segs != null && segs.Count > 0)
        {
            AlignToAudio(words, segs, clip, toks, segRates, gaps, out restEnd, out total);
            audioMode = true;
        }
        else
        {
            AlignBySpeed(words, toks, segRates, gaps, out restEnd, out total);
        }

        BuildEmotionTrack(words, marks, total);

        int before = toks.Count;
        ReduceTokens(toks, segRates);
        AssembleKeys(toks, segRates, gaps, restEnd, total);

        int kept = 0;
        foreach (var tk in toks) if (!tk.dropped) kept++;
        string info = (audioMode ? "Audio: " + debugSegments.Count + " speech segments, " : "No audio: ") +
                      "rate ≈ " + DebugRate.ToString("0.0") + " syllables/s, kept " +
                      kept + "/" + before + " visemes (" + (before > 0 ? Mathf.RoundToInt(100f * kept / before) : 100) + "%)";
        DebugInfo = string.IsNullOrEmpty(DebugInfo) ? info : DebugInfo + "\n" + info;
    }

    void ClearTimelineState()
    {
        keys.Clear();
        emoKeys.Clear();
        resolveCache.Clear();
        debugSegments.Clear();
        DebugEnvelope = null;
        DebugEnvHop = 0f;
        DebugEnvRef = 0f;
        DebugRate = 0f;
        DebugInfo = "";
        duration = 0f;
        envLoaded = false;
    }

    void BuildTimelineFromFile()
    {
        ClearTimelineState();
        LipsyncTimeFileData data;
        try
        {
            data = JsonUtility.FromJson<LipsyncTimeFileData>(timeFile.text);
        }
        catch (Exception e)
        {
            DebugInfo = "Could not read .lstime: " + e.Message;
            Debug.LogWarning("LipsyncGM: " + DebugInfo, this);
            return;
        }

        if (data == null || data.version != 1 || data.poses == null || data.poses.Count == 0)
        {
            DebugInfo = "Invalid or empty .lstime file. Expected version 1 with at least one pose.";
            Debug.LogWarning("LipsyncGM: " + DebugInfo, this);
            return;
        }

        if (!string.IsNullOrEmpty(data.sourceText))
            text = data.sourceText;

        var orderedPoses = new List<LipsyncTimePose>(data.poses);
        orderedPoses.Sort((a, b) =>
        {
            float ta = a != null ? a.time : float.PositiveInfinity;
            float tb = b != null ? b.time : float.PositiveInfinity;
            return ta.CompareTo(tb);
        });
        int missingSlots = 0;
        float lastTime = 0f;
        foreach (var pose in orderedPoses)
        {
            if (pose == null || float.IsNaN(pose.time) || float.IsInfinity(pose.time) || string.IsNullOrEmpty(pose.pose))
                continue;
            float poseTime = Mathf.Max(0f, pose.time);
            float amplitude = float.IsNaN(pose.amplitude) || float.IsInfinity(pose.amplitude)
                ? 1f : Mathf.Clamp(pose.amplitude, 0f, 2f);
            float importance = float.IsNaN(pose.importance) || float.IsInfinity(pose.importance)
                ? 1f : pose.importance;
            keys.Add(new Key
            {
                time = poseTime,
                slot = pose.pose,
                imp = importance,
                amp = amplitude
            });
            lastTime = Mathf.Max(lastTime, poseTime);
            if (pose.pose != "Rest" && (slots == null || !slots.Exists(s => s != null && s.name == pose.pose)))
                missingSlots++;
        }

        if (keys.Count == 0)
        {
            DebugInfo = "The .lstime file has no usable pose keys.";
            Debug.LogWarning("LipsyncGM: " + DebugInfo, this);
            return;
        }

        if (data.emotions != null)
        {
            var orderedEmotions = new List<LipsyncTimeEmotion>(data.emotions);
            orderedEmotions.Sort((a, b) =>
            {
                float ta = a != null ? a.time : float.PositiveInfinity;
                float tb = b != null ? b.time : float.PositiveInfinity;
                return ta.CompareTo(tb);
            });
            foreach (var emotionKey in orderedEmotions)
            {
                if (emotionKey == null || float.IsNaN(emotionKey.time) || float.IsInfinity(emotionKey.time)) continue;
                emoKeys.Add(new EmoKey
                {
                    time = Mathf.Max(0f, emotionKey.time),
                    happy = float.IsNaN(emotionKey.happy) || float.IsInfinity(emotionKey.happy)
                        ? 0f : Mathf.Clamp01(emotionKey.happy),
                    sad = float.IsNaN(emotionKey.sad) || float.IsInfinity(emotionKey.sad)
                        ? 0f : Mathf.Clamp01(emotionKey.sad)
                });
            }
        }

        float fileDuration = float.IsNaN(data.duration) || float.IsInfinity(data.duration)
            ? 0f : Mathf.Max(0f, data.duration);
        duration = Mathf.Max(fileDuration, lastTime + 0.05f);
        DebugInfo = "Loaded .lstime: " + keys.Count + " poses, " + duration.ToString("0.00") + " s";
        if (missingSlots > 0)
            DebugInfo += "\n" + missingSlots + " pose slot(s) are not present on this LipsyncGM.";
    }

    void AlignBySpeed(List<Word> words, List<TTok> toks, List<float> segRates, List<Vector2> gaps,
                      out float restEnd, out float total)
    {
        float syl = 1f / Mathf.Max(0.5f, speed);
        float pauseScale = Mathf.Clamp(4f / speed, 0.4f, 2f);
        float t = 0.1f;
        int seg = 0;
        segRates.Add(speed);

        foreach (var w in words)
        {
            float d = syl * w.syl;
            w.start = t;
            PlaceTokens(w, t, d, seg, toks);
            t += d + wordGap;
            if (w.pauseAfter)
            {
                float p = w.pauseLen * pauseScale;
                gaps.Add(new Vector2(t, t + p));
                t += p;
                seg++;
                segRates.Add(speed);
            }
        }
        DebugRate = speed;
        restEnd = t + 0.12f;
        total = t + 0.24f;
    }

    void AlignToAudio(List<Word> words, List<Vector2> segs, AudioClip clip, List<TTok> toks,
                      List<float> segRates, List<Vector2> gaps, out float restEnd, out float total)
    {
        int n = words.Count;
        var cum = new float[n + 1];
        for (int i = 0; i < n; i++) cum[i + 1] = cum[i] + words[i].syl;
        float wTot = cum[n];

        float speechTotal = 0f;
        foreach (var s in segs) speechTotal += s.y - s.x;

        var startWord = new int[segs.Count + 1];
        startWord[segs.Count] = n;
        float speechBefore = 0f;
        for (int k = 1; k < segs.Count; k++)
        {
            speechBefore += segs[k - 1].y - segs[k - 1].x;
            float p = speechBefore / speechTotal * wTot;
            int best = startWord[k - 1];
            float bestCost = float.MaxValue;
            for (int b = startWord[k - 1]; b <= n; b++)
            {
                float cost = Mathf.Abs(cum[b] - p);
                if (b > 0 && b < n && words[b - 1].pauseAfter) cost *= 0.5f;
                if (cost < bestCost) { bestCost = cost; best = b; }
            }
            startWord[k] = best;
        }

        var active = new List<Vector2>();
        for (int k = 0; k < segs.Count; k++)
        {
            int w0 = startWord[k], w1 = startWord[k + 1];
            float wk = cum[w1] - cum[w0];
            float dk = segs[k].y - segs[k].x;
            segRates.Add(wk > 0f ? wk / dk : 0f);
            if (wk <= 0f) continue;

            active.Add(segs[k]);
            float t = segs[k].x;
            for (int i = w0; i < w1; i++)
            {
                float d = dk * words[i].syl / wk;
                words[i].start = t;
                PlaceTokens(words[i], t, d, k, toks);
                t += d;
            }
        }
        DebugRate = wTot / speechTotal;

        float cur = 0f;
        foreach (var a in active)
        {
            if (a.x - cur > 0.02f) gaps.Add(new Vector2(cur, a.x));
            cur = a.y;
        }
        if (clip.length - cur > 0.02f) gaps.Add(new Vector2(cur, clip.length));

        restEnd = clip.length;
        total = clip.length + 0.05f;
    }

    static void PlaceTokens(Word w, float t0, float d, int seg, List<TTok> outList)
    {
        float sum = 0f;
        foreach (var k in w.toks) sum += k.w;
        float t = t0;
        foreach (var k in w.toks)
        {
            float dur = d * k.w / sum;
            outList.Add(new TTok { time = t + dur * 0.5f, slot = k.slot, imp = k.imp, seg = seg });
            t += dur;
        }
    }

    float KeepRatio(float rate)
    {
        if (rate <= fastRate) return 1f;
        float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(fastRate, Mathf.Max(fastRate + 0.1f, veryFastRate), rate));
        return Mathf.Lerp(1f, minKeepRatio, t);
    }

    void ReduceTokens(List<TTok> toks, List<float> segRates)
    {
        int i = 0;
        while (i < toks.Count)
        {
            int seg = toks[i].seg;
            int j = i;
            while (j < toks.Count && toks[j].seg == seg) j++;

            float rate = seg < segRates.Count ? segRates[seg] : speed;
            int n = j - i;
            int keepN = Mathf.CeilToInt(KeepRatio(rate) * n);

            if (keepN < n)
            {
                var alive = new List<int>();
                for (int k = i; k < j; k++) alive.Add(k);

                while (alive.Count > keepN)
                {
                    int bestPos = -1;
                    float bestImp = 2f, bestGap = float.MaxValue;
                    for (int a = 0; a < alive.Count; a++)
                    {
                        TTok tk = toks[alive[a]];
                        if (tk.imp >= 0.99f) continue;
                        float prev = a > 0 ? toks[alive[a - 1]].time : tk.time - 0.2f;
                        float next = a < alive.Count - 1 ? toks[alive[a + 1]].time : tk.time + 0.2f;
                        float gap = next - prev;
                        bool better = tk.imp < bestImp - 1e-4f ||
                                      (Mathf.Abs(tk.imp - bestImp) <= 1e-4f && gap < bestGap);
                        if (better) { bestImp = tk.imp; bestGap = gap; bestPos = a; }
                    }
                    if (bestPos < 0) break;
                    toks[alive[bestPos]].dropped = true;
                    alive.RemoveAt(bestPos);
                }
            }
            i = j;
        }
    }

    void AssembleKeys(List<TTok> toks, List<float> segRates, List<Vector2> gaps, float restEnd, float total)
    {
        var raw = new List<Key>();
        raw.Add(new Key { time = 0f, slot = "Rest", imp = 0.1f, amp = 1f });

        foreach (var tk in toks)
        {
            if (tk.dropped) continue;

            float rate = tk.seg < segRates.Count ? segRates[tk.seg] : speed;
            float tFast = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(fastRate, Mathf.Max(fastRate + 0.1f, veryFastRate), rate));
            float amp = Mathf.Lerp(1f, fastAmplitude, tFast);

            if (envLoaded && tk.slot != "BMP" && tk.slot != "FV")
            {
                float g = Mathf.Clamp(EnvAt(tk.time) / envRef, 0.45f, 1.1f);
                amp *= Mathf.Lerp(1f, g, loudnessInfluence);
            }
            raw.Add(new Key { time = tk.time, slot = tk.slot, imp = tk.imp, amp = amp });
        }

        foreach (var g in gaps)
        {
            float len = g.y - g.x;
            if (len >= 0.2f)
            {
                float d = Mathf.Min(minKeyInterval, len * 0.4f);
                raw.Add(new Key { time = g.x + d, slot = "Rest", imp = 2f, amp = 1f });
                raw.Add(new Key { time = g.y - d, slot = "Rest", imp = 2f, amp = 1f });
            }
            else
            {
                raw.Add(new Key { time = g.x + len * 0.5f, slot = "Rest", imp = 2f, amp = 1f });
            }
        }
        raw.Add(new Key { time = restEnd, slot = "Rest", imp = 2f, amp = 1f });

        raw.Sort((x, y) => x.time.CompareTo(y.time));

        keys.Clear();
        foreach (var kk in raw)
        {
            Key k = kk;
            bool skip = false;
            while (keys.Count > 0 && k.time - keys[keys.Count - 1].time < minKeyInterval)
            {
                Key last = keys[keys.Count - 1];
                if (k.imp > last.imp) keys.RemoveAt(keys.Count - 1);
                else { skip = true; break; }
            }
            if (!skip) keys.Add(k);
        }

        duration = Mathf.Max(total, keys.Count > 0 ? keys[keys.Count - 1].time + 0.05f : 0f);
    }


    static bool IsVowel(char c)
    {
        return c == 'a' || c == 'e' || c == 'i' || c == 'o' || c == 'u' || c == 'y';
    }

    static int VowelRank(char c)
    {
        switch (c)
        {
            case 'a': return 3;
            case 'e':
            case 'o': return 2;
            case 'u': return 1;
            default: return 0;
        }
    }

    static int CountVowelRuns(string w)
    {
        int runs = 0; bool inRun = false;
        foreach (char c in w)
        {
            if (IsVowel(c)) { if (!inRun) runs++; inRun = true; }
            else inRun = false;
        }
        return runs;
    }

    static string Normalize(string s)
    {
        s = s.ToLowerInvariant().Replace('đ', 'd');
        string d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (char c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString();
    }

    static readonly System.Text.RegularExpressions.Regex TagRx =
        new System.Text.RegularExpressions.Regex(@"\[\s*([^\]\s]+)\s*([0-9]*\.?[0-9]+)?\s*\]");

    static bool TryEmotion(string tag, out Emotion emo)
    {
        string n = Normalize(tag);
        emo = Emotion.Neutral;
        switch (n)
        {
            case "happy": case "vui": case "smile": case "joy": emo = Emotion.Happy; return true;
            case "sad": case "buon": case "cry": emo = Emotion.Sad; return true;
            case "neutral": case "normal": case "none": case "reset": emo = Emotion.Neutral; return true;
        }
        return false;
    }

    static List<Word> ParseWords(string raw, float defIntensity, out List<EmoMark> marks)
    {
        marks = new List<EmoMark>();
        var words = new List<Word>();
        int pos = 0;
        foreach (System.Text.RegularExpressions.Match m in TagRx.Matches(raw))
        {
            Emotion emo;
            if (!TryEmotion(m.Groups[1].Value, out emo)) continue;
            ParseChunk(raw.Substring(pos, m.Index - pos), words);

            float inten = defIntensity;
            if (m.Groups[2].Success)
            {
                float v;
                if (float.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) inten = v;
            }
            marks.Add(new EmoMark { wordIndex = words.Count, emo = emo, intensity = Mathf.Clamp01(inten) });
            pos = m.Index + m.Length;
        }
        ParseChunk(raw.Substring(pos), words);
        return words;
    }

    static void ParseChunk(string raw, List<Word> words)
    {
        string s = Normalize(raw);
        var sb = new StringBuilder();

        for (int i = 0; i <= s.Length; i++)
        {
            char c = i < s.Length ? s[i] : ' ';
            if (char.IsLetter(c)) { sb.Append(c); continue; }

            if (sb.Length > 0)
            {
                string wt = sb.ToString();
                sb.Length = 0;
                List<Tok> toks = Tokenize(wt);
                if (toks.Count > 0)
                    words.Add(new Word { text = wt, toks = toks, syl = Mathf.Max(1, CountVowelRuns(wt)) });
            }

            float pause = 0f;
            if (c == ',' || c == ';' || c == ':') pause = 0.2f;
            else if (c == '.' || c == '!' || c == '?' || c == '\n') pause = 0.4f;
            if (pause > 0f && words.Count > 0)
            {
                Word last = words[words.Count - 1];
                last.pauseAfter = true;
                last.pauseLen = Mathf.Max(last.pauseLen, pause);
            }
        }
    }

    void BuildEmotionTrack(List<Word> words, List<EmoMark> marks, float total)
    {
        float lastT = 0f;
        foreach (var m in marks)
        {
            float t = m.wordIndex < words.Count ? Mathf.Max(0f, words[m.wordIndex].start - 0.1f) : total;
            if (t < lastT) t = lastT;
            lastT = t;
            emoKeys.Add(new EmoKey
            {
                time = t,
                happy = m.emo == Emotion.Happy ? m.intensity : 0f,
                sad = m.emo == Emotion.Sad ? m.intensity : 0f
            });
        }
    }

    static void AddTok(List<Tok> list, string slot, float w, float imp, bool vowel, int rank)
    {
        if (list.Count > 0 && list[list.Count - 1].slot == slot)
        {
            Tok last = list[list.Count - 1];
            last.w += w * 0.5f;
            last.imp = Mathf.Max(last.imp, imp);
            last.vowel |= vowel;
            last.rank = Mathf.Max(last.rank, rank);
            list[list.Count - 1] = last;
        }
        else list.Add(new Tok { slot = slot, w = w, imp = imp, vowel = vowel, rank = rank });
    }

    static List<Tok> Tokenize(string w)
    {
        var r = new List<Tok>();
        bool seenV = false;
        int i = 0;
        while (i < w.Length)
        {
            string two = i + 1 < w.Length ? w.Substring(i, 2) : "";
            string three = i + 2 < w.Length ? w.Substring(i, 3) : "";

            if (!seenV)
            {
                if (three == "ngh") { AddTok(r, "Other", 0.3f, 0.2f, false, 0); i += 3; continue; }
                if (two == "ph") { AddTok(r, "FV", 0.4f, 0.8f, false, 0); i += 2; continue; }
                if (two == "qu") { AddTok(r, "U", 0.5f, 0.4f, false, 0); i += 2; continue; }
                if (two == "th" || two == "tr") { AddTok(r, "DTNL", 0.35f, 0.35f, false, 0); i += 2; continue; }
                if (two == "ch" || two == "kh" || two == "gh" || two == "ng" || two == "nh")
                { AddTok(r, "Other", 0.3f, 0.2f, false, 0); i += 2; continue; }
                if (two == "gi" && i + 2 < w.Length && IsVowel(w[i + 2]))
                { AddTok(r, "Other", 0.3f, 0.2f, false, 0); i += 2; continue; }
            }

            char c = w[i];
            switch (c)
            {
                case 'a': AddTok(r, "A", 1f, 1f, true, VowelRank(c)); seenV = true; break;
                case 'e': AddTok(r, "E", 1f, 1f, true, VowelRank(c)); seenV = true; break;
                case 'i':
                case 'y': AddTok(r, "I", 1f, 1f, true, VowelRank(c)); seenV = true; break;
                case 'o': AddTok(r, "O", 1f, 1f, true, VowelRank(c)); seenV = true; break;
                case 'u': AddTok(r, "U", 1f, 1f, true, VowelRank(c)); seenV = true; break;
                default:
                    if (seenV)
                    {
                        if (c == 'm' || c == 'p') AddTok(r, "BMP", 0.35f, 0.9f, false, 0);
                    }
                    else
                    {
                        if (c == 'b' || c == 'm' || c == 'p') AddTok(r, "BMP", 0.4f, 0.95f, false, 0);
                        else if (c == 'v' || c == 'f') AddTok(r, "FV", 0.4f, 0.8f, false, 0);
                        else if (c == 'd' || c == 't' || c == 'n' || c == 'l') AddTok(r, "DTNL", 0.35f, 0.35f, false, 0);
                        else AddTok(r, "Other", 0.3f, 0.2f, false, 0);
                    }
                    break;
            }
            i++;
        }

        int best = -1, bestRank = -1;
        for (int k = 0; k < r.Count; k++)
            if (r[k].vowel && r[k].rank > bestRank) { best = k; bestRank = r[k].rank; }
        for (int k = 0; k < r.Count; k++)
        {
            if (!r[k].vowel) continue;
            Tok t = r[k];
            if (k == best) { t.imp = 1f; t.w = 1f; }
            else { t.imp = 0.5f; t.w = 0.5f; }
            r[k] = t;
        }
        return r;
    }



#if UNITY_EDITOR

    class PoseData
    {
        public Vector3[] pos; public Quaternion[] rot; public Vector3[] scl;
    }

    static PoseData Capture(Transform[] all)
    {
        var p = new PoseData
        {
            pos = new Vector3[all.Length],
            rot = new Quaternion[all.Length],
            scl = new Vector3[all.Length]
        };
        for (int i = 0; i < all.Length; i++)
        {
            p.pos[i] = all[i].localPosition;
            p.rot[i] = all[i].localRotation;
            p.scl[i] = all[i].localScale;
        }
        return p;
    }

    static void ApplyPose(Transform[] all, PoseData p)
    {
        for (int i = 0; i < all.Length; i++)
        {
            all[i].localPosition = p.pos[i];
            all[i].localRotation = p.rot[i];
            all[i].localScale = p.scl[i];
        }
    }

    static bool Differs(PoseData a, PoseData b, int i)
    {
        if ((a.pos[i] - b.pos[i]).sqrMagnitude > 1e-10f) return true;
        if ((a.scl[i] - b.scl[i]).sqrMagnitude > 1e-10f) return true;
        if (Quaternion.Angle(a.rot[i], b.rot[i]) > 0.01f) return true;
        return false;
    }

    [ContextMenu("Bake Poses")]
    public void Bake()
    {
        GameObject root = GetSampleRoot();
        if (HasDefaultPose) RestoreDefaultPose(); else CaptureDefaultPose();

        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        int N = all.Length;
        PoseData init = Capture(all);

        var poses = new Dictionary<VisemeSlot, PoseData>();
        foreach (var s in slots)
        {
            if (s.clip == null) continue;
            s.clip.SampleAnimation(root, s.sampleTime);
            poses[s] = Capture(all);
            ApplyPose(all, init);
        }

        if (poses.Count == 0)
        {
            Debug.LogError("LipsyncGM: no animation clips are assigned to the viseme slots.");
            return;
        }

        PoseData restPose = init;
        bool restFromClip = false;
        foreach (var s in slots)
        {
            if (s.name == "Rest" && s.clip != null && poses.ContainsKey(s))
            { restPose = poses[s]; restFromClip = true; break; }
        }

        PoseData reference = restPose;
        if (!restFromClip)
        {
            foreach (var kv in poses) { reference = kv.Value; break; }
        }

        var chosen = new HashSet<Transform>();
        foreach (var mb in mouthBones)
            if (mb != null && mb.bone != null && mb.role != MouthRole.Ignore) chosen.Add(mb.bone);

        var idx = new List<int>();
        for (int i = 0; i < N; i++)
        {
            if (all[i] == root.transform) continue;
            if (chosen.Count > 0)
            {
                if (!chosen.Contains(all[i])) continue;
                idx.Add(i);
                continue;
            }
            if (mouthRoot != null && !(all[i] == mouthRoot || all[i].IsChildOf(mouthRoot))) continue;

            bool variable = false;
            foreach (var p in poses.Values)
                if (Differs(reference, p, i)) { variable = true; break; }
            if (variable) idx.Add(i);
        }

        if (chosen.Count > 0)
        {
            var lost = new StringBuilder();
            int lostN = 0;
            foreach (var c in chosen)
                if (Array.IndexOf(all, c) < 0) { lostN++; lost.Append(c.name).Append(", "); }
            if (lostN > 0)
                Debug.LogWarning("LipsyncGM: " + lostN + " bones are outside sampleRoot and cannot be baked: " + lost);
        }

        int M = idx.Count;
        bones = new Transform[M];
        restPos = new Vector3[M];
        restRot = new Quaternion[M];
        restScl = new Vector3[M];
        for (int j = 0; j < M; j++)
        {
            int i = idx[j];
            bones[j] = all[i];
            restPos[j] = restPose.pos[i];
            restRot[j] = restPose.rot[i];
            restScl[j] = restPose.scl[i];
        }

        foreach (var s in slots)
        {
            PoseData p;
            if (poses.TryGetValue(s, out p))
            {
                s.pos = new Vector3[M]; s.rot = new Quaternion[M]; s.scl = new Vector3[M];
                for (int j = 0; j < M; j++)
                {
                    s.pos[j] = p.pos[idx[j]];
                    s.rot[j] = p.rot[idx[j]];
                    s.scl[j] = p.scl[idx[j]];
                }
            }
            else { s.pos = null; s.rot = null; s.scl = null; }
        }

        ApplyPose(all, init);
        resolveCache.Clear();
        EditorUtility.SetDirty(this);
        if (!Application.isPlaying)
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);

        var names = new StringBuilder();
        for (int j = 0; j < M; j++) names.Append(bones[j].name).Append(j < M - 1 ? ", " : "");
        Debug.Log("LipsyncGM: baked " + poses.Count + " poses for " + M + " mouth bones: " + names);
        if (M == 0)
            Debug.LogWarning("LipsyncGM: no bones changed between poses. Check that the clip paths match the character hierarchy.");
    }

#endif

}
