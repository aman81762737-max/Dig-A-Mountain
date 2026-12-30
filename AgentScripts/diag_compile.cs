var sb = new System.Text.StringBuilder();
string pkgPath = "Packages/com.ivanmurzak.unity.mcp/Runtime/Rql/Adapters/Struct/UnityEngine_Keyframe_Adapter.cs";
string diskPath = "Library/PackageCache/com.ivanmurzak.unity.mcp@598036393535/Runtime/Rql/Adapters/Struct/UnityEngine_Keyframe_Adapter.cs";

var ms = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEditor.MonoScript>(pkgPath);
sb.AppendLine("MonoScript pkg path: " + (ms == null ? "null" : ms.GetType().Name));
var ms2 = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEditor.MonoScript>(diskPath);
sb.AppendLine("MonoScript disk path: " + (ms2 == null ? "null" : ms2.GetType().Name));

var imp = UnityEditor.AssetImporter.GetAtPath(pkgPath);
sb.AppendLine("importer: " + (imp == null ? "null" : imp.GetType().Name));

string asmdef = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromScriptPath(pkgPath);
sb.AppendLine("asmdef for pkg path: " + (asmdef ?? "null"));
string asmdef2 = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromScriptPath(diskPath);
sb.AppendLine("asmdef for disk path: " + (asmdef2 ?? "null"));

sb.AppendLine("isCompiling=" + UnityEditor.EditorApplication.isCompiling);
return sb.ToString();
