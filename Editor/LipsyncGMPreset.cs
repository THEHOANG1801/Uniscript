using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Preset file for LipsyncGM (*.lipsync).
/// A preset stores everything needed to reuse a lipsync setup on other characters that share the same rig:
///   - the mouth bone set (paths relative to the character's sample root, with roles) and the manual lip ring order,
///   - the .anim clip of every pose (GUID + path + name, so it survives moving the file),
///   - parameters of the component, but ONLY the ones that differ from the component defaults,
///   - pose-suggestion parameter overrides, but ONLY the ones that differ from the script defaults.
/// Values that were never changed are not written to the file.
/// Place this file in an Editor folder.
/// </summary>
public static class LipsyncGMPreset
{
    // ------------------------------------------------------------------ file format

    [Serializable] public class NameValue { public string name; public string value; }
    [Serializable] public class BoneEntry { public string path; public string role; }
    [Serializable] public class PoseEntry { public string name; public string clipGuid; public string clipPath; public string clipName; }
    [Serializable]
    public class ParamEntry
    {
        public string name;
        public float jaw, wide, round, press, fv, smile, tUp, tBack, tTip;
    }

    [Serializable]
    public class PresetData
    {
        public int version = 1;
        public string rig;                                              // informational: name of the sample root
        public List<BoneEntry> bones = new List<BoneEntry>();           // mouth bone set
        public string mouthRoot;                                        // optional
        public List<string> lipRing = new List<string>();               // optional manual ring order
        public List<PoseEntry> poses = new List<PoseEntry>();           // .anim clip per pose
        public List<NameValue> poseOptions = new List<NameValue>();     // only non-default: "<pose>.sampleTime", "<pose>.keys"
        public List<ParamEntry> poseParams = new List<ParamEntry>();    // only pose parameters changed from the defaults
        public List<NameValue> settings = new List<NameValue>();        // only component parameters changed from the defaults
    }

    public class ApplyOptions
    {
        public bool bones = true;
        public bool poses = true;
        public bool poseParams = true;
        public bool settings = true;
        public bool resetUnlisted = true;   // anything not stored in the preset goes back to its default
        public bool bake = true;
    }

    // ------------------------------------------------------------------ settings discovery (reflection)

    // fields that are never part of a preset (scene references, runtime data, per-character content)
    static readonly HashSet<string> SkipFields = new HashSet<string>
    {
        "sampleRoot", "mouthRoot", "mouthBones", "slots", "text", "audioClip", "audioSource",
        "poseParams", "lipRing", "bones", "restPos", "restRot", "restScl", "defaultPose"
    };

    class Setting
    {
        public string name;
        public FieldInfo outer;
        public FieldInfo inner;   // not null for "suggest.*"

        public Type ValueType { get { return (inner ?? outer).FieldType; } }

        public object Get(object comp)
        {
            object o = outer.GetValue(comp);
            return inner == null ? o : inner.GetValue(o);
        }

        public void Set(object comp, object v)
        {
            if (inner == null) { outer.SetValue(comp, v); return; }
            object o = outer.GetValue(comp);
            inner.SetValue(o, v);
        }
    }

    static bool Supported(Type t)
    {
        return t == typeof(float) || t == typeof(int) || t == typeof(bool) || t == typeof(string) ||
               t.IsEnum || t == typeof(Vector2) || t == typeof(Vector3);
    }

    static List<Setting> DiscoverSettings()
    {
        var res = new List<Setting>();
        foreach (FieldInfo f in typeof(LipsyncGM).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (SkipFields.Contains(f.Name)) continue;
            if (f.IsDefined(typeof(HideInInspector), true) || f.IsDefined(typeof(NonSerializedAttribute), true)) continue;

            if (f.Name == "suggest")
            {
                foreach (FieldInfo g in f.FieldType.GetFields(BindingFlags.Public | BindingFlags.Instance))
                    if (Supported(g.FieldType))
                        res.Add(new Setting { name = "suggest." + g.Name, outer = f, inner = g });
                continue;
            }
            if (Supported(f.FieldType)) res.Add(new Setting { name = f.Name, outer = f });
        }
        return res;
    }

    static string F(float v) { return v.ToString("R", CultureInfo.InvariantCulture); }

    static string ToStr(object v)
    {
        if (v == null) return "";
        if (v is float) return F((float)v);
        if (v is int) return ((int)v).ToString(CultureInfo.InvariantCulture);
        if (v is bool) return (bool)v ? "true" : "false";
        if (v is Vector3) { var x = (Vector3)v; return F(x.x) + "," + F(x.y) + "," + F(x.z); }
        if (v is Vector2) { var x = (Vector2)v; return F(x.x) + "," + F(x.y); }
        return v.ToString();   // string, enum
    }

    static bool TryParse(Type t, string s, out object val)
    {
        val = null;
        try
        {
            if (t == typeof(float)) { val = float.Parse(s, CultureInfo.InvariantCulture); return true; }
            if (t == typeof(int)) { val = int.Parse(s, CultureInfo.InvariantCulture); return true; }
            if (t == typeof(bool)) { val = s == "true" || s == "True" || s == "1"; return true; }
            if (t == typeof(string)) { val = s ?? ""; return true; }
            if (t.IsEnum) { val = Enum.Parse(t, s); return true; }
            if (t == typeof(Vector3))
            {
                string[] p = s.Split(',');
                val = new Vector3(float.Parse(p[0], CultureInfo.InvariantCulture),
                                  float.Parse(p[1], CultureInfo.InvariantCulture),
                                  float.Parse(p[2], CultureInfo.InvariantCulture));
                return true;
            }
            if (t == typeof(Vector2))
            {
                string[] p = s.Split(',');
                val = new Vector2(float.Parse(p[0], CultureInfo.InvariantCulture),
                                  float.Parse(p[1], CultureInfo.InvariantCulture));
                return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    static bool SameValue(object a, object b)
    {
        if (a is string || b is string) return ((a as string) ?? "") == ((b as string) ?? "");
        if (a == null || b == null) return a == b;
        if (a is float) return Mathf.Abs((float)a - (float)b) < 1e-5f;
        if (a is Vector3) return ((Vector3)a - (Vector3)b).sqrMagnitude < 1e-10f;
        if (a is Vector2) return ((Vector2)a - (Vector2)b).sqrMagnitude < 1e-10f;
        return a.Equals(b);
    }

    // ------------------------------------------------------------------ defaults

    /// <summary>Temporary component holding the default values (never shown, always destroyed).</summary>
    static LipsyncGM MakeDefaults(out GameObject holder)
    {
        holder = new GameObject("__LipsyncGM_Defaults") { hideFlags = HideFlags.HideAndDontSave };
        return holder.AddComponent<LipsyncGM>();
    }

    static Type FindType(string name)
    {
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type t = null;
            try { t = a.GetType(name); } catch (Exception) { }
            if (t != null) return t;
        }
        return null;
    }

    /// <summary>Script default of a pose parameter set (read from the pose suggester through reflection so it never goes stale).</summary>
    static ParamEntry GetDefaultParams(string poseName)
    {
        try
        {
            Type t = FindType("LipSyncPoseSuggester");
            if (t == null) return null;
            MethodInfo m = t.GetMethod("GetDefaultParams", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
            if (m == null) return null;
            object r = m.Invoke(null, new object[] { poseName });
            if (r == null) return null;

            var e = new ParamEntry { name = poseName };
            Type rt = r.GetType();
            foreach (string fn in new[] { "jaw", "wide", "round", "press", "fv", "smile", "tUp", "tBack", "tTip" })
            {
                FieldInfo fi = rt.GetField(fn);
                if (fi == null) return null;
                typeof(ParamEntry).GetField(fn).SetValue(e, fi.GetValue(r));
            }
            return e;
        }
        catch (Exception) { return null; }
    }

    static bool SameParams(ParamEntry a, LipsyncGM.PoseParams b)
    {
        return Mathf.Abs(a.jaw - b.jaw) < 1e-4f && Mathf.Abs(a.wide - b.wide) < 1e-4f && Mathf.Abs(a.round - b.round) < 1e-4f &&
               Mathf.Abs(a.press - b.press) < 1e-4f && Mathf.Abs(a.fv - b.fv) < 1e-4f && Mathf.Abs(a.smile - b.smile) < 1e-4f &&
               Mathf.Abs(a.tUp - b.tUp) < 1e-4f && Mathf.Abs(a.tBack - b.tBack) < 1e-4f && Mathf.Abs(a.tTip - b.tTip) < 1e-4f;
    }

    // ------------------------------------------------------------------ paths / clips

    static string RelPath(Transform t, Transform root)
    {
        string p = t.name;
        for (Transform c = t.parent; c != null && c != root; c = c.parent) p = c.name + "/" + p;
        return p;
    }

    /// <summary>Find a bone by path under the root. Falls back to the unique / best suffix match by name.</summary>
    static Transform ResolveBone(Transform root, string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        Transform direct = root.Find(path);
        if (direct != null) return direct;

        string[] parts = path.Split('/');
        string leaf = parts[parts.Length - 1];
        Transform best = null;
        int bestScore = 0;
        bool tie = false;
        foreach (Transform c in root.GetComponentsInChildren<Transform>(true))
        {
            if (c == root || c.name != leaf) continue;
            int score = 0;
            Transform cur = c;
            for (int i = parts.Length - 1; i >= 0 && cur != null && cur != root; i--, cur = cur.parent)
            {
                if (cur.name != parts[i]) break;
                score++;
            }
            if (score > bestScore) { best = c; bestScore = score; tie = false; }
            else if (score == bestScore) tie = true;
        }
        return tie ? null : best;
    }

    static Transform ResolvePresetRoot(LipsyncGM target, PresetData data)
    {
        if (target.sampleRoot != null) return target.sampleRoot.transform;

        Transform best = null;
        int bestScore = int.MinValue;
        Transform[] candidates = target.GetComponentsInChildren<Transform>(true);
        foreach (Transform candidate in candidates)
        {
            int directMatches = 0;
            int resolvedMatches = 0;
            foreach (BoneEntry bone in data.bones)
            {
                if (string.IsNullOrEmpty(bone.path)) continue;
                if (candidate.Find(bone.path) != null) directMatches++;
                if (ResolveBone(candidate, bone.path) != null) resolvedMatches++;
            }

            bool rigNameMatch = !string.IsNullOrEmpty(data.rig) &&
                (string.Equals(candidate.name, data.rig, StringComparison.OrdinalIgnoreCase) ||
                 candidate.name.StartsWith(data.rig + "(", StringComparison.OrdinalIgnoreCase));
            if (resolvedMatches == 0 && !rigNameMatch) continue;

            int score = directMatches * 100 + resolvedMatches * 10 + (rigNameMatch ? 10000 : 0);
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }

        if (best != null) return best;
        Animator childAnimator = target.GetComponentInChildren<Animator>(true);
        if (childAnimator != null) return childAnimator.transform;
        return target.GetSampleRoot().transform;
    }

    static AnimationClip LoadClipAt(string assetPath, string clipName)
    {
        if (string.IsNullOrEmpty(assetPath)) return null;
        if (assetPath.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);

        foreach (UnityEngine.Object o in AssetDatabase.LoadAllAssetsAtPath(assetPath))   // clip inside a model file
        {
            var c = o as AnimationClip;
            if (c != null && !c.name.StartsWith("__preview__") && (string.IsNullOrEmpty(clipName) || c.name == clipName)) return c;
        }
        return null;
    }

    static AnimationClip ResolveClip(PoseEntry e)
    {
        AnimationClip clip = null;
        if (!string.IsNullOrEmpty(e.clipGuid))
            clip = LoadClipAt(AssetDatabase.GUIDToAssetPath(e.clipGuid), e.clipName);
        if (clip == null) clip = LoadClipAt(e.clipPath, e.clipName);

        if (clip == null && !string.IsNullOrEmpty(e.clipName))   // moved to another project / folder: look by name
        {
            string folder = string.IsNullOrEmpty(e.clipPath) ? "" : Path.GetDirectoryName(e.clipPath).Replace('\\', '/');
            AnimationClip any = null;
            foreach (string g in AssetDatabase.FindAssets(e.clipName + " t:AnimationClip"))
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                AnimationClip c = LoadClipAt(p, e.clipName);
                if (c == null || c.name != e.clipName) continue;
                if (folder.Length > 0 && p.StartsWith(folder, StringComparison.Ordinal)) return c;
                if (any == null) any = c;
            }
            clip = any;
        }
        return clip;
    }

    // ------------------------------------------------------------------ capture (component -> preset)

    public static PresetData Capture(LipsyncGM t)
    {
        var d = new PresetData();
        Transform root = t.GetSampleRoot().transform;
        d.rig = root.name.Replace("(Clone)", "").Trim();

        GameObject holder = null;
        try
        {
            LipsyncGM def = MakeDefaults(out holder);

            // bones
            foreach (var mb in t.mouthBones)
                if (mb != null && mb.bone != null && mb.bone != root)
                    d.bones.Add(new BoneEntry { path = RelPath(mb.bone, root), role = mb.role.ToString() });
            if (t.mouthRoot != null && t.mouthRoot != root) d.mouthRoot = RelPath(t.mouthRoot, root);
            if (t.lipRing != null)
                foreach (var r in t.lipRing)
                    if (r != null && r != root) d.lipRing.Add(RelPath(r, root));

            // pose clips (+ options that differ from default)
            var defKeys = new Dictionary<string, string>();
            foreach (var s in def.slots) defKeys[s.name] = s.keys;

            foreach (var s in t.slots)
            {
                if (s == null || s.clip == null) continue;
                string path = AssetDatabase.GetAssetPath(s.clip);
                d.poses.Add(new PoseEntry
                {
                    name = s.name,
                    clipGuid = AssetDatabase.AssetPathToGUID(path),
                    clipPath = path,
                    clipName = s.clip.name
                });
                if (Mathf.Abs(s.sampleTime) > 1e-5f)
                    d.poseOptions.Add(new NameValue { name = s.name + ".sampleTime", value = F(s.sampleTime) });

                string dk;
                bool hasDefault = defKeys.TryGetValue(s.name, out dk);
                if (!string.IsNullOrEmpty(s.keys) && (!hasDefault || s.keys != dk))
                    d.poseOptions.Add(new NameValue { name = s.name + ".keys", value = s.keys });
            }

            // pose parameter overrides that really differ from the script defaults
            if (t.poseParams != null)
            {
                foreach (var p in t.poseParams)
                {
                    if (p == null || string.IsNullOrEmpty(p.name)) continue;
                    ParamEntry dp = GetDefaultParams(p.name);
                    if (dp != null && SameParams(dp, p)) continue;
                    d.poseParams.Add(new ParamEntry
                    {
                        name = p.name, jaw = p.jaw, wide = p.wide, round = p.round, press = p.press,
                        fv = p.fv, smile = p.smile, tUp = p.tUp, tBack = p.tBack, tTip = p.tTip
                    });
                }
            }

            // component parameters that differ from the component defaults
            foreach (Setting s in DiscoverSettings())
            {
                object cur = s.Get(t);
                object dv = s.Get(def);
                if (!SameValue(cur, dv)) d.settings.Add(new NameValue { name = s.name, value = ToStr(cur) });
            }
        }
        finally
        {
            if (holder != null) UnityEngine.Object.DestroyImmediate(holder);
        }
        return d;
    }

    public static string Summary(PresetData d)
    {
        return "Bones: " + d.bones.Count + "   Pose clips: " + d.poses.Count +
               "   Changed parameters: " + d.settings.Count + "   Pose parameter overrides: " + d.poseParams.Count +
               (string.IsNullOrEmpty(d.rig) ? "" : "\nRig: " + d.rig);
    }

    // ------------------------------------------------------------------ apply (preset -> component)

    static void MarkDirty(UnityEngine.Object o)
    {
        EditorUtility.SetDirty(o);
        if (!Application.isPlaying && PrefabUtility.IsPartOfPrefabInstance(o))
            PrefabUtility.RecordPrefabInstancePropertyModifications(o);
    }

    static NameValue FindNV(List<NameValue> list, string name)
    {
        return list.Find(x => x.name == name);
    }

    public static string Apply(LipsyncGM t, PresetData d, ApplyOptions o)
    {
        var sb = new StringBuilder();
        Undo.RecordObject(t, "Load Lipsync Preset");
        Transform root = ResolvePresetRoot(t, d);
        if (t.sampleRoot == null && root != t.transform)
        {
            t.sampleRoot = root.gameObject;
            sb.AppendLine("Sample Root: found child rig '" + root.name + "'.");
        }

        GameObject holder = null;
        try
        {
            LipsyncGM def = MakeDefaults(out holder);

            // ---- bones
            if (o.bones)
            {
                var list = new List<LipsyncGM.MouthBone>();
                var missing = new List<string>();
                foreach (BoneEntry b in d.bones)
                {
                    Transform tr = ResolveBone(root, b.path);
                    if (tr == null) { missing.Add(b.path); continue; }
                    LipsyncGM.MouthRole role;
                    if (!TryParseRole(b.role, out role)) role = LipsyncGM.MouthRole.Auto;
                    list.Add(new LipsyncGM.MouthBone { bone = tr, role = role });
                }
                t.mouthBones = list;
                t.mouthRoot = string.IsNullOrEmpty(d.mouthRoot) ? null : ResolveBone(root, d.mouthRoot);

                var ring = new List<Transform>();
                foreach (string rp in d.lipRing)
                {
                    Transform tr = ResolveBone(root, rp);
                    if (tr != null) ring.Add(tr);
                }
                t.lipRing = ring.Count >= 3 ? ring : new List<Transform>();

                sb.AppendLine("Bones: " + list.Count + "/" + d.bones.Count + " applied" + (ring.Count >= 3 ? ", lip ring order restored" : ""));
                if (missing.Count > 0)
                    sb.AppendLine("  Missing on this character (" + missing.Count + "): " + string.Join(", ", missing.GetRange(0, Mathf.Min(6, missing.Count)).ToArray()) + (missing.Count > 6 ? " ..." : ""));
            }

            // ---- pose clips
            if (o.poses)
            {
                t.EnsureDefaultSlots();
                var defKeys = new Dictionary<string, string>();
                foreach (var s in def.slots) defKeys[s.name] = s.keys;

                var inPreset = new HashSet<string>();
                var missingClips = new List<string>();
                int applied = 0;
                foreach (PoseEntry e in d.poses)
                {
                    inPreset.Add(e.name);
                    AnimationClip clip = ResolveClip(e);
                    if (clip == null) { missingClips.Add(e.name); continue; }

                    LipsyncGM.VisemeSlot slot = t.slots.Find(x => x.name == e.name);
                    if (slot == null)
                    {
                        slot = new LipsyncGM.VisemeSlot { name = e.name, keys = e.name.ToLowerInvariant() };
                        t.slots.Add(slot);
                    }
                    slot.clip = clip;

                    NameValue st = FindNV(d.poseOptions, e.name + ".sampleTime");
                    float stv;
                    slot.sampleTime = st != null && float.TryParse(st.value, NumberStyles.Float, CultureInfo.InvariantCulture, out stv) ? stv : 0f;

                    NameValue kv = FindNV(d.poseOptions, e.name + ".keys");
                    string dk;
                    if (kv != null) slot.keys = kv.value;
                    else if (defKeys.TryGetValue(e.name, out dk)) slot.keys = dk;
                    applied++;
                }

                if (o.resetUnlisted)
                    foreach (var s in t.slots)
                        if (!inPreset.Contains(s.name)) s.clip = null;   // the preset defines the complete pose list

                sb.AppendLine("Pose clips: " + applied + "/" + d.poses.Count + " applied");
                if (missingClips.Count > 0)
                    sb.AppendLine("  Clip not found for: " + string.Join(", ", missingClips.ToArray()));
            }

            // ---- pose parameter overrides
            if (o.poseParams)
            {
                if (t.poseParams == null) t.poseParams = new List<LipsyncGM.PoseParams>();
                if (o.resetUnlisted) t.poseParams.Clear();
                foreach (ParamEntry p in d.poseParams)
                {
                    t.poseParams.RemoveAll(x => x.name == p.name);
                    t.poseParams.Add(new LipsyncGM.PoseParams
                    {
                        name = p.name, jaw = p.jaw, wide = p.wide, round = p.round, press = p.press,
                        fv = p.fv, smile = p.smile, tUp = p.tUp, tBack = p.tBack, tTip = p.tTip
                    });
                }
                sb.AppendLine("Pose parameter overrides: " + d.poseParams.Count);
            }

            // ---- component parameters
            if (o.settings)
            {
                int set = 0, reset = 0;
                foreach (Setting s in DiscoverSettings())
                {
                    NameValue nv = FindNV(d.settings, s.name);
                    object val;
                    if (nv != null)
                    {
                        if (TryParse(s.ValueType, nv.value, out val)) { s.Set(t, val); set++; }
                    }
                    else if (o.resetUnlisted)
                    {
                        object dv = s.Get(def);
                        if (!SameValue(s.Get(t), dv)) { s.Set(t, dv); reset++; }
                    }
                }
                sb.AppendLine("Parameters: " + set + " from preset" + (reset > 0 ? ", " + reset + " reset to default" : ""));
            }
        }
        finally
        {
            if (holder != null) UnityEngine.Object.DestroyImmediate(holder);
        }

        t.ClearAudioCache();
        if (!t.HasDefaultPose) t.CaptureDefaultPose();
        MarkDirty(t);

        if (o.bake && (o.bones || o.poses))
        {
            bool anyClip = false;
            foreach (var s in t.slots) if (s.clip != null) { anyClip = true; break; }
            if (anyClip)
            {
                try { t.Bake(); sb.AppendLine("Baked poses."); }
                catch (Exception e) { sb.AppendLine("Bake failed: " + e.Message); }
            }
            else sb.AppendLine("Bake skipped (no pose clips are assigned).");
        }
        return sb.ToString().TrimEnd();
    }

    public static bool TryLoadForSpawnedPrefab(LipsyncGM target, GameObject spawnedRoot, GameObject sourcePrefab, out string report)
    {
        report = null;
        if (target == null || spawnedRoot == null) return false;

        // Prefer the preset explicitly chosen for this LipsyncGM in its Inspector.
        // This also handles prefab and rig naming differences in toy catalogs.
        UnityEngine.Object selectedPreset = target.presetFile != null ? target.presetFile : presetAsset;
        if (selectedPreset != null)
        {
            string selectedError;
            PresetData selectedData = Parse(selectedPreset, out selectedError);
            if (selectedData != null)
            {
                target.sampleRoot = null;
                report = Apply(target, selectedData, new ApplyOptions { bake = false });
                target.Bake();
                report = "Loaded selected preset " + AssetDatabase.GetAssetPath(selectedPreset) +
                    " for spawned " + spawnedRoot.name + ". Baked runtime poses.\n" + report;
                return true;
            }
        }

        if (sourcePrefab == null)
        {
            report = "Could not resolve the spawned prefab source, and no valid preset is assigned to LipsyncGM.";
            return false;
        }

        string prefabPath = AssetDatabase.GetAssetPath(sourcePrefab).Replace('\\', '/');
        if (string.IsNullOrEmpty(prefabPath))
        {
            report = "Cannot locate the source prefab asset for '" + spawnedRoot.name + "'.";
            return false;
        }
        string folder = Path.GetDirectoryName(prefabPath).Replace('\\', '/') + "/Animations/Lipsync";
        if (!AssetDatabase.IsValidFolder(folder))
        {
            report = "Preset folder not found: " + folder;
            return false;
        }

        string[] guids = AssetDatabase.FindAssets("t:TextAsset", new[] { folder });
        UnityEngine.Object soleCandidate = null;
        PresetData soleData = null;
        int candidateCount = 0;
        string parseError = null;
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.Equals(Path.GetExtension(path), ".lipsync", StringComparison.OrdinalIgnoreCase)) continue;
            UnityEngine.Object asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
            string error;
            PresetData data = Parse(asset, out error);
            if (data == null) { parseError = error; continue; }
            candidateCount++;
            if (soleCandidate != null) { soleCandidate = null; soleData = null; }
            else { soleCandidate = asset; soleData = data; }

            bool matches = string.Equals(data.rig, sourcePrefab.name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileNameWithoutExtension(path), sourcePrefab.name, StringComparison.OrdinalIgnoreCase);
            if (!matches) continue;

            target.sampleRoot = null;
            report = Apply(target, data, new ApplyOptions { bake = false });
            target.Bake();
            report = "Loaded " + path + " for spawned " + spawnedRoot.name + ". Baked runtime poses.\n" + report;
            return true;
        }

        if (candidateCount == 0)
        {
            report = parseError != null ? "Could not parse .lipsync preset: " + parseError :
                "No .lipsync file found in " + folder;
            return false;
        }
        if (candidateCount != 1 || soleCandidate == null || soleData == null)
        {
            report = "Found " + candidateCount + " .lipsync files in " + folder + ", but none matched prefab '" + sourcePrefab.name + "'.";
            return false;
        }
        target.sampleRoot = null;
        report = Apply(target, soleData, new ApplyOptions { bake = false });
        target.Bake();
        report = "Loaded " + AssetDatabase.GetAssetPath(soleCandidate) + " for spawned " + spawnedRoot.name + ". Baked runtime poses.\n" + report;
        return true;
    }

    static bool TryParseRole(string s, out LipsyncGM.MouthRole role)
    {
        role = LipsyncGM.MouthRole.Auto;
        if (string.IsNullOrEmpty(s)) return false;
        try { role = (LipsyncGM.MouthRole)Enum.Parse(typeof(LipsyncGM.MouthRole), s); return true; }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------ GUI (called from LipsyncGMWindow)

    const string PrefKey = "LipsyncGM.LastPresetGuid";
    static UnityEngine.Object presetAsset;
    static bool restored;
    static bool showOptions;
    static readonly ApplyOptions opt = new ApplyOptions();
    static string lastReport = "";

    static UnityEngine.Object cacheAsset;
    static PresetData cacheData;
    static string cacheError;

    static void Remember()
    {
        string path = presetAsset != null ? AssetDatabase.GetAssetPath(presetAsset) : "";
        EditorPrefs.SetString(PrefKey, string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path));
        cacheAsset = null;
    }

    static PresetData Parse(UnityEngine.Object asset, out string error)
    {
        error = null;
        if (asset == null) return null;
        if (cacheAsset == asset && (cacheData != null || cacheError != null)) { error = cacheError; return cacheData; }
        cacheAsset = asset;
        cacheData = null;
        cacheError = null;
        try
        {
            string path = AssetDatabase.GetAssetPath(asset);
            string extension = Path.GetExtension(path);
            if (!string.Equals(extension, ".lipsync", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a .lipsync preset file.");

            string json = File.ReadAllText(Path.GetFullPath(path), Encoding.UTF8);
            cacheData = JsonUtility.FromJson<PresetData>(json);
            if (cacheData == null) cacheError = "The file is empty or not a valid preset.";
            else if (cacheData.version > 1) cacheError = "This preset was created by a newer version (v" + cacheData.version + "). Some data may be ignored.";
        }
        catch (Exception e) { cacheError = "Cannot read preset: " + e.Message; }
        error = cacheError;
        return cacheData;
    }

    static string GuessFolder(LipsyncGM t)
    {
        foreach (var s in t.slots)
        {
            if (s == null || s.clip == null) continue;
            string p = AssetDatabase.GetAssetPath(s.clip);
            if (!string.IsNullOrEmpty(p)) return Path.GetDirectoryName(p).Replace('\\', '/');
        }
        return "Assets";
    }

    static string Sanitize(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in string.IsNullOrEmpty(s) ? "Lipsync" : s)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        return sb.ToString();
    }

    static bool Browse(Action<string> notify)
    {
        string startFolder = Application.dataPath;
        if (presetAsset != null)
        {
            string currentPath = AssetDatabase.GetAssetPath(presetAsset);
            if (!string.IsNullOrEmpty(currentPath))
                startFolder = Path.GetDirectoryName(Path.GetFullPath(currentPath));
        }

        string selectedPath = EditorUtility.OpenFilePanel("Select Lipsync Preset", startFolder, "lipsync");
        if (string.IsNullOrEmpty(selectedPath)) return false;

        string fullPath = Path.GetFullPath(selectedPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string assetsRoot = Path.GetFullPath(Application.dataPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        bool insideAssets = fullPath.StartsWith(assetsRoot + Path.DirectorySeparatorChar,
                                  StringComparison.OrdinalIgnoreCase) ||
                            fullPath.StartsWith(assetsRoot + Path.AltDirectorySeparatorChar,
                                  StringComparison.OrdinalIgnoreCase);
        if (!insideAssets)
        {
            if (notify != null) notify("Select a .lipsync file inside this project's Assets folder.");
            return false;
        }

        string assetPath = "Assets" + fullPath.Substring(assetsRoot.Length).Replace('\\', '/');
        if (!IsPresetPath(assetPath))
        {
            if (notify != null) notify("The selected file is not a valid LipsyncGM preset.");
            return false;
        }

        AssetDatabase.ImportAsset(assetPath);
        presetAsset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
        if (presetAsset == null)
        {
            if (notify != null) notify("Unity could not load the selected .lipsync file.");
            return false;
        }

        Remember();
        if (notify != null) notify("Selected preset: " + assetPath);
        return true;
    }

    static bool IsPresetPath(string path)
    {
        string extension = Path.GetExtension(path);
        if (!string.Equals(extension, ".lipsync", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase)) return false;

        string json;
        try { json = File.ReadAllText(Path.GetFullPath(path), Encoding.UTF8); }
        catch (Exception) { return false; }

        if (json.IndexOf("\"rig\"", StringComparison.Ordinal) < 0 ||
            json.IndexOf("\"bones\"", StringComparison.Ordinal) < 0) return false;

        try
        {
            PresetData data = JsonUtility.FromJson<PresetData>(json);
            return data != null && data.version > 0 && !string.IsNullOrEmpty(data.rig);
        }
        catch (Exception)
        {
            return false;
        }
    }

    static void SaveNow(LipsyncGM t, bool asNew, Action<string> notify)
    {
        PresetData data = Capture(t);
        string path;
        if (!asNew && presetAsset != null)
        {
            path = AssetDatabase.GetAssetPath(presetAsset);
            if (!EditorUtility.DisplayDialog("Overwrite preset", "Overwrite '" + path + "' with the current setup?", "Overwrite", "Cancel")) return;
        }
        else
        {
            path = EditorUtility.SaveFilePanelInProject("Save Lipsync Preset", Sanitize(data.rig), "lipsync",
                                                        "Choose where to save the preset", GuessFolder(t));
            if (string.IsNullOrEmpty(path)) return;
        }

        if (!path.EndsWith(".lipsync", StringComparison.OrdinalIgnoreCase))
        {
            const string legacyJsonPresetExtension = ".lipsyncgm.json";
            string basePath = path.EndsWith(legacyJsonPresetExtension, StringComparison.OrdinalIgnoreCase)
                ? path.Substring(0, path.Length - legacyJsonPresetExtension.Length)
                : Path.ChangeExtension(path, null);
            string lipsyncPath = AssetDatabase.GenerateUniqueAssetPath(basePath + ".lipsync");
            string moveError = AssetDatabase.MoveAsset(path, lipsyncPath);
            if (!string.IsNullOrEmpty(moveError))
            {
                if (notify != null) notify("Could not convert the preset to .lipsync: " + moveError);
                return;
            }
            path = lipsyncPath;
        }

        File.WriteAllText(Path.GetFullPath(path), JsonUtility.ToJson(data, true), new UTF8Encoding(false));
        AssetDatabase.ImportAsset(path);
        presetAsset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
        Remember();
        lastReport = "Saved: " + path + "\n" + Summary(data);
        if (notify != null) notify("Preset saved.");
    }

    static void LoadNow(LipsyncGM t, Action<string> notify)
    {
        string err;
        PresetData d = Parse(presetAsset, out err);
        if (d == null) { lastReport = err ?? "No preset selected."; return; }
        t.presetFile = presetAsset as TextAsset;
        lastReport = "Loaded: " + AssetDatabase.GetAssetPath(presetAsset) + "\n" + Apply(t, d, opt);
        if (notify != null) notify("Preset loaded.");
    }

    /// <summary>Draws the Preset section. Every action is passed to defer(...) so the window can run it after layout.</summary>
    public static void DrawGUI(LipsyncGM target, Action<Action> defer, Action<string> notify)
    {
        if (!restored)
        {
            restored = true;
            string g = EditorPrefs.GetString(PrefKey, "");
            if (!string.IsNullOrEmpty(g))
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                if (!string.IsNullOrEmpty(p)) presetAsset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(p);
            }
            if (target.presetFile != null) presetAsset = target.presetFile;
        }

        EditorGUILayout.LabelField("Preset (bones + pose clips + changed parameters)", EditorStyles.boldLabel);

        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginChangeCheck();
            presetAsset = EditorGUILayout.ObjectField("Preset File (.lipsync)", presetAsset, typeof(UnityEngine.Object), false);
            if (EditorGUI.EndChangeCheck())
            {
                target.presetFile = presetAsset as TextAsset;
                EditorUtility.SetDirty(target);
                Remember();
            }
            if (GUILayout.Button("Browse", GUILayout.Width(60))) Browse(notify);
        }

        if (presetAsset != null)
        {
            string err;
            PresetData d = Parse(presetAsset, out err);
            if (d != null) EditorGUILayout.HelpBox(Summary(d), MessageType.None);
            if (!string.IsNullOrEmpty(err)) EditorGUILayout.HelpBox(err, d == null ? MessageType.Error : MessageType.Warning);
        }

        showOptions = EditorGUILayout.Foldout(showOptions, "Load options", true);
        if (showOptions)
        {
            opt.bones = EditorGUILayout.ToggleLeft("Mouth bones (and lip ring order)", opt.bones);
            opt.poses = EditorGUILayout.ToggleLeft("Pose clips (.anim)", opt.poses);
            opt.poseParams = EditorGUILayout.ToggleLeft("Pose parameter overrides", opt.poseParams);
            opt.settings = EditorGUILayout.ToggleLeft("Component parameters", opt.settings);
            opt.resetUnlisted = EditorGUILayout.ToggleLeft("Reset anything not in the preset to its default", opt.resetUnlisted);
            opt.bake = EditorGUILayout.ToggleLeft("Bake poses after loading", opt.bake);
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            bool wasGuiEnabled = GUI.enabled;
            GUI.enabled = true;
            if (GUILayout.Button("Load Preset", GUILayout.Height(24)))
                defer(() => { if (Browse(notify)) LoadNow(target, notify); });
            GUI.enabled = wasGuiEnabled;
            if (GUILayout.Button("Save", GUILayout.Height(24))) defer(() => SaveNow(target, false, notify));
            if (GUILayout.Button("Save As...", GUILayout.Height(24))) defer(() => SaveNow(target, true, notify));
        }

        if (!string.IsNullOrEmpty(lastReport))
            EditorGUILayout.HelpBox(lastReport, MessageType.None);
    }
}
