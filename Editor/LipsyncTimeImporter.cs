using System.IO;
#if UNITY_2020_2_OR_NEWER
using UnityEditor.AssetImporters;
#else
using UnityEditor.Experimental.AssetImporters;
#endif
using UnityEngine;

[ScriptedImporter(1, "lstime")]
public class LipsyncTimeImporter : ScriptedImporter
{
    public override void OnImportAsset(AssetImportContext context)
    {
        var timeline = new TextAsset(File.ReadAllText(context.assetPath));
        timeline.name = Path.GetFileNameWithoutExtension(context.assetPath);
        context.AddObjectToAsset("timeline", timeline);
        context.SetMainObject(timeline);
    }
}
