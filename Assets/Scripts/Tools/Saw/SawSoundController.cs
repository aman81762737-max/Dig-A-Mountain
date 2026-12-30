using UnityEngine;

/// <summary>
/// Saw audio: engine start/stop one-shots, idle and move loops crossfaded by
/// vehicle speed, plus blade spin-up/spin/cut layers.
/// Add to the same GameObject as SawVehicleController (or a parent of it).
/// AudioSources are created automatically as children - only assign clips.
/// </summary>
[DisallowMultipleComponent]
public class SawSoundController : MonoBehaviour
{
    [Header("Engine")]
    [SerializeField] private AudioClip engineStartClip;
    [SerializeField] private AudioClip engineStopClip;
    [SerializeField] private AudioClip engineIdleClip;
    [SerializeField] private AudioClip engineMoveClip;

    [Header("Blade (optional)")]
    [SerializeField] private AudioClip bladeSpinUpClip;
    [SerializeField] private AudioClip bladeSpinLoopClip;
    [SerializeField] private AudioClip bladeSpinDownClip;
    [SerializeField] private AudioClip bladeCutClip;

    [Header("Audio Listener")]
    [SerializeField] private AudioListener audioListener;

    [Header("Mix")]
    [SerializeField, Range(0f, 1f)] private float masterVolume = 1f;
    [SerializeField, Range(0f, 1f)] private float idleVolume = 0.5f;
    [SerializeField, Range(0f, 1f)] private float moveVolume = 0.75f;
    [SerializeField, Range(0f, 1f)] private float bladeVolume = 0.65f;
    [SerializeField, Range(0f, 1f)] private float cutVolume = 0.8f;
    [SerializeField] private float idlePitch = 0.95f;
    [SerializeField] private float movePitch = 1.3f;
    [SerializeField] private float bladeMinPitch = 0.7f;
    [SerializeField] private float bladeMaxPitch = 1.6f;
    [SerializeField, Min(0.1f)] private float blendSpeed = 5f;
    [SerializeField, Min(10f)] private float spatialMinDistance = 4f;
    [SerializeField, Min(20f)] private float spatialMaxDistance = 120f;

    private AudioSource oneShot;
    private AudioSource idle;
    private AudioSource move;
    private AudioSource bladeOneShot;
    private AudioSource bladeLoop;
    private AudioSource bladeCut;

    private IVehicleController vehicle;
    private IVehicleEngine engine;
    private IVehicleBlade blade;

    private bool wasRunning;
    private bool wasStarting;
    private bool bladeWasActive;
    private float bladeActiveLevel;
    private float startStopTimer;
    private bool isStoppingSequence;

    private void Awake()
    {
        vehicle = GetComponentInParent<IVehicleController>();
        if (vehicle == null)
            vehicle = GetComponentInChildren<IVehicleController>(true);

        engine = GetComponentInParent<IVehicleEngine>();
        if (engine == null)
            engine = GetComponentInChildren<IVehicleEngine>(true);

        blade = GetComponentInParent<IVehicleBlade>();
        if (blade == null)
            blade = GetComponentInChildren<IVehicleBlade>(true);

        oneShot = CreateSource("EngineOneShot", false);
        idle = CreateSource("EngineIdle", true);
        move = CreateSource("EngineMove", true);
        bladeOneShot = CreateSource("BladeOneShot", false);
        bladeLoop = CreateSource("BladeSpin", true);
        bladeCut = CreateSource("BladeCut", true);

        if (engineIdleClip != null) idle.clip = engineIdleClip;
        if (engineMoveClip != null) move.clip = engineMoveClip;
        if (bladeSpinLoopClip != null) bladeLoop.clip = bladeSpinLoopClip;
        if (bladeCutClip != null) bladeCut.clip = bladeCutClip;
    }

    private AudioSource CreateSource(string childName, bool loop)
    {
        GameObject go = new GameObject(childName);
        go.transform.SetParent(transform, false);

        AudioSource source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = loop;
        source.spatialBlend = (audioListener != null) ? 0f : 1f;
        source.minDistance = spatialMinDistance;
        source.maxDistance = spatialMaxDistance;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.dopplerLevel = 0.5f;
        source.volume = 0f;
        return source;
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        float speed01 = vehicle != null ? vehicle.Speed01 : 0f;
        bool running = engine != null && engine.EngineRunning;
        bool starting = engine != null && engine.EngineStarting;

        // --- engine one-shots with fade handling ---
        if (starting && !wasStarting && engineStartClip != null)
        {
            oneShot.clip = engineStartClip;
            oneShot.Play();
            oneShot.volume = 0f;
            startStopTimer = 0f;
            isStoppingSequence = false;
        }

        if (!running && wasRunning && !isStoppingSequence && engineStopClip != null)
        {
            isStoppingSequence = true;
            startStopTimer = 0f;
        }

        if (isStoppingSequence)
        {
            startStopTimer += dt;
            if (startStopTimer >= 0.15f && oneShot.clip != engineStopClip)
            {
                oneShot.Stop();
                oneShot.clip = engineStopClip;
                oneShot.Play();
                oneShot.volume = 0f;
            }
            if (startStopTimer >= 2.5f)
            {
                isStoppingSequence = false;
                oneShot.Stop();
            }
        }

        if (oneShot.isPlaying)
        {
            float targetVol = masterVolume;
            if (isStoppingSequence)
                targetVol = masterVolume * (1f - Mathf.Clamp01(startStopTimer / 2.5f));
            oneShot.volume = Mathf.MoveTowards(oneShot.volume, targetVol, blendSpeed * dt);
        }

        wasRunning = running;
        wasStarting = starting;

        // --- engine loops (keep playing during stop sequence for continuity) ---
        bool engineIdleActive = (running || isStoppingSequence) && idle.clip != null;
        bool engineMoveActive = (running || isStoppingSequence) && speed01 > 0.02f && move.clip != null;

        float idleTarget = engineIdleActive ? idleVolume * (1f - speed01 * 0.35f) : 0f;
        float moveTarget = engineMoveActive ? moveVolume * Mathf.Clamp01(speed01 * 1.2f) : 0f;

        // During stop sequence, fade loops to zero after stop clip starts
        if (isStoppingSequence && startStopTimer > 0.15f)
        {
            float stopFade = 1f - Mathf.Clamp01((startStopTimer - 0.15f) / 0.8f);
            idleTarget *= stopFade;
            moveTarget *= stopFade;
        }

        idle.volume = Mathf.MoveTowards(idle.volume, idleTarget * masterVolume, blendSpeed * dt);
        move.volume = Mathf.MoveTowards(move.volume, moveTarget * masterVolume, blendSpeed * dt);

        float pitch = Mathf.Lerp(idlePitch, movePitch, Mathf.Clamp01(speed01));
        idle.pitch = pitch;
        move.pitch = pitch;

        if (idleTarget > 0f && !idle.isPlaying) idle.Play();
        if (idleTarget <= 0f && idle.isPlaying && idle.volume <= 0.001f) idle.Stop();
        if (moveTarget > 0f && !move.isPlaying) move.Play();
        if (moveTarget <= 0f && move.isPlaying && move.volume <= 0.001f) move.Stop();

        UpdateBlade(dt, running);
    }

    private void UpdateBlade(float dt, bool engineRunning)
    {
        bool hasBlade = blade != null && bladeSpinLoopClip != null;
        float bladeSpeed01 = hasBlade ? Mathf.Clamp01(blade.BladeSpeed01) : 0f;
        bool cutting = hasBlade && blade.BladeCutting && engineRunning;

        bool bladeActive = hasBlade && engineRunning && bladeSpeed01 > 0.02f;

        // spin up/down one-shots on active edges (manual volume fade for blend)
        if (bladeActive && !bladeWasActive)
        {
            if (bladeSpinUpClip != null)
            {
                bladeOneShot.clip = bladeSpinUpClip;
                bladeOneShot.Play();
                bladeOneShot.volume = 0f;
            }
        }
        else if (!bladeActive && bladeWasActive)
        {
            if (bladeSpinDownClip != null && bladeSpeed01 > 0.005f)
            {
                bladeOneShot.clip = bladeSpinDownClip;
                bladeOneShot.Play();
                bladeOneShot.volume = 0f;
            }
        }
        bladeWasActive = bladeActive;

        // Fade blade one-shot volume
        if (bladeOneShot.isPlaying)
        {
            bladeOneShot.volume = Mathf.MoveTowards(bladeOneShot.volume, masterVolume, blendSpeed * dt);
            if (!bladeActive && bladeOneShot.volume <= 0.001f)
                bladeOneShot.Stop();
        }

        bladeActiveLevel = Mathf.MoveTowards(
            bladeActiveLevel,
            bladeActive ? 1f : 0f,
            blendSpeed * dt
        );

        float bladeTarget = bladeActiveLevel * bladeVolume *
                            Mathf.Clamp01(bladeSpeed01 * 1.25f) * masterVolume;
        bladeLoop.volume = Mathf.MoveTowards(bladeLoop.volume, bladeTarget, blendSpeed * dt);
        bladeLoop.pitch = Mathf.Lerp(bladeMinPitch, bladeMaxPitch, bladeSpeed01);

        if (bladeTarget > 0f && !bladeLoop.isPlaying) bladeLoop.Play();
        if (bladeTarget <= 0f && bladeLoop.isPlaying && bladeLoop.volume <= 0.001f) bladeLoop.Stop();

        float cutTarget = cutting ? cutVolume * masterVolume : 0f;
        bladeCut.volume = Mathf.MoveTowards(bladeCut.volume, cutTarget, blendSpeed * dt);

        if (cutTarget > 0f && !bladeCut.isPlaying) bladeCut.Play();
        if (cutTarget <= 0f && bladeCut.isPlaying && bladeCut.volume <= 0.001f) bladeCut.Stop();
    }

    private void OnValidate()
    {
        masterVolume = Mathf.Clamp01(masterVolume);
        idleVolume = Mathf.Clamp01(idleVolume);
        moveVolume = Mathf.Clamp01(moveVolume);
        bladeVolume = Mathf.Clamp01(bladeVolume);
        cutVolume = Mathf.Clamp01(cutVolume);
        blendSpeed = Mathf.Max(0.1f, blendSpeed);
        spatialMinDistance = Mathf.Max(4f, spatialMinDistance);
        spatialMaxDistance = Mathf.Max(spatialMinDistance + 10f, spatialMaxDistance);
    }
}
