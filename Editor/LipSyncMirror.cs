using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

public class LipSyncMirror
{
    public class Pair
    {
        public Transform left, right;
    }

    struct Rest
    {
        public Vector3 pos, scl;
        public Quaternion rot;
        public Matrix4x4 parentM;
        public Quaternion parentQ;
    }

    struct State
    {
        public Vector3 pos, scl;
        public Quaternion rot;
    }

    public readonly List<Pair> pairs = new List<Pair>();
    public readonly List<Transform> centers = new List<Transform>();
    public bool keepCenterSymmetric = true;

    LipsyncGM target;
    Transform root;
    Vector3 normal = Vector3.right;
    float center, width;
    readonly List<Transform> bones = new List<Transform>();
    readonly Dictionary<Transform, Rest> rests = new Dictionary<Transform, Rest>();
    readonly Dictionary<Transform, State> snap = new Dictionary<Transform, State>();


    public void Build(LipsyncGM t, List<Transform> setBones, Vector3 worldRight)
    {
        target = t;
        root = t.GetSampleRoot().transform;
        normal = root.InverseTransformDirection(worldRight).normalized;

        bones.Clear();
        rests.Clear();
        foreach (var b in setBones)
        {
            if (b == null || b == root || !b.IsChildOf(root)) continue;
            bones.Add(b);
            rests[b] = ReadRest(b);
        }
        AutoPair();
        Snapshot();
    }

    static string PathOf(Transform t, Transform root)
    {
        string p = t.name;
        for (Transform c = t.parent; c != null && c != root; c = c.parent) p = c.name + "/" + p;
        return p;
    }

    void LocalRest(Transform t, Dictionary<string, LipsyncGM.PoseEntry> map,
                   out Vector3 pos, out Quaternion rot, out Vector3 scl)
    {
        LipsyncGM.PoseEntry e;
        if (map.TryGetValue(PathOf(t, root), out e)) { pos = e.pos; rot = e.rot; scl = e.scl; }
        else { pos = t.localPosition; rot = t.localRotation; scl = t.localScale; }
    }

    Rest ReadRest(Transform b)
    {
        var map = new Dictionary<string, LipsyncGM.PoseEntry>();
        foreach (var e in target.defaultPose) map[e.path] = e;

        var r = new Rest { parentM = Matrix4x4.identity, parentQ = Quaternion.identity };
        LocalRest(b, map, out r.pos, out r.rot, out r.scl);
        for (Transform p = b.parent; p != null && p != root; p = p.parent)
        {
            Vector3 pos, scl; Quaternion rot;
            LocalRest(p, map, out pos, out rot, out scl);
            r.parentM = Matrix4x4.TRS(pos, rot, scl) * r.parentM;
            r.parentQ = rot * r.parentQ;
        }
        return r;
    }

    Vector3 RestPoint(Transform b)
    {
        Rest r = rests[b];
        return r.parentM.MultiplyPoint3x4(r.pos);
    }

    float Side(Transform b) { return Vector3.Dot(RestPoint(b), normal) - center; }

    Vector3 Reflect(Vector3 v) { return v - 2f * Vector3.Dot(v, normal) * normal; }

    Vector3 MirrorPoint(Vector3 p) { return Reflect(p - normal * center) + normal * center; }


    static readonly Regex SideRx = new Regex(
        @"(?i:left|right)|(?<=^|[_.\- ])[LlRr](?=$|[_.\- ]|\d)|(?<=[a-z])[LR](?=$|\d|[_.\- ])");

    static string NameKey(string n, out int s)
    {
        int side = 0;
        string key = SideRx.Replace(n, m =>
        {
            side = char.ToLowerInvariant(m.Value[0]) == 'l' ? -1 : 1;
            return "*";
        }, 1);
        s = side;
        return key;
    }

    public void AutoPair()
    {
        pairs.Clear();
        centers.Clear();
        if (bones.Count == 0) return;

        float min = float.MaxValue, max = float.MinValue;
        foreach (var b in bones)
        {
            float x = Vector3.Dot(RestPoint(b), normal);
            min = Mathf.Min(min, x);
            max = Mathf.Max(max, x);
        }
        width = Mathf.Max(1e-4f, max - min);
        center = (min + max) * 0.5f;

        var used = new HashSet<Transform>();
        var named = new List<Pair>();
        float midSum = 0f;
        foreach (var a in bones)
        {
            int sa;
            string ka = NameKey(a.name, out sa);
            if (sa == 0 || used.Contains(a)) continue;

            Transform best = null;
            float bd = float.MaxValue;
            foreach (var b in bones)
            {
                int sb;
                if (b == a || used.Contains(b) || NameKey(b.name, out sb) != ka || sb != -sa) continue;
                float d = Vector3.Distance(MirrorPoint(RestPoint(a)), RestPoint(b));
                if (d < bd) { bd = d; best = b; }
            }
            if (best == null) continue;
            used.Add(a);
            used.Add(best);
            named.Add(new Pair { left = a, right = best });
            midSum += Vector3.Dot(RestPoint(a) + RestPoint(best), normal) * 0.5f;
        }
        if (named.Count > 0) center = midSum / named.Count;
        foreach (var p in named) AddPair(p.left, p.right);

        float midTol = width * 0.04f;
        float tol = width * 0.15f;
        var cand = new List<KeyValuePair<float, Pair>>();
        foreach (var a in bones)
        {
            if (used.Contains(a) || Side(a) > -midTol) continue;
            foreach (var b in bones)
            {
                if (used.Contains(b) || Side(b) < midTol) continue;
                float d = Vector3.Distance(MirrorPoint(RestPoint(a)), RestPoint(b));
                if (d <= tol) cand.Add(new KeyValuePair<float, Pair>(d, new Pair { left = a, right = b }));
            }
        }
        cand.Sort((x, y) => x.Key.CompareTo(y.Key));
        foreach (var c in cand)
        {
            if (used.Contains(c.Value.left) || used.Contains(c.Value.right)) continue;
            used.Add(c.Value.left);
            used.Add(c.Value.right);
            AddPair(c.Value.left, c.Value.right);
        }

        foreach (var b in bones)
            if (!used.Contains(b) && Mathf.Abs(Side(b)) <= midTol) centers.Add(b);
    }

    public void AddPair(Transform a, Transform b)
    {
        if (a == null || b == null || a == b || !rests.ContainsKey(a) || !rests.ContainsKey(b)) return;
        pairs.RemoveAll(p => p.left == a || p.left == b || p.right == a || p.right == b);
        centers.Remove(a);
        centers.Remove(b);
        if (Side(a) > Side(b)) { var tmp = a; a = b; b = tmp; }
        pairs.Add(new Pair { left = a, right = b });
    }

    public List<string> Unpaired()
    {
        var r = new List<string>();
        foreach (var b in bones)
            if (b != null && !centers.Contains(b) && !pairs.Exists(p => p.left == b || p.right == b))
                r.Add(b.name);
        return r;
    }


    State Compute(Transform src, Transform dst)
    {
        Rest s = rests[src], d = rests[dst];

        Vector3 move = Reflect(s.parentM.MultiplyVector(src.localPosition - s.pos));

        Quaternion delta = s.parentQ * (src.localRotation * Quaternion.Inverse(s.rot)) * Quaternion.Inverse(s.parentQ);
        Vector3 axis = -Reflect(new Vector3(delta.x, delta.y, delta.z));
        Quaternion mirrored = new Quaternion(axis.x, axis.y, axis.z, delta.w);

        Vector3 sc = src.localScale;
        return new State
        {
            pos = d.pos + d.parentM.inverse.MultiplyVector(move),
            rot = Quaternion.Inverse(d.parentQ) * mirrored * d.parentQ * d.rot,
            scl = new Vector3(Ratio(sc.x, s.scl.x) * d.scl.x, Ratio(sc.y, s.scl.y) * d.scl.y, Ratio(sc.z, s.scl.z) * d.scl.z)
        };
    }

    static float Ratio(float a, float b) { return Mathf.Abs(b) < 1e-6f ? 1f : a / b; }

    static void Write(Transform t, State s)
    {
        Undo.RecordObject(t, "Mirror lip bone");
        t.localPosition = s.pos;
        t.localRotation = s.rot;
        t.localScale = s.scl;
    }

    void Symmetrize(Transform c)
    {
        State m = Compute(c, c);
        Write(c, new State
        {
            pos = Vector3.Lerp(c.localPosition, m.pos, 0.5f),
            rot = Quaternion.Slerp(c.localRotation, m.rot, 0.5f),
            scl = c.localScale
        });
    }

    public void ApplyFrom(Transform src)
    {
        if (src == null || !rests.ContainsKey(src)) return;
        foreach (var p in pairs)
        {
            if (p.left == null || p.right == null) continue;
            if (p.left == src) Write(p.right, Compute(src, p.right));
            else if (p.right == src) Write(p.left, Compute(src, p.left));
        }
        if (keepCenterSymmetric && centers.Contains(src)) Symmetrize(src);
        Snapshot();
    }

    public void CopyAll(bool leftToRight)
    {
        foreach (var p in pairs)
        {
            if (p.left == null || p.right == null) continue;
            Transform src = leftToRight ? p.left : p.right;
            Transform dst = leftToRight ? p.right : p.left;
            Write(dst, Compute(src, dst));
        }
        Snapshot();
    }

    public void Flip()
    {
        foreach (var p in pairs)
        {
            if (p.left == null || p.right == null) continue;
            State toRight = Compute(p.left, p.right);
            State toLeft = Compute(p.right, p.left);
            Write(p.right, toRight);
            Write(p.left, toLeft);
        }
        foreach (var c in centers)
            if (c != null) Write(c, Compute(c, c));
        Snapshot();
    }


    public void Snapshot()
    {
        snap.Clear();
        foreach (var b in bones)
            if (b != null) snap[b] = new State { pos = b.localPosition, rot = b.localRotation, scl = b.localScale };
    }

    bool Changed(Transform t)
    {
        State s;
        if (!snap.TryGetValue(t, out s)) return false;
        return (t.localPosition - s.pos).sqrMagnitude > 1e-12f ||
               (t.localScale - s.scl).sqrMagnitude > 1e-12f ||
               Quaternion.Angle(t.localRotation, s.rot) > 0.01f;
    }

    static bool ByUser(Transform t)
    {
        return GUIUtility.hotControl != 0 || Selection.Contains(t.gameObject);
    }

    public void Tick()
    {
        bool dirty = false;
        foreach (var p in pairs)
        {
            if (p.left == null || p.right == null) continue;
            bool l = Changed(p.left), r = Changed(p.right);
            if (!l && !r) continue;
            dirty = true;
            if (l == r) continue;
            Transform src = l ? p.left : p.right;
            if (ByUser(src)) Write(l ? p.right : p.left, Compute(src, l ? p.right : p.left));
        }
        foreach (var c in centers)
        {
            if (c == null || !Changed(c)) continue;
            dirty = true;
            if (keepCenterSymmetric && ByUser(c)) Symmetrize(c);
        }
        if (dirty) Snapshot();
    }

    public void DrawScene()
    {
        Handles.color = new Color(0.2f, 0.9f, 1f, 0.9f);
        foreach (var p in pairs)
            if (p.left != null && p.right != null)
                Handles.DrawDottedLine(p.left.position, p.right.position, 3f);

        Handles.color = new Color(1f, 0.85f, 0.2f, 0.9f);
        foreach (var c in centers)
            if (c != null)
                Handles.SphereHandleCap(0, c.position, Quaternion.identity,
                                        HandleUtility.GetHandleSize(c.position) * 0.05f, EventType.Repaint);
    }
}
