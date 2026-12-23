using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class CreateOverrideControllerFromPreview
{
    private const string PreferredControllerName = "AC_Animation_Preview";
    private const string PreferredControllerPath =
        "Assets/_Game/Models/_NewToys/Ted/AC_Animation_Preview.controller";

    private const string MenuPath = "Tools/Animator/Override Controller (from AC_Animation_Preview)";

    [MenuItem(MenuPath, false, 400)]
    public static void Create()
    {
        List<AnimationClip> clips = CollectClips(out string outputFolder);
        if (clips.Count == 0)
        {
            Debug.LogWarning("Hãy chọn folder chứa animation hoặc các AnimationClip / FBX animation.");
            return;
        }

        RuntimeAnimatorController baseController = FindBaseController(outputFolder);
        if (baseController == null)
        {
            Debug.LogError("Không tìm thấy Animator Controller nào trong project.");
            return;
        }

        string prefix = GetCommonPrefix(clips);
        string assetName = string.IsNullOrEmpty(prefix) ? "AC_NewOverride" : "AC_" + prefix;
        string path = AssetDatabase.GenerateUniqueAssetPath($"{outputFolder}/{assetName}.overrideController");

        var oc = new AnimatorOverrideController(baseController);

        var overrides = new List<KeyValuePair<AnimationClip, AnimationClip>>();
        oc.GetOverrides(overrides);

        var used = new HashSet<AnimationClip>();
        var result = new List<KeyValuePair<AnimationClip, AnimationClip>>();
        var log = new System.Text.StringBuilder();

        foreach (var pair in overrides)
        {
            AnimationClip original = pair.Key;
            AnimationClip match = FindBestMatch(original.name, clips, used);
            if (match != null) used.Add(match);

            result.Add(new KeyValuePair<AnimationClip, AnimationClip>(original, match));
            log.AppendLine($"  {original.name}  ->  {(match != null ? match.name : "(không tìm thấy)")}");
        }

        oc.ApplyOverrides(result);

        AssetDatabase.CreateAsset(oc, path);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Selection.activeObject = oc;
        EditorGUIUtility.PingObject(oc);
        Debug.Log($"Đã tạo {path}\nController gốc: {AssetDatabase.GetAssetPath(baseController)}\n{log}");
    }

    [MenuItem(MenuPath, true)]
    private static bool Validate()
    {
        return Selection.objects != null && Selection.objects.Length > 0;
    }

    // ---------- Tìm controller gốc ----------
    private static RuntimeAnimatorController FindBaseController(string startFolder)
    {
        // 1. Đường dẫn cố định
        var c = AssetDatabase.LoadAssetAtPath<AnimatorController>(PreferredControllerPath);
        if (c != null) return c;

        // 2. Tìm AC_Animation_Preview ở bất kỳ đâu
        foreach (string guid in AssetDatabase.FindAssets($"{PreferredControllerName} t:AnimatorController"))
        {
            string p = AssetDatabase.GUIDToAssetPath(guid);
            if (Path.GetFileNameWithoutExtension(p) == PreferredControllerName)
            {
                Debug.LogWarning($"AC_Animation_Preview không nằm ở đường dẫn mặc định, dùng bản tìm được: {p}");
                return AssetDatabase.LoadAssetAtPath<AnimatorController>(p);
            }
        }

        // 3. Controller khác: gần folder đang chọn nhất (đi dần lên folder cha)
        string folder = startFolder;
        while (!string.IsNullOrEmpty(folder) && folder.StartsWith("Assets"))
        {
            var found = AssetDatabase.FindAssets("t:AnimatorController", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => Path.GetDirectoryName(p).Replace('\\', '/') == folder)
                .OrderByDescending(p => p.ToLowerInvariant().Contains("preview"))
                .ThenBy(p => p)
                .FirstOrDefault();

            if (found != null)
            {
                Debug.LogWarning($"Không thấy AC_Animation_Preview, dùng controller gần nhất: {found}");
                return AssetDatabase.LoadAssetAtPath<AnimatorController>(found);
            }

            int idx = folder.LastIndexOf('/');
            if (idx <= 0) break;
            folder = folder.Substring(0, idx);
        }

        // 4. Controller bất kỳ trong project
        string any = AssetDatabase.FindAssets("t:AnimatorController")
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => p.StartsWith("Assets/"))
            .OrderByDescending(p => p.ToLowerInvariant().Contains("preview"))
            .ThenBy(p => p)
            .FirstOrDefault();

        if (any != null)
        {
            Debug.LogWarning($"Không thấy AC_Animation_Preview, dùng controller đầu tiên tìm được: {any}");
            return AssetDatabase.LoadAssetAtPath<AnimatorController>(any);
        }

        return null;
    }

    // ---------- Thu thập clip từ selection ----------
    private static List<AnimationClip> CollectClips(out string outputFolder)
    {
        var clips = new List<AnimationClip>();
        var assetPaths = new HashSet<string>();
        outputFolder = "Assets";

        foreach (var obj in Selection.objects)
        {
            string p = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(p)) continue;

            if (AssetDatabase.IsValidFolder(p))
            {
                outputFolder = p;
                foreach (string guid in AssetDatabase.FindAssets("t:AnimationClip t:Model", new[] { p }))
                    assetPaths.Add(AssetDatabase.GUIDToAssetPath(guid));
            }
            else
            {
                assetPaths.Add(p);
                outputFolder = Path.GetDirectoryName(p).Replace('\\', '/');
            }
        }

        foreach (string p in assetPaths)
        {
            foreach (var a in AssetDatabase.LoadAllAssetsAtPath(p))
            {
                if (a is AnimationClip c && !c.name.StartsWith("__preview__"))
                    clips.Add(c);
            }
        }

        return clips.Distinct().OrderBy(c => c.name).ToList();
    }

    // ---------- Match tên clip ----------
    private static AnimationClip FindBestMatch(string originalName, List<AnimationClip> clips, HashSet<AnimationClip> used)
    {
        string key = originalName.ToLowerInvariant();
        AnimationClip best = null;
        int bestScore = 0;

        foreach (var c in clips)
        {
            if (used.Contains(c)) continue;

            string n = c.name.ToLowerInvariant();
            string[] tokens = n.Split('_', ' ', '-');
            int score = 0;

            if (n == key) score = 100;
            else if (tokens.Contains(key)) score = 80;
            else if (n.EndsWith("_" + key)) score = 70;
            else if (tokens.Any(t => t.StartsWith(key))) score = 50;
            else if (n.Contains(key)) score = 30;

            if (score > 0) score = score * 1000 - n.Length;

            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }
        return best;
    }

    private static string GetCommonPrefix(List<AnimationClip> clips)
    {
        var groups = clips
            .Select(c => c.name.Split('_')[0])
            .GroupBy(s => s)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();
        return groups?.Key ?? "";
    }
}
