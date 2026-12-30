string[] files = {
    "Packages/com.ivanmurzak.unity.mcp/Runtime/Rql/Adapters/Struct/UnityEngine_Keyframe_Adapter.cs",
    "Packages/com.ivanmurzak.unity.mcp/Runtime/Rql/Adapters/Struct/UnityEngine_AnimationCurve_Adapter.cs",
    "Packages/com.ivanmurzak.unity.mcp/Runtime/Rql/Adapters/Struct/Unity_Mathematics_float2_Adapter.cs",
    "Packages/com.ivanmurzak.unity.mcp/Runtime/Rql/Adapters/Struct/Unity_Mathematics_float3_Adapter.cs",
    "Packages/com.ivanmurzak.unity.mcp/Runtime/Rql/Adapters/Struct/Unity_Mathematics_float4_Adapter.cs",
    "Packages/com.ivanmurzak.unity.mcp/Runtime/Rql/Adapters/Struct/Unity_Mathematics_quaternion_Adapter.cs"
};
var sb = new System.Text.StringBuilder();
foreach (var f in files)
{
    bool exists = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(f) != null;
    UnityEditor.AssetDatabase.ImportAsset(f, UnityEditor.ImportAssetOptions.ForceSynchronousImport | UnityEditor.ImportAssetOptions.ForceUpdate);
    sb.AppendLine(f + " -> imported, wasKnown=" + exists);
}
return sb.ToString();
