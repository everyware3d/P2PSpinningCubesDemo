
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

public static class UnlockOVRCameras
{
    [MenuItem("Tools/XR/Unlock Cameras")]
    static void UnlockCameras()
    {
        var cameras = Object.FindObjectsByType<Camera>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);

        foreach (Camera cam in cameras)
        {
            Debug.Log(
                $"Camera: {cam.name}" +
                $" Camera flags: {cam.hideFlags}" +
                $" GameObject flags: {cam.gameObject.hideFlags}");

            cam.hideFlags &= ~HideFlags.NotEditable;
            cam.gameObject.hideFlags &= ~HideFlags.NotEditable;

            EditorUtility.SetDirty(cam);
            EditorUtility.SetDirty(cam.gameObject);

            EditorSceneManager.MarkSceneDirty(
                cam.gameObject.scene);
        }

        EditorSceneManager.SaveOpenScenes();
    }
}
