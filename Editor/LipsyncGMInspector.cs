using System;
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(LipsyncGM))]
public class LipsyncGMInspector : Editor
{
    Action pendingAction;
    string statusMessage;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        if (targets.Length != 1)
        {
            EditorGUILayout.HelpBox("Select one LipsyncGM component to load a preset.", MessageType.Info);
            return;
        }

        EditorGUILayout.Space(8f);
        LipsyncGM component = (LipsyncGM)target;
        if (GUILayout.Button("Generate .lstime from Current Text", GUILayout.Height(26f)))
            SetStatus(LStime_Gen.GenerateFromCurrent(component));

        EditorGUILayout.Space(6f);
        LipsyncGMPreset.DrawGUI(component, action => pendingAction = action, SetStatus);

        if (!string.IsNullOrEmpty(statusMessage))
            EditorGUILayout.HelpBox(statusMessage, MessageType.None);

        Action actionToRun = pendingAction;
        pendingAction = null;
        if (actionToRun != null)
        {
            actionToRun();
            serializedObject.Update();
            Repaint();
        }
    }

    void SetStatus(string message)
    {
        statusMessage = message;
        Repaint();
    }
}
