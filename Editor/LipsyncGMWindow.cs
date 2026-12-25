using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public class LipsyncGMWindow : EditorWindow
{
    LipsyncGM target;
    GameObject characterRoot;
    string lastError;
    string scriptWarning;
    SerializedObject so;
    Vector2 scroll;

    bool previewing;
    double lastTime;
    float t;

    string report = "";
    bool showAdvanced;
    Action pending;
    string openingPrefabPath;

    [MenuItem("Tools/Animator/Lipsync GM")]
    static void Open()
    {
        var w = GetWindow<LipsyncGMWindow>("Lipsync GM");
        w.minSize = new Vector2(380, 560);
    }

    void OnEnable()
    {
        scriptWarning = CheckScriptLocation();
        EditorApplication.update += Tick;
        Selection.selectionChanged += OnSelection;
        OnSelection();
    }

    void OnDisable()
    {
        EditorApplication.update -= Tick;
        Selection.selectionChanged -= OnSelection;
        StopPreview();
    }

    void OnSelection()
    {
        if (Selection.activeGameObject != null)
        {
            var c = Selection.activeGameObject.GetComponentInParent<LipsyncGM>();
            if (c != null && EditorUtility.IsPersistent(c))
            {
                OpenPrefabAsset(c.gameObject);
                Repaint();
                return;
            }
            if (c != null && c != target) { StopPreview(); target = c; so = null; }
            if (target == null) characterRoot = GuessRoot(Selection.activeGameObject);
        }
        Repaint();
    }

    void Tick()
    {
        if (!previewing || target == null) return;

        double now = EditorApplication.timeSinceStartup;
        t += (float)(now - lastTime);
        lastTime = now;

        if (t >= target.Duration)
        {
            if (target.loop)
            {
                var ac = target.GetAudioClip();
                t = ac != null ? target.audioOffset : 0f;
                if (ac != null) EditorAudioPreview.Play(ac);
            }
            else { StopPreview(); return; }
        }
        target.Evaluate(t);
        SceneView.RepaintAll();
        Repaint();
    }

    void StartPreview()
    {
        if (target == null) return;
        target.BuildTimeline();
        if (target.HasDefaultPose) target.RestoreDefaultPose();
        if (target.Duration <= 0f || !target.HasBakedData)
        {
            ShowNotification(new GUIContent("No baked poses or the text is empty."));
            return;
        }
        var aclip = target.GetAudioClip();
        t = aclip != null ? target.audioOffset : 0f;
        lastTime = EditorApplication.timeSinceStartup;
        previewing = true;
        if (aclip != null) EditorAudioPreview.Play(aclip);
    }

    void StopPreview()
    {
        if (previewing) EditorAudioPreview.Stop();
        if (previewing && target != null)
        {
            if (target.HasDefaultPose) target.RestoreDefaultPose();
            else target.ResetPose();
        }
        previewing = false;
    }

    void Notify(string msg)
    {
        ShowNotification(new GUIContent(msg));
        Debug.Log("LipsyncGM: " + msg);
    }

    void OnGUI()
    {
        EditorGUILayout.Space(4);
        var newTarget = (LipsyncGM)EditorGUILayout.ObjectField("Character (LipsyncGM)", target, typeof(LipsyncGM), true);
        if (newTarget != target)
        {
            StopPreview();
            so = null;
            if (newTarget != null && EditorUtility.IsPersistent(newTarget))
            {
                target = null;
                OpenPrefabAsset(newTarget.gameObject);
            }
            else target = newTarget;
        }

        if (target == null)
        {
            EditorGUILayout.HelpBox(
                "No LipsyncGM component is assigned. Attach it to the character root " +
                "(the object containing the full skeleton, such as Default_Head), not to a single bone.\n" +
                "Quick setup: select the mouth bones (set A) in the Hierarchy, then click the button below. " +
                "The tool finds the character root, adds the component, and adds the selected bones.",
                MessageType.Info);

            if (characterRoot == null && Selection.activeGameObject != null)
                characterRoot = GuessRoot(Selection.activeGameObject);
            characterRoot = (GameObject)EditorGUILayout.ObjectField("Character Root", characterRoot, typeof(GameObject), true);

            if (!string.IsNullOrEmpty(scriptWarning))
                EditorGUILayout.HelpBox(scriptWarning, MessageType.Error);
            if (!string.IsNullOrEmpty(lastError))
                EditorGUILayout.HelpBox(lastError, MessageType.Error);

            using (new EditorGUI.DisabledScope(characterRoot == null))
            {
                string nm = characterRoot != null ? characterRoot.name : "...";
                if (GUILayout.Button("Add LipsyncGM to '" + nm + "' (include selected bones)", GUILayout.Height(28)))
                    CreateOn(characterRoot);
            }
            return;
        }

        if (so == null || so.targetObject != target) so = new SerializedObject(target);
        so.Update();
        pending = null;

        scroll = EditorGUILayout.BeginScrollView(scroll);

        LipsyncGMPreset.DrawGUI(target, a => pending = a, Notify);
        EditorGUILayout.Space(8);

        EditorGUILayout.LabelField("Prebuilt Timeline", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(so.FindProperty("timeFile"), new GUIContent(".lstime File"));
        if (GUILayout.Button("Generate .lstime from Current Text", GUILayout.Height(25f)))
            pending = () => Notify(LStime_Gen.GenerateFromCurrent(target));
        if (target.timeFile != null)
            EditorGUILayout.HelpBox(
                "This .lstime drives pose timing. Text and audio analysis are bypassed; Audio Source can still play a clip in sync.",
                MessageType.Info);
        EditorGUILayout.Space(4);

        EditorGUILayout.LabelField("1. Skeleton & Poses", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(so.FindProperty("sampleRoot"));
        EditorGUILayout.PropertyField(so.FindProperty("mouthRoot"), new GUIContent("Mouth Root (optional, for quick setup)"));

        EditorGUILayout.Space(2);
        EditorGUILayout.LabelField("Mouth Bones (Set A)", EditorStyles.boldLabel);
        var mbProp = so.FindProperty("mouthBones");
        int removeAt = -1;
        for (int i = 0; i < mbProp.arraySize; i++)
        {
            var ep = mbProp.GetArrayElementAtIndex(i);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PropertyField(ep.FindPropertyRelative("bone"), GUIContent.none);
                EditorGUILayout.PropertyField(ep.FindPropertyRelative("role"), GUIContent.none, GUILayout.Width(92));
                if (GUILayout.Button("✕", GUILayout.Width(22))) removeAt = i;
            }
        }
        if (removeAt >= 0)
        {
            int ra = removeAt;
            pending = () => { Undo.RecordObject(target, "Remove mouth bone"); target.mouthBones.RemoveAt(ra); EditorUtility.SetDirty(target); };
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("＋ Add Selected Bones")) pending = () => AddSelected(false);
            if (GUILayout.Button("＋ Include Descendants")) pending = () => AddSelected(true);
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Assign Roles (Auto Bones)")) pending = () =>
            {
                string m; LipSyncPoseSuggester.AutoFillRoles(target, true, out m); Notify(m);
            };
            if (GUILayout.Button("Load from Mouth Root")) pending = () =>
            {
                if (target.mouthRoot == null) { Notify("Mouth Root is not assigned."); return; }
                AddBones(target.mouthRoot.GetComponentsInChildren<Transform>(true));
            };
            if (GUILayout.Button("Clear All")) pending = () =>
            {
                Undo.RecordObject(target, "Clear mouth bones"); target.mouthBones.Clear(); EditorUtility.SetDirty(target);
            };
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Validate Bone Set")) pending = () => { report = LipSyncPoseSuggester.CheckSet(target); };
            if (GUILayout.Button("＋ Add Missing Descendants")) pending = AddDescendantsOfSet;
            if (GUILayout.Button("🎛 Edit Poses...")) pending = () => LipPoseEditorWindow.Open(target);
        }
        EditorGUILayout.Space(2);
        EditorGUILayout.PropertyField(so.FindProperty("suggest"), new GUIContent("Pose Suggestion Settings"), true);

        EditorGUILayout.HelpBox(
            "Step 0: select the Set A bones in the Hierarchy, click '＋ Add Selected Bones', then 'Assign Roles'. Correct any roles that are wrong. Keep the character in its neutral pose while assigning roles.\n" +
            "The tongue usually has two bones. Add both; the tool detects the tongue base and tip from the hierarchy, or assign TongueBase / TongueTip manually.\n" +
            "Option A: click 'Suggest Poses' to generate pose clips from the mouth bones.\n" +
            "Option B: click 'Add Missing Slots' and choose a folder containing .anim pose clips. Matching clips fill empty slots, and animated transforms are added to Mouth Bones.\n" +
            "You can also select several clips in the Project window and click 'Auto Assign'.\n" +
            "You can combine both options: existing clips are kept while empty slots are suggested.",
            MessageType.None);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Analyze Bones"))
                pending = () => { report = LipSyncPoseSuggester.Report(target); };
            if (GUILayout.Button("Add Missing Slots"))
                pending = ImportPoseFolder;
        }
        if (!string.IsNullOrEmpty(report))
            EditorGUILayout.HelpBox(report, MessageType.None);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("✨ Suggest Poses (Empty Slots)", GUILayout.Height(26)))
                pending = () => SuggestAll(false);
            if (GUILayout.Button("✨ Suggest & Overwrite All", GUILayout.Height(26)))
                pending = () => SuggestAll(true);
        }

        EditorGUILayout.Space(4);
        var slotsProp = so.FindProperty("slots");
        for (int i = 0; i < slotsProp.arraySize; i++)
        {
            var sp = slotsProp.GetArrayElementAtIndex(i);
            string sname = sp.FindPropertyRelative("name").stringValue;
            int idx = i;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(sname, EditorStyles.boldLabel, GUILayout.Width(52));
                EditorGUILayout.PropertyField(sp.FindPropertyRelative("clip"), GUIContent.none);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(56);
                bool hasClip = sp.FindPropertyRelative("clip").objectReferenceValue != null;
                bool canSuggest = Array.IndexOf(LipSyncPoseSuggester.VisemeNames, sname) >= 0;

                EditorGUI.BeginDisabledGroup(!hasClip);
                if (GUILayout.Button("▶ Xem")) pending = () =>
                {
                    var s = target.slots[idx];
                    LipSyncPoseSuggester.PreviewClip(target, s.clip, s.sampleTime);
                };
                EditorGUI.EndDisabledGroup();

                EditorGUI.BeginDisabledGroup(!canSuggest);
                if (GUILayout.Button("✨ Suggest")) pending = () =>
                {
                    string msg;
                    LipSyncPoseSuggester.Generate(target, target.slots[idx].name, true, out msg);
                    Notify(msg);
                };
                EditorGUI.EndDisabledGroup();

                if (GUILayout.Button("💾 Save Current Pose")) pending = () =>
                {
                    string msg;
                    LipSyncPoseSuggester.SaveCurrentPose(target, target.slots[idx], out msg);
                    Notify(msg);
                };
            }
        }

        showAdvanced = EditorGUILayout.Foldout(showAdvanced, "Slot Details (auto-assign keywords, clip sample time)", true);
        if (showAdvanced) EditorGUILayout.PropertyField(slotsProp, true);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Auto Assign Selected .anim Clips")) pending = AutoAssign;
            if (GUILayout.Button("↺ Reset to Default")) pending = ResetMouth;
        }

        if (GUILayout.Button("💾 Capture Default Pose (from Current Pose)")) pending = () =>
        {
            StopPreview();
            target.CaptureDefaultPose();
            Notify("Captured the default pose for " + target.defaultPose.Count + " transforms.");
        };
        if (target.HasDefaultPose)
            EditorGUILayout.HelpBox("Captured the default pose for " + target.defaultPose.Count +
                                    " transforms. Preview, Reset, and Bake restore this pose first.", MessageType.None);
        else
            EditorGUILayout.HelpBox("No default pose has been captured. Return the character to its neutral pose (mouth closed, no preview active), " +
                                    "then click 'Capture Default Pose'.", MessageType.Warning);

        EditorGUI.BeginDisabledGroup(Application.isPlaying);
        if (GUILayout.Button("Bake Poses", GUILayout.Height(26)))
            pending = () => { StopPreview(); target.Bake(); };
        EditorGUI.EndDisabledGroup();

        if (target.HasBakedData)
            EditorGUILayout.HelpBox("Baked " + target.bones.Length + " mouth bones.", MessageType.None);
        else
            EditorGUILayout.HelpBox("Poses have not been baked. Click Bake Poses after assigning pose clips.", MessageType.Warning);

        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("2. Text", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(so.FindProperty("text"));
        EditorGUILayout.PropertyField(so.FindProperty("speed"), new GUIContent("Speaking Rate (syllables/second)"));
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Slow")) so.FindProperty("speed").floatValue = 3f;
            if (GUILayout.Button("Normal")) so.FindProperty("speed").floatValue = 4.5f;
            if (GUILayout.Button("Fast")) so.FindProperty("speed").floatValue = 7f;
        }
        EditorGUILayout.PropertyField(so.FindProperty("intensity"), new GUIContent("Mouth Intensity"));
        EditorGUILayout.PropertyField(so.FindProperty("wordGap"));
        EditorGUILayout.PropertyField(so.FindProperty("loop"));
        EditorGUILayout.PropertyField(so.FindProperty("playOnStart"));

        EditorGUILayout.Space(4);
        EditorGUILayout.LabelField("Emotion (Happy / Sad)", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(so.FindProperty("emotion"), new GUIContent("Base Emotion"));
        EditorGUILayout.PropertyField(so.FindProperty("emotionIntensity"), new GUIContent("Intensity"));
        EditorGUILayout.PropertyField(so.FindProperty("emotionBlendTime"), new GUIContent("Blend Time (s)"));
        EditorGUILayout.PropertyField(so.FindProperty("applyEmotionWhenIdle"), new GUIContent("Keep Emotion While Idle"));
        EditorGUILayout.HelpBox(
            "Change emotion mid-sentence with text tags, for example:\n[happy] hello everyone [sad] I feel sad [neutral]\n" +
            "Add an intensity value with tags such as [happy 0.9]. Happy and Sad slots need clips before baking.",
            MessageType.None);
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Insert [happy]")) pending = () => InsertTag("[happy] ");
            if (GUILayout.Button("Insert [sad]")) pending = () => InsertTag("[sad] ");
            if (GUILayout.Button("Insert [neutral]")) pending = () => InsertTag("[neutral] ");
        }

        EditorGUILayout.Space(4);
        EditorGUILayout.LabelField("Audio Sync", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(so.FindProperty("audioClip"), new GUIContent("Audio Clip (analysis / playback)"));
        EditorGUILayout.PropertyField(so.FindProperty("audioSource"));
        EditorGUILayout.PropertyField(so.FindProperty("silenceDb"), new GUIContent("Silence Threshold (dB)"));
        EditorGUILayout.PropertyField(so.FindProperty("minSilence"), new GUIContent("Minimum Silence (s)"));
        EditorGUILayout.PropertyField(so.FindProperty("loudnessInfluence"), new GUIContent("Mouth Response to Loudness"));
        EditorGUILayout.PropertyField(so.FindProperty("audioOffset"), new GUIContent("Mouth Lead Time (s)"));

        EditorGUILayout.Space(4);
        EditorGUILayout.LabelField("Smoothing / Fast Speech", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(so.FindProperty("fastRate"), new GUIContent("Start Reducing Visemes (syllables/s)"));
        EditorGUILayout.PropertyField(so.FindProperty("veryFastRate"), new GUIContent("Very Fast Rate (syllables/s)"));
        EditorGUILayout.PropertyField(so.FindProperty("minKeepRatio"), new GUIContent("Minimum Viseme Ratio"));
        EditorGUILayout.PropertyField(so.FindProperty("minKeyInterval"), new GUIContent("Minimum Pose Interval (s)"));
        EditorGUILayout.PropertyField(so.FindProperty("fastAmplitude"), new GUIContent("Fast Speech Pose Strength"));
        if (GUILayout.Button("Reanalyze Audio")) pending = () => { target.ClearAudioCache(); target.BuildTimeline(); };

        so.ApplyModifiedProperties();

        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("3. Preview", EditorStyles.boldLabel);

        if (Application.isPlaying)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("▶ Speak", GUILayout.Height(28))) target.Speak();
                if (GUILayout.Button("■ Stop", GUILayout.Height(28))) target.Stop();
            }
        }
        else
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (!previewing)
                {
                    if (GUILayout.Button("▶ Preview", GUILayout.Height(28))) StartPreview();
                }
                else
                {
                    if (GUILayout.Button("■ Stop", GUILayout.Height(28))) StopPreview();
                }
                if (GUILayout.Button("Build Timeline", GUILayout.Height(28)))
                {
                    StopPreview();
                    target.BuildTimeline();
                }
            }

            if (target.Duration > 0f)
            {
                EditorGUI.BeginChangeCheck();
                float nt = EditorGUILayout.Slider("Time", t, 0f, target.Duration);
                if (EditorGUI.EndChangeCheck())
                {
                    previewing = false;
                    t = nt;
                    target.Evaluate(t);
                    SceneView.RepaintAll();
                }
                EditorGUILayout.LabelField("Duration: " + target.Duration.ToString("0.00") + " s");
                DrawTimeline();
                if (!string.IsNullOrEmpty(target.DebugInfo))
                    EditorGUILayout.HelpBox(target.DebugInfo, MessageType.None);
            }
        }

        EditorGUILayout.EndScrollView();

        if (pending != null)
        {
            var act = pending;
            pending = null;
            act();
            so = null;
            Repaint();
        }
    }

    void DrawTimeline()
    {
        Rect r = GUILayoutUtility.GetRect(10f, 80f, GUILayout.ExpandWidth(true));
        float dur = target.Duration;
        if (dur <= 0f) return;

        EditorGUI.DrawRect(r, new Color(0.12f, 0.12f, 0.12f));

        foreach (var sg in target.DebugSegments)
        {
            float x0 = r.x + r.width * Mathf.Clamp01(sg.x / dur);
            float x1 = r.x + r.width * Mathf.Clamp01(sg.y / dur);
            EditorGUI.DrawRect(new Rect(x0, r.y, Mathf.Max(1f, x1 - x0), r.height), new Color(0.15f, 0.35f, 0.2f, 0.8f));
        }

        float[] env = target.DebugEnvelope;
        if (env != null && target.DebugEnvHop > 0f)
        {
            int cols = Mathf.Max(1, (int)r.width);
            float refV = Mathf.Max(1e-5f, target.DebugEnvRef * 1.6f);
            for (int c = 0; c < cols; c++)
            {
                int i0 = (int)((c / (float)cols) * dur / target.DebugEnvHop);
                int i1 = (int)(((c + 1) / (float)cols) * dur / target.DebugEnvHop);
                float m = 0f;
                for (int i = i0; i <= i1 && i < env.Length; i++)
                    if (i >= 0 && env[i] > m) m = env[i];
                float h = Mathf.Clamp01(m / refV) * r.height;
                if (h > 0.5f)
                    EditorGUI.DrawRect(new Rect(r.x + c, r.yMax - h, 1f, h), new Color(0.55f, 0.8f, 1f, 0.85f));
            }
        }

        float lastLabel = -100f;
        for (int k = 0; k < target.KeyCount; k++)
        {
            float x = r.x + r.width * Mathf.Clamp01(target.KeyTime(k) / dur);
            string sn = target.KeySlot(k);
            bool rest = sn == "Rest";
            EditorGUI.DrawRect(new Rect(x, r.y, 1f, r.height),
                rest ? new Color(0.6f, 0.6f, 0.6f, 0.6f) : new Color(1f, 0.65f, 0.2f, 0.9f));
            if (!rest && x - lastLabel > 16f)
            {
                GUI.Label(new Rect(x + 1f, r.y, 40f, 14f), sn, EditorStyles.miniLabel);
                lastLabel = x;
            }
        }

        for (int k = 0; k < target.EmotionKeyCount; k++)
        {
            float ex = r.x + r.width * Mathf.Clamp01(target.EmotionKeyTime(k) / dur);
            float h = target.EmotionKeyHappy(k), sd = target.EmotionKeySad(k);
            string lb = h > 0f ? "Happy" : (sd > 0f ? "Sad" : "Neutral");
            Color ec = h > 0f ? new Color(1f, 0.9f, 0.2f) : (sd > 0f ? new Color(0.35f, 0.55f, 1f) : Color.white);
            EditorGUI.DrawRect(new Rect(ex, r.y, 2f, r.height), ec);
            GUI.Label(new Rect(ex + 2f, r.yMax - 14f, 60f, 14f), lb, EditorStyles.miniLabel);
        }

        float px = r.x + r.width * Mathf.Clamp01(t / dur);
        EditorGUI.DrawRect(new Rect(px - 1f, r.y, 2f, r.height), Color.red);

        Event e = Event.current;
        if ((e.type == EventType.MouseDown || e.type == EventType.MouseDrag) && r.Contains(e.mousePosition))
        {
            previewing = false;
            EditorAudioPreview.Stop();
            t = Mathf.Clamp01((e.mousePosition.x - r.x) / r.width) * dur;
            target.Evaluate(t);
            SceneView.RepaintAll();
            e.Use();
            Repaint();
        }
    }

    void InsertTag(string tag)
    {
        Undo.RecordObject(target, "Insert emotion tag");
        string cur = target.text ?? "";
        if (cur.Length > 0 && !cur.EndsWith(" ") && !cur.EndsWith("\n")) cur += " ";
        target.text = cur + tag;
        EditorUtility.SetDirty(target);
    }

    static GameObject GuessRoot(GameObject go)
    {
        var anim = go.GetComponentInParent<Animator>();
        return anim != null ? anim.gameObject : go.transform.root.gameObject;
    }

    static string CheckScriptLocation()
    {
        string asm = typeof(LipsyncGM).Assembly.GetName().Name;
        string path = null;
        foreach (var g in AssetDatabase.FindAssets("LipsyncGM t:MonoScript"))
        {
            string pth = AssetDatabase.GUIDToAssetPath(g);
            if (pth.EndsWith("/LipsyncGM.cs")) { path = pth; break; }
        }

        bool inEditorAsm = asm.IndexOf("Editor", StringComparison.OrdinalIgnoreCase) >= 0;
        bool inEditorFolder = path != null && path.Contains("/Editor/");
        if (inEditorAsm || inEditorFolder)
        {
            return "LipsyncGM.cs is inside an Editor folder" + (path != null ? " (" + path + ")" : "") +
                   " and cannot be attached to a GameObject. Move it outside the Editor folder, " +
                   "for example to Assets/Scripts/Lipsync/LipsyncGM.cs. Only editor tools should remain in the Editor folder.";
        }
        return null;
    }

    void CreateOn(GameObject root)
    {
        lastError = null;
        try
        {
            scriptWarning = CheckScriptLocation();
            if (scriptWarning != null) { lastError = "Cannot add the component. See the warning above."; return; }

            if (EditorUtility.IsPersistent(root))
            {
                OpenPrefabAsset(root);
                return;
            }

            var existing = root.GetComponent<LipsyncGM>();
            LipsyncGM comp = existing != null ? existing : Undo.AddComponent<LipsyncGM>(root);
            if (comp == null)
            {
                lastError = "Unity could not add LipsyncGM to '" + root.name + "'. Check the Console for details.";
                return;
            }

            target = comp;
            so = null;
            if (!target.HasDefaultPose) target.CaptureDefaultPose();
            if (target.slots == null || target.slots.Count == 0) target.CreateDefaultSlots();

            var list = new List<Transform>();
            foreach (var tr in Selection.GetTransforms(SelectionMode.Unfiltered))
                if (tr != root.transform) list.Add(tr);

            if (list.Count > 0)
            {
                AddBones(list);
                string m;
                LipSyncPoseSuggester.AutoFillRoles(target, true, out m);
            }
            EditorUtility.SetDirty(target);
        }
        catch (Exception e)
        {
            lastError = "Error: " + e.GetType().Name + " - " + e.Message;
            Debug.LogException(e);
        }
    }

    void OpenPrefabAsset(GameObject root)
    {
        if (root == null)
            return;

        string path = AssetDatabase.GetAssetPath(root);
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
        {
            lastError = "This rig is a model asset (such as an FBX), not an editable prefab. " +
                        "Create a prefab from the rig, then open that prefab.";
            Repaint();
            return;
        }

        PrefabStage currentStage = PrefabStageUtility.GetCurrentPrefabStage();
        if (currentStage != null && currentStage.assetPath == path)
        {
            ConfigurePrefabStage(currentStage);
            return;
        }

        if (openingPrefabPath == path)
            return;

        openingPrefabPath = path;
        try
        {
            PrefabStageUtility.OpenPrefab(path);
            EditorApplication.delayCall += () =>
            {
                if (this == null)
                    return;

                PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
                if (stage == null || stage.assetPath != path || stage.prefabContentsRoot == null)
                {
                    openingPrefabPath = null;
                    lastError = "Could not open the prefab for editing: " + path;
                    Repaint();
                    return;
                }

                ConfigurePrefabStage(stage);
            };
        }
        catch (Exception e)
        {
            openingPrefabPath = null;
            lastError = "Could not open prefab: " + e.Message;
            Debug.LogException(e);
            Repaint();
        }
    }

    void ConfigurePrefabStage(PrefabStage stage)
    {
        openingPrefabPath = null;
        if (stage == null || stage.prefabContentsRoot == null)
        {
            lastError = "Prefab Mode is not ready.";
            Repaint();
            return;
        }

        GameObject prefabRoot = stage.prefabContentsRoot;
        characterRoot = prefabRoot;
        LipsyncGM existing = prefabRoot.GetComponentInChildren<LipsyncGM>(true);
        if (existing != null)
        {
            StopPreview();
            target = existing;
            so = null;
            Repaint();
            return;
        }

        CreateOn(prefabRoot);
        if (target != null)
            ShowNotification(new GUIContent("LipsyncGM was added to the prefab. Save Prefab Mode to keep the changes."));
        Repaint();
    }

    void AddDescendantsOfSet()
    {
        var list = new List<Transform>();
        foreach (var mb in target.mouthBones)
            if (mb != null && mb.bone != null && mb.role != LipsyncGM.MouthRole.Ignore)
                list.AddRange(mb.bone.GetComponentsInChildren<Transform>(true));
        AddBones(list);
    }

    void AddSelected(bool withChildren)
    {
        var sel = Selection.GetTransforms(SelectionMode.Unfiltered);
        if (sel.Length == 0) { Notify("Select bones in the Hierarchy or Scene."); return; }
        var list = new List<Transform>();
        foreach (var s in sel)
        {
            if (withChildren) list.AddRange(s.GetComponentsInChildren<Transform>(true));
            else list.Add(s);
        }
        AddBones(list);
    }

    void AddBones(IEnumerable<Transform> bones)
    {
        Transform root = target.GetSampleRoot().transform;
        Undo.RecordObject(target, "Add mouth bones");
        int added = 0, outside = 0, existed = 0;
        foreach (var tr in bones)
        {
            if (tr == null || tr == root) continue;
            if (!tr.IsChildOf(root)) { outside++; continue; }
            Transform b = tr;
            if (target.mouthBones.Exists(m => m != null && m.bone == b)) { existed++; continue; }
            target.mouthBones.Add(new LipsyncGM.MouthBone { bone = b });
            added++;
        }
        EditorUtility.SetDirty(target);
        Notify("Added " + added + " bones" + (existed > 0 ? ", " + existed + " already assigned" : "") +
               (outside > 0 ? ", skipped " + outside + " outside sampleRoot" : ""));
    }

    void SuggestAll(bool overwrite)
    {
        StopPreview();
        string msg;
        bool ok = LipSyncPoseSuggester.Generate(target, null, overwrite, out msg);
        Notify(msg);
        if (ok && !Application.isPlaying) target.Bake();
    }

    void ResetMouth()
    {
        StopPreview();
        LipSyncPoseSuggester.ResetToDefault(target);
    }

    void AutoAssign()
    {
        var clips = Selection.GetFiltered<AnimationClip>(SelectionMode.Assets);
        if (clips.Length == 0)
        {
            Notify("Select .anim files in the Project window.");
            return;
        }

        Undo.RecordObject(target, "Auto assign clips");
        int count = 0;
        foreach (var slot in target.slots)
        {
            if (string.IsNullOrEmpty(slot.keys)) continue;
            string[] ks = slot.keys.ToLowerInvariant().Split(',');
            foreach (var clip in clips)
            {
                string[] tokens = Regex.Split(clip.name.ToLowerInvariant(), "[^a-z0-9]+");
                bool match = false;
                foreach (var tk in tokens)
                {
                    foreach (var k in ks)
                        if (tk.Length > 0 && tk == k.Trim()) { match = true; break; }
                    if (match) break;
                }
                if (match) { slot.clip = clip; count++; break; }
            }
        }
        EditorUtility.SetDirty(target);
        Notify("Assigned " + count + " slots.");
    }

    void ImportPoseFolder()
    {
        if (target == null) return;

        string startFolder = Application.dataPath;
        string configuredFolder = target.suggest != null ? target.suggest.outputFolder : null;
        if (!string.IsNullOrWhiteSpace(configuredFolder) && AssetDatabase.IsValidFolder(configuredFolder))
            startFolder = Path.GetFullPath(configuredFolder);

        string selectedFolder = EditorUtility.OpenFolderPanel("Select Folder With Lip Pose Clips", startFolder, "");
        if (string.IsNullOrEmpty(selectedFolder)) return;

        string assetsRoot = Path.GetFullPath(Application.dataPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullFolder = Path.GetFullPath(selectedFolder)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        bool isAssetsFolder = string.Equals(fullFolder, assetsRoot, StringComparison.OrdinalIgnoreCase) ||
                              fullFolder.StartsWith(assetsRoot + Path.DirectorySeparatorChar,
                                  StringComparison.OrdinalIgnoreCase) ||
                              fullFolder.StartsWith(assetsRoot + Path.AltDirectorySeparatorChar,
                                  StringComparison.OrdinalIgnoreCase);
        if (!isAssetsFolder)
        {
            Notify("Choose a folder inside this project's Assets directory.");
            return;
        }

        string assetFolder = "Assets" + fullFolder.Substring(assetsRoot.Length).Replace('\\', '/');
        if (!AssetDatabase.IsValidFolder(assetFolder))
        {
            Notify("The selected folder is not a valid Unity Assets folder.");
            return;
        }

        var clips = new List<AnimationClip>();
        var paths = new List<string>();
        foreach (string guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { assetFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.Equals(Path.GetExtension(path), ".anim", StringComparison.OrdinalIgnoreCase)) continue;
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null) continue;
            clips.Add(clip);
            paths.Add(path);
        }

        if (clips.Count == 0)
        {
            Notify("No .anim clips were found in the selected folder or its subfolders.");
            return;
        }

        var sorted = new List<KeyValuePair<string, AnimationClip>>();
        for (int i = 0; i < clips.Count; i++) sorted.Add(new KeyValuePair<string, AnimationClip>(paths[i], clips[i]));
        sorted.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
        clips.Clear();
        foreach (var item in sorted) clips.Add(item.Value);

        StopPreview();
        Undo.RecordObject(target, "Import lip pose clips and bones");
        target.EnsureDefaultSlots();

        var usedClips = new HashSet<AnimationClip>();
        int assignedSlots = 0;
        foreach (var slot in target.slots)
        {
            if (slot == null || slot.clip != null) continue;

            AnimationClip bestClip = null;
            int bestScore = 0;
            foreach (var clip in clips)
            {
                if (usedClips.Contains(clip)) continue;
                int score = ClipMatchScore(clip, slot);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestClip = clip;
                }
            }

            if (bestClip == null) continue;
            slot.clip = bestClip;
            usedClips.Add(bestClip);
            assignedSlots++;
        }

        Transform root = target.GetSampleRoot().transform;
        if (target.mouthBones == null) target.mouthBones = new List<LipsyncGM.MouthBone>();
        var knownBones = new HashSet<Transform>();
        foreach (var mouthBone in target.mouthBones)
            if (mouthBone != null && mouthBone.bone != null) knownBones.Add(mouthBone.bone);

        int addedBones = 0;
        int unresolvedBindings = 0;
        var scannedClips = new HashSet<AnimationClip>();
        foreach (var slot in target.slots)
        {
            if (slot == null || slot.clip == null || !scannedClips.Add(slot.clip)) continue;
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(slot.clip))
            {
                if (binding.type != typeof(Transform) || !IsTransformCurve(binding.propertyName)) continue;
                if (string.IsNullOrEmpty(binding.path)) continue;

                Transform bone = root.Find(binding.path);
                if (bone == null)
                {
                    unresolvedBindings++;
                    continue;
                }
                if (bone == root || !bone.IsChildOf(root) || !knownBones.Add(bone)) continue;

                target.mouthBones.Add(new LipsyncGM.MouthBone { bone = bone });
                addedBones++;
            }
        }

        EditorUtility.SetDirty(target);
        if (PrefabUtility.IsPartOfPrefabInstance(target))
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);

        string message = "Found " + clips.Count + " .anim clips, assigned " + assignedSlots +
                         " empty slots, and added " + addedBones + " animated bones.";
        if (unresolvedBindings > 0)
            message += " " + unresolvedBindings + " animation paths did not match the current sampleRoot.";
        Notify(message);
    }

    static int ClipMatchScore(AnimationClip clip, LipsyncGM.VisemeSlot slot)
    {
        if (clip == null || slot == null) return 0;

        var names = new List<string> { clip.name };
        string assetPath = AssetDatabase.GetAssetPath(clip);
        if (!string.IsNullOrEmpty(assetPath)) names.Add(Path.GetFileNameWithoutExtension(assetPath));

        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedNames = new List<string>();
        foreach (string name in names)
        {
            foreach (string token in Regex.Split(name.ToLowerInvariant(), "[^a-z0-9]+"))
                if (!string.IsNullOrEmpty(token)) tokens.Add(token);
            normalizedNames.Add(Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]", ""));
        }

        string normalizedSlot = Regex.Replace((slot.name ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
        if (!string.IsNullOrEmpty(normalizedSlot) && tokens.Contains(normalizedSlot)) return 100;

        var aliases = new List<string>();
        if (!string.IsNullOrWhiteSpace(slot.keys)) aliases.AddRange(slot.keys.Split(','));
        foreach (string alias in aliases)
        {
            string normalizedAlias = Regex.Replace(alias.Trim().ToLowerInvariant(), "[^a-z0-9]", "");
            if (string.IsNullOrEmpty(normalizedAlias)) continue;
            if (tokens.Contains(normalizedAlias)) return 80;

            foreach (string normalizedName in normalizedNames)
            {
                if (normalizedName.EndsWith("lip" + normalizedAlias, StringComparison.Ordinal) ||
                    normalizedName.EndsWith("viseme" + normalizedAlias, StringComparison.Ordinal))
                    return 60;
            }
        }

        return 0;
    }

    static bool IsTransformCurve(string propertyName)
    {
        if (string.IsNullOrEmpty(propertyName)) return false;
        string property = propertyName.ToLowerInvariant();
        return property.StartsWith("localposition", StringComparison.Ordinal) ||
               property.StartsWith("localrotation", StringComparison.Ordinal) ||
               property.StartsWith("localeulerangles", StringComparison.Ordinal) ||
               property.StartsWith("localscale", StringComparison.Ordinal) ||
               property.StartsWith("m_localposition", StringComparison.Ordinal) ||
               property.StartsWith("m_localrotation", StringComparison.Ordinal) ||
               property.StartsWith("m_localeulerangles", StringComparison.Ordinal) ||
               property.StartsWith("m_localscale", StringComparison.Ordinal);
    }
}


static class EditorAudioPreview
{
    static readonly System.Type T = typeof(Editor).Assembly.GetType("UnityEditor.AudioUtil");
    const BindingFlags F = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public static void Play(AudioClip clip)
    {
        if (clip == null || T == null) return;
        Stop();
        try
        {
            var sig3 = new[] { typeof(AudioClip), typeof(int), typeof(bool) };
            MethodInfo m = T.GetMethod("PlayPreviewClip", F, null, sig3, null);
            if (m == null) m = T.GetMethod("PlayClip", F, null, sig3, null);
            if (m != null) { m.Invoke(null, new object[] { clip, 0, false }); return; }
            m = T.GetMethod("PlayClip", F, null, new[] { typeof(AudioClip) }, null);
            if (m != null) m.Invoke(null, new object[] { clip });
        }
        catch (System.Exception) { }
    }

    public static void Stop()
    {
        if (T == null) return;
        try
        {
            MethodInfo m = T.GetMethod("StopAllPreviewClips", F, null, System.Type.EmptyTypes, null);
            if (m == null) m = T.GetMethod("StopAllClips", F, null, System.Type.EmptyTypes, null);
            if (m != null) m.Invoke(null, null);
        }
        catch (System.Exception) { }
    }
}
