#if UNITY_EDITOR
// Đặt file này vào Assets/Editor/
// Mở cửa sổ: Tools > Play Keeper > Open Window
//
// Cách hoạt động (chế độ Auto):
//  1. Bấm Play: sau vài frame script chụp "baseline" (trạng thái ban đầu) của mọi component trong scene.
//  2. Trong lúc Play, script tự quét định kỳ và so sánh với baseline. Cửa sổ hiển thị:
//       tên GameObject > component > từng giá trị đổi (cũ -> mới), component mới thêm [+], component bị xóa [-].
//     Có thể bỏ tick những thay đổi không muốn giữ.
//  3. Bấm Stop: các thay đổi đã tick được áp dụng vào scene ở Edit Mode
//     (tự động, hoặc bấm "Apply selected" nếu tắt Auto apply).
//
// Chế độ phạm vi: "Toàn bộ scene" (mặc định, không cần tự thêm object) hoặc "Chỉ danh sách theo dõi".

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// ============================================================
//  Settings + change-set model (serializable)
// ============================================================
[Serializable]
internal class PKTrackEntry
{
    public string scene;
    public string path;
    public bool children;
    [NonSerialized] public GameObject runtimeGo;
}

[Serializable]
internal class PKSettings
{
    public bool enabled = true;
    public int scope = 0;               // 0 = toàn bộ scene, 1 = chỉ danh sách theo dõi
    public bool autoScan = true;
    public float scanInterval = 1f;
    public bool ignoreTransform = true;
    public string ignoreTypes = "";     // tên type, cách nhau bởi dấu phẩy
    public bool autoApply = true;
    public bool syncStructure = true;   // áp dụng add/remove component
    public bool applyValues = true;     // áp dụng giá trị
    public List<PKTrackEntry> entries = new List<PKTrackEntry>();
}

[Serializable]
internal class PKPropChange
{
    public string id, path, label, oldDisp, newDisp, newValue;
    public bool include = true;
}

[Serializable]
internal class PKCompChange
{
    public const int Modified = 0, Added = 1, Removed = 2;
    public string id, typeName, shortName;
    public int occurrence, kind;
    public bool include = true;
    public List<PKPropChange> props = new List<PKPropChange>();
}

[Serializable]
internal class PKGoChange
{
    public string id, key, scene, path;
    public bool include = true;
    public List<PKCompChange> comps = new List<PKCompChange>();
}

[Serializable]
internal class PKChangeSet
{
    public string time;
    public List<PKGoChange> gos = new List<PKGoChange>();
    public List<string> runtimeNew = new List<string>();   // object sinh ra lúc runtime (chỉ hiển thị)
    public List<string> runtimeGone = new List<string>();  // object bị xóa lúc runtime (chỉ hiển thị)
}

// ============================================================
//  Core
// ============================================================
[InitializeOnLoad]
public static class PlayModeValueKeeper
{
    const string PendingKey = "PlayKeeper.PendingChanges";
    const int BaselineDelayTicks = 5; // số tick editor chờ sau khi vào Play để Awake/Start chạy xong

    // ---------- Snapshot classes ----------
    class PropSnap { public string path, label, value, disp; }
    class CompSnap
    {
        public string typeName, shortName; public int occ;
        public List<PropSnap> props = new List<PropSnap>();
        public Dictionary<string, PropSnap> map = new Dictionary<string, PropSnap>();
    }
    class GoSnap { public string key, scene, path; public List<CompSnap> comps = new List<CompSnap>(); }
    class Baseline
    {
        public Dictionary<string, GoSnap> gos;
        public HashSet<string> skipped;
        public string time; public int goCount, compCount, dup;
    }
    [Serializable] class CurveData { public Keyframe[] keys; public WrapMode pre; public WrapMode post; }

    static readonly HashSet<string> skipRoot = new HashSet<string>
    {
        "m_Script", "m_GameObject", "m_ObjectHideFlags", "m_EditorHideFlags",
        "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset",
        "m_EditorClassIdentifier", "m_PrefabInternal"
    };

    // ---------- State ----------
    static Baseline _base;
    static int baselineTicks;
    internal static PKChangeSet Live;          // thay đổi đang phát hiện (Play Mode)
    internal static PKChangeSet LastApplied;   // lần áp dụng gần nhất
    internal static double LastScan;
    static readonly HashSet<string> Excluded = new HashSet<string>(); // id đã bị bỏ tick
    static PKChangeSet _pending;

    internal static bool BaselineReady { get { return _base != null; } }
    internal static string BaselineInfo
    {
        get
        {
            return _base == null ? "" :
                _base.goCount + " GameObject, " + _base.compCount + " component (lúc " + _base.time + ")" +
                (_base.dup > 0 ? ", bỏ qua " + _base.dup + " object trùng đường dẫn" : "");
        }
    }

    // ---------- Settings / log ----------
    static PKSettings _s;
    static string PrefKey { get { return "PlayKeeper.Settings." + Application.dataPath.GetHashCode(); } }

    internal static PKSettings S
    {
        get
        {
            if (_s == null)
            {
                var j = EditorPrefs.GetString(PrefKey, "");
                _s = string.IsNullOrEmpty(j) ? new PKSettings() : JsonUtility.FromJson<PKSettings>(j);
                if (_s == null) _s = new PKSettings();
                if (_s.entries == null) _s.entries = new List<PKTrackEntry>();
            }
            return _s;
        }
    }

    internal static void SaveSettings() { EditorPrefs.SetString(PrefKey, JsonUtility.ToJson(S)); }

    internal static readonly List<string> LogLines = new List<string>();

    internal static void Log(string msg, bool warning = false)
    {
        LogLines.Add(DateTime.Now.ToString("HH:mm:ss  ") + msg);
        if (LogLines.Count > 100) LogLines.RemoveAt(0);
        if (warning) Debug.LogWarning("[PlayKeeper] " + msg); else Debug.Log("[PlayKeeper] " + msg);
        foreach (var w in Resources.FindObjectsOfTypeAll<PlayKeeperWindow>()) w.Repaint();
    }

    static PlayModeValueKeeper()
    {
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }

    // ---------- Include / exclude ----------
    internal static void SetInclude(string id, bool include)
    {
        if (include) Excluded.Remove(id); else Excluded.Add(id);
    }

    // ---------- Pending ----------
    internal static PKChangeSet GetPending()
    {
        if (_pending == null)
        {
            var j = SessionState.GetString(PendingKey, "");
            if (!string.IsNullOrEmpty(j)) _pending = JsonUtility.FromJson<PKChangeSet>(j);
        }
        return _pending;
    }

    internal static void SetPending(PKChangeSet cs)
    {
        _pending = cs;
        if (cs == null) SessionState.EraseString(PendingKey);
        else SessionState.SetString(PendingKey, JsonUtility.ToJson(cs));
    }

    internal static void SavePending()
    {
        if (_pending != null) SessionState.SetString(PendingKey, JsonUtility.ToJson(_pending));
    }

    internal static void ApplyPending()
    {
        var cs = GetPending();
        SetPending(null);
        if (cs == null) return;
        ApplyChangeSet(cs);
        LastApplied = cs;
    }

    internal static void DiscardPending()
    {
        SetPending(null);
        Log("Đã bỏ các thay đổi đang chờ.");
    }

    // ---------- Tracking list (scope = danh sách) ----------
    internal static void AddEntry(GameObject go, bool children)
    {
        if (go == null || !go.scene.IsValid()) return; // bỏ qua prefab asset
        string scene = go.scene.name, path = GetPath(go.transform);
        PKTrackEntry e = S.entries.Find(x => x.scene == scene && x.path == path);
        if (e == null) { e = new PKTrackEntry { scene = scene, path = path }; S.entries.Add(e); }
        e.children = children;
        if (Application.isPlaying) e.runtimeGo = go;
        SaveSettings();
        Log("Track: " + path + (children ? " (+children)" : ""));

        if (Application.isPlaying && _base != null) // object thêm giữa chừng: lấy baseline từ trạng thái hiện tại
        {
            var list = new List<GameObject>();
            ExpandGO(go, children, new HashSet<GameObject>(), list);
            int dup = 0, cc = 0;
            var snap = Capture(list, _base.skipped, ref dup, ref cc);
            foreach (var kv in snap) if (!_base.gos.ContainsKey(kv.Key)) _base.gos[kv.Key] = kv.Value;
        }
    }

    internal static GameObject ResolveEntry(PKTrackEntry e)
    {
        if (e.runtimeGo != null) return e.runtimeGo;
        return FindGO(e.scene, e.path);
    }

    static void ExpandGO(GameObject go, bool children, HashSet<GameObject> set, List<GameObject> list)
    {
        if (children)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
                if (set.Add(t.gameObject)) list.Add(t.gameObject);
        }
        else if (set.Add(go)) list.Add(go);
    }

    static List<GameObject> ScopeGOs()
    {
        var list = new List<GameObject>();
        var set = new HashSet<GameObject>();
        if (S.scope == 0)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                foreach (var root in sc.GetRootGameObjects()) ExpandGO(root, true, set, list);
            }
        }
        else
        {
            foreach (var e in S.entries)
            {
                var go = ResolveEntry(e);
                if (go != null) ExpandGO(go, e.children, set, list);
            }
        }
        return list;
    }

    static HashSet<string> IgnoreSet()
    {
        var h = new HashSet<string>();
        if (S.ignoreTransform) { h.Add("transform"); h.Add("recttransform"); }
        foreach (var n in (S.ignoreTypes ?? "").Split(new[] { ',', ';', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            h.Add(n.Trim().ToLowerInvariant());
        return h;
    }

    // ---------- Menu ----------
    [MenuItem("Tools/Animator/Play Keeper/Open Window")]
    static void OpenWindow() { PlayKeeperWindow.Open(); }

    [MenuItem("CONTEXT/Component/Track GameObject (Play Keeper)")]
    static void TrackFromComponent(MenuCommand cmd)
    {
        var c = cmd.context as Component;
        if (c != null) AddEntry(c.gameObject, false);
    }

    [MenuItem("GameObject/Play Keeper/Track (+Children)", false, 50)]
    static void TrackWithChildren() { foreach (var go in Selection.gameObjects) AddEntry(go, true); }

    [MenuItem("GameObject/Play Keeper/Track (only this)", false, 51)]
    static void TrackOnly() { foreach (var go in Selection.gameObjects) AddEntry(go, false); }

    [MenuItem("GameObject/Play Keeper/Track (+Children)", true)]
    static bool TrackWithChildrenValidate() { return Selection.gameObjects.Length > 0; }

    [MenuItem("GameObject/Play Keeper/Track (only this)", true)]
    static bool TrackOnlyValidate() { return Selection.gameObjects.Length > 0; }

    // ---------- Play mode hooks ----------
    static void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (!S.enabled) return;

        if (state == PlayModeStateChange.EnteredPlayMode)
        {
            Excluded.Clear();
            Live = null;
            LastApplied = null;
            _base = null;
            baselineTicks = BaselineDelayTicks;
            EditorApplication.update -= BaselineTick;
            EditorApplication.update += BaselineTick;
        }
        else if (state == PlayModeStateChange.ExitingPlayMode)
        {
            EditorApplication.update -= BaselineTick;
            if (_base != null)
            {
                ScanNow(); // quét lần cuối
                var cs = Live;
                if (cs != null && cs.gos.Count > 0)
                {
                    SetPending(cs);
                    Log("Phát hiện thay đổi trên " + cs.gos.Count + " GameObject lúc Stop.");
                }
                else Log("Không có thay đổi nào cần giữ.");
            }
            _base = null;
            Live = null;
            foreach (var e in S.entries) e.runtimeGo = null;
        }
        else if (state == PlayModeStateChange.EnteredEditMode)
        {
            var p = GetPending();
            if (p != null && p.gos.Count > 0 && S.autoApply) ApplyPending();
            else foreach (var w in Resources.FindObjectsOfTypeAll<PlayKeeperWindow>()) w.Repaint();
        }
    }

    static void BaselineTick()
    {
        if (!Application.isPlaying) { EditorApplication.update -= BaselineTick; return; }
        if (--baselineTicks > 0) return;
        EditorApplication.update -= BaselineTick;
        TakeBaseline();
    }

    internal static void TakeBaseline()
    {
        if (!Application.isPlaying) return;
        var ig = IgnoreSet();
        int dup = 0, cc = 0;
        var gos = Capture(ScopeGOs(), ig, ref dup, ref cc);
        _base = new Baseline
        {
            gos = gos, skipped = ig, time = DateTime.Now.ToString("HH:mm:ss"),
            goCount = gos.Count, compCount = cc, dup = dup
        };
        Live = new PKChangeSet { time = _base.time };
        LastScan = EditorApplication.timeSinceStartup;
        Log("Baseline: " + BaselineInfo);
    }

    internal static void ScanNow()
    {
        if (!Application.isPlaying || _base == null || !S.enabled) return;
        int dup = 0, cc = 0;
        var ig = IgnoreSet();
        var cur = Capture(ScopeGOs(), _base.skipped, ref dup, ref cc);
        Live = Diff(_base, cur, ig);
        LastScan = EditorApplication.timeSinceStartup;
    }

    // ---------- Capture ----------
    static Dictionary<string, GoSnap> Capture(IEnumerable<GameObject> gos, HashSet<string> ignore, ref int dup, ref int compCount)
    {
        var res = new Dictionary<string, GoSnap>();
        foreach (var go in gos)
        {
            if (go == null) continue;
            string path = GetPath(go.transform);
            string key = go.scene.name + "|" + path;
            if (res.ContainsKey(key)) { dup++; continue; }
            var gs = new GoSnap { key = key, scene = go.scene.name, path = path };
            var occ = new Dictionary<Type, int>();
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null) continue; // missing script
                var t = c.GetType();
                int o; occ.TryGetValue(t, out o); occ[t] = o + 1;
                if (ignore.Contains(t.Name.ToLowerInvariant())) continue;
                gs.comps.Add(CaptureComp(c, o));
                compCount++;
            }
            res[key] = gs;
        }
        return res;
    }

    static CompSnap CaptureComp(Component c, int occurrence)
    {
        var cs = new CompSnap { typeName = c.GetType().AssemblyQualifiedName, shortName = c.GetType().Name, occ = occurrence };
        using (var so = new SerializedObject(c))
        {
            var it = so.GetIterator();
            bool enter = true;
            while (it.Next(enter))
            {
                enter = it.propertyType == SerializedPropertyType.Generic;
                if (skipRoot.Contains(it.propertyPath)) continue;
                string v, d;
                if (!TryGet(it, out v, out d)) continue;
                var ps = new PropSnap { path = it.propertyPath, label = Pretty(it.propertyPath), value = v, disp = d };
                cs.props.Add(ps);
                cs.map[ps.path] = ps;
            }
        }
        return cs;
    }

    static string Pretty(string path)
    {
        path = path.Replace(".Array.size", " (size)").Replace(".Array.data[", "[");
        var seg = path.Split('.');
        for (int i = 0; i < seg.Length; i++)
            if (seg[i].StartsWith("m_")) seg[i] = seg[i].Substring(2);
        return string.Join(".", seg);
    }

    static string Trunc(string s, int n) { return s.Length <= n ? s : s.Substring(0, n) + "…"; }

    static bool TryGet(SerializedProperty p, out string v, out string d)
    {
        v = null; d = null;
        var inv = CultureInfo.InvariantCulture;
        switch (p.propertyType)
        {
            case SerializedPropertyType.Integer: v = p.longValue.ToString(inv); d = v; return true;
            case SerializedPropertyType.ArraySize:
            case SerializedPropertyType.LayerMask:
            case SerializedPropertyType.Character: v = p.intValue.ToString(inv); d = v; return true;
            case SerializedPropertyType.Boolean: v = p.boolValue ? "1" : "0"; d = p.boolValue ? "true" : "false"; return true;
            case SerializedPropertyType.Float: v = p.floatValue.ToString("R", inv); d = p.floatValue.ToString("0.####", inv); return true;
            case SerializedPropertyType.String: v = p.stringValue ?? ""; d = "\"" + Trunc(v, 40) + "\""; return true;
            case SerializedPropertyType.Enum:
                {
                    int ei = p.enumValueIndex; v = ei.ToString(inv);
                    var names = p.enumDisplayNames;
                    d = (ei >= 0 && ei < names.Length) ? names[ei] : v;
                    return true;
                }
            case SerializedPropertyType.Color: v = JsonUtility.ToJson(p.colorValue); d = "#" + ColorUtility.ToHtmlStringRGBA(p.colorValue); return true;
            case SerializedPropertyType.Vector2: v = JsonUtility.ToJson(p.vector2Value); d = p.vector2Value.ToString("0.###"); return true;
            case SerializedPropertyType.Vector3: v = JsonUtility.ToJson(p.vector3Value); d = p.vector3Value.ToString("0.###"); return true;
            case SerializedPropertyType.Vector4: v = JsonUtility.ToJson(p.vector4Value); d = p.vector4Value.ToString("0.###"); return true;
            case SerializedPropertyType.Quaternion: v = JsonUtility.ToJson(p.quaternionValue); d = "euler " + p.quaternionValue.eulerAngles.ToString("0.#"); return true;
            case SerializedPropertyType.Rect: v = JsonUtility.ToJson(p.rectValue); d = p.rectValue.ToString("0.##"); return true;
            case SerializedPropertyType.Bounds: v = JsonUtility.ToJson(p.boundsValue); d = p.boundsValue.ToString("0.##"); return true;
            case SerializedPropertyType.Vector2Int: v = JsonUtility.ToJson(p.vector2IntValue); d = p.vector2IntValue.ToString(); return true;
            case SerializedPropertyType.Vector3Int: v = JsonUtility.ToJson(p.vector3IntValue); d = p.vector3IntValue.ToString(); return true;
            case SerializedPropertyType.AnimationCurve:
                {
                    var cv = p.animationCurveValue;
                    if (cv == null) return false;
                    v = JsonUtility.ToJson(new CurveData { keys = cv.keys, pre = cv.preWrapMode, post = cv.postWrapMode });
                    d = "Curve (" + cv.length + " keys)";
                    return true;
                }
            case SerializedPropertyType.ObjectReference:
                {
                    var o = p.objectReferenceValue;
                    v = EncodeRef(o);
                    d = o == null ? "None" : o.name + " (" + o.GetType().Name + ")";
                    return true;
                }
            default: return false;
        }
    }

    // ---------- Diff ----------
    static PKChangeSet Diff(Baseline b, Dictionary<string, GoSnap> cur, HashSet<string> ignoreNow)
    {
        var cs = new PKChangeSet { time = DateTime.Now.ToString("HH:mm:ss") };

        foreach (var kv in cur)
        {
            var cg = kv.Value;
            GoSnap bg;
            if (!b.gos.TryGetValue(kv.Key, out bg)) { cs.runtimeNew.Add(cg.path); continue; }

            var baseMap = new Dictionary<string, CompSnap>();
            foreach (var bc in bg.comps) baseMap[bc.typeName + "#" + bc.occ] = bc;
            var curMap = new Dictionary<string, CompSnap>();
            foreach (var cc in cg.comps) curMap[cc.typeName + "#" + cc.occ] = cc;

            PKGoChange gch = null;
            Func<PKGoChange> getGo = () =>
            {
                if (gch == null)
                {
                    gch = new PKGoChange { id = "G|" + cg.key, key = cg.key, scene = cg.scene, path = cg.path };
                    gch.include = !Excluded.Contains(gch.id);
                    cs.gos.Add(gch);
                }
                return gch;
            };

            foreach (var cc in cg.comps)
            {
                string lname = cc.shortName.ToLowerInvariant();
                if (ignoreNow.Contains(lname)) continue;
                string ck = cc.typeName + "#" + cc.occ;
                string cid = "C|" + cg.key + "|" + ck;
                CompSnap bc;
                if (!baseMap.TryGetValue(ck, out bc))
                {
                    if (b.skipped.Contains(lname)) continue; // type bị bỏ qua lúc chụp baseline
                    var add = NewComp(cid, cc, PKCompChange.Added);
                    foreach (var pr in cc.props)
                        add.props.Add(NewProp(cid, pr, "", pr.disp));
                    getGo().comps.Add(add);
                }
                else
                {
                    PKCompChange mod = null;
                    foreach (var pr in cc.props)
                    {
                        PropSnap bp;
                        bool has = bc.map.TryGetValue(pr.path, out bp);
                        if (has && bp.value == pr.value) continue;
                        if (mod == null) mod = NewComp(cid, cc, PKCompChange.Modified);
                        mod.props.Add(NewProp(cid, pr, has ? bp.disp : "—", pr.disp));
                    }
                    if (mod != null) getGo().comps.Add(mod);
                }
            }

            foreach (var bc in bg.comps)
            {
                if (ignoreNow.Contains(bc.shortName.ToLowerInvariant())) continue;
                string ck = bc.typeName + "#" + bc.occ;
                if (curMap.ContainsKey(ck)) continue;
                getGo().comps.Add(NewComp("C|" + cg.key + "|" + ck, bc, PKCompChange.Removed));
            }
        }

        foreach (var kv in b.gos)
        {
            if (cur.ContainsKey(kv.Key)) continue;
            if (FindGO(kv.Value.scene, kv.Value.path) == null) cs.runtimeGone.Add(kv.Value.path);
        }
        return cs;
    }

    static PKCompChange NewComp(string id, CompSnap c, int kind)
    {
        var cc = new PKCompChange { id = id + "|" + kind, typeName = c.typeName, shortName = c.shortName, occurrence = c.occ, kind = kind };
        cc.include = !Excluded.Contains(cc.id);
        return cc;
    }

    static PKPropChange NewProp(string compId, PropSnap p, string oldDisp, string newDisp)
    {
        var pc = new PKPropChange { id = compId + "|" + p.path, path = p.path, label = p.label, oldDisp = oldDisp, newDisp = newDisp, newValue = p.value };
        pc.include = !Excluded.Contains(pc.id);
        return pc;
    }

    internal static void Summarize(PKChangeSet cs, out int modifiedProps, out int added, out int removed)
    {
        modifiedProps = added = removed = 0;
        foreach (var g in cs.gos)
            foreach (var c in g.comps)
            {
                if (c.kind == PKCompChange.Added) added++;
                else if (c.kind == PKCompChange.Removed) removed++;
                else modifiedProps += c.props.Count;
            }
    }

    // ---------- Apply ----------
    static void ApplyChangeSet(PKChangeSet cs)
    {
        int rem = 0, add = 0, props = 0, missing = 0;
        var targets = new List<KeyValuePair<GameObject, PKGoChange>>();
        foreach (var g in cs.gos)
        {
            if (!g.include) continue;
            var go = FindGO(g.scene, g.path);
            if (go == null) { missing++; Log("Không tìm thấy GameObject: " + g.path, true); continue; }
            targets.Add(new KeyValuePair<GameObject, PKGoChange>(go, g));
        }

        // Lượt 1: cấu trúc (xóa/thêm component)
        if (S.syncStructure)
        {
            foreach (var kv in targets)
            {
                var go = kv.Key;
                foreach (var c in kv.Value.comps.Where(x => x.include && x.kind == PKCompChange.Removed).OrderByDescending(x => x.occurrence))
                {
                    var t = Type.GetType(c.typeName);
                    if (t == null) continue;
                    var l = ExactComps(go, t);
                    if (c.occurrence >= l.Count) continue;
                    try { Undo.DestroyObjectImmediate(l[c.occurrence]); rem++; Log("Xóa " + c.shortName + " khỏi " + go.name); }
                    catch (Exception ex) { Log("Không xóa được " + c.shortName + " trên " + go.name + ": " + ex.Message, true); }
                }
                foreach (var c in kv.Value.comps.Where(x => x.include && x.kind == PKCompChange.Added).OrderBy(x => x.occurrence))
                {
                    var t = Type.GetType(c.typeName);
                    if (t == null) continue;
                    int guard = 0;
                    while (ExactComps(go, t).Count <= c.occurrence && guard++ < 8)
                    {
                        Component nc = null;
                        try { nc = Undo.AddComponent(go, t); }
                        catch (Exception ex) { Log("Không thêm được " + c.shortName + " vào " + go.name + ": " + ex.Message, true); break; }
                        if (nc == null) { Log("Không thêm được " + c.shortName + " vào " + go.name, true); break; }
                        add++; Log("Thêm " + c.shortName + " vào " + go.name);
                    }
                }
            }
        }

        // Lượt 2: giá trị
        if (S.applyValues)
        {
            foreach (var kv in targets)
                foreach (var c in kv.Value.comps)
                {
                    if (!c.include || c.kind == PKCompChange.Removed) continue;
                    var t = Type.GetType(c.typeName);
                    if (t == null) continue;
                    var l = ExactComps(kv.Key, t);
                    if (c.occurrence >= l.Count) continue;
                    props += ApplyProps(l[c.occurrence], c);
                }
        }

        foreach (var kv in targets)
            if (kv.Key.scene.IsValid()) EditorSceneManager.MarkSceneDirty(kv.Key.scene);

        Log("Đã áp dụng: " + props + " giá trị, +" + add + " / −" + rem + " component trên " + targets.Count + " GameObject" +
            (missing > 0 ? " (" + missing + " không tìm thấy)" : "") + ".");
    }

    static int ApplyProps(Component comp, PKCompChange cc)
    {
        int n = 0;
        using (var so = new SerializedObject(comp))
        {
            foreach (var pr in cc.props)
            {
                if (!pr.include) continue;
                var p = so.FindProperty(pr.path);
                if (p == null) continue;
                try { TrySet(p, pr.newValue); n++; }
                catch (Exception ex) { Log("Lỗi set " + pr.path + ": " + ex.Message, true); }
            }
            so.ApplyModifiedProperties(); // có Undo
        }
        EditorUtility.SetDirty(comp);
        return n;
    }

    static void TrySet(SerializedProperty p, string v)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (p.propertyType)
        {
            case SerializedPropertyType.Integer: p.longValue = long.Parse(v, inv); break;
            case SerializedPropertyType.ArraySize:
            case SerializedPropertyType.LayerMask:
            case SerializedPropertyType.Character: p.intValue = int.Parse(v, inv); break;
            case SerializedPropertyType.Boolean: p.boolValue = v == "1"; break;
            case SerializedPropertyType.Float: p.floatValue = float.Parse(v, inv); break;
            case SerializedPropertyType.String: p.stringValue = v; break;
            case SerializedPropertyType.Enum: p.enumValueIndex = int.Parse(v, inv); break;
            case SerializedPropertyType.Color: p.colorValue = JsonUtility.FromJson<Color>(v); break;
            case SerializedPropertyType.Vector2: p.vector2Value = JsonUtility.FromJson<Vector2>(v); break;
            case SerializedPropertyType.Vector3: p.vector3Value = JsonUtility.FromJson<Vector3>(v); break;
            case SerializedPropertyType.Vector4: p.vector4Value = JsonUtility.FromJson<Vector4>(v); break;
            case SerializedPropertyType.Quaternion: p.quaternionValue = JsonUtility.FromJson<Quaternion>(v); break;
            case SerializedPropertyType.Rect: p.rectValue = JsonUtility.FromJson<Rect>(v); break;
            case SerializedPropertyType.Bounds: p.boundsValue = JsonUtility.FromJson<Bounds>(v); break;
            case SerializedPropertyType.Vector2Int: p.vector2IntValue = JsonUtility.FromJson<Vector2Int>(v); break;
            case SerializedPropertyType.Vector3Int: p.vector3IntValue = JsonUtility.FromJson<Vector3Int>(v); break;
            case SerializedPropertyType.AnimationCurve:
                {
                    var d = JsonUtility.FromJson<CurveData>(v);
                    p.animationCurveValue = new AnimationCurve(d.keys) { preWrapMode = d.pre, postWrapMode = d.post };
                    break;
                }
            case SerializedPropertyType.ObjectReference:
                {
                    UnityEngine.Object o;
                    if (DecodeRef(v, out o)) p.objectReferenceValue = o; // không resolve được thì giữ nguyên giá trị cũ
                    break;
                }
        }
    }

    // ---------- Object reference ----------
    // Asset : "A|assetPath|name|typeAQN"
    // Scene : "S|sceneName|goPath|typeAQN|occurrence"  (typeAQN = GameObject nếu là GameObject)
    static string EncodeRef(UnityEngine.Object o)
    {
        if (o == null) return "";
        string ap = AssetDatabase.GetAssetPath(o);
        if (!string.IsNullOrEmpty(ap))
            return "A|" + ap + "|" + o.name + "|" + o.GetType().AssemblyQualifiedName;

        var comp = o as Component;
        if (comp != null)
            return "S|" + comp.gameObject.scene.name + "|" + GetPath(comp.transform) + "|" +
                   comp.GetType().AssemblyQualifiedName + "|" + OccurrenceOf(comp);
        var go = o as GameObject;
        if (go != null)
            return "S|" + go.scene.name + "|" + GetPath(go.transform) + "|" + typeof(GameObject).AssemblyQualifiedName + "|0";
        return "";
    }

    static bool DecodeRef(string s, out UnityEngine.Object result)
    {
        result = null;
        if (string.IsNullOrEmpty(s)) return true; // null reference
        var a = s.Split('|');
        if (a[0] == "A" && a.Length >= 4)
        {
            var type = Type.GetType(a[3]);
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(a[1]))
                if (o != null && o.name == a[2] && (type == null || type.IsInstanceOfType(o))) { result = o; return true; }
            result = AssetDatabase.LoadMainAssetAtPath(a[1]);
            return result != null;
        }
        if (a[0] == "S" && a.Length >= 5)
        {
            var go = FindGO(a[1], a[2]);
            if (go == null) return false;
            var type = Type.GetType(a[3]);
            if (type == typeof(GameObject)) { result = go; return true; }
            if (type == null) return false;
            var comps = ExactComps(go, type);
            int idx = int.Parse(a[4]);
            if (idx < comps.Count) { result = comps[idx]; return true; }
        }
        return false;
    }

    // ---------- Helpers ----------
    internal static string GetPath(Transform t)
    {
        var path = t.name;
        while (t.parent != null) { t = t.parent; path = t.name + "/" + path; }
        return path;
    }

    static List<Component> ExactComps(GameObject go, Type type)
    {
        var res = new List<Component>();
        foreach (var c in go.GetComponents<Component>())
            if (c != null && c.GetType() == type) res.Add(c);
        return res;
    }

    static int OccurrenceOf(Component c)
    {
        return ExactComps(c.gameObject, c.GetType()).IndexOf(c);
    }

    internal static GameObject FindGO(string sceneName, string path)
    {
        var parts = path.Split('/');
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            var sc = SceneManager.GetSceneAt(i);
            if (!sc.isLoaded || sc.name != sceneName) continue;
            foreach (var root in sc.GetRootGameObjects())
            {
                if (root.name != parts[0]) continue;
                Transform t = root.transform;
                for (int k = 1; k < parts.Length && t != null; k++) t = t.Find(parts[k]);
                if (t != null) return t.gameObject;
            }
        }
        return null;
    }
}

// ============================================================
//  GUI
// ============================================================
public class PlayKeeperWindow : EditorWindow
{
    int tab;
    Vector2 scroll, scrollList, scrollLog;
    string search = "";
    bool addWithChildren = true;
    bool showRuntime;
    readonly HashSet<string> expanded = new HashSet<string>();
    GUIStyle rich, richFold;

    public static void Open()
    {
        var w = GetWindow<PlayKeeperWindow>("Play Keeper");
        w.minSize = new Vector2(420, 460);
        w.Show();
    }

    void OnEnable()
    {
        EditorApplication.playModeStateChanged += OnPlayState;
        Selection.selectionChanged += Repaint;
    }

    void OnDisable()
    {
        EditorApplication.playModeStateChanged -= OnPlayState;
        Selection.selectionChanged -= Repaint;
    }

    void OnPlayState(PlayModeStateChange s) { Repaint(); }

    void OnInspectorUpdate() { if (Application.isPlaying) Repaint(); }

    // Quét định kỳ khi cửa sổ đang mở
    void Update()
    {
        var s = PlayModeValueKeeper.S;
        if (!Application.isPlaying || !s.enabled || !s.autoScan || !PlayModeValueKeeper.BaselineReady) return;
        if (EditorApplication.timeSinceStartup - PlayModeValueKeeper.LastScan >= s.scanInterval)
        {
            PlayModeValueKeeper.ScanNow();
            Repaint();
        }
    }

    void EnsureStyles()
    {
        if (rich != null) return;
        rich = new GUIStyle(EditorStyles.label) { richText = true, clipping = TextClipping.Clip };
        richFold = new GUIStyle(EditorStyles.foldout) { richText = true };
    }

    static string Esc(string s) { return string.IsNullOrEmpty(s) ? "" : s.Replace("<", "＜").Replace(">", "＞"); }

    void OnGUI()
    {
        EnsureStyles();
        tab = GUILayout.Toolbar(tab, new[] { "Thay đổi", "Cài đặt" });
        GUILayout.Space(4);
        if (tab == 0) DrawChanges(); else DrawSettings();
    }

    // ------------------------------------------------------------
    //  Tab: Thay đổi
    // ------------------------------------------------------------
    void DrawChanges()
    {
        var s = PlayModeValueKeeper.S;
        bool playing = Application.isPlaying;

        if (!s.enabled)
        {
            EditorGUILayout.HelpBox("Play Keeper đang tắt. Bật lại ở tab Cài đặt.", MessageType.Info);
            return;
        }

        PKChangeSet cs = null;
        bool editable = false;
        string title = "";

        if (playing)
        {
            if (PlayModeValueKeeper.BaselineReady)
                EditorGUILayout.HelpBox("Đang theo dõi: " + PlayModeValueKeeper.BaselineInfo, MessageType.Info);
            else
                EditorGUILayout.HelpBox("Đang chờ lấy baseline (sau vài frame đầu của Play Mode)...", MessageType.Warning);

            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(!PlayModeValueKeeper.BaselineReady))
            {
                if (GUILayout.Button("Scan now")) PlayModeValueKeeper.ScanNow();
                if (GUILayout.Button("Reset baseline")) PlayModeValueKeeper.TakeBaseline();
            }
            EditorGUILayout.EndHorizontal();

            cs = PlayModeValueKeeper.Live;
            editable = true;
            title = "Thay đổi đang phát hiện (sẽ được giữ khi Stop)";
        }
        else
        {
            var pend = PlayModeValueKeeper.GetPending();
            if (pend != null && pend.gos.Count > 0)
            {
                cs = pend; editable = true;
                title = "Thay đổi đang chờ áp dụng";
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Apply selected")) { PlayModeValueKeeper.ApplyPending(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button("Discard")) { PlayModeValueKeeper.DiscardPending(); GUIUtility.ExitGUI(); }
                EditorGUILayout.EndHorizontal();
            }
            else if (PlayModeValueKeeper.LastApplied != null)
            {
                cs = PlayModeValueKeeper.LastApplied; editable = false;
                title = "Đã áp dụng ở lần Stop gần nhất";
            }
            else
            {
                EditorGUILayout.HelpBox("Chưa có thay đổi. Bấm Play, chỉnh component (đổi giá trị, Add/Remove/Paste component), rồi Stop.", MessageType.Info);
            }
        }

        if (cs != null) DrawChangeSet(cs, editable, title);

        DrawLog();
    }

    void DrawChangeSet(PKChangeSet cs, bool editable, string title)
    {
        int mod, add, rem;
        PlayModeValueKeeper.Summarize(cs, out mod, out add, out rem);

        GUILayout.Space(4);
        GUILayout.Label(title, EditorStyles.boldLabel);
        GUILayout.Label(
            cs.gos.Count + " GameObject  |  " + mod + " giá trị đổi  |  <color=#6fd36f>+" + add + " component</color>  |  <color=#ff7a7a>−" + rem + " component</color>" +
            (string.IsNullOrEmpty(cs.time) ? "" : "  |  cập nhật " + cs.time), rich);

        EditorGUILayout.BeginHorizontal();
        search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField);
        using (new EditorGUI.DisabledScope(!editable))
        {
            if (GUILayout.Button("Tick all", EditorStyles.miniButton, GUILayout.Width(60))) SetAll(cs, true);
            if (GUILayout.Button("Untick all", EditorStyles.miniButton, GUILayout.Width(70))) SetAll(cs, false);
        }
        EditorGUILayout.EndHorizontal();

        scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.MinHeight(140));
        bool changed = false;
        string q = (search ?? "").Trim().ToLowerInvariant();
        using (new EditorGUI.DisabledScope(!editable))
        {
            foreach (var g in cs.gos)
            {
                if (q.Length > 0 && !MatchGo(g, q)) continue;
                DrawGo(g, ref changed);
            }
        }

        int rn = cs.runtimeNew.Count, rg = cs.runtimeGone.Count;
        if (rn + rg > 0)
        {
            GUILayout.Space(4);
            showRuntime = EditorGUILayout.Foldout(showRuntime,
                "Runtime: +" + rn + " object mới, −" + rg + " object bị xóa (không áp dụng)", true);
            if (showRuntime)
            {
                EditorGUI.indentLevel++;
                for (int i = 0; i < Mathf.Min(rn, 100); i++) EditorGUILayout.LabelField("+ " + cs.runtimeNew[i], EditorStyles.miniLabel);
                for (int i = 0; i < Mathf.Min(rg, 100); i++) EditorGUILayout.LabelField("− " + cs.runtimeGone[i], EditorStyles.miniLabel);
                EditorGUI.indentLevel--;
            }
        }
        EditorGUILayout.EndScrollView();

        if (changed && !Application.isPlaying) PlayModeValueKeeper.SavePending();
    }

    static bool MatchGo(PKGoChange g, string q)
    {
        if (g.path.ToLowerInvariant().Contains(q)) return true;
        foreach (var c in g.comps)
        {
            if (c.shortName.ToLowerInvariant().Contains(q)) return true;
            foreach (var p in c.props) if (p.label.ToLowerInvariant().Contains(q)) return true;
        }
        return false;
    }

    static void SetAll(PKChangeSet cs, bool v)
    {
        foreach (var g in cs.gos)
        {
            g.include = v; PlayModeValueKeeper.SetInclude(g.id, v);
            foreach (var c in g.comps)
            {
                c.include = v; PlayModeValueKeeper.SetInclude(c.id, v);
                foreach (var p in c.props) { p.include = v; PlayModeValueKeeper.SetInclude(p.id, v); }
            }
        }
        if (!Application.isPlaying) PlayModeValueKeeper.SavePending();
    }

    void DrawGo(PKGoChange g, ref bool changed)
    {
        int slash = g.path.LastIndexOf('/');
        string leaf = slash >= 0 ? g.path.Substring(slash + 1) : g.path;
        string parent = slash >= 0 ? g.path.Substring(0, slash) : "";

        EditorGUILayout.BeginHorizontal();
        bool inc = EditorGUILayout.Toggle(g.include, GUILayout.Width(18));
        if (inc != g.include) { g.include = inc; PlayModeValueKeeper.SetInclude(g.id, inc); changed = true; }

        bool open = expanded.Contains(g.id) || (search ?? "").Trim().Length > 0;
        string label = "<b>" + Esc(leaf) + "</b>" +
                       (parent.Length > 0 ? "  <color=#888888>" + Esc(parent) + "</color>" : "") +
                       "  <color=#9aa0a6>(" + g.comps.Count + " thay đổi)</color>";
        bool nowOpen = EditorGUILayout.Foldout(open, new GUIContent(label, g.path), true, richFold);
        EditorGUILayout.EndHorizontal();
        if (nowOpen != open) { if (nowOpen) expanded.Add(g.id); else expanded.Remove(g.id); }
        if (!nowOpen) return;

        foreach (var c in g.comps) DrawComp(c, ref changed);
    }

    void DrawComp(PKCompChange c, ref bool changed)
    {
        string tag = c.kind == PKCompChange.Added ? "<color=#6fd36f>[+]</color>"
                   : c.kind == PKCompChange.Removed ? "<color=#ff7a7a>[−]</color>"
                   : "<color=#ffd24d>[~]</color>";
        string extra = c.kind == PKCompChange.Added ? "thêm mới, " + c.props.Count + " giá trị"
                     : c.kind == PKCompChange.Removed ? "bị xóa"
                     : c.props.Count + " giá trị đổi";
        string name = c.shortName + (c.occurrence > 0 ? " #" + (c.occurrence + 1) : "");

        EditorGUILayout.BeginHorizontal();
        GUILayout.Space(18);
        bool inc = EditorGUILayout.Toggle(c.include, GUILayout.Width(18));
        if (inc != c.include) { c.include = inc; PlayModeValueKeeper.SetInclude(c.id, inc); changed = true; }

        string label = tag + " <b>" + Esc(name) + "</b>  <color=#9aa0a6>(" + extra + ")</color>";
        bool hasProps = c.kind != PKCompChange.Removed && c.props.Count > 0;
        bool open = expanded.Contains(c.id);
        if (hasProps)
        {
            bool nowOpen = EditorGUILayout.Foldout(open, new GUIContent(label), true, richFold);
            if (nowOpen != open) { if (nowOpen) expanded.Add(c.id); else expanded.Remove(c.id); }
            open = nowOpen;
        }
        else
        {
            GUILayout.Label(label, rich);
        }
        EditorGUILayout.EndHorizontal();

        if (!hasProps || !open) return;

        float labelW = Mathf.Max(110f, position.width * 0.32f);
        foreach (var p in c.props)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(40);
            bool pi = EditorGUILayout.Toggle(p.include, GUILayout.Width(18));
            if (pi != p.include) { p.include = pi; PlayModeValueKeeper.SetInclude(p.id, pi); changed = true; }
            GUILayout.Label(new GUIContent(p.label, p.path), GUILayout.Width(labelW));
            if (c.kind == PKCompChange.Modified)
                GUILayout.Label("<color=#9aa0a6>" + Esc(p.oldDisp) + "</color>  →  <b>" + Esc(p.newDisp) + "</b>", rich);
            else
                GUILayout.Label("<b>" + Esc(p.newDisp) + "</b>", rich);
            EditorGUILayout.EndHorizontal();
        }
    }

    void DrawLog()
    {
        GUILayout.Space(6);
        EditorGUILayout.BeginHorizontal();
        GUILayout.Label("Log", EditorStyles.boldLabel);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Clear log", EditorStyles.miniButton, GUILayout.Width(70)))
            PlayModeValueKeeper.LogLines.Clear();
        EditorGUILayout.EndHorizontal();

        scrollLog = EditorGUILayout.BeginScrollView(scrollLog, EditorStyles.helpBox, GUILayout.Height(80));
        foreach (var line in PlayModeValueKeeper.LogLines)
            EditorGUILayout.LabelField(line, EditorStyles.miniLabel);
        EditorGUILayout.EndScrollView();
    }

    // ------------------------------------------------------------
    //  Tab: Cài đặt
    // ------------------------------------------------------------
    void DrawSettings()
    {
        var s = PlayModeValueKeeper.S;

        EditorGUI.BeginChangeCheck();
        s.enabled = EditorGUILayout.ToggleLeft("Bật Play Keeper", s.enabled, EditorStyles.boldLabel);

        using (new EditorGUI.DisabledScope(!s.enabled))
        {
            GUILayout.Space(4);
            GUILayout.Label("Nhận diện thay đổi", EditorStyles.boldLabel);

            s.scope = EditorGUILayout.Popup("Phạm vi theo dõi", s.scope,
                new[] { "Toàn bộ scene (tự động)", "Chỉ danh sách bên dưới" });
            s.autoScan = EditorGUILayout.ToggleLeft("Tự quét liên tục khi cửa sổ đang mở", s.autoScan);
            using (new EditorGUI.DisabledScope(!s.autoScan))
                s.scanInterval = EditorGUILayout.Slider("Chu kỳ quét (giây)", s.scanInterval, 0.25f, 10f);
            if (s.scope == 0 && s.autoScan)
                EditorGUILayout.HelpBox("Scene lớn có thể bị giật khi quét liên tục: tăng chu kỳ quét hoặc tắt tự quét " +
                                        "(lần quét cuối lúc Stop luôn được thực hiện).", MessageType.None);

            s.ignoreTransform = EditorGUILayout.ToggleLeft("Bỏ qua Transform / RectTransform (tránh nhiễu từ animation, physics)", s.ignoreTransform);
            s.ignoreTypes = EditorGUILayout.TextField(new GUIContent("Bỏ qua thêm các type", "Tên type, cách nhau bởi dấu phẩy. Ví dụ: Animator, Rigidbody"), s.ignoreTypes);
            EditorGUILayout.HelpBox("Đổi các tùy chọn bỏ qua giữa chừng chỉ có hiệu lực đầy đủ sau khi bấm Reset baseline.", MessageType.None);

            GUILayout.Space(4);
            GUILayout.Label("Áp dụng khi Stop", EditorStyles.boldLabel);
            s.autoApply = EditorGUILayout.ToggleLeft("Tự áp dụng khi Stop (tắt = bấm Apply selected thủ công)", s.autoApply);
            s.syncStructure = EditorGUILayout.ToggleLeft("Áp dụng add / remove component", s.syncStructure);
            s.applyValues = EditorGUILayout.ToggleLeft("Áp dụng thay đổi giá trị", s.applyValues);

            GUILayout.Space(6);
            using (new EditorGUI.DisabledScope(s.scope != 1))
            {
                GUILayout.Label("Danh sách theo dõi (" + s.entries.Count + ")", EditorStyles.boldLabel);
                addWithChildren = EditorGUILayout.ToggleLeft("Khi thêm: kèm toàn bộ object con", addWithChildren);

                EditorGUILayout.BeginHorizontal();
                using (new EditorGUI.DisabledScope(Selection.gameObjects.Length == 0))
                {
                    if (GUILayout.Button("Add Selected"))
                        foreach (var go in Selection.gameObjects) PlayModeValueKeeper.AddEntry(go, addWithChildren);
                }
                if (GUILayout.Button("Clear list"))
                {
                    s.entries.Clear();
                    PlayModeValueKeeper.SaveSettings();
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();

                DrawDropArea();

                scrollList = EditorGUILayout.BeginScrollView(scrollList, GUILayout.MinHeight(60), GUILayout.MaxHeight(200));
                int removeIdx = -1;
                for (int i = 0; i < s.entries.Count; i++)
                {
                    var e = s.entries[i];
                    var go = PlayModeValueKeeper.ResolveEntry(e);
                    EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);

                    var prev = GUI.color;
                    if (go == null) GUI.color = new Color(1f, 0.65f, 0.65f);
                    var content = new GUIContent(e.path + (go == null ? "  (không thấy trong scene)" : ""), e.scene + " / " + e.path);
                    if (GUILayout.Button(content, EditorStyles.label) && go != null)
                    {
                        EditorGUIUtility.PingObject(go);
                        Selection.activeGameObject = go;
                    }
                    GUI.color = prev;

                    e.children = GUILayout.Toggle(e.children, "+Children", GUILayout.Width(80));
                    if (GUILayout.Button("X", GUILayout.Width(24))) removeIdx = i;
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
                if (removeIdx >= 0)
                {
                    s.entries.RemoveAt(removeIdx);
                    PlayModeValueKeeper.SaveSettings();
                }
            }
        }
        if (EditorGUI.EndChangeCheck()) PlayModeValueKeeper.SaveSettings();
    }

    void DrawDropArea()
    {
        var r = GUILayoutUtility.GetRect(0, 34, GUILayout.ExpandWidth(true));
        GUI.Box(r, "Kéo thả GameObject từ Hierarchy vào đây", EditorStyles.helpBox);

        var ev = Event.current;
        if ((ev.type == EventType.DragUpdated || ev.type == EventType.DragPerform) && r.Contains(ev.mousePosition))
        {
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (ev.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                foreach (var o in DragAndDrop.objectReferences)
                {
                    var go = o as GameObject;
                    if (go != null && go.scene.IsValid()) PlayModeValueKeeper.AddEntry(go, addWithChildren);
                }
            }
            ev.Use();
        }
    }
}
#endif
