using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class LipSyncPoseSuggester
{
    public enum Role { Jaw, Chin, UpperLip, LowerLip, Corner, Tongue, TongueBase, TongueTip, TeethLower, TeethUpper, Other }

    public class BoneInfo
    {
        public Transform t;
        public Role role = Role.Other;
        public float nx;
        public bool byName;
        public bool lip;
        public float wu, wl, wc;
        public float jw;
        public float px, py;
        public float yRel;
        public int ringIndex = -1;
        public string arc = "";
    }

    class Frame
    {
        public Transform root;
        public Vector3 right, up, fwd, center, pivot;
        public float W;
        public List<BoneInfo> bones;
        public List<BoneInfo> ring = new List<BoneInfo>();
    }

    struct P { public float jaw, wide, round, press, fv, tUp, tBack, tTip, smile; }

    public static readonly string[] VisemeNames = { "Rest", "A", "E", "I", "O", "U", "BMP", "FV", "DTNL", "Happy", "Sad" };

    static P Params(string n)
    {
        switch (n)
        {
            case "A":    return new P { jaw = 1.00f, wide = 0.15f, tUp = -0.5f };
            case "E":    return new P { jaw = 0.45f, wide = 0.65f, tUp = 0.2f, tTip = 0.1f };
            case "I":    return new P { jaw = 0.20f, wide = 1.00f, tUp = 0.6f, tTip = 0.2f };
            case "O":    return new P { jaw = 0.65f, round = 0.80f, tUp = 0.1f, tBack = 0.6f };
            case "U":    return new P { jaw = 0.20f, round = 1.00f, tUp = 0.3f, tBack = 1.0f };
            case "BMP":  return new P { press = 1.00f };
            case "FV":   return new P { jaw = 0.12f, fv = 1.00f, wide = 0.15f };
            case "DTNL": return new P { jaw = 0.30f, wide = 0.30f, tUp = 0.5f, tTip = 1.0f };
            case "Happy": return new P { smile = 1.00f, wide = 0.40f, jaw = 0.08f };
            case "Sad":   return new P { smile = -0.65f, round = 0.07f, press = 0.13f };
            default:     return new P();
        }
    }

    static float JawWeight(Role r)
    {
        switch (r)
        {
            case Role.Jaw:
            case Role.Chin:
            case Role.LowerLip:
            case Role.TeethLower: return 1f;
            case Role.Tongue:
            case Role.TongueBase:
            case Role.TongueTip: return 0.6f;
            case Role.Corner: return 0.5f;
            default: return 0f;
        }
    }


    static readonly Regex KeyRx = new Regex("jaw|mouth|lip|tongue|teeth|tooth|chin|cheek", RegexOptions.IgnoreCase);

    public static List<Transform> GetCandidates(LipsyncGM ls)
    {
        GameObject root = ls.GetSampleRoot();
        var res = new List<Transform>();

        var manual = new HashSet<Transform>();
        foreach (var mb in ls.mouthBones)
            if (mb != null && mb.bone != null && mb.role != LipsyncGM.MouthRole.Ignore) manual.Add(mb.bone);

        if (manual.Count > 0)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t != root.transform && manual.Contains(t)) res.Add(t);
        }
        else if (ls.mouthRoot != null)
        {
            res.AddRange(ls.mouthRoot.GetComponentsInChildren<Transform>(true));
        }
        else
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t != root.transform && KeyRx.IsMatch(t.name)) res.Add(t);
        }
        res.Remove(root.transform);
        return res;
    }

    static bool HasWord(string n, string words)
    {
        return Regex.IsMatch(n, "(^|[^a-z])(" + words + ")([^a-z]|$)");
    }

    static bool ByName(string name, out Role role)
    {
        string n = name.ToLowerInvariant();
        role = Role.Other;
        if (n.Contains("tongue")) { role = n.Contains("tip") ? Role.TongueTip : Role.Tongue; return true; }
        if (n.Contains("teeth") || n.Contains("tooth"))
        {
            role = (n.Contains("low") || n.Contains("down") || n.Contains("bot") || n.Contains("under") || n.Contains("jaw"))
                ? Role.TeethLower : Role.TeethUpper;
            return true;
        }
        if (n.Contains("jaw")) { role = Role.Jaw; return true; }
        if (n.Contains("chin")) { role = Role.Chin; return true; }
        if (n.Contains("corner") || n.Contains("cnr")) { role = Role.Corner; return true; }
        if (n.Contains("upper") || HasWord(n, "up|top")) { role = Role.UpperLip; return true; }
        if (n.Contains("lower") || HasWord(n, "low|bot|bottom|down|under")) { role = Role.LowerLip; return true; }
        return false;
    }

    static bool IsStructural(BoneInfo b)
    {
        return b.byName && (b.role == Role.Jaw || b.role == Role.Chin || b.role == Role.Tongue || b.role == Role.TongueBase || b.role == Role.TongueTip ||
                            b.role == Role.TeethLower || b.role == Role.TeethUpper);
    }

    static int Depth(Transform t)
    {
        int d = 0;
        for (Transform q = t.parent; q != null; q = q.parent) d++;
        return d;
    }

    static void ResolveTongue(Frame f)
    {
        var tg = new List<BoneInfo>();
        foreach (var x in f.bones)
            if (x.role == Role.Tongue || x.role == Role.TongueBase || x.role == Role.TongueTip) tg.Add(x);
        if (tg.Count < 2) return;

        bool hasBase = tg.Exists(x => x.role == Role.TongueBase);
        bool hasTip = tg.Exists(x => x.role == Role.TongueTip);
        if (hasBase && hasTip) return;

        tg.Sort((p, q) =>
        {
            int c = Depth(p.t).CompareTo(Depth(q.t));
            if (c != 0) return c;
            return Vector3.Dot(p.t.position - f.center, f.fwd).CompareTo(Vector3.Dot(q.t.position - f.center, f.fwd));
        });

        if (!hasBase && !hasTip)
        {
            tg[0].role = Role.TongueBase;
            tg[tg.Count - 1].role = Role.TongueTip;
            for (int i = 1; i < tg.Count - 1; i++) tg[i].role = Role.Tongue;
        }
        else if (!hasBase)
        {
            for (int i = 0; i < tg.Count; i++)
                if (tg[i].role != Role.TongueTip) { tg[i].role = Role.TongueBase; break; }
        }
        else
        {
            for (int i = tg.Count - 1; i >= 0; i--)
                if (tg[i].role != Role.TongueBase) { tg[i].role = Role.TongueTip; break; }
        }
    }


    static bool IsLipCandidate(BoneInfo b)
    {
        return b.role == Role.UpperLip || b.role == Role.LowerLip || b.role == Role.Corner || b.role == Role.Other;
    }

    static float RingAngle(BoneInfo b, float cxm, float width, float halfH)
    {
        float ax = (b.px - cxm) / (0.5f * width);
        float ay = b.py / halfH;
        return Mathf.Atan2(ay, ax);
    }

    static void BuildRing(Frame f, LipsyncGM ls)
    {
        var members = new List<BoneInfo>();
        bool manual = false;
        if (ls.lipRing != null && ls.lipRing.Count >= 3)
        {
            foreach (var t in ls.lipRing)
            {
                Transform tt = t;
                BoneInfo bi = f.bones.Find(x => x.t == tt);
                if (bi != null && !members.Contains(bi)) members.Add(bi);
            }
            manual = members.Count >= 3;
            if (!manual) members.Clear();
        }
        if (!manual)
            foreach (var b in f.bones) if (IsLipCandidate(b)) members.Add(b);

        if (members.Count >= 3) BuildRingFrom(f, members, manual);
        FinishNonRing(f);
    }

    static void BuildRingFrom(Frame f, List<BoneInfo> members, bool manual)
    {
        Vector3 c = Vector3.zero;
        foreach (var b in members) c += b.t.position;
        c /= members.Count;

        float xR = float.MinValue, xL = float.MaxValue, halfH = 1e-5f;
        foreach (var b in members)
        {
            Vector3 d = b.t.position - c;
            b.px = Vector3.Dot(d, f.right);
            b.py = Vector3.Dot(d, f.up);
            xR = Mathf.Max(xR, b.px);
            xL = Mathf.Min(xL, b.px);
            halfH = Mathf.Max(halfH, Mathf.Abs(b.py));
        }
        float width = Mathf.Max(1e-4f, xR - xL);
        float cxm = 0.5f * (xR + xL);

        var ring = new List<BoneInfo>(members);
        if (!manual)
            ring.Sort((a, b) => RingAngle(a, cxm, width, halfH).CompareTo(RingAngle(b, cxm, width, halfH)));

        int n = ring.Count;
        int iR = 0;
        for (int i = 1; i < n; i++) if (ring[i].px > ring[iR].px) iR = i;
        var rot = new List<BoneInfo>();
        for (int i = 0; i < n; i++) rot.Add(ring[(iR + i) % n]);
        ring = rot;

        float area = 0f;
        for (int i = 0; i < n; i++)
        {
            BoneInfo p = ring[i], q = ring[(i + 1) % n];
            area += p.px * q.py - q.px * p.py;
        }
        if (area < 0f) ring.Reverse(1, n - 1);

        int iL = 1;
        for (int i = 2; i < n; i++) if (ring[i].px < ring[iL].px) iL = i;

        for (int i = 0; i < n; i++)
        {
            BoneInfo b = ring[i];
            b.ringIndex = i;
            b.nx = Mathf.Clamp(2f * (b.px - cxm) / width, -1f, 1f);
            b.yRel = b.py;

            string arc = (i == 0 || i == iL) ? "corner" : (i < iL ? "upper" : "lower");
            if (b.byName)
            {
                if (b.role == Role.UpperLip) arc = "upper";
                else if (b.role == Role.LowerLip) arc = "lower";
                else if (b.role == Role.Corner) arc = "corner";
            }

            float s = Mathf.Clamp01((xR - b.px) / width);
            float prof = Mathf.Sin(Mathf.PI * s);

            b.lip = true;
            b.arc = arc;
            if (arc == "corner")
            {
                b.role = Role.Corner; b.wc = 1f; b.wu = 0f; b.wl = 0f; b.jw = 0.5f;
            }
            else if (arc == "upper")
            {
                b.role = Role.UpperLip; b.wu = prof; b.wl = 0f; b.wc = 1f - prof; b.jw = 0f;
            }
            else
            {
                b.role = Role.LowerLip; b.wl = prof; b.wu = 0f; b.wc = 1f - prof; b.jw = Mathf.Clamp01(prof * 1.5f);
            }
        }

        f.ring = ring;
        f.center = c + f.right * cxm;
        f.W = width;
    }

    static void FinishNonRing(Frame f)
    {
        foreach (var b in f.bones)
        {
            if (b.lip) continue;
            if (b.role != Role.UpperLip && b.role != Role.LowerLip && b.role != Role.Corner) continue;

            Vector3 d = b.t.position - f.center;
            b.nx = Mathf.Clamp(Vector3.Dot(d, f.right) / (0.5f * f.W), -1f, 1f);
            b.yRel = Vector3.Dot(d, f.up);
            b.lip = true;
            if (b.role == Role.UpperLip) { b.wu = 1f; b.wl = 0f; b.wc = 0f; b.jw = 0f; b.arc = "upper"; }
            else if (b.role == Role.LowerLip) { b.wl = 1f; b.wu = 0f; b.wc = 0f; b.jw = 1f; b.arc = "lower"; }
            else { b.wc = 1f; b.wu = 0f; b.wl = 0f; b.jw = 0.5f; b.arc = "corner"; }
        }
    }

    static float JawW(BoneInfo b)
    {
        switch (b.role)
        {
            case Role.Jaw:
            case Role.Chin:
            case Role.TeethLower: return 1f;
            case Role.Tongue:
            case Role.TongueBase:
            case Role.TongueTip: return 0.6f;
        }
        return b.lip ? b.jw : 0f;
    }

    static LipsyncGM.MouthRole ManualRole(LipsyncGM ls, Transform t)
    {
        foreach (var mb in ls.mouthBones)
            if (mb != null && mb.bone == t) return mb.role;
        return LipsyncGM.MouthRole.Auto;
    }

    public static int AutoFillRoles(LipsyncGM ls, bool onlyAuto, out string msg)
    {
        string err;
        Frame f = BuildFrame(ls, out err, true);
        if (f == null) { msg = err; return 0; }

        Undo.RecordObject(ls, "Auto roles");
        int n = 0;
        foreach (var mb in ls.mouthBones)
        {
            if (mb == null || mb.bone == null) continue;
            if (onlyAuto && mb.role != LipsyncGM.MouthRole.Auto) continue;
            BoneInfo bi = f.bones.Find(b => b.t == mb.bone);
            if (bi == null || bi.role == Role.Other) continue;
            mb.role = (LipsyncGM.MouthRole)Enum.Parse(typeof(LipsyncGM.MouthRole), bi.role.ToString());
            n++;
        }
        EditorUtility.SetDirty(ls);
        msg = "Assigned roles to " + n + " bones. Review the bone list.";
        return n;
    }

    static Frame BuildFrame(LipsyncGM ls, out string error, bool ignoreManual = false, bool restoreDefault = true)
    {
        error = null;
        if (restoreDefault && ls.HasDefaultPose) ls.RestoreDefaultPose();
        var f = new Frame();
        f.root = ls.GetSampleRoot().transform;

        Vector3 fl = ls.suggest.faceForward;
        if (fl.sqrMagnitude < 1e-6f) fl = Vector3.forward;
        f.fwd = f.root.TransformDirection(fl.normalized).normalized;
        f.right = Vector3.Cross(f.root.up, f.fwd).normalized;
        f.up = Vector3.Cross(f.fwd, f.right).normalized;

        var cands = GetCandidates(ls);
        if (cands.Count == 0)
        {
            error = "No mouth bones are assigned. Select the Set A bones in the Hierarchy and click '＋ Add Selected Bones'.";
            return null;
        }

        f.bones = new List<BoneInfo>();
        foreach (var t in cands)
        {
            var bi = new BoneInfo { t = t };
            Role r;
            LipsyncGM.MouthRole mr = ignoreManual ? LipsyncGM.MouthRole.Auto : ManualRole(ls, t);
            if (mr != LipsyncGM.MouthRole.Auto && mr != LipsyncGM.MouthRole.Ignore)
            {
                bi.role = (Role)Enum.Parse(typeof(Role), mr.ToString());
                bi.byName = true;
            }
            else if (ByName(t.name, out r)) { bi.role = r; bi.byName = true; }
            f.bones.Add(bi);
        }

        var lipLike = new List<BoneInfo>();
        foreach (var b in f.bones) if (!IsStructural(b)) lipLike.Add(b);
        if (lipLike.Count == 0) lipLike = f.bones;

        Vector3 c = Vector3.zero;
        foreach (var b in lipLike) c += b.t.position;
        c /= lipLike.Count;
        f.center = c;

        float halfW = 1e-5f, halfH = 1e-5f;
        foreach (var b in lipLike)
        {
            Vector3 d = b.t.position - c;
            halfW = Mathf.Max(halfW, Mathf.Abs(Vector3.Dot(d, f.right)));
            halfH = Mathf.Max(halfH, Mathf.Abs(Vector3.Dot(d, f.up)));
        }
        f.W = halfW * 2f;
        if (f.W < 1e-4f) f.W = 0.05f;

        foreach (var b in f.bones)
        {
            Vector3 d = b.t.position - c;
            b.nx = Mathf.Clamp(Vector3.Dot(d, f.right) / halfW, -1f, 1f);
            float ny = Vector3.Dot(d, f.up) / halfH;
            if (!b.byName)
            {
                float dzN = Vector3.Dot(d, f.fwd) / f.W;
                if (dzN < -0.12f && dzN > -0.5f && Mathf.Abs(b.nx) < 0.5f) b.role = Role.Tongue;
                else if (Mathf.Abs(b.nx) > 0.6f) b.role = Role.Corner;
                else if (ny >= 0.1f) b.role = Role.UpperLip;
                else if (ny <= -0.1f) b.role = Role.LowerLip;
                else b.role = Role.Other;
            }
        }

        ResolveTongue(f);
        BuildRing(f, ls);

        BoneInfo jaw = null;
        foreach (var b in f.bones) if (b.role == Role.Jaw) { jaw = b; break; }
        f.pivot = jaw != null ? jaw.t.position : f.center - f.fwd * (0.8f * f.W);
        return f;
    }

    public static string Report(LipsyncGM ls)
    {
        string err;
        var f = BuildFrame(ls, out err);
        if (f == null) return err;
        var sb = new StringBuilder();
        sb.AppendLine("Mouth width ≈ " + f.W.ToString("0.000") + ", " + f.bones.Count + " bones:");
        foreach (var b in f.bones)
            sb.AppendLine("  " + b.t.name + " → " + b.role + (b.byName ? " (fixed role)" : " (inferred from position)") +
                          ", x=" + b.nx.ToString("0.00"));
        if (f.ring.Count > 0)
        {
        sb.AppendLine("Lip ring (" + f.ring.Count + " points, counterclockwise from the +X corner):");
            for (int i = 0; i < f.ring.Count; i++)
                sb.AppendLine("  " + (i + 1) + ". " + f.ring[i].t.name + "  [" + f.ring[i].arc + "]");
        }
        return sb.ToString();
    }


    static void ApplyTongue(Frame f, LipsyncGM ls, P p, float amp)
    {
        if (Mathf.Abs(p.tUp) < 1e-4f && Mathf.Abs(p.tTip) < 1e-4f && Mathf.Abs(p.tBack) < 1e-4f) return;

        BoneInfo tb = null, tt = null;
        var mids = new List<BoneInfo>();
        foreach (var x in f.bones)
        {
            if (x.role == Role.TongueBase) tb = x;
            else if (x.role == Role.TongueTip) tt = x;
            else if (x.role == Role.Tongue) mids.Add(x);
        }
        float ta = ls.suggest.tongueAngle * amp;

        if (tb != null && tt != null)
        {
            float baseAng = -p.tUp * 0.45f * ta;
            float tipAng = -(p.tUp * 0.4f + p.tTip * 0.9f) * 0.55f * ta;
            float midAng = 0.5f * (baseAng + tipAng);
            tb.t.Rotate(f.right, baseAng, Space.World);
            foreach (var m in mids) m.t.Rotate(f.right, midAng, Space.World);
            tt.t.Rotate(f.right, tipAng, Space.World);
        }
        else
        {
            var all = new List<BoneInfo>();
            if (tb != null) all.Add(tb);
            all.AddRange(mids);
            if (tt != null) all.Add(tt);
            if (all.Count > 0)
            {
                float total = -(p.tUp + 0.7f * p.tTip) * ta;
                foreach (var x in all) x.t.Rotate(f.right, total / all.Count, Space.World);
            }
        }

        if (Mathf.Abs(p.tBack) > 1e-4f)
        {
            BoneInfo root = tb;
            if (root == null && mids.Count > 0) root = mids[0];
            if (root == null) root = tt;
            if (root != null) root.t.position += -f.fwd * (p.tBack * 0.10f * f.W * amp);
        }
    }

    static void ApplyViseme(Frame f, LipsyncGM ls, P p)
    {
        float amp = ls.suggest.amplitude;
        float W = f.W;

        float jawAngle = p.jaw * ls.suggest.maxJawAngle * amp;
        if (Mathf.Abs(jawAngle) > 1e-4f)
        {
            var members = new HashSet<Transform>();
            foreach (var b in f.bones) if (JawW(b) > 0f) members.Add(b.t);
            foreach (var b in f.bones)
            {
                float w = JawW(b);
                if (w <= 0f) continue;
                bool hasAncestor = false;
                for (Transform a = b.t.parent; a != null; a = a.parent)
                    if (members.Contains(a)) { hasAncestor = true; break; }
                if (hasAncestor) continue;
                b.t.RotateAround(f.pivot, f.right, jawAngle * w);
            }

            // Opening the jaw also carries it slightly toward the back of the head.
            // Use the detected face-forward basis so this works for rotated rigs.
            foreach (var b in f.bones)
            {
                if (b.role != Role.Jaw) continue;
                b.t.position += -f.fwd * (0.20f * W * p.jaw * amp);
                break;
            }
        }

        ApplyTongue(f, ls, p, amp);

        foreach (var b in f.bones)
        {
            if (!b.lip) continue;
            float wu = b.wu, wl = b.wl, wc = b.wc;

            float dx = b.nx * W * (0.25f * p.wide - 0.30f * p.round + 0.12f * p.smile);
            float dy = 0f;
            float dz = W * 0.12f * p.round * (1f - 0.4f * wc);

            dy += wu * W * (0.04f * p.jaw + 0.02f * p.wide + 0.03f * p.smile);
            dy += -b.yRel * p.press * 0.9f * (1f - wc);
            dy += wl * W * (0.20f * p.fv + 0.03f * p.smile + 0.05f * Mathf.Max(0f, -p.smile));
            dz += -wl * W * 0.06f * p.fv;
            dy += wc * W * (0.10f * p.wide + 0.20f * p.smile - 0.03f * p.round);
            dz += -wc * W * (0.03f * p.wide + 0.02f * p.smile);

            b.t.position += (f.right * dx + f.up * dy + f.fwd * dz) * amp;
        }


        // BMP presses the upper and lower lips toward one another around world X.
        if (p.press > 0.95f)
        {
            foreach (var b in f.bones)
            {
                if (b.role == Role.UpperLip) b.t.Rotate(Vector3.right, 15f * amp, Space.World);
                else if (b.role == Role.LowerLip) b.t.Rotate(Vector3.right, -15f * amp, Space.World);
            }
        }

        // Give the lower lip and lower teeth extra clearance when the mouth opens.
        if (p.jaw > 0f)
        {
            BoneInfo centerLowerLip = null;
            int lowerLipCount = 0;
            foreach (var b in f.bones)
            {
                if (b.role != Role.LowerLip) continue;
                lowerLipCount++;
                if (centerLowerLip == null || Mathf.Abs(b.nx) < Mathf.Abs(centerLowerLip.nx))
                    centerLowerLip = b;
            }

            foreach (var b in f.bones)
            {
                float lowerDrop = 0f;
                if (b.role == Role.TeethLower) lowerDrop = 0.10f;
                else if (b.role == Role.LowerLip)
                    lowerDrop = lowerLipCount >= 3 && b == centerLowerLip ? 0.15f : 0.10f;

                if (lowerDrop > 0f)
                    b.t.position -= f.up * (W * lowerDrop * p.jaw * amp);

                if (b.role == Role.Corner)
                    b.t.position -= f.fwd * (W * 0.15f * p.jaw * amp);
            }
        }
    }

    static void CaptureAll(Transform[] all, Vector3[] pos, Quaternion[] rot, Vector3[] scl)
    {
        for (int i = 0; i < all.Length; i++)
        {
            pos[i] = all[i].localPosition; rot[i] = all[i].localRotation; scl[i] = all[i].localScale;
        }
    }

    static void RestoreAll(Transform[] all, Vector3[] pos, Quaternion[] rot, Vector3[] scl)
    {
        for (int i = 0; i < all.Length; i++)
        {
            all[i].localPosition = pos[i]; all[i].localRotation = rot[i]; all[i].localScale = scl[i];
        }
    }


    static string CharName(LipsyncGM ls)
    {
        string name = ls != null ? ls.name : "Character";
        string[] markers = { "anim", "rig", "standardscaler" };
        int cutAt = name.Length;
        foreach (string marker in markers)
        {
            int index = name.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && index < cutAt) cutAt = index;
        }

        name = name.Substring(0, cutAt).TrimEnd('_', '-', ' ');
        name = Regex.Replace(name, "[^A-Za-z0-9_\\-]", "_");
        return string.IsNullOrEmpty(name) ? "Character" : name;
    }

    static string GetDefaultOutputFolder(LipsyncGM ls)
    {
        GameObject rigRoot = ls.GetSampleRoot();
        PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
        string rigPath = stage != null ? stage.assetPath : "";
        UnityEngine.Object rigAsset = PrefabUtility.GetCorrespondingObjectFromSource(rigRoot);
        if (rigAsset == null) rigAsset = PrefabUtility.GetCorrespondingObjectFromOriginalSource(rigRoot);
        if (rigAsset == null) rigAsset = rigRoot;

        if (string.IsNullOrEmpty(rigPath)) rigPath = AssetDatabase.GetAssetPath(rigAsset);
        if (string.IsNullOrEmpty(rigPath) || !rigPath.StartsWith("Assets/", StringComparison.Ordinal))
            return "Assets/Animations/Lipsync";

        int directoryEnd = rigPath.LastIndexOf('/');
        string rigDirectory = directoryEnd >= 0 ? rigPath.Substring(0, directoryEnd) : "Assets";
        return rigDirectory + "/Animations/Lipsync";
    }

    static string EnsureFolder(LipsyncGM ls)
    {
        string configuredFolder = ls.suggest.outputFolder;
        if (!string.IsNullOrEmpty(configuredFolder)) configuredFolder = configuredFolder.TrimEnd('/');
        string baseF = string.IsNullOrEmpty(configuredFolder) || configuredFolder == "Assets/LipSyncPoses"
            ? GetDefaultOutputFolder(ls)
            : configuredFolder;
        string[] parts = baseF.Split('/');
        string cur = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = cur + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]);
            cur = next;
        }
        return cur;
    }

    static void SetKey(AnimationClip c, string path, string prop, float v)
    {
        var curve = new AnimationCurve(new Keyframe(0f, v), new Keyframe(1f / 30f, v));
        c.SetCurve(path, typeof(Transform), prop, curve);
    }

    static AnimationClip MakeClip(string name, Transform root, List<Transform> bones, Vector3[] pos, Quaternion[] rot)
    {
        var clip = new AnimationClip { name = name, frameRate = 30f };
        for (int i = 0; i < bones.Count; i++)
        {
            string path = AnimationUtility.CalculateTransformPath(bones[i], root);
            SetKey(clip, path, "localPosition.x", pos[i].x);
            SetKey(clip, path, "localPosition.y", pos[i].y);
            SetKey(clip, path, "localPosition.z", pos[i].z);
            SetKey(clip, path, "localRotation.x", rot[i].x);
            SetKey(clip, path, "localRotation.y", rot[i].y);
            SetKey(clip, path, "localRotation.z", rot[i].z);
            SetKey(clip, path, "localRotation.w", rot[i].w);
        }
        clip.EnsureQuaternionContinuity();
        return clip;
    }

    static AnimationClip SaveClip(AnimationClip clip, string path)
    {
        var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (existing != null)
        {
            EditorUtility.CopySerialized(clip, existing);
            EditorUtility.SetDirty(existing);
            return existing;
        }
        AssetDatabase.CreateAsset(clip, path);
        return clip;
    }

    public static LipsyncGM.VisemeSlot GetOrCreateSlot(LipsyncGM ls, string name)
    {
        var slot = ls.slots.Find(s => s.name == name);
        if (slot == null)
        {
            slot = new LipsyncGM.VisemeSlot { name = name, keys = name.ToLowerInvariant() };
            ls.slots.Add(slot);
        }
        return slot;
    }

    public static bool Generate(LipsyncGM ls, string only, bool overwrite, out string msg)
    {
        string err;
        Frame f = BuildFrame(ls, out err);
        if (f == null) { msg = err; return false; }

        Transform[] all = ls.GetSampleRoot().GetComponentsInChildren<Transform>(true);
        var ip = new Vector3[all.Length];
        var ir = new Quaternion[all.Length];
        var isc = new Vector3[all.Length];
        CaptureAll(all, ip, ir, isc);

        int nb = f.bones.Count;
        int nv = VisemeNames.Length;
        var pos = new Vector3[nv][];
        var rot = new Quaternion[nv][];

        try
        {
            for (int v = 0; v < nv; v++)
            {
                ApplyViseme(f, ls, Params(VisemeNames[v], ls));
                pos[v] = new Vector3[nb];
                rot[v] = new Quaternion[nb];
                for (int b = 0; b < nb; b++)
                {
                    pos[v][b] = f.bones[b].t.localPosition;
                    rot[v][b] = f.bones[b].t.localRotation;
                }
                RestoreAll(all, ip, ir, isc);
            }
        }
        finally
        {
            RestoreAll(all, ip, ir, isc);
        }

        var active = new List<int>();
        for (int b = 0; b < nb; b++)
        {
            for (int v = 1; v < nv; v++)
            {
                if ((pos[v][b] - pos[0][b]).sqrMagnitude > 1e-10f || Quaternion.Angle(rot[v][b], rot[0][b]) > 0.01f)
                { active.Add(b); break; }
            }
        }
        if (active.Count == 0)
        {
            msg = "No pose movement could be inferred. Check Mouth Root and Face Forward settings.";
            return false;
        }

        if (HasManualSet(ls))
        {
            active.Clear();
            for (int bi2 = 0; bi2 < nb; bi2++) active.Add(bi2);
        }

        string folder = EnsureFolder(ls);
        Undo.RecordObject(ls, "Suggest lip poses");

        var boneList = new List<Transform>();
        foreach (int b in active) boneList.Add(f.bones[b].t);

        int made = 0;
        for (int v = 0; v < nv; v++)
        {
            string name = VisemeNames[v];
            if (only != null && only != name) continue;

            var slot = GetOrCreateSlot(ls, name);
            if (only == null && slot.clip != null && !overwrite) continue;

            var p = new Vector3[active.Count];
            var r = new Quaternion[active.Count];
            for (int i = 0; i < active.Count; i++) { p[i] = pos[v][active[i]]; r[i] = rot[v][active[i]]; }

            string cname = CharName(ls) + "_LS_" + name;
            AnimationClip clip = MakeClip(cname, f.root, boneList, p, r);
            slot.clip = SaveClip(clip, folder + "/" + cname + ".anim");
            slot.sampleTime = 0f;
            made++;
        }

        AssetDatabase.SaveAssets();
        EditorUtility.SetDirty(ls);
        msg = "Generated " + made + " .anim poses for " + active.Count + " bones in " + folder;
        return true;
    }

    public static bool SaveCurrentPose(LipsyncGM ls, LipsyncGM.VisemeSlot slot, out string msg)
    {
        Transform root = ls.GetSampleRoot().transform;
        var set = new List<Transform>();
        foreach (var t in GetCandidates(ls)) if (t != root && !set.Contains(t)) set.Add(t);
        if (ls.HasBakedData)
            foreach (var b in ls.bones) if (b != null && b != root && !set.Contains(b)) set.Add(b);
        if (set.Count == 0) { msg = "No mouth bones found. Assign Mouth Root."; return false; }

        var pos = new Vector3[set.Count];
        var rot = new Quaternion[set.Count];
        for (int i = 0; i < set.Count; i++) { pos[i] = set[i].localPosition; rot[i] = set[i].localRotation; }

        string folder = EnsureFolder(ls);
        string cname = CharName(ls) + "_LS_" + slot.name;
        Undo.RecordObject(ls, "Save lip pose");
        AnimationClip clip = MakeClip(cname, root, set, pos, rot);
        slot.clip = SaveClip(clip, folder + "/" + cname + ".anim");
        slot.sampleTime = 0f;
        AssetDatabase.SaveAssets();
        EditorUtility.SetDirty(ls);
        msg = "Saved pose '" + slot.name + "' → " + folder + "/" + cname + ".anim";
        return true;
    }



    static P ToP(LipsyncGM.PoseParams o)
    {
        return new P
        {
            jaw = o.jaw, wide = o.wide, round = o.round, press = o.press, fv = o.fv,
            tUp = o.tUp, tBack = o.tBack, tTip = o.tTip, smile = o.smile
        };
    }

    static P Params(string n, LipsyncGM ls)
    {
        LipsyncGM.PoseParams o = ls != null ? ls.FindParams(n) : null;
        return o != null ? ToP(o) : Params(n);
    }

    public static LipsyncGM.PoseParams GetDefaultParams(string n)
    {
        P p = Params(n);
        return new LipsyncGM.PoseParams
        {
            name = n, jaw = p.jaw, wide = p.wide, round = p.round, press = p.press, fv = p.fv,
            tUp = p.tUp, tBack = p.tBack, tTip = p.tTip, smile = p.smile
        };
    }

    public static LipsyncGM.PoseParams GetEffectiveParams(LipsyncGM ls, string n)
    {
        LipsyncGM.PoseParams o = ls.FindParams(n);
        return o != null ? o : GetDefaultParams(n);
    }

    public static bool HasManualSet(LipsyncGM ls)
    {
        foreach (var mb in ls.mouthBones)
            if (mb != null && mb.bone != null && mb.role != LipsyncGM.MouthRole.Ignore) return true;
        return false;
    }

    public static void PreviewParams(LipsyncGM ls, LipsyncGM.PoseParams pp)
    {
        if (!ls.HasDefaultPose) ls.CaptureDefaultPose();
        string err;
        Frame f = BuildFrame(ls, out err);
        if (f == null) return;
        ApplyViseme(f, ls, ToP(pp));
        SceneView.RepaintAll();
    }

    public static bool GetFrameInfo(LipsyncGM ls, bool restoreDefault, out Vector3 right, out Vector3 up, out Vector3 fwd, out float width)
    {
        string err;
        Frame f = BuildFrame(ls, out err, false, restoreDefault);
        right = Vector3.right; up = Vector3.up; fwd = Vector3.forward; width = 0.05f;
        if (f == null) return false;
        right = f.right; up = f.up; fwd = f.fwd; width = f.W;
        return true;
    }

    public static string CheckSet(LipsyncGM ls)
    {
        var sb = new StringBuilder();
        Transform root = ls.GetSampleRoot().transform;

        var inSet = new HashSet<Transform>();
        var ignored = new HashSet<Transform>();
        int rows = 0, empty = 0, dup = 0, outside = 0;
        foreach (var mb in ls.mouthBones)
        {
            rows++;
            if (mb == null || mb.bone == null) { empty++; continue; }
            if (mb.bone == root || !mb.bone.IsChildOf(root))
            {
                outside++;
                sb.AppendLine("  ✗ outside sampleRoot: " + mb.bone.name);
                continue;
            }
            if (mb.role == LipsyncGM.MouthRole.Ignore) { ignored.Add(mb.bone); continue; }
            if (!inSet.Add(mb.bone)) dup++;
        }
        sb.Insert(0, "Bone set: " + rows + " entries → " + inSet.Count + " valid bones" +
                     (dup > 0 ? ", " + dup + " duplicates" : "") +
                     (empty > 0 ? ", " + empty + " empty entries" : "") +
                     (ignored.Count > 0 ? ", " + ignored.Count + " ignored" : "") +
                     (outside > 0 ? ", " + outside + " outside sampleRoot" : "") + "\n");

        var notAdded = new List<string>();
        foreach (var t in Selection.GetTransforms(SelectionMode.Unfiltered))
            if (t != root && t.IsChildOf(root) && !inSet.Contains(t) && !ignored.Contains(t)) notAdded.Add(t.name);
        if (notAdded.Count > 0)
            sb.AppendLine("⚠ Selected but not in the set: " + string.Join(", ", notAdded.ToArray()));

        var kids = new List<string>();
        var seen = new HashSet<Transform>();
        foreach (var b in inSet)
            foreach (Transform c in b.GetComponentsInChildren<Transform>(true))
                if (c != b && !inSet.Contains(c) && !ignored.Contains(c) && seen.Add(c)) kids.Add(c.name);
        if (kids.Count > 0)
            sb.AppendLine("⚠ Descendants of set bones that are not assigned (" + kids.Count + "): " +
                          string.Join(", ", kids.ToArray()) + "  → click '＋ Add Missing Descendants'");

        if (ls.HasBakedData)
        {
            var notBaked = new List<string>();
            foreach (var b in inSet) if (Array.IndexOf(ls.bones, b) < 0) notBaked.Add(b.name);
            if (notBaked.Count > 0)
                sb.AppendLine("⚠ Not baked (click Bake Poses): " + string.Join(", ", notBaked.ToArray()));
        }

        string err;
        Frame f = BuildFrame(ls, out err, true, false);
        if (f != null)
        {
            var unclear = new List<string>();
            foreach (var b in f.bones) if (b.role == Role.Other) unclear.Add(b.t.name);
            if (unclear.Count > 0)
                sb.AppendLine("ℹ Role unclear (bone stays still in generated poses; assign its role manually): " + string.Join(", ", unclear.ToArray()));
        }

        if (notAdded.Count == 0 && kids.Count == 0) sb.AppendLine("✓ No missing bones found.");
        return sb.ToString();
    }


    public class RingInfo
    {
        public List<Transform> ring = new List<Transform>();
        public List<string> arcs = new List<string>();
        public List<Transform> others = new List<Transform>();
        public List<Transform> tongue = new List<Transform>();
        public Transform jaw;
        public Vector3 right, up, fwd, center;
        public float width;
        public bool manual;
    }

    public static bool GetRingInfo(LipsyncGM ls, out RingInfo info, out string msg)
    {
        info = null;
        msg = "";
        string err;
        Frame f = BuildFrame(ls, out err, false, false);
        if (f == null) { msg = err; return false; }

        info = new RingInfo { right = f.right, up = f.up, fwd = f.fwd, center = f.center, width = f.W };
        info.manual = ls.lipRing != null && ls.lipRing.Count >= 3;
        foreach (var b in f.ring) { info.ring.Add(b.t); info.arcs.Add(b.arc); }

        BoneInfo tb = null, tt = null;
        var mids = new List<BoneInfo>();
        foreach (var b in f.bones)
        {
            if (b.role == Role.TongueBase) tb = b;
            else if (b.role == Role.TongueTip) tt = b;
            else if (b.role == Role.Tongue) mids.Add(b);
            if (b.role == Role.Jaw && info.jaw == null) info.jaw = b.t;
            if (b.ringIndex < 0) info.others.Add(b.t);
        }
        if (tb != null) info.tongue.Add(tb.t);
        foreach (var m in mids) info.tongue.Add(m.t);
        if (tt != null) info.tongue.Add(tt.t);

        if (f.ring.Count < 3) msg = "Could not build the lip ring. At least 3 lip bones are required.";
        return true;
    }

    public static bool DetectFaceForward(LipsyncGM ls, out string msg)
    {
        string err;
        Frame f = BuildFrame(ls, out err, false, false);
        if (f == null) { msg = err; return false; }
        if (f.ring.Count < 3) { msg = "A lip ring with at least 3 lip bones is required to detect face direction."; return false; }

        Vector3 back = Vector3.zero;
        int n = 0;
        foreach (var b in f.bones)
        {
            if (b.role == Role.Jaw || b.role == Role.Tongue || b.role == Role.TongueBase || b.role == Role.TongueTip)
            { back += b.t.position; n++; }
        }
        if (n == 0) { msg = "A jaw or tongue bone is required to detect face direction."; return false; }
        back /= n;

        Vector3 v = f.center - back;
        v -= Vector3.Dot(v, f.root.up) * f.root.up;
        if (v.sqrMagnitude < 1e-10f) { msg = "Could not detect face direction: mouth and jaw/tongue positions overlap horizontally."; return false; }

        Vector3 local = f.root.InverseTransformDirection(v.normalized).normalized;
        Undo.RecordObject(ls, "Detect face forward");
        ls.suggest.faceForward = local;
        EditorUtility.SetDirty(ls);
        msg = "Face direction (local) = (" + local.x.ToString("0.00") + ", " + local.y.ToString("0.00") + ", " + local.z.ToString("0.00") + ")";
        return true;
    }

    public static void PreviewClip(LipsyncGM ls, AnimationClip clip, float time)
    {
        if (clip == null) return;
        GameObject root = ls.GetSampleRoot();
        Undo.RecordObjects(root.GetComponentsInChildren<Transform>(true), "Preview lip pose");
        if (!ls.HasDefaultPose) ls.CaptureDefaultPose();
        ls.RestoreDefaultPose();
        clip.SampleAnimation(root, time);
        SceneView.RepaintAll();
    }

    public static void ResetToDefault(LipsyncGM ls)
    {
        GameObject root = ls.GetSampleRoot();
        Undo.RecordObjects(root.GetComponentsInChildren<Transform>(true), "Reset lip pose");
        if (ls.RestoreDefaultPose() == 0) ls.ResetPose();
        SceneView.RepaintAll();
    }
}
