var sb = new System.Text.StringBuilder();
string[] paths = {
    "Assets/Scripts/Tools/Saw/SawSoundController.cs",
    "Assets/Scripts/Tools/Saw/SawVehicleController.cs",
    "Assets/Scripts/Tools/RockBreaker/RockbreakerController.cs",
    "Assets/Scripts/VehicalUniversal/IVehicleEngine.cs",
    "Assets/Scripts/VehicalUniversal/IVehicleBlade.cs"
};
foreach (var p in paths)
{
    var obj = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(p);
    sb.AppendLine(p + " -> " + (obj == null ? "NOT IMPORTED" : obj.GetType().Name));
}
return sb.ToString();
