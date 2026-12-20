using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class AddDebugShaderTool
{
    [MenuItem("Tools/Add Internal-Colored Shader")]
    public static void AddShader()
    {
        Shader shader = Shader.Find("Hidden/Internal-Colored");
        if (shader == null)
        {
            Debug.LogError("引擎內找不到 Hidden/Internal-Colored");
            return;
        }

        var graphicsSettings = AssetDatabase.LoadAssetAtPath<GraphicsSettings>("ProjectSettings/GraphicsSettings.asset");
        var serializedObj = new SerializedObject(graphicsSettings);
        var arrayProp = serializedObj.FindProperty("m_AlwaysIncludedShaders");

        for (int i = 0; i < arrayProp.arraySize; i++)
        {
            if (arrayProp.GetArrayElementAtIndex(i).objectReferenceValue == shader)
            {
                Debug.Log("Always Included Shaders 裡已經有 Hidden/Internal-Colored 了！");
                return;
            }
        }

        int index = arrayProp.arraySize;
        arrayProp.InsertArrayElementAtIndex(index);
        arrayProp.GetArrayElementAtIndex(index).objectReferenceValue = shader;
        serializedObj.ApplyModifiedProperties();
        AssetDatabase.SaveAssets();

        Debug.Log("已成功將 Hidden/Internal-Colored 加入 Always Included Shaders！");
    }
}