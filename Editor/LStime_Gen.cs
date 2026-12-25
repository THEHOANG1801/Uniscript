using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public class LStime_Gen : EditorWindow
{
    LipsyncGM target;
    AudioClip sourceAudio;
    TextAsset sourceTextFile;
    string manualText = "";
    bool assignTimelineToTarget = true;
    bool assignAudioForPlayback = true;
    Vector2 textScroll;
    string statusMessage = "";

    [MenuItem("Tools/Animator/LStime Generator")]
    static void OpenWindow()
    {
        LipsyncGM selected = Selection.activeGameObject != null
            ? Selection.activeGameObject.GetComponent<LipsyncGM>() : null;
        OpenFor(selected);
    }

    public static void OpenFor(LipsyncGM component)
    {
        var window = GetWindow<LStime_Gen>("LStime Generator");
        window.minSize = new Vector2(440f, 420f);
        window.target = component;
        window.sourceTextFile = null;
        window.manualText = component != null ? component.text ?? "" : "";
        window.sourceAudio = component != null ? component.GetAudioClip() : null;

        if (component != null && EditorUtility.IsPersistent(component))
        {
            string prefabPath = AssetDatabase.GetAssetPath(component.gameObject);
            if (!string.IsNullOrEmpty(prefabPath) && prefabPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                window.target = null;
                PrefabStageUtility.OpenPrefab(prefabPath);
                EditorApplication.delayCall += () =>
                {
                    if (window == null) return;
                    PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
                    if (stage != null && stage.assetPath == prefabPath && stage.prefabContentsRoot != null)
                        window.target = stage.prefabContentsRoot.GetComponentInChildren<LipsyncGM>(true);
                    window.Repaint();
                };
            }
            else
            {
                window.target = null;
                window.statusMessage = "This rig is a model asset. Create an editable prefab to assign the generated timeline.";
            }
        }
        window.Show();
        window.Focus();
    }

    public static string GenerateFromCurrent(LipsyncGM component)
    {
        if (component == null) return "Select a LipsyncGM component first.";
        if (string.IsNullOrWhiteSpace(component.text)) return "LipsyncGM Text is empty.";

        AudioClip inputAudio = component.GetAudioClip();
        if (inputAudio != null && inputAudio.loadType == AudioClipLoadType.Streaming)
            return "The current Audio Clip uses Streaming load type. Change it to Decompress On Load or Compressed In Memory, then generate again.";

        LipsyncTimeFileData data;
        string buildInfo;
        try
        {
            data = BuildTimeFileData(component, component.text, inputAudio, out buildInfo);
            bool hasAudioIdentity = AddAudioFileIdentity(data, inputAudio);
            if (inputAudio == null)
                buildInfo += "\nNo AudioClip is assigned; source audio path and SHA-256 are empty.";
            else if (!hasAudioIdentity)
                buildInfo += "\nThe source clip has no readable project asset file; its audio path or SHA-256 could not be recorded.";
        }
        catch (Exception e)
        {
            component.BuildTimeline();
            Debug.LogException(e);
            return "Could not analyze the current LipsyncGM Text: " + e.Message;
        }

        if (data == null || data.poses == null || data.poses.Count == 0)
        {
            component.BuildTimeline();
            return "No pose keys were generated. Check the current Text and baked pose slots.";
        }

        string saveFolder, defaultName;
        GetAudioOutputDefaults(component, inputAudio, out saveFolder, out defaultName);
        string assetPath = EditorUtility.SaveFilePanelInProject(
            "Save LipSync Timeline", defaultName, "lstime",
            "Save the timeline next to its source audio using the same file name.", saveFolder);
        if (string.IsNullOrEmpty(assetPath))
        {
            component.BuildTimeline();
            return "Timeline generation cancelled.";
        }

        try
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string fullPath = Path.GetFullPath(Path.Combine(projectRoot, assetPath));
            File.WriteAllText(fullPath, JsonUtility.ToJson(data, true), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            TextAsset imported = AssetDatabase.LoadAssetAtPath<TextAsset>(assetPath);
            if (imported == null)
            {
                component.BuildTimeline();
                return "The file was written, but Unity did not import it as a TextAsset. Check the .lstime importer.";
            }

            Undo.RecordObject(component, "Generate and Assign LipSync Timeline");
            component.timeFile = imported;
            MarkTargetDirty(component);
            if (!EditorUtility.IsPersistent(component) && component.gameObject.scene.IsValid())
                EditorSceneManager.MarkSceneDirty(component.gameObject.scene);
            component.BuildTimeline();
            return "Generated and loaded " + assetPath + "\n" + buildInfo;
        }
        catch (Exception e)
        {
            component.BuildTimeline();
            Debug.LogException(e);
            return "Could not save the .lstime file: " + e.Message;
        }
    }

    void OnGUI()
    {
        EditorGUILayout.HelpBox(
            "Generate a standalone .lstime from text and audio. A LipsyncGM rig is optional; assign one only if you also want to load the generated timeline onto it.",
            MessageType.Info);

        target = (LipsyncGM)EditorGUILayout.ObjectField("LipsyncGM Rig (optional)", target, typeof(LipsyncGM), true);
        sourceAudio = (AudioClip)EditorGUILayout.ObjectField("Source Audio", sourceAudio, typeof(AudioClip), false);
        sourceTextFile = (TextAsset)EditorGUILayout.ObjectField("Text File (optional)", sourceTextFile, typeof(TextAsset), false);

        if (sourceTextFile == null)
        {
            EditorGUILayout.LabelField("Text", EditorStyles.boldLabel);
            textScroll = EditorGUILayout.BeginScrollView(textScroll, GUILayout.MinHeight(130f));
            manualText = EditorGUILayout.TextArea(manualText, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }
        else
        {
            EditorGUILayout.HelpBox(
                "Using text from " + sourceTextFile.name + " (" + sourceTextFile.text.Length + " characters). Clear the Text File field to enter text manually.",
                MessageType.None);
        }

        using (new EditorGUI.DisabledScope(target == null))
        {
            assignTimelineToTarget = EditorGUILayout.ToggleLeft("Assign generated .lstime to LipsyncGM", assignTimelineToTarget);
            using (new EditorGUI.DisabledScope(!assignTimelineToTarget || target == null))
                assignAudioForPlayback = EditorGUILayout.ToggleLeft("Also set source audio for playback", assignAudioForPlayback);
        }
        if (target == null)
            EditorGUILayout.HelpBox("No rig selected: the timeline will be saved as a standalone asset. To play it later, assign it to a LipsyncGM with baked pose data.", MessageType.None);

        string inputText = sourceTextFile != null ? sourceTextFile.text : manualText;
        bool audioCanBeAnalyzed = sourceAudio != null && sourceAudio.loadType != AudioClipLoadType.Streaming;
        if (sourceAudio != null && !audioCanBeAnalyzed)
        {
            EditorGUILayout.HelpBox(
                "This clip uses Streaming load type, which LipsyncGM cannot analyze with GetData. Change it to Decompress On Load or Compressed In Memory before generating.",
                MessageType.Warning);
        }

        EditorGUILayout.Space(6f);
        using (new EditorGUI.DisabledScope(!audioCanBeAnalyzed || string.IsNullOrWhiteSpace(inputText)))
        {
            if (GUILayout.Button("Generate .lstime", GUILayout.Height(30f)))
                Generate(inputText);
        }

        if (!string.IsNullOrEmpty(statusMessage))
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.HelpBox(statusMessage, statusMessage.StartsWith("Generated", StringComparison.Ordinal)
                ? MessageType.Info : MessageType.Warning);
        }
    }

    static string GetCharacterFolder(LipsyncGM component)
    {
        if (component == null) return "Assets";

        GameObject character = component.sampleRoot != null ? component.sampleRoot : component.gameObject;
        string assetPath = AssetDatabase.GetAssetPath(character);
        if (string.IsNullOrEmpty(assetPath))
        {
            GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(character);
            if (source != null) assetPath = AssetDatabase.GetAssetPath(source);
        }
        if (string.IsNullOrEmpty(assetPath))
        {
            GameObject outerRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(character);
            if (outerRoot != null)
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(outerRoot);
                if (source != null) assetPath = AssetDatabase.GetAssetPath(source);
            }
        }

        if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
            return "Assets";

        string folder = Path.GetDirectoryName(assetPath);
        if (string.IsNullOrEmpty(folder)) return "Assets";
        folder = folder.Replace('\\', '/');
        return AssetDatabase.IsValidFolder(folder) ? folder : "Assets";
    }

    static void GetAudioOutputDefaults(LipsyncGM component, AudioClip clip, out string folder, out string fileName)
    {
        string assetPath = clip != null ? AssetDatabase.GetAssetPath(clip) : "";
        if (!string.IsNullOrEmpty(assetPath))
        {
            assetPath = assetPath.Replace('\\', '/');
            if (assetPath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                string audioFolder = Path.GetDirectoryName(assetPath);
                audioFolder = string.IsNullOrEmpty(audioFolder) ? "" : audioFolder.Replace('\\', '/');
                if (!string.IsNullOrEmpty(audioFolder) && AssetDatabase.IsValidFolder(audioFolder))
                {
                    folder = audioFolder;
                    fileName = Path.GetFileNameWithoutExtension(assetPath);
                    return;
                }
            }
        }

        folder = GetCharacterFolder(component);
        fileName = clip != null ? Path.GetFileNameWithoutExtension(clip.name) : "LipsyncTimeline";
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "LipsyncTimeline";
        foreach (char invalid in Path.GetInvalidFileNameChars())
            fileName = fileName.Replace(invalid, '_');
    }

    static bool AddAudioFileIdentity(LipsyncTimeFileData data, AudioClip clip)
    {
        if (data == null) return false;
        data.sourceAudioPath = "";
        data.sourceAudioSha256 = "";
        if (clip == null) return false;

        string assetPath = AssetDatabase.GetAssetPath(clip);
        if (string.IsNullOrEmpty(assetPath)) return false;

        assetPath = assetPath.Replace('\\', '/');
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string fullPath = Path.GetFullPath(Path.Combine(projectRoot, assetPath));
        if (!File.Exists(fullPath))
        {
            string resolvedPath = Path.GetFullPath(assetPath);
            if (File.Exists(resolvedPath)) fullPath = resolvedPath;
        }

        data.sourceAudioPath = assetPath;
        if (!File.Exists(fullPath)) return false;

        using (SHA256 sha256 = SHA256.Create())
        using (FileStream stream = File.OpenRead(fullPath))
            data.sourceAudioSha256 = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        return !string.IsNullOrEmpty(data.sourceAudioSha256);
    }

    void Generate(string inputText)
    {
        if (sourceAudio == null || string.IsNullOrWhiteSpace(inputText)) return;

        LipsyncTimeFileData data;
        string buildInfo;
        try
        {
            data = BuildTimeFileData(target, inputText, sourceAudio, out buildInfo);
            bool hasAudioIdentity = AddAudioFileIdentity(data, sourceAudio);
            if (!hasAudioIdentity)
                buildInfo += "\nThe source clip has no readable project asset file; its audio path or SHA-256 could not be recorded.";
        }
        catch (Exception e)
        {
            if (target != null) target.BuildTimeline();
            statusMessage = "Could not analyze the inputs: " + e.Message;
            Debug.LogException(e);
            return;
        }

        if (data == null || data.poses == null || data.poses.Count == 0)
        {
            if (target != null) target.BuildTimeline();
            statusMessage = "No pose keys were generated. Check the text and the rig's pose slots.";
            return;
        }

        string saveFolder, defaultName;
        GetAudioOutputDefaults(target, sourceAudio, out saveFolder, out defaultName);
        string assetPath = EditorUtility.SaveFilePanelInProject(
            "Save LipSync Timeline", defaultName, "lstime",
            "Save the timeline next to its source audio using the same file name.", saveFolder);
        if (string.IsNullOrEmpty(assetPath))
        {
            if (target != null) target.BuildTimeline();
            return;
        }

        try
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string fullPath = Path.GetFullPath(Path.Combine(projectRoot, assetPath));
            File.WriteAllText(fullPath, JsonUtility.ToJson(data, true), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            TextAsset imported = AssetDatabase.LoadAssetAtPath<TextAsset>(assetPath);

            if (imported == null)
            {
                statusMessage = "The .lstime file was written, but Unity did not import it as a TextAsset. Check the .lstime importer.";
                if (target != null) target.BuildTimeline();
                return;
            }

            if (target != null && assignTimelineToTarget)
            {
                Undo.RecordObject(target, "Assign LipSync Timeline");
                target.timeFile = imported;
                if (assignAudioForPlayback)
                {
                    target.audioClip = sourceAudio;
                    if (target.audioSource == null)
                        target.audioSource = target.GetComponent<AudioSource>();
                }
                MarkTargetDirty(target);
                if (!EditorUtility.IsPersistent(target) && target.gameObject.scene.IsValid())
                    EditorSceneManager.MarkSceneDirty(target.gameObject.scene);
                target.BuildTimeline();
            }
            else
            {
                if (target != null) target.BuildTimeline();
            }

            statusMessage = "Generated " + assetPath + "\n" + buildInfo;
        }
        catch (Exception e)
        {
            if (target != null) target.BuildTimeline();
            statusMessage = "Could not generate .lstime: " + e.Message;
            Debug.LogException(e);
        }
    }

    static LipsyncTimeFileData BuildTimeFileData(LipsyncGM settingsSource, string inputText, AudioClip inputAudio, out string buildInfo)
    {
        GameObject temporaryObject = null;
        LipsyncGM generator = settingsSource;
        if (generator == null)
        {
            temporaryObject = new GameObject("LStimeGeneratorAnalysis") { hideFlags = HideFlags.HideAndDontSave };
            generator = temporaryObject.AddComponent<LipsyncGM>();
        }

        try
        {
            LipsyncTimeFileData data = generator.GenerateTimeFileData(inputText, inputAudio);
            buildInfo = generator.DebugInfo;
            return data;
        }
        finally
        {
            if (temporaryObject != null) UnityEngine.Object.DestroyImmediate(temporaryObject);
        }
    }

    static void MarkTargetDirty(LipsyncGM component)
    {
        if (component == null) return;
        EditorUtility.SetDirty(component);
        if (PrefabUtility.IsPartOfPrefabInstance(component))
            PrefabUtility.RecordPrefabInstancePropertyModifications(component);
    }
}
