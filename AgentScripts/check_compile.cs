var sb = new System.Text.StringBuilder();
sb.AppendLine("isCompiling=" + UnityEditor.EditorApplication.isCompiling);
sb.AppendLine("isPlayingOrWillChangePlaymode=" + UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode);
UnityEditor.Compilation.CompilationPipeline.RequestScriptCompilation(UnityEditor.Compilation.RequestScriptCompilationOptions.CleanBuildCache);
sb.AppendLine("after request isCompiling=" + UnityEditor.EditorApplication.isCompiling);
return sb.ToString();
