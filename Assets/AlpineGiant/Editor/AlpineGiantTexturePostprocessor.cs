using UnityEditor;
using UnityEngine;

namespace AlpineGiant.EditorTools
{
    /// <summary>Makes sure the procedural terrain textures import with the right settings (normal maps, tiling, aniso).</summary>
    public class AlpineGiantTexturePostprocessor : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            if (!assetPath.Contains("/AlpineGiant/Textures/")) return;
            var imp = (TextureImporter)assetImporter;
            string file = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            if (file.EndsWith("_normal"))
            {
                imp.textureType = TextureImporterType.NormalMap;
                imp.wrapMode = TextureWrapMode.Repeat;
                imp.anisoLevel = 8;
                imp.maxTextureSize = 1024;
            }
            else if (file.EndsWith("_albedo"))
            {
                imp.textureType = TextureImporterType.Default;
                imp.wrapMode = TextureWrapMode.Repeat;
                imp.anisoLevel = 8;
                imp.maxTextureSize = 1024;
            }
            else if (file == "water_streaks")
            {
                imp.wrapMode = TextureWrapMode.Repeat;
                imp.alphaIsTransparency = true;
            }
            else if (file == "soft_dot")
            {
                imp.wrapMode = TextureWrapMode.Clamp;
                imp.alphaIsTransparency = true;
            }
        }
    }
}
