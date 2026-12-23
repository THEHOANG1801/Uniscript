using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class AnimationExtractor
{
    #region Menu

    [MenuItem("Tools/Animator/Animation/Convert To .anim", false, 1000)]
    [MenuItem("Assets/Convert To .anim", false, 1000)]
    private static void Convert()
    {
        ConvertAnimations(false);
    }

    [MenuItem("Tools/Animator/Animation/Convert To .anim (Loop)", false, 1001)]
    [MenuItem("Assets/Convert To .anim (Loop)", false, 1001)]
    private static void ConvertLoop()
    {
        ConvertAnimations(true);
    }

    [MenuItem("Tools/Animator/Animation/Convert To .anim", true)]
    [MenuItem("Tools/Animator/Animation/Convert To .anim (Loop)", true)]
    [MenuItem("Assets/Convert To .anim", true)]
    [MenuItem("Assets/Convert To .anim (Loop)", true)]
    private static bool ValidateConvert()
    {
        foreach (UnityEngine.Object obj in Selection.objects)
        {
            string path = AssetDatabase.GetAssetPath(obj);

            if (Path.GetExtension(path).Equals(".fbx", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    #endregion

    private static void ConvertAnimations(bool loop)
    {
        foreach (UnityEngine.Object obj in Selection.objects)
        {
            string fbxPath = AssetDatabase.GetAssetPath(obj);

            if (!Path.GetExtension(fbxPath).Equals(".fbx", StringComparison.OrdinalIgnoreCase))
                continue;

            // Extract toàn bộ animation
            ExtractAnimations(fbxPath, loop);

            // Xóa FBX sau khi extract thành công
            if (AssetDatabase.DeleteAsset(fbxPath))
            {
                Debug.Log($"Deleted FBX : {fbxPath}");
            }
            else
            {
                Debug.LogWarning($"Cannot delete FBX : {fbxPath}");
            }
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log("Animation Convert Finished.");
    }

    private static void ExtractAnimations(string fbxPath, bool loop)
    {
        string folder = Path.GetDirectoryName(fbxPath);

        UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(fbxPath);

        foreach (UnityEngine.Object asset in assets)
        {
            if (!(asset is AnimationClip clip))
                continue;

            // Bỏ qua Preview Animation
            if (clip.name.StartsWith("__preview__"))
                continue;

            string animName = BuildAnimName(clip.name);

            string animPath = Path.Combine(folder, animName + ".anim");
            animPath = animPath.Replace("\\", "/");

            // Replace nếu đã tồn tại
            if (AssetDatabase.LoadAssetAtPath<AnimationClip>(animPath) != null)
            {
                AssetDatabase.DeleteAsset(animPath);
            }

            AnimationClip newClip = new AnimationClip();

            EditorUtility.CopySerialized(clip, newClip);

            if (loop)
            {
                SetLoop(newClip);
            }

            AssetDatabase.CreateAsset(newClip, animPath);

            Debug.Log($"Created : {animName}.anim");
        }
    }

    /// <summary>
    /// VS193A_BiancaTwin_Anim_PhysicalIntro
    /// =>
    /// VS193A_PhysicalIntro
    /// </summary>
    private static string BuildAnimName(string clipName)
    {
        string[] parts = clipName.Split('_');

        if (parts.Length < 4)
            return clipName;

        string prefix = parts[0];

        int animIndex = Array.IndexOf(parts, "Anim");

        if (animIndex < 0 || animIndex >= parts.Length - 1)
            return clipName;

        string suffix = string.Join("_",
            parts,
            animIndex + 1,
            parts.Length - animIndex - 1);

        return $"{prefix}_{suffix}";
    }

    /// <summary>
    /// Bật Loop Time + Loop Pose
    /// </summary>
    private static void SetLoop(AnimationClip clip)
    {
        SerializedObject so = new SerializedObject(clip);

        SerializedProperty settings =
            so.FindProperty("m_AnimationClipSettings");

        if (settings == null)
            return;

        settings.FindPropertyRelative("m_LoopTime").boolValue = true;
        //settings.FindPropertyRelative("m_LoopBlend").boolValue = true;
        ///settings.FindPropertyRelative("m_LoopBlendOrientation").boolValue = true;
        //settings.FindPropertyRelative("m_LoopBlendPositionY").boolValue = true;
        //settings.FindPropertyRelative("m_LoopBlendPositionXZ").boolValue = true;

        so.ApplyModifiedPropertiesWithoutUndo();
    }
} 
