using UnityEngine;
using UnityEditor;
using UnityEditor.Animations;
using System.IO;
using System.Collections.Generic;

// ═══════════════════════════════════════════════════════
//  DATA
// ═══════════════════════════════════════════════════════
[System.Serializable]
public class StateSnapshot
{
    public string stateName;
    public string animPath;
    public bool   loopTime;
    public bool   loopBlend;
    public float  speed;
    public bool   isDefault;
}

[System.Serializable]
public class OverrideSnapshot
{
    public string originalClipName;
    public string overrideAnimPath;
}

[System.Serializable]
public class ControllerSnapshot
{
    public string                 controllerPath;
    public string                 controllerType;
    public string                 baseControllerPath;
    public string                 savedAt;
    public string                 note;           // ghi chú tuỳ ý
    public List<StateSnapshot>    states    = new();
    public List<OverrideSnapshot> overrides = new();
}

[System.Serializable]
public class SnapshotCollection
{
    public List<ControllerSnapshot> snapshots = new();
}

// ═══════════════════════════════════════════════════════
//  EDITOR WINDOW
// ═══════════════════════════════════════════════════════
public class AnimControllerManager : EditorWindow
{
    // ── State ──────────────────────────────────────────
    RuntimeAnimatorController _target;
    SnapshotCollection        _collection = new();
    int                       _selectedIndex = -1;
    string                    _noteInput  = "";
    Vector2                   _scrollLeft;
    Vector2                   _scrollRight;

    // ── Config path ────────────────────────────────────
    static string ConfigDir  => Path.Combine(Application.dataPath, "../ProjectSettings/AnimManager");
    static string ConfigPath => Path.Combine(ConfigDir, "anim_snapshots.json");

    // ── Styles ─────────────────────────────────────────
    GUIStyle _styleHeader, _styleCard, _styleCardSelected,
             _styleTag, _styleMono, _styleBadge, _styleNote;
    bool     _stylesReady;

    // ─────────────────────────────────────────────
    [MenuItem("Tools/Animator/Anim Controller Manager")]
    static void Open() =>
        GetWindow<AnimControllerManager>("🎬 Anim Manager").minSize = new Vector2(680, 560);

    void OnEnable()  => LoadFromFile();
    void OnDisable() => SaveToFile();

    // ═══════════════════════════════════════════════════
    //  GUI — Layout 2 cột
    // ═══════════════════════════════════════════════════
    void OnGUI()
    {
        InitStyles();
        DrawHeader();
        DrawControllerPicker();
        EditorGUILayout.Space(4);

        EditorGUILayout.BeginHorizontal();

        // Cột trái: danh sách snapshot
        DrawLeftPanel();

        // Divider
        Rect div = GUILayoutUtility.GetRect(2, 0, GUILayout.Width(2), GUILayout.ExpandHeight(true));
        EditorGUI.DrawRect(div, new Color(0.3f, 0.3f, 0.3f, 0.6f));

        // Cột phải: chi tiết snapshot được chọn
        DrawRightPanel();

        EditorGUILayout.EndHorizontal();

        DrawBottomBar();
    }

    // ─────────────────────────────────────────────
    void DrawHeader()
    {
        Rect r = GUILayoutUtility.GetRect(0, 44, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(r, new Color(0.11f, 0.11f, 0.17f));
        GUI.Label(new Rect(r.x + 12, r.y + 8, r.width - 120, 28),
            "Anim Controller Manager", _styleHeader);

        // Config path label
        GUI.Label(new Rect(r.x + 12, r.y + 28, r.width - 24, 14),
            ConfigPath.Replace("\\", "/"), EditorStyles.miniLabel);
    }

    void DrawControllerPicker()
    {
        EditorGUILayout.Space(6);
        EditorGUILayout.BeginHorizontal();
        GUILayout.Label("Controller", GUILayout.Width(80));
        _target = (RuntimeAnimatorController)EditorGUILayout.ObjectField(
            _target, typeof(RuntimeAnimatorController), false);

        if (_target != null)
        {
            bool isOv = _target is AnimatorOverrideController;
            GUI.backgroundColor = isOv ? new Color(0.8f, 0.5f, 0.1f) : new Color(0.2f, 0.5f, 0.8f);
            GUILayout.Label(isOv ? "OVERRIDE" : "BASE", _styleBadge,
                GUILayout.Width(62), GUILayout.Height(18));
            GUI.backgroundColor = Color.white;
        }
        EditorGUILayout.EndHorizontal();

        if (_target is AnimatorOverrideController ov && ov.runtimeAnimatorController != null)
        {
            EditorGUI.BeginDisabledGroup(true);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("  Base", GUILayout.Width(80));
            EditorGUILayout.ObjectField(ov.runtimeAnimatorController,
                typeof(AnimatorController), false);
            EditorGUILayout.EndHorizontal();
            EditorGUI.EndDisabledGroup();
        }
    }

    // ─────────────────────────────────────────────
    // CỘT TRÁI — danh sách snapshot
    // ─────────────────────────────────────────────
    void DrawLeftPanel()
    {
        EditorGUILayout.BeginVertical(GUILayout.Width(220), GUILayout.ExpandHeight(true));
        EditorGUILayout.Space(4);
        GUILayout.Label("SNAPSHOTS", EditorStyles.boldLabel);
        Divider();

        _scrollLeft = EditorGUILayout.BeginScrollView(_scrollLeft, GUILayout.ExpandHeight(true));

        if (_collection.snapshots.Count == 0)
        {
            GUILayout.Label("Chưa có snapshot nào.", EditorStyles.centeredGreyMiniLabel);
        }
        else
        {
            for (int i = 0; i < _collection.snapshots.Count; i++)
            {
                var snap = _collection.snapshots[i];
                bool selected = i == _selectedIndex;
                var  style    = selected ? _styleCardSelected : _styleCard;

                EditorGUILayout.BeginVertical(style);

                // Tên controller
                string ctrlName = Path.GetFileNameWithoutExtension(snap.controllerPath);
                GUILayout.Label(ctrlName, EditorStyles.boldLabel);

                // Type + thời gian
                EditorGUILayout.BeginHorizontal();
                GUI.backgroundColor = snap.controllerType == "Override"
                    ? new Color(0.8f, 0.5f, 0.1f) : new Color(0.2f, 0.5f, 0.8f);
                GUILayout.Label(snap.controllerType == "Override" ? "OVR" : "BASE",
                    _styleBadge, GUILayout.Width(36), GUILayout.Height(14));
                GUI.backgroundColor = Color.white;
                GUILayout.Label(snap.savedAt, EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();

                // Note
                if (!string.IsNullOrEmpty(snap.note))
                    GUILayout.Label($"📝 {snap.note}", _styleNote);

                // Số states/overrides
                int count = snap.controllerType == "Override"
                    ? snap.overrides.Count : snap.states.Count;
                GUILayout.Label($"{count} entries", EditorStyles.miniLabel);

                EditorGUILayout.EndVertical();

                // Click chọn
                Rect cardRect = GUILayoutUtility.GetLastRect();
                if (Event.current.type == EventType.MouseDown &&
                    cardRect.Contains(Event.current.mousePosition))
                {
                    _selectedIndex = i;
                    GUI.FocusControl(null);
                    LoadControllerFromSnapshot(snap);
                    Repaint();
                }

                EditorGUILayout.Space(2);
            }
        }

        EditorGUILayout.EndScrollView();
        EditorGUILayout.EndVertical();
    }

    // ─────────────────────────────────────────────
    // CỘT PHẢI — chi tiết snapshot
    // ─────────────────────────────────────────────
    void DrawRightPanel()
    {
        EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
        EditorGUILayout.Space(4);

        if (_selectedIndex < 0 || _selectedIndex >= _collection.snapshots.Count)
        {
            GUILayout.FlexibleSpace();
            GUILayout.Label("← Chọn snapshot để xem chi tiết",
                EditorStyles.centeredGreyMiniLabel);
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndVertical();
            return;
        }

        var snap = _collection.snapshots[_selectedIndex];

        // Header chi tiết
        EditorGUILayout.BeginHorizontal();
        GUILayout.Label(Path.GetFileNameWithoutExtension(snap.controllerPath),
            EditorStyles.boldLabel);
        GUILayout.FlexibleSpace();
        GUILayout.Label(snap.savedAt, EditorStyles.miniLabel);
        EditorGUILayout.EndHorizontal();

        GUILayout.Label(snap.controllerPath, EditorStyles.miniLabel);
        Divider();

        // Nội dung
        _scrollRight = EditorGUILayout.BeginScrollView(_scrollRight, GUILayout.ExpandHeight(true));

        if (snap.controllerType == "Override")
        {
            foreach (var ov in snap.overrides)
            {
                EditorGUILayout.BeginVertical(_styleCard);
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label(ov.originalClipName, EditorStyles.boldLabel, GUILayout.Width(160));
                GUILayout.Label("→", GUILayout.Width(18));
                GUILayout.Label(string.IsNullOrEmpty(ov.overrideAnimPath)
                    ? "(clip gốc)"
                    : Path.GetFileName(ov.overrideAnimPath), EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndVertical();
                EditorGUILayout.Space(2);
            }
        }
        else
        {
            foreach (var ss in snap.states)
            {
                EditorGUILayout.BeginVertical(_styleCard);
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label(ss.stateName, EditorStyles.boldLabel);
                if (ss.isDefault) GUILayout.Label("DEFAULT", _styleTag, GUILayout.Width(56));
                GUILayout.FlexibleSpace();
                GUILayout.Label($"×{ss.speed:F1}", _styleMono, GUILayout.Width(34));
                EditorGUILayout.EndHorizontal();
                GUILayout.Label(string.IsNullOrEmpty(ss.animPath)
                    ? "⚠ No clip"
                    : Path.GetFileName(ss.animPath), EditorStyles.miniLabel);
                GUILayout.Label(
                    $"Loop: {B(ss.loopTime)}  RootBlend: {B(ss.loopBlend)}",
                    EditorStyles.miniLabel);
                EditorGUILayout.EndVertical();
                EditorGUILayout.Space(2);
            }
        }

        EditorGUILayout.EndScrollView();
        EditorGUILayout.EndVertical();
    }

    // ─────────────────────────────────────────────
    // BOTTOM BAR
    // ─────────────────────────────────────────────
    void DrawBottomBar()
    {
        Divider();
        EditorGUILayout.Space(4);
        EditorGUILayout.BeginHorizontal();

        // Note input
        GUILayout.Label("Note:", GUILayout.Width(36));
        _noteInput = EditorGUILayout.TextField(_noteInput, GUILayout.Width(140));

        // Save
        GUI.backgroundColor = new Color(0.25f, 0.65f, 0.45f);
        if (GUILayout.Button("💾 Save", GUILayout.Height(26)))
        {
            DoSave();
            SaveToFile();
        }

        // Restore
        bool hasSelected = _selectedIndex >= 0 &&
                           _selectedIndex < _collection.snapshots.Count;
        GUI.enabled = hasSelected && _target != null;
        GUI.backgroundColor = new Color(0.35f, 0.55f, 0.85f);
        if (GUILayout.Button("↩ Restore", GUILayout.Height(26)))
            DoRestore();
        GUI.enabled = true;

        // Export JSON riêng
        GUI.backgroundColor = new Color(0.5f, 0.4f, 0.7f);
        if (GUILayout.Button("📤 Export", GUILayout.Height(26)))
            DoExportSingle();

        // Import JSON
        GUI.backgroundColor = new Color(0.45f, 0.45f, 0.45f);
        if (GUILayout.Button("📥 Import", GUILayout.Height(26)))
            DoImport();

        // Delete
        GUI.enabled = hasSelected;
        GUI.backgroundColor = new Color(0.75f, 0.3f, 0.3f);
        if (GUILayout.Button("🗑", GUILayout.Width(28), GUILayout.Height(26)))
        {
            _collection.snapshots.RemoveAt(_selectedIndex);
            _selectedIndex = Mathf.Clamp(_selectedIndex - 1, -1,
                _collection.snapshots.Count - 1);
            SaveToFile();
        }
        GUI.enabled = true;
        GUI.backgroundColor = Color.white;

        // Open folder
        if (GUILayout.Button("📂", GUILayout.Width(28), GUILayout.Height(26)))
            EditorUtility.RevealInFinder(ConfigPath);

        EditorGUILayout.EndHorizontal();
        EditorGUILayout.Space(4);
    }

    // ═══════════════════════════════════════════════════
    //  SAVE SNAPSHOT
    // ═══════════════════════════════════════════════════
    void DoSave()
    {
        if (_target == null) return;

        var snap = new ControllerSnapshot
        {
            controllerPath = AssetDatabase.GetAssetPath(_target),
            savedAt        = System.DateTime.Now.ToString("HH:mm:ss dd/MM/yyyy"),
            note           = _noteInput.Trim()
        };

        if (_target is AnimatorOverrideController oc)
        {
            snap.controllerType     = "Override";
            snap.baseControllerPath = AssetDatabase.GetAssetPath(oc.runtimeAnimatorController);

            var list = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            oc.GetOverrides(list);
            foreach (var kv in list)
                snap.overrides.Add(new OverrideSnapshot
                {
                    originalClipName = kv.Key  != null ? kv.Key.name  : "",
                    overrideAnimPath = kv.Value != null
                        ? AssetDatabase.GetAssetPath(kv.Value) : ""
                });
        }
        else if (_target is AnimatorController ac)
        {
            snap.controllerType = "AnimatorController";
            var sm  = ac.layers[0].stateMachine;
            string def = sm.defaultState != null ? sm.defaultState.name : "";

            foreach (var cs in sm.states)
            {
                var s    = cs.state;
                var clip = s.motion as AnimationClip;
                var cfg  = clip != null
                    ? AnimationUtility.GetAnimationClipSettings(clip)
                    : new AnimationClipSettings();

                snap.states.Add(new StateSnapshot
                {
                    stateName = s.name,
                    animPath  = clip != null ? AssetDatabase.GetAssetPath(clip) : "",
                    loopTime  = cfg.loopTime,
                    loopBlend = cfg.loopBlend,
                    speed     = s.speed,
                    isDefault = s.name == def
                });
            }
        }

        _collection.snapshots.Add(snap);
        _selectedIndex = _collection.snapshots.Count - 1;
        _noteInput     = "";
        Debug.Log($"[AnimManager] ✅ Saved snapshot → {ConfigPath}");
        Repaint();
    }

    // ═══════════════════════════════════════════════════
    //  AUTO-LOAD CONTROLLER TỪ SNAPSHOT
    // ═══════════════════════════════════════════════════
    void LoadControllerFromSnapshot(ControllerSnapshot snap)
    {
        if (string.IsNullOrEmpty(snap.controllerPath)) return;

        var loaded = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(snap.controllerPath);
        if (loaded == null)
        {
            Debug.LogWarning($"[AnimManager] ⚠ Không tìm thấy controller tại: {snap.controllerPath}");
            return;
        }

        _target = loaded;
        GUI.FocusControl(null);
    }

    // ═══════════════════════════════════════════════════
    //  RESTORE
    // ═══════════════════════════════════════════════════
    void DoRestore()
    {
        var snap = _collection.snapshots[_selectedIndex];

        if (AssetDatabase.GetAssetPath(_target) != snap.controllerPath)
        {
            EditorUtility.DisplayDialog("Anim Manager",
                "Controller # snapshot!\n pls reseclect controller.", "OK");
            return;
        }

        bool ok = EditorUtility.DisplayDialog("Restore",
            $"Restore [{snap.controllerType}] snapshot: {snap.savedAt}?",
            "Restore", "Cancel");
        if (!ok) return;

        if (snap.controllerType == "Override")
            RestoreOverride(snap);
        else
            RestoreController(snap);

        Repaint();
    }

    void RestoreOverride(ControllerSnapshot snap)
    {
        var oc = (AnimatorOverrideController)_target;
        Undo.RecordObject(oc, "Restore Override Controller");

        var list = new List<KeyValuePair<AnimationClip, AnimationClip>>();
        oc.GetOverrides(list);

        var indexMap = new Dictionary<string, int>();
        for (int i = 0; i < list.Count; i++)
            if (list[i].Key != null) indexMap[list[i].Key.name] = i;

        foreach (var s in snap.overrides)
        {
            if (!indexMap.TryGetValue(s.originalClipName, out int idx)) continue;
            var clip = string.IsNullOrEmpty(s.overrideAnimPath) ? null
                : AssetDatabase.LoadAssetAtPath<AnimationClip>(s.overrideAnimPath);
            list[idx] = new KeyValuePair<AnimationClip, AnimationClip>(list[idx].Key, clip);
        }

        oc.ApplyOverrides(list);
        EditorUtility.SetDirty(oc);
        AssetDatabase.SaveAssets();
        Debug.Log("[AnimManager] ↩ Override Restore hoàn tất.");
    }

    void RestoreController(ControllerSnapshot snap)
    {
        var ac = (AnimatorController)_target;
        Undo.RecordObject(ac, "Restore Animator Controller");
        var sm  = ac.layers[0].stateMachine;

        foreach (var ss in snap.states)
        {
            AnimatorState state = null;
            foreach (var cs in sm.states)
                if (cs.state.name == ss.stateName) { state = cs.state; break; }

            if (state == null) state = sm.AddState(ss.stateName);

            if (!string.IsNullOrEmpty(ss.animPath))
            {
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(ss.animPath);
                if (clip != null)
                {
                    state.motion = clip;
                    var cfg = AnimationUtility.GetAnimationClipSettings(clip);
                    cfg.loopTime = ss.loopTime; cfg.loopBlend = ss.loopBlend;
                    AnimationUtility.SetAnimationClipSettings(clip, cfg);
                    EditorUtility.SetDirty(clip);
                }
            }
            state.speed = ss.speed;
            if (ss.isDefault) sm.defaultState = state;
        }

        EditorUtility.SetDirty(ac);
        AssetDatabase.SaveAssets();
        Debug.Log("[AnimManager] ↩ Controller Restore hoàn tất.");
    }

    // ═══════════════════════════════════════════════════
    //  FILE I/O
    // ═══════════════════════════════════════════════════
    void SaveToFile()
    {
        Directory.CreateDirectory(ConfigDir);
        string json = JsonUtility.ToJson(_collection, prettyPrint: true);
        File.WriteAllText(ConfigPath, json);
    }

    void LoadFromFile()
    {
        if (!File.Exists(ConfigPath)) return;
        string json = File.ReadAllText(ConfigPath);
        _collection = JsonUtility.FromJson<SnapshotCollection>(json)
                      ?? new SnapshotCollection();
    }

    void DoExportSingle()
    {
        if (_selectedIndex < 0) return;
        string path = EditorUtility.SaveFilePanel(
            "Export Snapshot", "", "anim_snapshot", "json");
        if (string.IsNullOrEmpty(path)) return;

        string json = JsonUtility.ToJson(_collection.snapshots[_selectedIndex], prettyPrint: true);
        File.WriteAllText(path, json);
        Debug.Log($"[AnimManager] 📤 Exported → {path}");
    }

    void DoImport()
    {
        string path = EditorUtility.OpenFilePanel("Import Snapshot", "", "json");
        if (string.IsNullOrEmpty(path)) return;

        string json = File.ReadAllText(path);
        var snap = JsonUtility.FromJson<ControllerSnapshot>(json);
        if (snap == null) { Debug.LogError("[AnimManager] ❌ File JSON không hợp lệ."); return; }

        _collection.snapshots.Add(snap);
        _selectedIndex = _collection.snapshots.Count - 1;
        SaveToFile();
        Debug.Log($"[AnimManager] 📥 Imported: {path}");
        Repaint();
    }

    // ═══════════════════════════════════════════════════
    //  HELPERS
    // ═══════════════════════════════════════════════════
    static string B(bool v) => v ? "✅" : "❌";

    void Divider() => EditorGUI.DrawRect(
        GUILayoutUtility.GetRect(0, 1, GUILayout.ExpandWidth(true)),
        new Color(0.35f, 0.35f, 0.35f, 0.5f));

    void InitStyles()
    {
        if (_stylesReady) return;

        _styleHeader = new GUIStyle(EditorStyles.boldLabel)
            { fontSize = 14, alignment = TextAnchor.MiddleLeft };
        _styleHeader.normal.textColor = new Color(0.9f, 0.9f, 1f);

        _styleCard = new GUIStyle("HelpBox")
            { padding = new RectOffset(8, 8, 5, 5) };

        _styleCardSelected = new GUIStyle("HelpBox")
            { padding = new RectOffset(8, 8, 5, 5) };
        _styleCardSelected.normal.background = MakeTex(new Color(0.2f, 0.35f, 0.55f, 0.5f));

        _styleTag = new GUIStyle(EditorStyles.miniLabel)
            { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
        _styleTag.normal.textColor  = new Color(0.4f, 1f, 0.6f);
        _styleTag.normal.background = MakeTex(new Color(0.15f, 0.35f, 0.2f));

        _styleMono = new GUIStyle(EditorStyles.miniLabel)
            { alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold };
        _styleMono.normal.textColor = new Color(1f, 0.85f, 0.4f);

        _styleBadge = new GUIStyle(EditorStyles.miniLabel)
            { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
        _styleBadge.normal.textColor  = Color.white;
        _styleBadge.normal.background = MakeTex(new Color(0.2f, 0.2f, 0.3f));

        _styleNote = new GUIStyle(EditorStyles.miniLabel);
        _styleNote.normal.textColor = new Color(0.8f, 0.8f, 0.5f);

        _stylesReady = true;
    }

    static Texture2D MakeTex(Color c)
    {
        var t = new Texture2D(1, 1);
        t.SetPixel(0, 0, c); t.Apply(); return t;
    }
}
