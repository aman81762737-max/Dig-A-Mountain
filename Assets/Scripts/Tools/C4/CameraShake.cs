using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Nothing to attach and nothing to set up: just keep this file in your project.
// It shakes whichever camera is drawing the screen, so switching cameras is handled by itself.
// (It is a MonoBehaviour only so that a copy already dragged onto a camera does no harm.)
public class CameraShake : MonoBehaviour
{
    private const float MaxAngle = 4f;     // degrees
    private const float MaxOffset = 0.12f; // metres
    private const float Frequency = 22f;
    private const float Recovery = 1.4f;   // how fast the shake dies down

    private static readonly List<(float start, float strength)> shakes = new List<(float start, float strength)>();

    private static Transform shaken; // the camera that is offset right now
    private static Vector3 restPosition;
    private static Quaternion restRotation;

    // The camera that is switched on right now
    public static Camera ActiveCamera
    {
        get
        {
            foreach (Camera cam in Camera.allCameras) // lists only cameras that are on
                if (cam.targetTexture == null)
                    return cam;

            return null;
        }
    }

    public static void Shake(float strength, float delay)
    {
        if (strength > 0f)
            shakes.Add((Time.time + delay, Mathf.Clamp01(strength)));
    }

    // Unity runs this by itself when the game starts
    [RuntimeInitializeOnLoadMethod]
    private static void Hook()
    {
        shakes.Clear();
        shaken = null;

        // Built-in render pipeline
        Camera.onPreCull -= Apply;
        Camera.onPreCull += Apply;
        Camera.onPostRender -= Restore;
        Camera.onPostRender += Restore;

        // URP / HDRP
        RenderPipelineManager.beginCameraRendering -= ApplyScriptable;
        RenderPipelineManager.beginCameraRendering += ApplyScriptable;
        RenderPipelineManager.endCameraRendering -= RestoreScriptable;
        RenderPipelineManager.endCameraRendering += RestoreScriptable;
    }

    private static float CurrentStrength()
    {
        float total = 0f;

        for (int i = shakes.Count - 1; i >= 0; i--)
        {
            float age = Time.time - shakes[i].start;
            if (age < 0f)
                continue; // the shockwave hasn't arrived yet

            float left = shakes[i].strength - age * Recovery;
            if (left <= 0f)
                shakes.RemoveAt(i);
            else
                total += left;
        }

        return Mathf.Clamp01(total);
    }

    // Offset the camera just before it draws...
    private static void Apply(Camera cam)
    {
        // Leave the Scene view, minimaps and other Render Texture cameras alone
        if (shaken != null || cam.cameraType != CameraType.Game || cam.targetTexture != null)
            return;

        float strength = CurrentStrength();
        if (strength <= 0f)
            return;

        shaken = cam.transform;
        restPosition = shaken.localPosition;
        restRotation = shaken.localRotation;

        float power = strength * strength;
        float t = Time.time * Frequency;
        float x = Mathf.PerlinNoise(t, 0f) * 2f - 1f;
        float y = Mathf.PerlinNoise(t, 10f) * 2f - 1f;
        float z = Mathf.PerlinNoise(t, 20f) * 2f - 1f;

        shaken.localRotation = restRotation * Quaternion.Euler(x * MaxAngle * power, y * MaxAngle * power, z * MaxAngle * power);
        shaken.localPosition = restPosition + new Vector3(y, z, 0f) * (MaxOffset * power);
    }

    // ...and put it back right after, so it never fights your camera scripts
    private static void Restore(Camera cam)
    {
        if (shaken == null || cam.transform != shaken)
            return;

        shaken.localPosition = restPosition;
        shaken.localRotation = restRotation;
        shaken = null;
    }

    private static void ApplyScriptable(ScriptableRenderContext context, Camera cam) => Apply(cam);
    private static void RestoreScriptable(ScriptableRenderContext context, Camera cam) => Restore(cam);
}
