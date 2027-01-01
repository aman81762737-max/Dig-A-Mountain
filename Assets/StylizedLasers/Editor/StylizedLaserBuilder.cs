#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace StylizedLasers.Editor
{
    public static class StylizedLaserBuilder
    {
        private const string Root = "Assets/StylizedLasers";
        private const string TexDir = Root + "/Textures";
        private const string MatDir = Root + "/Materials";
        private const string PrefabDir = Root + "/Prefabs";
        private const string SceneDir = Root + "/Scenes";

        [MenuItem("Tools/Stylized Lasers/Rebuild All Prefabs & Demo Scene")]
        public static void BuildAll()
        {
            Directory.CreateDirectory(TexDir);
            Directory.CreateDirectory(MatDir);
            Directory.CreateDirectory(PrefabDir);
            Directory.CreateDirectory(SceneDir);

            GenerateAllTextures();
            AssetDatabase.Refresh();
            ConfigureTextureImporters();

            var shBeam = Shader.Find("StylizedLasers/URP_LaserBeam");
            var shPart = Shader.Find("StylizedLasers/URP_LaserParticle");
            if (shBeam == null || shPart == null)
            {
                Debug.LogError("StylizedLasers shaders not found! Make sure shaders compiled cleanly.");
                return;
            }

            var tStreak = LoadTex("Laser_StreakCore.png");
            var tNoise = LoadTex("Laser_EnergyNoise.png");
            var tGlow = LoadTex("Laser_SoftGlow.png");
            var tSpark = LoadTex("Laser_SparkStreak.png");
            var tBolt = LoadTex("Laser_LightningArc.png");
            var tSwirl = LoadTex("Laser_SwirlRing.png");
            var tGrid = LoadTex("Laser_GridFloor.png");

            // Shared reusable unit quad mesh for spinning rings (clean local XY plane facing +Z)
            var quadMesh = CreateQuadMesh();

            // 1. BLUE LIGHTNING LASER
            var pBlue = BuildLaserPrefab(
                "Laser_BlueLightning",
                shBeam, shPart, tStreak, tNoise, tGlow, tSpark, tBolt, tSwirl, quadMesh,
                LaserArcStyle.LightningJagged,
                coreCol: new Color(1.5f, 2.5f, 5.2f, 1f),
                glowCol: new Color(0.14f, 0.42f, 4.4f, 1f),
                accentCol: new Color(0.45f, 1.35f, 5.0f, 1f),
                lightCol: new Color(0.22f, 0.55f, 1f),
                baseWidth: 0.28f,
                arcAmp: 0.22f,
                arcFreq: 1.8f,
                jitterSpeed: 24f,
                scrollSpeed: 3.1f,
                ringSpin: 190f,
                useBoltSprites: true,
                useSwirlRings: false
            );

            // 2. ORANGE FIRE / VORTEX LASER
            var pOrange = BuildLaserPrefab(
                "Laser_OrangeFire",
                shBeam, shPart, tStreak, tNoise, tGlow, tSpark, tBolt, tSwirl, quadMesh,
                LaserArcStyle.FlameHelix,
                coreCol: new Color(5.0f, 2.8f, 0.40f, 1f),
                glowCol: new Color(4.4f, 0.82f, 0.06f, 1f),
                accentCol: new Color(5.2f, 1.55f, 0.14f, 1f),
                lightCol: new Color(1f, 0.48f, 0.08f),
                baseWidth: 0.30f,
                arcAmp: 0.19f,
                arcFreq: 2.1f,
                jitterSpeed: 30f,
                scrollSpeed: 2.8f,
                ringSpin: 260f,
                useBoltSprites: false,
                useSwirlRings: true
            );

            // 3. MAGENTA PLASMA LASER
            var pMagenta = BuildLaserPrefab(
                "Laser_MagentaPlasma",
                shBeam, shPart, tStreak, tNoise, tGlow, tSpark, tBolt, tSwirl, quadMesh,
                LaserArcStyle.PlasmaTwist,
                coreCol: new Color(4.8f, 1.35f, 3.8f, 1f),
                glowCol: new Color(4.2f, 0.14f, 2.5f, 1f),
                accentCol: new Color(5.0f, 0.42f, 3.2f, 1f),
                lightCol: new Color(1f, 0.18f, 0.72f),
                baseWidth: 0.27f,
                arcAmp: 0.17f,
                arcFreq: 1.6f,
                jitterSpeed: 20f,
                scrollSpeed: 3.0f,
                ringSpin: 210f,
                useBoltSprites: false,
                useSwirlRings: true
            );

            BuildDemoScene(pBlue, pOrange, pMagenta, tGrid);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[StylizedLasers] Built all 3 standalone prefabs + StylizedLasers_Demo.unity!");
        }

        private static GameObject BuildLaserPrefab(
            string prefabName,
            Shader shBeam, Shader shPart,
            Texture2D tStreak, Texture2D tNoise, Texture2D tGlow, Texture2D tSpark, Texture2D tBolt, Texture2D tSwirl,
            Mesh quadMesh,
            LaserArcStyle arcStyle,
            Color coreCol, Color glowCol, Color accentCol, Color lightCol,
            float baseWidth, float arcAmp, float arcFreq, float jitterSpeed, float scrollSpeed, float ringSpin,
            bool useBoltSprites, bool useSwirlRings)
        {
            string mBase = MatDir + "/" + prefabName;

            var matCore = MakeBeamMat(mBase + "_BeamCore.mat", shBeam, tStreak, tNoise, coreCol, glowCol,
                tileDensity: 0.55f, scroll: scrollSpeed * 1.4f, distort: 0.06f, edgePow: 2.2f, coreTight: 0.45f);
            var matGlow = MakeBeamMat(mBase + "_BeamGlow.mat", shBeam, tStreak, tNoise, coreCol, glowCol,
                tileDensity: 0.38f, scroll: scrollSpeed, distort: 0.16f, edgePow: 1.35f, coreTight: 0.22f);
            var matArc = MakeBeamMat(mBase + "_BeamArc.mat", shBeam, tStreak, tNoise, coreCol * 1.1f, accentCol,
                tileDensity: 0.85f, scroll: scrollSpeed * 2.0f, distort: 0.08f, edgePow: 1.8f, coreTight: 0.42f);

            var matGlowPart = MakePartMat(mBase + "_Glow.mat", shPart, tGlow, tNoise, coreCol, 0.95f, 0.0f);
            var matSpark = MakePartMat(mBase + "_Spark.mat", shPart, tSpark, tNoise, accentCol, 1.3f, 0.0f);
            var matBolt = MakePartMat(mBase + "_Bolt.mat", shPart, tBolt, tNoise, accentCol, 1.4f, 0.25f);
            var matSwirl = MakePartMat(mBase + "_Swirl.mat", shPart, tSwirl, tNoise, accentCol, 1.35f, 0.40f);

            var root = new GameObject(prefabName);
            var ctrl = root.AddComponent<StylizedLaserController>();
            ctrl.arcStyle = arcStyle;
            ctrl.coreColor = coreCol;
            ctrl.glowColor = glowCol;
            ctrl.baseWidth = baseWidth;
            ctrl.coreWidthRatio = 0.36f;
            ctrl.beamScrollSpeed = scrollSpeed;
            ctrl.arcAmplitude = arcAmp;
            ctrl.arcFrequency = arcFreq;
            ctrl.arcJitterSpeed = jitterSpeed;
            ctrl.ringSpinSpeed = ringSpin;

            // ---------------- PART 1: MUZZLE FX ----------------
            var muzzle = new GameObject("MuzzleFX").transform;
            muzzle.SetParent(root.transform, false);
            ctrl.muzzleRoot = muzzle;

            var mGlowPS = CreateBurstPS("Muzzle_CoreGlow", muzzle, matGlowPart,
                rate: 12f, maxP: 16, lifeMin: 0.16f, lifeMax: 0.28f,
                speedMin: 0f, speedMax: 0.1f, sizeMin: 0.85f, sizeMax: 1.35f,
                shapeRadius: 0.05f, stretch: false, startCol: new Color(1f, 1f, 1f, 0.85f));

            var mSparkPS = CreateBurstPS("Muzzle_Sparks", muzzle, matSpark,
                rate: 36f, maxP: 55, lifeMin: 0.18f, lifeMax: 0.38f,
                speedMin: 1.4f, speedMax: 4.2f, sizeMin: 0.07f, sizeMax: 0.14f,
                shapeRadius: 0.10f, stretch: true, startCol: new Color(1f, 1f, 1f, 1f));

            var mAccentPS = CreateBurstPS(useBoltSprites ? "Muzzle_Bolts" : "Muzzle_FlameWisps", muzzle,
                useBoltSprites ? matBolt : matSwirl,
                rate: useBoltSprites ? 22f : 16f, maxP: 32,
                lifeMin: 0.10f, lifeMax: 0.24f,
                speedMin: 0.0f, speedMax: 0.35f,
                sizeMin: useBoltSprites ? 0.65f : 0.72f,
                sizeMax: useBoltSprites ? 1.30f : 1.38f,
                shapeRadius: 0.12f, stretch: false, startCol: new Color(1f, 1f, 1f, 0.95f),
                randomRot: true);

            // Spinning stylized rings facing outward along the laser / camera plane
            var mRingA = CreateRingQuad("Muzzle_Ring_A", muzzle, useSwirlRings ? matSwirl : matBolt, quadMesh, 1.05f, Quaternion.identity);
            var mRingB = CreateRingQuad("Muzzle_Ring_B", muzzle, useSwirlRings ? matSwirl : matBolt, quadMesh, 0.80f, Quaternion.Euler(25f, 65f, 35f));
            ctrl.spinningMuzzleRings = new[] { mRingA.transform, mRingB.transform };

            var mLight = new GameObject("Muzzle_Light").AddComponent<Light>();
            mLight.transform.SetParent(muzzle, false);
            mLight.type = LightType.Point;
            mLight.color = lightCol;
            mLight.range = 6.5f;
            mLight.intensity = 3.2f;
            mLight.shadows = LightShadows.None;
            ctrl.muzzleLight = mLight;
            ctrl.muzzleParticles = new[] { mGlowPS, mSparkPS, mAccentPS };

            // ---------------- PART 2: BEAM FX ----------------
            var beam = new GameObject("BeamFX").transform;
            beam.SetParent(root.transform, false);
            ctrl.beamRoot = beam;

            ctrl.coreLine = CreateLine("Beam_CoreLine", beam, matCore, 2, baseWidth * 0.36f, 2);
            ctrl.glowLine = CreateLine("Beam_GlowLine", beam, matGlow, 2, baseWidth, 0);
            ctrl.arcLineA = CreateLine("Beam_ArcLine_A", beam, matArc, 28, baseWidth * 0.30f, 3);
            ctrl.arcLineB = CreateLine("Beam_ArcLine_B", beam, matArc, 28, baseWidth * 0.22f, 4);

            var bSparks = CreateBeamBoxPS("Beam_TrailSparks", beam, useBoltSprites ? matBolt : matSpark,
                rate: 32f, maxP: 65, stretch: !useBoltSprites,
                sizeMin: useBoltSprites ? 0.22f : 0.05f,
                sizeMax: useBoltSprites ? 0.44f : 0.11f);
            ctrl.beamParticles = new[] { bSparks };

            // ---------------- PART 3: IMPACT FX ----------------
            var impact = new GameObject("ImpactFX").transform;
            impact.SetParent(root.transform, false);
            impact.localPosition = new Vector3(0f, 0f, 10f);
            ctrl.impactRoot = impact;

            var iGlowPS = CreateBurstPS("Impact_CoreFlash", impact, matGlowPart,
                rate: 16f, maxP: 20, lifeMin: 0.14f, lifeMax: 0.26f,
                speedMin: 0f, speedMax: 0.12f, sizeMin: 1.05f, sizeMax: 1.65f,
                shapeRadius: 0.06f, stretch: false, startCol: new Color(1f, 1f, 1f, 0.9f));

            var iSparkPS = CreateBurstPS("Impact_RadialSparks", impact, matSpark,
                rate: 56f, maxP: 90, lifeMin: 0.20f, lifeMax: 0.48f,
                speedMin: 2.2f, speedMax: 6.2f, sizeMin: 0.08f, sizeMax: 0.16f,
                shapeRadius: 0.10f, stretch: true, startCol: new Color(1f, 1f, 1f, 1f),
                hemisphere: true);

            var iAccentPS = CreateBurstPS(useBoltSprites ? "Impact_Bolts" : "Impact_SwirlBurst", impact,
                useBoltSprites ? matBolt : matSwirl,
                rate: useBoltSprites ? 28f : 18f, maxP: 36,
                lifeMin: 0.12f, lifeMax: 0.28f,
                speedMin: 0.0f, speedMax: 0.45f,
                sizeMin: useBoltSprites ? 0.85f : 0.90f,
                sizeMax: useBoltSprites ? 1.65f : 1.75f,
                shapeRadius: 0.14f, stretch: false, startCol: new Color(1f, 1f, 1f, 0.95f),
                randomRot: true);

            var iRingA = CreateRingQuad("Impact_Ring_A", impact, useSwirlRings ? matSwirl : matBolt, quadMesh, 1.45f, Quaternion.identity);
            var iRingB = CreateRingQuad("Impact_Ring_B", impact, useSwirlRings ? matSwirl : matBolt, quadMesh, 1.08f, Quaternion.Euler(0f, 90f, 40f));
            ctrl.spinningImpactRings = new[] { iRingA.transform, iRingB.transform };

            var iLight = new GameObject("Impact_Light").AddComponent<Light>();
            iLight.transform.SetParent(impact, false);
            iLight.type = LightType.Point;
            iLight.color = lightCol;
            iLight.range = 8.0f;
            iLight.intensity = 4.6f;
            iLight.shadows = LightShadows.None;
            ctrl.impactLight = iLight;
            ctrl.impactParticles = new[] { iGlowPS, iSparkPS, iAccentPS };

            // Initialize prefab cleanly & save standalone prefab!
            string pPath = PrefabDir + "/" + prefabName + ".prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, pPath);
            Object.DestroyImmediate(root);
            return prefab;
        }

        private static void BuildDemoScene(GameObject pBlue, GameObject pOrange, GameObject pMagenta, Texture2D tGrid)
        {
            var prevScene = EditorSceneManager.GetActiveScene();
            string demoPath = SceneDir + "/StylizedLasers_Demo.unity";
            // Additive so user's unsaved SampleScene changes are NEVER discarded or overwritten!
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            EditorSceneManager.SetActiveScene(scene);

            // Dark moody grid studio matching reference video!
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.06f, 0.07f, 0.10f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = new Color(0.03f, 0.035f, 0.05f);
            RenderSettings.fogDensity = 0.018f;

            var gridMat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            gridMat.mainTexture = tGrid;
            gridMat.mainTextureScale = new Vector2(12f, 12f);
            gridMat.SetColor("_BaseColor", Color.white);
            gridMat.SetFloat("_Smoothness", 0.18f);
            AssetDatabase.CreateAsset(gridMat, MatDir + "/Demo_DarkGrid.mat");

            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "Demo_GridFloor";
            floor.transform.localScale = new Vector3(6f, 1f, 6f);
            floor.GetComponent<Renderer>().sharedMaterial = gridMat;

            var backWallMat = new Material(gridMat);
            backWallMat.mainTextureScale = new Vector2(6f, 2f);
            AssetDatabase.CreateAsset(backWallMat, MatDir + "/Demo_WallGrid.mat");

            // Main back target wall where the 3 showcase beams hit!
            var backWall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            backWall.name = "Demo_TargetWall";
            backWall.transform.position = new Vector3(0f, 3.0f, 11.0f);
            backWall.transform.localScale = new Vector3(24f, 6f, 0.6f);
            backWall.GetComponent<Renderer>().sharedMaterial = backWallMat;

            // Staggered side obstacle walls (for sweeping live raycast wall-clipping test!)
            for (int i = 0; i < 2; i++)
            {
                var w = GameObject.CreatePrimitive(PrimitiveType.Cube);
                w.name = $"Demo_SweepWall_{i}";
                w.transform.position = new Vector3(13.5f + (i == 0 ? -1.8f : 1.8f), 2.0f, i == 0 ? 6.2f : 8.5f);
                w.transform.localScale = new Vector3(2.8f, 4.0f, 0.5f);
                w.GetComponent<Renderer>().sharedMaterial = backWallMat;
            }

            // Instantiate all 3 standalone prefabs side by side!
            var lBlue = (GameObject)PrefabUtility.InstantiatePrefab(pBlue);
            lBlue.name = "Laser_BlueLightning_Showcase";
            lBlue.transform.position = new Vector3(-3.6f, 1.35f, -1.0f);

            var lOrange = (GameObject)PrefabUtility.InstantiatePrefab(pOrange);
            lOrange.name = "Laser_OrangeFire_Showcase";
            lOrange.transform.position = new Vector3(0.0f, 1.35f, -1.0f);

            var lMagenta = (GameObject)PrefabUtility.InstantiatePrefab(pMagenta);
            lMagenta.name = "Laser_MagentaPlasma_Showcase";
            lMagenta.transform.position = new Vector3(3.6f, 1.35f, -1.0f);

            // Bonus 4th sweeping instance demonstrating live wall clipping like 0:21-0:24 in the video!
            var lSweep = (GameObject)PrefabUtility.InstantiatePrefab(pMagenta);
            lSweep.name = "Laser_MagentaPlasma_SweepDemo";
            lSweep.transform.position = new Vector3(13.5f, 1.35f, 0.0f);
            lSweep.AddComponent<LaserDemoSweep>();

            // Subtle cool dim rim directional light
            var dirLight = new GameObject("DimKeyLight").AddComponent<Light>();
            dirLight.type = LightType.Directional;
            dirLight.intensity = 0.25f;
            dirLight.color = new Color(0.75f, 0.82f, 1f);
            dirLight.transform.rotation = Quaternion.Euler(48f, -30f, 0f);

            // Main Camera with URP Post-Processing ON!
            var camGO = new GameObject("Main Camera");
            camGO.tag = "MainCamera";
            var cam = camGO.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.025f, 0.028f, 0.042f);
            cam.fieldOfView = 52f;
            camGO.transform.position = new Vector3(0f, 5.2f, -6.2f);
            camGO.transform.LookAt(new Vector3(0f, 1.15f, 5.0f));
            var camData = cam.GetUniversalAdditionalCameraData();
            camData.renderPostProcessing = true;

            // Global URP Volume with crisp HDR Bloom + ACES Tonemapping!
            var volGO = new GameObject("Global_BloomVolume");
            var vol = volGO.AddComponent<Volume>();
            vol.isGlobal = true;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            var bloom = profile.Add<Bloom>(true);
            bloom.threshold.overrideState = true; bloom.threshold.value = 0.78f;
            bloom.intensity.overrideState = true; bloom.intensity.value = 0.82f;
            bloom.scatter.overrideState = true; bloom.scatter.value = 0.72f;
            var tm = profile.Add<Tonemapping>(true);
            tm.mode.overrideState = true; tm.mode.value = TonemappingMode.ACES;
            AssetDatabase.CreateAsset(profile, SceneDir + "/StylizedLasers_Volume.asset");
            vol.sharedProfile = profile;

            EditorSceneManager.SaveScene(scene, SceneDir + "/StylizedLasers_Demo.unity");
        }

        // ---------------- Material & Component Helpers ----------------
        private static Material MakeBeamMat(string path, Shader sh, Texture2D streak, Texture2D noise,
            Color core, Color glow, float tileDensity, float scroll, float distort, float edgePow, float coreTight)
        {
            var m = new Material(sh);
            m.SetTexture("_MainTex", streak);
            m.SetTexture("_NoiseTex", noise);
            m.SetColor("_CoreColor", core);
            m.SetColor("_GlowColor", glow);
            m.SetFloat("_TileDensity", tileDensity);
            m.SetFloat("_ScrollSpeed", scroll);
            m.SetFloat("_NoiseSpeed", scroll * 0.75f);
            m.SetFloat("_DistortAmount", distort);
            m.SetFloat("_EdgePower", edgePow);
            m.SetFloat("_CoreTightness", coreTight);
            m.SetFloat("_Intensity", 1f);
            m.SetFloat("_EndFade", 0.03f);
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        private static Material MakePartMat(string path, Shader sh, Texture2D tex, Texture2D noise,
            Color tint, float intensity, float noiseStr)
        {
            var m = new Material(sh);
            m.SetTexture("_MainTex", tex);
            m.SetTexture("_NoiseTex", noise);
            m.SetColor("_TintColor", tint);
            m.SetFloat("_Intensity", intensity);
            m.SetFloat("_NoiseStrength", noiseStr);
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        private static LineRenderer CreateLine(string name, Transform parent, Material mat, int count, float width, int sortOrder)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = mat;
            lr.positionCount = count;
            lr.useWorldSpace = true;
            lr.startWidth = width;
            lr.endWidth = width;
            lr.textureMode = LineTextureMode.Stretch;
            lr.alignment = LineAlignment.View;
            lr.numCapVertices = 2;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.sortingOrder = sortOrder;
            return lr;
        }

        private static GameObject CreateRingQuad(string name, Transform parent, Material mat, Mesh quad, float scale, Quaternion rot)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localRotation = rot;
            go.transform.localScale = Vector3.one * scale;
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = quad;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return go;
        }

        private static ParticleSystem CreateBurstPS(string name, Transform parent, Material mat,
            float rate, int maxP, float lifeMin, float lifeMax, float speedMin, float speedMax,
            float sizeMin, float sizeMax, float shapeRadius, bool stretch, Color startCol,
            bool randomRot = false, bool hemisphere = false)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speedMin, speedMax);
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            main.startColor = startCol;
            main.maxParticles = maxP;
            if (randomRot) main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);

            var em = ps.emission;
            em.rateOverTime = rate;

            var sh = ps.shape;
            sh.enabled = true;
            sh.shapeType = hemisphere ? ParticleSystemShapeType.Hemisphere : ParticleSystemShapeType.Sphere;
            sh.radius = shapeRadius;

            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 0.7f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.14f), new GradientAlphaKey(0.6f, 0.65f), new GradientAlphaKey(0f, 1f) }
            );
            col.color = grad;

            var sz = ps.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.35f), new Keyframe(0.25f, 1f), new Keyframe(1f, 0.05f)));

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            if (stretch)
            {
                r.renderMode = ParticleSystemRenderMode.Stretch;
                r.lengthScale = 3.2f;
                r.velocityScale = 0.28f;
            }
            return ps;
        }

        private static ParticleSystem CreateBeamBoxPS(string name, Transform parent, Material mat,
            float rate, int maxP, bool stretch, float sizeMin, float sizeMax)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.22f, 0.48f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.4f, 1.5f);
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            main.maxParticles = maxP;
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);

            var em = ps.emission;
            em.rateOverTime = rate;

            var sh = ps.shape;
            sh.enabled = true;
            sh.shapeType = ParticleSystemShapeType.Box;
            sh.scale = new Vector3(0.28f, 0.28f, 10f);

            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0f, 1f) }
            );
            col.color = grad;

            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            if (stretch)
            {
                r.renderMode = ParticleSystemRenderMode.Stretch;
                r.lengthScale = 2.6f;
                r.velocityScale = 0.22f;
            }
            return ps;
        }

        private static Mesh CreateQuadMesh()
        {
            string path = MatDir + "/UnitQuad.asset";
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing != null) return existing;
            var m = new Mesh { name = "UnitQuad" };
            m.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3( 0.5f, -0.5f, 0f),
                new Vector3( 0.5f,  0.5f, 0f),
                new Vector3(-0.5f,  0.5f, 0f),
            };
            m.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            m.RecalculateNormals();
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        // ---------------- Procedural Seamless VFX Textures ----------------
        private static void GenerateAllTextures()
        {
            SaveTex("Laser_StreakCore.png", 512, 128, (u, v, x, y) =>
            {
                float d = Mathf.Abs(v * 2f - 1f);
                float core = Mathf.Exp(-d * d * 22f);
                float n1 = TileNoise(u * 6f, v * 5f, 6, 5, 11);
                float n2 = TileNoise(u * 14f, v * 9f, 14, 9, 29);
                float tendrils = Mathf.Exp(-d * d * 4.5f) * Mathf.Clamp01((n1 * 0.65f + n2 * 0.55f) - 0.12f);
                float val = Mathf.Clamp01(core * 0.95f + tendrils * 1.15f);
                return new Color(val, val, val, val);
            });

            SaveTex("Laser_EnergyNoise.png", 256, 256, (u, v, x, y) =>
            {
                float n = TileNoise(u * 4f, v * 4f, 4, 4, 7) * 0.50f
                        + TileNoise(u * 8f, v * 8f, 8, 8, 19) * 0.30f
                        + TileNoise(u * 16f, v * 16f, 16, 16, 41) * 0.20f;
                return new Color(n, n, n, 1f);
            });

            SaveTex("Laser_SoftGlow.png", 256, 256, (u, v, x, y) =>
            {
                float dx = u * 2f - 1f, dy = v * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float g = Mathf.Exp(-r * r * 6.5f) + Mathf.Exp(-r * r * 26f) * 0.7f;
                float edge = Mathf.Clamp01(1f - r);
                float a = Mathf.Clamp01(g * edge * edge * 1.1f);
                return new Color(a, a, a, a);
            });

            SaveTex("Laser_SparkStreak.png", 256, 64, (u, v, x, y) =>
            {
                float dx = u * 2f - 1f, dy = v * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx * 1.2f + dy * dy * 4.5f);
                float a = Mathf.Clamp01(Mathf.Exp(-r * r * 3.8f) * Mathf.Clamp01(1f - r));
                return new Color(a, a, a, a);
            });

            SaveTex("Laser_LightningArc.png", 256, 256, (u, v, x, y) =>
            {
                float dx = u * 2f - 1f, dy = v * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float ang = Mathf.Atan2(dy, dx);
                // 6 crisp jagged lightning branches radiating from center!
                float bolt = 0f;
                for (int b = 0; b < 6; b++)
                {
                    float baseA = b * Mathf.PI * 2f / 6f + 0.25f;
                    float wob = (Mathf.Sin(r * 19f + b * 3.1f) * 0.18f + Mathf.Sin(r * 41f + b * 7.3f) * 0.08f);
                    float da = Mathf.Abs(Mathf.DeltaAngle((ang + wob) * Mathf.Rad2Deg, baseA * Mathf.Rad2Deg)) * Mathf.Deg2Rad;
                    float w = Mathf.Lerp(0.11f, 0.025f, r);
                    bolt = Mathf.Max(bolt, Mathf.Exp(-(da * da) / (w * w)) * Mathf.Clamp01(1f - r * 1.05f));
                }
                float center = Mathf.Exp(-r * r * 28f);
                float val = Mathf.Clamp01(Mathf.Max(bolt * 1.2f, center));
                return new Color(val, val, val, val);
            });

            SaveTex("Laser_SwirlRing.png", 256, 256, (u, v, x, y) =>
            {
                float dx = u * 2f - 1f, dy = v * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float ang = Mathf.Atan2(dy, dx);
                // Two fiery tapered incomplete spiral arcs for dynamic vortex rings!
                float arc1 = Mathf.Exp(-Mathf.Pow((r - 0.56f + Mathf.Sin(ang * 2f) * 0.07f) / 0.085f, 2f));
                float fade1 = Mathf.Clamp01(0.55f + 0.65f * Mathf.Sin(ang + 0.4f));
                float arc2 = Mathf.Exp(-Mathf.Pow((r - 0.76f - Mathf.Cos(ang * 2f) * 0.06f) / 0.055f, 2f));
                float fade2 = Mathf.Clamp01(0.40f + 0.75f * Mathf.Sin(ang - 2.1f));
                float core = Mathf.Exp(-r * r * 18f) * 0.45f;
                float n = TileNoise(u * 8f, v * 8f, 8, 8, 63);
                float val = Mathf.Clamp01((arc1 * fade1 + arc2 * fade2 * 0.9f) * (0.65f + n * 0.65f) + core);
                val *= Mathf.Clamp01((1f - r) * 4f);
                return new Color(val, val, val, val);
            });

            SaveTex("Laser_GridFloor.png", 512, 512, (u, v, x, y) =>
            {
                float gx = Mathf.Min(x % 64, 64 - (x % 64));
                float gy = Mathf.Min(y % 64, 64 - (y % 64));
                float line = (gx <= 1.2f || gy <= 1.2f) ? 1f : 0f;
                float sub = (Mathf.Min(x % 16, 16 - (x % 16)) < 0.7f || Mathf.Min(y % 16, 16 - (y % 16)) < 0.7f) ? 0.25f : 0f;
                float vcol = 0.045f + line * 0.095f + sub * 0.03f;
                return new Color(vcol, vcol * 1.03f, vcol * 1.12f, 1f);
            });
        }

        private static void SaveTex(string name, int w, int h, System.Func<float, float, int, int, Color> eval)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var cols = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h;
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    cols[y * w + x] = eval(u, v, x, y);
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            File.WriteAllBytes(TexDir + "/" + name, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
        }

        private static void ConfigureTextureImporters()
        {
            string[] clampTex = { "Laser_SoftGlow.png", "Laser_SparkStreak.png", "Laser_LightningArc.png", "Laser_SwirlRing.png" };
            foreach (var fn in Directory.GetFiles(TexDir, "*.png"))
            {
                string ap = fn.Replace("\\", "/");
                var imp = AssetImporter.GetAtPath(ap) as TextureImporter;
                if (imp == null) continue;
                bool isClamp = System.Array.Exists(clampTex, c => ap.EndsWith(c));
                imp.wrapMode = isClamp ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
                imp.sRGBTexture = !ap.EndsWith("Laser_EnergyNoise.png");
                imp.mipmapEnabled = true;
                imp.alphaIsTransparency = isClamp;
                imp.SaveAndReimport();
            }
        }

        private static float TileNoise(float x, float y, int px, int py, int seed)
        {
            int x0 = Mathf.FloorToInt(x) % px; if (x0 < 0) x0 += px;
            int y0 = Mathf.FloorToInt(y) % py; if (y0 < 0) y0 += py;
            int x1 = (x0 + 1) % px;
            int y1 = (y0 + 1) % py;
            float fx = x - Mathf.Floor(x); fx = fx * fx * (3f - 2f * fx);
            float fy = y - Mathf.Floor(y); fy = fy * fy * (3f - 2f * fy);
            float h00 = Hash(x0, y0, seed), h10 = Hash(x1, y0, seed);
            float h01 = Hash(x0, y1, seed), h11 = Hash(x1, y1, seed);
            return Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fy);
        }

        private static float Hash(int x, int y, int seed)
        {
            int n = x * 374761393 + y * 668265263 + seed * 2147483647;
            n = (n ^ (n >> 13)) * 1274126177;
            return ((n ^ (n >> 16)) & 0x7fffffff) / 2147483647f;
        }

        private static Texture2D LoadTex(string name)
        {
            return AssetDatabase.LoadAssetAtPath<Texture2D>(TexDir + "/" + name);
        }
    }
}
#endif
