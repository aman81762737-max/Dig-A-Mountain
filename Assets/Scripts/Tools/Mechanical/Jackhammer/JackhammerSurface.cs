using UnityEngine;

public enum JackhammerMaterial
{
    Soil,
    Sandstone,
    Limestone,
    Granite,
    Crystal,
    ExtremelyHardOre,
    Custom
}

[DisallowMultipleComponent]
public sealed class JackhammerSurface : MonoBehaviour
{
    public JackhammerMaterial material = JackhammerMaterial.Limestone;
    [Min(0.1f)] public float resistanceMultiplier = 1f;

    public float resistance =>
        GetBaseResistance(material) * Mathf.Max(0.1f, resistanceMultiplier);

    public float fractureFeedbackMultiplier
    {
        get
        {
            switch (material)
            {
                case JackhammerMaterial.Crystal:
                    return 1.6f;
                case JackhammerMaterial.ExtremelyHardOre:
                    return 0.7f;
                default:
                    return 1f;
            }
        }
    }

    private static float GetBaseResistance(JackhammerMaterial surface)
    {
        switch (surface)
        {
            case JackhammerMaterial.Soil:
                return 0.4f;
            case JackhammerMaterial.Sandstone:
                return 0.65f;
            case JackhammerMaterial.Limestone:
                return 1f;
            case JackhammerMaterial.Granite:
                return 1.8f;
            case JackhammerMaterial.Crystal:
                return 1.3f;
            case JackhammerMaterial.ExtremelyHardOre:
                return 4f;
            default:
                return 1f;
        }
    }
}
