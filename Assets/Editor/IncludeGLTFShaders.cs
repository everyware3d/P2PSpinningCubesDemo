
using UnityEngine;
using UnityEditor;
using System.IO;

public static class IncludeGLTFShaders
{
    [MenuItem("Tools/GLTF/Include Runtime Shaders")]
    public static void IncludeShaders()
    {
        string[] shaderNames =
        {
            "Shader Graphs/glTF-pbrMetallicRoughness",
            "Shader Graphs/glTF-unlit",
            "Shader Graphs/glTF-pbrSpecularGlossiness"
        };

        string folder = "Assets/Resources/GLTFMaterials";

        Directory.CreateDirectory(folder);
        AssetDatabase.Refresh();

        foreach (string shaderName in shaderNames)
        {
            Shader shader = Shader.Find(shaderName);

            if (shader == null)
            {
                Debug.LogError("Cannot find: " + shaderName);
                continue;
            }

            string path = folder + "/" +
                shaderName.Replace("Shader Graphs/", "") +
                ".mat";

            Material mat =
                AssetDatabase.LoadAssetAtPath<Material>(path);

            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
                EditorUtility.SetDirty(mat);
            }

            Debug.Log("GLTF: Included " + shaderName);
            Debug.Log("GLTF: Shader path: " +
                AssetDatabase.GetAssetPath(shader));
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
    }
}
