using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public class LipPoseEditorWindow : EditorWindow
{
    LipsyncGM target;
    int slotIndex;
    LipsyncGM.PoseParams cur = new LipsyncGM.PoseParams();

    bool live = true;
    bool showParams = true;
    bool showBones = true;
    bool bakeAfterSave = true;
    Vector2 scroll;
    Action pending;

    readonly List<Transform> setBones = new List<Transform>();
    string[] boneNames = new string[] { "(Select Bone)" };
    int boneIndex = -1;
    Vector3 baseWorldPos;
    Quaternion baseWorldRot = Quaternion.identity;
    Vector3 offPos;
    Vector3 offRot;

    Vector3 axRight = Vector3.right, axUp = Vector3.up, axFwd = Vector3.forward;
    float mouthW = 0.05f;
    string status = "";

    readonly LipSyncMirror mirror = new LipSyncMirror();
    bool mirrorOn = false;
    bool showPairs = false;
    int pairA, pairB;

    void OnEnable()
    {
        SceneView.duringSceneGui += OnScene;
        Undo.undoRedoPerformed += OnUndoRedo;
    }

    void OnDisable()
    {
        SceneView.duringSceneGui -= OnScene;
        Undo.undoRedoPerformed -= OnUndoRedo;
    }

    void OnUndoRedo() { mirror.Snapshot(); }

    void OnScene(SceneView view)
    {
        if (target == null || Application.isPlaying) return;

        if (mirrorOn)
        {
            mirror.Tick();
            if (Event.current.type == EventType.Repaint) mirror.DrawScene();
        }
        if (showRing) DrawRingOverlay();
    }

    [MenuItem("Tools/Animator/Lipsync GM Pose Editor")]
    static void Menu()
    {
        var w = GetWindow<LipPoseEditorWindow>("Lipsync GM Pose Editor");
        w.minSize = new Vector2(380, 600);
        if (w.target == null && Selection.activeGameObject != null)
        {
            var c = Selection.activeGameObject.GetComponentInParent<LipsyncGM>();
            if (c != null) w.SetTarget(c);
        }
    }

    public static void Open(LipsyncGM t)
    {
        var w = GetWindow<LipPoseEditorWindow>("Lip Pose Editor");
        w.minSize = new Vector2(380, 600);
        w.SetTarget(t);
        w.Show();
    }

    void SetTarget(LipsyncGM t)
    {
        target = t;
        ringInfo = null;
        picking = false;
        slotIndex = 0;
        status = "";
        RefreshAll();
        Repaint();
    }


    void RefreshAll()
    {
        boneIndex = -1;
        setBones.Clear();
        boneNames = new string[] { "(Select Bone)" };
        if (target == null || Application.isPlaying) return;

        if (!target.HasDefaultPose) target.CaptureDefaultPose();

        Vector3 r, u, f;
        float w;
        if (LipSyncPoseSuggester.GetFrameInfo(target, true, out r, out u, out f, out w))
        {
            axRight = r; axUp = u; axFwd = f; mouthW = w;
        }

        foreach (var b in LipSyncPoseSuggester.GetCandidates(target)) setBones.Add(b);
        boneNames = new string[setBones.Count + 1];
        boneNames[0] = "(Select Bone)";
        for (int i = 0; i < setBones.Count; i++) boneNames[i + 1] = setBones[i].name;

        mirror.Build(target, setBones, axRight);
        pairA = pairB = 0;
        LoadSlot();
        RebuildRing();
    }

    string SlotName() { return LipSyncPoseSuggester.VisemeNames[slotIndex]; }

    LipsyncGM.VisemeSlot FindSlot(string n)
    {
        return target.slots.Find(s => s.name == n);
    }

    static void CopyTo(LipsyncGM.PoseParams s, LipsyncGM.PoseParams d)
    {
        d.name = s.name; d.jaw = s.jaw; d.wide = s.wide; d.round = s.round; d.press = s.press;
        d.fv = s.fv; d.smile = s.smile; d.tUp = s.tUp; d.tBack = s.tBack; d.tTip = s.tTip;
    }

    static LipsyncGM.PoseParams Copy(LipsyncGM.PoseParams s)
    {
        var d = new LipsyncGM.PoseParams();
        CopyTo(s, d);
        return d;
    }

    void LoadSlot()
    {
        string n = SlotName();
        cur = Copy(LipSyncPoseSuggester.GetEffectiveParams(target, n));
        cur.name = n;

        var slot = FindSlot(n);
        if (slot != null && slot.clip != null)
        {
            LipSyncPoseSuggester.PreviewClip(target, slot.clip, slot.sampleTime);
            status = "Showing saved pose: " + slot.clip.name;
        }
        else
        {
            LipSyncPoseSuggester.PreviewParams(target, cur);
            status = "No clip assigned to '" + n + "'. Showing the suggested pose parameters.";
        }
        CaptureBoneBaseline();
    }

    void CaptureBoneBaseline()
    {
        offPos = Vector3.zero;
        offRot = Vector3.zero;
        mirror.Snapshot();
        if (boneIndex >= 0 && boneIndex < setBones.Count)
        {
            baseWorldPos = setBones[boneIndex].position;
            baseWorldRot = setBones[boneIndex].rotation;
        }
    }

    void OnSelectionChange()
    {
        if (target != null && setBones.Count > 0 && Selection.activeTransform != null)
        {
            int i = setBones.IndexOf(Selection.activeTransform);
            if (i >= 0 && i != boneIndex)
            {
                boneIndex = i;
                CaptureBoneBaseline();
            }
        }
        Repaint();
    }


    void StoreOverride()
    {
        string n = SlotName();
        Undo.RecordObject(target, "Edit lip params");
        var o = target.FindParams(n);
        if (o == null)
        {
            o = new LipsyncGM.PoseParams { name = n };
            target.poseParams.Add(o);
        }
        CopyTo(cur, o);
        o.name = n;
        EditorUtility.SetDirty(target);
    }

    void ApplyParams()
    {
        LipSyncPoseSuggester.PreviewParams(target, cur);
        status = "Showing the parameter-based pose (not saved as an .anim clip).";
        CaptureBoneBaseline();
    }

    void ResetParamsToDefault()
    {
        string n = SlotName();
        target.poseParams.RemoveAll(x => x.name == n);
        EditorUtility.SetDirty(target);
        cur = Copy(LipSyncPoseSuggester.GetDefaultParams(n));
        ApplyParams();
    }

    void ApplyBoneOffset()
    {
        if (boneIndex < 0 || boneIndex >= setBones.Count) return;
        Transform b = setBones[boneIndex];
        Undo.RecordObject(b, "Tweak lip bone");

        Vector3 d = axRight * (offPos.x * 0.01f * mouthW)
                  + axUp * (offPos.y * 0.01f * mouthW)
                  + axFwd * (offPos.z * 0.01f * mouthW);
        b.position = baseWorldPos + d;

        Quaternion q = Quaternion.AngleAxis(offRot.z, axFwd) *
                       Quaternion.AngleAxis(offRot.y, axUp) *
                       Quaternion.AngleAxis(offRot.x, axRight);
        b.rotation = q * baseWorldRot;
        if (mirrorOn) mirror.ApplyFrom(b);
        SceneView.RepaintAll();
    }

    void ResetBone()
    {
        if (boneIndex < 0 || boneIndex >= setBones.Count) return;
        Transform b = setBones[boneIndex];
        Undo.RecordObject(b, "Reset lip bone");
        b.position = baseWorldPos;
        b.rotation = baseWorldRot;
        offPos = Vector3.zero;
        offRot = Vector3.zero;
        if (mirrorOn) mirror.ApplyFrom(b);
        SceneView.RepaintAll();
    }

    void SaveDisplayed()
    {
        string n = SlotName();
        var slot = LipSyncPoseSuggester.GetOrCreateSlot(target, n);
        string msg;
        if (!LipSyncPoseSuggester.SaveCurrentPose(target, slot, out msg)) { status = msg; return; }

        if (bakeAfterSave)
        {
            target.Bake();
            LipSyncPoseSuggester.PreviewClip(target, slot.clip, slot.sampleTime);
        }
        CaptureBoneBaseline();
        status = msg + (bakeAfterSave ? " (baked)" : " (remember to click Bake Poses)");
    }

    void RegenerateFromParams()
    {
        StoreOverride();
        string n = SlotName();
        string msg;
        bool ok = LipSyncPoseSuggester.Generate(target, n, true, out msg);
        status = msg;
        if (!ok) return;

        if (bakeAfterSave) target.Bake();
        var slot = FindSlot(n);
        if (slot != null && slot.clip != null)
            LipSyncPoseSuggester.PreviewClip(target, slot.clip, slot.sampleTime);
        CaptureBoneBaseline();
    }

    void ResetAll()
    {
        LipSyncPoseSuggester.ResetToDefault(target);
        offPos = Vector3.zero;
        offRot = Vector3.zero;
        mirror.Snapshot();
        status = "Reset all bones to the default pose.";
    }


    LipSyncPoseSuggester.RingInfo ringInfo;
    string ringMsg = "";
    string ringStatus = "";
    bool showRing = true;
    bool picking;
    readonly List<Transform> newOrder = new List<Transform>();
    bool dragMode = true;
    bool showAxes = true;

    static readonly Color RingOrange = new Color(1f, 0.45f, 0.05f, 1f);
    static readonly Color RingBlue = new Color(0.1f, 0.45f, 1f, 1f);
    static readonly Color RingPink = new Color(1f, 0.45f, 0.65f, 1f);
    static readonly Color RingGray = new Color(0.7f, 0.7f, 0.7f, 1f);

    void RebuildRing()
    {
        ringInfo = null;
        ringMsg = "";
        if (target == null) return;
        string msg;
        LipSyncPoseSuggester.GetRingInfo(target, out ringInfo, out msg);
        ringMsg = msg;
        SceneView.RepaintAll();
    }

    bool RingBroken()
    {
        if (ringInfo == null) return true;
        foreach (var r in ringInfo.ring) if (r == null) return true;
        foreach (var o in ringInfo.others) if (o == null) return true;
        return false;
    }

    bool RingDot(Transform tr, Color col, float scale)
    {
        Vector3 p = tr.position;
        float size = HandleUtility.GetHandleSize(p) * 0.045f * scale;
        Handles.color = col;
        return Handles.Button(p, Quaternion.identity, size, size * 1.5f, Handles.DotHandleCap);
    }

    static void RingLabel(Transform tr, string text)
    {
        Vector3 p = tr.position;
        Handles.Label(p + Vector3.up * HandleUtility.GetHandleSize(p) * 0.08f, text);
    }

    void DrawRingOverlay()
    {
        if (ringInfo != null && RingBroken()) RebuildRing();
        if (ringInfo != null)
        {
            DrawRingWires();
            DrawRingPickers();
            DrawRingAxes();
        }
        DrawRingPanel();
    }

    void DrawRingWires()
    {
        if (ringInfo.ring.Count >= 2)
        {
            var pts = new Vector3[ringInfo.ring.Count + 1];
            for (int i = 0; i < ringInfo.ring.Count; i++) pts[i] = ringInfo.ring[i].position;
            pts[ringInfo.ring.Count] = pts[0];
            Handles.color = RingOrange;
            Handles.DrawAAPolyLine(5f, pts);
        }
        if (ringInfo.tongue.Count >= 2)
        {
            var tp = new Vector3[ringInfo.tongue.Count];
            for (int i = 0; i < tp.Length; i++) tp[i] = ringInfo.tongue[i].position;
            Handles.color = RingPink;
            Handles.DrawAAPolyLine(4f, tp);
        }
    }

    void DrawRingPickers()
    {
        Transform sel = Selection.activeTransform;

        for (int i = 0; i < ringInfo.ring.Count; i++)
        {
            Transform tr = ringInfo.ring[i];
            if (tr == null) continue;

            if (picking)
            {
                int order = newOrder.IndexOf(tr);
                bool already = order >= 0;
                if (RingDot(tr, already ? Color.green : RingBlue, 1.3f) && !already) newOrder.Add(tr);
                RingLabel(tr, already ? (order + 1).ToString() : "·");
                continue;
            }
            if (tr == sel) { DrawRingSelected(tr, (i + 1) + " " + tr.name); continue; }
            if (RingDot(tr, RingBlue, 1f)) { Selection.activeTransform = tr; ringStatus = "Selected: " + tr.name; }
            RingLabel(tr, (i + 1).ToString());
        }

        foreach (var tr in ringInfo.others)
        {
            if (tr == null) continue;
            Color col = ringInfo.tongue.Contains(tr) ? RingPink : RingGray;

            if (picking)
            {
                int order = newOrder.IndexOf(tr);
                bool already = order >= 0;
                if (RingDot(tr, already ? Color.green : col, 1.1f) && !already) newOrder.Add(tr);
                if (already) RingLabel(tr, (order + 1).ToString());
                continue;
            }
            if (tr == sel) { DrawRingSelected(tr, tr.name); continue; }
            if (RingDot(tr, col, 0.9f)) { Selection.activeTransform = tr; ringStatus = "Selected: " + tr.name; }
        }
    }

    void DrawRingSelected(Transform tr, string label)
    {
        Vector3 p = tr.position;
        float size = HandleUtility.GetHandleSize(p) * 0.06f;
        Handles.color = Color.yellow;
        Handles.Label(p + Vector3.up * size * 2.5f, label);

        if (!dragMode)
        {
            Handles.DotHandleCap(0, p, Quaternion.identity, size * 0.8f, Event.current.type);
            return;
        }

        EditorGUI.BeginChangeCheck();
        Vector3 np = Handles.Slider2D(p, ringInfo.fwd, ringInfo.right, ringInfo.up, size, Handles.CircleHandleCap, 0f);
        if (EditorGUI.EndChangeCheck())
        {
            Undo.RecordObject(tr, "Move lip bone");
            tr.position = np;
            if (mirrorOn) mirror.ApplyFrom(tr);
        }
    }

    void DrawRingAxes()
    {
        if (!showAxes) return;
        Vector3 c = ringInfo.center;
        float len = Mathf.Max(ringInfo.width, 1e-3f) * 0.9f;
        Handles.color = Color.red;
        Handles.DrawLine(c, c + ringInfo.right * len);
        Handles.Label(c + ringInfo.right * len, "+X (right)");
        Handles.color = Color.green;
        Handles.DrawLine(c, c + ringInfo.up * len);
        Handles.Label(c + ringInfo.up * len, "+Y");
        Handles.color = new Color(0.2f, 0.5f, 1f);
        Handles.DrawLine(c, c + ringInfo.fwd * len);
        Handles.Label(c + ringInfo.fwd * len, "Face Direction");
    }

    void DrawRingPanel()
    {
        Handles.BeginGUI();
        GUILayout.BeginArea(new Rect(8f, 8f, 270f, picking ? 150f : 340f), "Lip Ring", GUI.skin.window);

        if (picking)
        {
            GUILayout.Label("Click the mouth markers in order, starting at any point and continuing around the mouth. Selected markers show their order.",
                            EditorStyles.wordWrappedMiniLabel);
            GUILayout.Label("Selected: " + newOrder.Count + " points");
            using (new GUILayout.HorizontalScope())
            {
                GUI.enabled = newOrder.Count >= 3;
                if (GUILayout.Button("Xong"))
                {
                    Undo.RecordObject(target, "Lip ring order");
                    target.lipRing = new List<Transform>(newOrder);
                    EditorUtility.SetDirty(target);
                    picking = false;
                    RebuildRing();
                    ringStatus = "Saved the lip ring order (" + target.lipRing.Count + " points).";
                }
                GUI.enabled = true;
                if (GUILayout.Button("Cancel")) { picking = false; newOrder.Clear(); }
                if (GUILayout.Button("Clear")) newOrder.Clear();
            }
            GUILayout.EndArea();
            Handles.EndGUI();
            return;
        }

        string summary = ringInfo == null ? ringMsg : "Lip ring: " + ringInfo.ring.Count + " points" +
                         (ringInfo.manual ? " (manual order)" : " (automatic)") + (string.IsNullOrEmpty(ringMsg) ? "" : " — " + ringMsg);
        GUILayout.Label(summary, EditorStyles.wordWrappedMiniLabel);

        if (ringInfo != null && ringInfo.ring.Count > 0)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < ringInfo.ring.Count; i++)
            {
                if (i > 0) sb.Append(" → ");
                sb.Append(ringInfo.ring[i].name).Append(" [").Append(ringInfo.arcs[i]).Append(']');
            }
            GUILayout.Label(sb.ToString(), EditorStyles.wordWrappedMiniLabel);
        }

        dragMode = GUILayout.Toggle(dragMode, "Drag yellow markers in the face plane");
        showAxes = GUILayout.Toggle(showAxes, "Show Face Axes");

        using (new GUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Refresh")) RebuildRing();
            if (GUILayout.Button("Set Order (Click)")) { picking = true; newOrder.Clear(); }
        }
        using (new GUILayout.HorizontalScope())
        {
            GUI.enabled = target.lipRing != null && target.lipRing.Count > 0;
            if (GUILayout.Button("Clear Manual Order"))
            {
                Undo.RecordObject(target, "Clear lip ring");
                target.lipRing.Clear();
                EditorUtility.SetDirty(target);
                RebuildRing();
                ringStatus = "Cleared the manual order. Using automatic order.";
            }
            GUI.enabled = true;
            if (GUILayout.Button("Hide")) { showRing = false; Repaint(); }
        }
        using (new GUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Detect Face Direction"))
            {
                string m;
                LipSyncPoseSuggester.DetectFaceForward(target, out m);
                ringStatus = m;
                RebuildRing();
            }
            if (GUILayout.Button("Flip Face Direction"))
            {
                Undo.RecordObject(target, "Flip face forward");
                target.suggest.faceForward = -target.suggest.faceForward;
                EditorUtility.SetDirty(target);
                RebuildRing();
                ringStatus = "Flipped the face direction.";
            }
        }
        if (!string.IsNullOrEmpty(ringStatus)) GUILayout.Label(ringStatus, EditorStyles.wordWrappedMiniLabel);

        GUILayout.EndArea();
        Handles.EndGUI();
    }


    void MirrorAction(Action act, string msg)
    {
        pending = () =>
        {
            act();
            CaptureBoneBaseline();
            status = msg + " (not saved as an .anim clip).";
            SceneView.RepaintAll();
        };
    }

    void DrawMirrorGUI()
    {
        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("Bone Mirroring", EditorStyles.boldLabel);

        EditorGUI.BeginChangeCheck();
        mirrorOn = GUILayout.Toggle(mirrorOn, mirrorOn ? "🪞 Mirror: ON" : "🪞 Mirror: OFF", "Button", GUILayout.Height(24));
        if (EditorGUI.EndChangeCheck()) { mirror.Snapshot(); SceneView.RepaintAll(); }

        mirror.keepCenterSymmetric = EditorGUILayout.Toggle("Keep Center Bones Symmetric", mirror.keepCenterSymmetric);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Left → Right")) MirrorAction(() => mirror.CopyAll(true), "Copied left side to right");
            if (GUILayout.Button("Right → Left")) MirrorAction(() => mirror.CopyAll(false), "Copied right side to left");
            if (GUILayout.Button("⇄ Flip Pose")) MirrorAction(mirror.Flip, "Flipped the pose left to right");
        }

        List<string> un = mirror.Unpaired();
        showPairs = EditorGUILayout.Foldout(showPairs,
            "Bone pairs: " + mirror.pairs.Count + ", center bones: " + mirror.centers.Count + ", unpaired: " + un.Count, true);
        if (!showPairs) return;

        foreach (var p in mirror.pairs)
        {
            var pair = p;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField((p.left != null ? p.left.name : "?") + "  ↔  " + (p.right != null ? p.right.name : "?"));
                if (GUILayout.Button("✕", GUILayout.Width(24))) pending = () => mirror.pairs.Remove(pair);
            }
        }
        if (un.Count > 0)
            EditorGUILayout.HelpBox("Unpaired bones: " + string.Join(", ", un.ToArray()), MessageType.Warning);

        pairA = EditorGUILayout.Popup("Manual Pair: Bone 1", pairA, boneNames);
        pairB = EditorGUILayout.Popup("Manual Pair: Bone 2", pairB, boneNames);
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginDisabledGroup(pairA <= 0 || pairB <= 0 || pairA == pairB);
            if (GUILayout.Button("Pair Bones"))
                pending = () => mirror.AddPair(setBones[pairA - 1], setBones[pairB - 1]);
            EditorGUI.EndDisabledGroup();
            if (GUILayout.Button("Auto Pair")) pending = mirror.AutoPair;
        }
    }


    void OnGUI()
    {
        pending = null;
        EditorGUILayout.Space(4);

            var nt = (LipsyncGM)EditorGUILayout.ObjectField("Character (LipsyncGM)", target, typeof(LipsyncGM), true);
        if (nt != target) SetTarget(nt);

        if (target == null)
        {
            EditorGUILayout.HelpBox("Select a character with LipsyncGM, or click '🎛 Edit Poses...' in the Lipsync GM window.", MessageType.Info);
            return;
        }
        if (Application.isPlaying)
        {
            EditorGUILayout.HelpBox("Edit poses only in Edit mode. Changes made during Play mode are lost when it stops.", MessageType.Warning);
            return;
        }
        if (setBones.Count == 0)
        {
            EditorGUILayout.HelpBox("No bones are assigned. Add bones in the Lipsync GM window, then click Refresh.", MessageType.Warning);
            if (GUILayout.Button("Refresh")) RefreshAll();
            return;
        }

        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.LabelField("Viseme / Pose", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("Viseme");
        EditorGUI.BeginChangeCheck();
        int ni = GUILayout.SelectionGrid(slotIndex, LipSyncPoseSuggester.VisemeNames, 6, EditorStyles.miniButton);
        if (EditorGUI.EndChangeCheck())
        {
            int sel = ni;
            pending = () => { slotIndex = sel; LoadSlot(); };
        }

        var slot0 = FindSlot(SlotName());
        EditorGUILayout.LabelField(".anim Clip", slot0 != null && slot0.clip != null ? slot0.clip.name : "(None)");

        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginDisabledGroup(slot0 == null || slot0.clip == null);
            if (GUILayout.Button("▶ Preview Saved Pose"))
                pending = () =>
                {
                    var s = FindSlot(SlotName());
                    LipSyncPoseSuggester.PreviewClip(target, s.clip, s.sampleTime);
                    status = "Showing saved pose: " + s.clip.name;
                    CaptureBoneBaseline();
                };
            EditorGUI.EndDisabledGroup();
            if (GUILayout.Button("✨ Use Parameters")) pending = ApplyParams;
            if (GUILayout.Button("↺ Default")) pending = ResetAll;
        }

        EditorGUILayout.Space(6);
        showParams = EditorGUILayout.Foldout(showParams, "1. Suggested Parameters (Jaw / Lips / Tongue)", true);
        if (showParams)
        {
            EditorGUI.BeginChangeCheck();
            cur.jaw = EditorGUILayout.Slider("Jaw Opening", cur.jaw, 0f, 1.2f);
            cur.wide = EditorGUILayout.Slider("Mouth Width", cur.wide, -0.5f, 1.2f);
            cur.round = EditorGUILayout.Slider("Lip Rounding", cur.round, 0f, 1.2f);
            cur.press = EditorGUILayout.Slider("Lip Press (B/M/P)", cur.press, 0f, 1.2f);
            cur.fv = EditorGUILayout.Slider("Lower Lip to Teeth (F/V)", cur.fv, 0f, 1.2f);
            cur.smile = EditorGUILayout.Slider("Smile (+) / Frown (−)", cur.smile, -1.2f, 1.2f);
            EditorGUILayout.LabelField("Tongue", EditorStyles.miniBoldLabel);
            cur.tUp = EditorGUILayout.Slider("Tongue Body Up (+) / Down (−)", cur.tUp, -1f, 1f);
            cur.tTip = EditorGUILayout.Slider("Curl Tongue Tip Up", cur.tTip, -0.5f, 1.2f);
            cur.tBack = EditorGUILayout.Slider("Move Tongue Back", cur.tBack, 0f, 1.2f);
            if (EditorGUI.EndChangeCheck())
                pending = () => { StoreOverride(); if (live) ApplyParams(); };

            live = EditorGUILayout.Toggle("Preview While Dragging", live);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Apply Parameters")) pending = () => { StoreOverride(); ApplyParams(); };
                if (GUILayout.Button("Reset to Script Defaults")) pending = ResetParamsToDefault;
            }
            EditorGUILayout.HelpBox("Parameters are saved per viseme and used by future pose suggestions. " +
                                    "Moving a slider rebuilds the pose from the default pose and clears manual bone adjustments.", MessageType.None);
        }

        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("Lip Ring (Scene)", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope())
        {
            bool nv = GUILayout.Toggle(showRing, showRing ? "◎ Ring and Picker Visible" : "◎ Show Ring and Picker", "Button", GUILayout.Height(24));
            if (nv != showRing) { showRing = nv; SceneView.RepaintAll(); }
            if (GUILayout.Button("Refresh Ring", GUILayout.Width(110))) pending = RebuildRing;
        }

        DrawMirrorGUI();

        EditorGUILayout.Space(6);
        showBones = EditorGUILayout.Foldout(showBones, "2. Adjust Individual Bones (Face Axes)", true);
        if (showBones)
        {
            int pi = EditorGUILayout.Popup("Bone", boneIndex + 1, boneNames) - 1;
            if (pi != boneIndex)
            {
                int pick = pi;
                pending = () =>
                {
                    boneIndex = pick;
                    CaptureBoneBaseline();
                    if (boneIndex >= 0) Selection.activeTransform = setBones[boneIndex];
                };
            }

            if (boneIndex >= 0 && boneIndex < setBones.Count)
            {
                EditorGUI.BeginChangeCheck();
                offPos.x = EditorGUILayout.Slider("Right (+) / Left (−)  %", offPos.x, -60f, 60f);
                offPos.y = EditorGUILayout.Slider("Up (+) / Down (−)  %", offPos.y, -60f, 60f);
                offPos.z = EditorGUILayout.Slider("Forward (+) / Back (−)  %", offPos.z, -60f, 60f);
                offRot.x = EditorGUILayout.Slider("Tilt Down (+) / Up (−)  °", offRot.x, -60f, 60f);
                offRot.y = EditorGUILayout.Slider("Yaw  °", offRot.y, -60f, 60f);
                offRot.z = EditorGUILayout.Slider("Roll  °", offRot.z, -60f, 60f);
                if (EditorGUI.EndChangeCheck()) pending = ApplyBoneOffset;

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Reset This Bone")) pending = ResetBone;
                    if (GUILayout.Button("Select in Scene (Use Gizmo)"))
                        pending = () => { Selection.activeTransform = setBones[boneIndex]; };
                }
                EditorGUILayout.HelpBox("Position offsets are percentages of mouth width. You can also select a bone and use Move / Rotate in the Scene; " +
                                        "all changes are written to the .anim clip when saved.", MessageType.None);
            }
        }

        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("3. Save", EditorStyles.boldLabel);
        bakeAfterSave = EditorGUILayout.Toggle("Bake After Saving", bakeAfterSave);

        if (GUILayout.Button("💾 Save Visible Pose (Including Manual Edits) → '" + SlotName() + "'", GUILayout.Height(28)))
            pending = SaveDisplayed;
        if (GUILayout.Button("⚙ Regenerate .anim from Parameters (Discard Manual Edits)"))
            pending = RegenerateFromParams;
        if (GUILayout.Button("↺ Reset to Default Pose")) pending = ResetAll;

        if (!string.IsNullOrEmpty(status))
            EditorGUILayout.HelpBox(status, MessageType.None);

        EditorGUILayout.EndScrollView();

        if (pending != null)
        {
            var act = pending;
            pending = null;
            act();
            Repaint();
        }
    }
}
