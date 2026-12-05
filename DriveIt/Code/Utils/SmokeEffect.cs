using AlgernonCommons;
using UnityEngine;

namespace DriveIt.Utils
{
    public class SmokeEffect : MovementParticleEffect
    {
        // Vanilla particle effects to clone, first one found wins. "Pool Steam" is the template
        private static readonly string[] TEMPLATE_EFFECTS = { "Factory Steam", "Pool Steam" };
        private const string EFFECT_NAME = "DriveIt Tire Smoke";

        // Particle shape. Angles in degrees, speeds in m/s, lifetimes in s, sizes in m.
        private const float MIN_LIFETIME = 1.2f;
        private const float MAX_LIFETIME = 2.4f;
        private const float MIN_START_SPEED = 0.2f;
        private const float MAX_START_SPEED = 0.6f;
        private const float MIN_SPAWN_ANGLE = 0.0f;
        private const float MAX_SPAWN_ANGLE = 35.0f;
        private const float SPAWN_RADIUS = 0.6f;
        private const float START_SIZE = 16.0f;
        private const float PARTICLES_PER_SECOND = 45.0f; // per wheel at full intensity
        private const int MAX_PARTICLES_PER_EMIT = 8;     // guards against a long frame emitting a huge burst

        /// <summary>
        /// Clones a vanilla smoke effect into a tire smoke effect. Returns null if no template effect exists.
        /// </summary>
        public static SmokeEffect CreateSmokeEffect()
        {
            ParticleEffect template = null;
            foreach (string templateName in TEMPLATE_EFFECTS)
            {
                template = FindTemplate(templateName);
                if (template != null)
                {
                    break;
                }
            }

            if (template == null)
            {
                Logging.Error("SmokeEffect: none of the template particle effects could be found");
                return null;
            }

            GameObject effectObject = Object.Instantiate(template).gameObject;
            effectObject.name = EFFECT_NAME;

            // Drop the template's own effect scripts, otherwise the clone would carry a second, unwanted copy.
            foreach (EffectInfo script in effectObject.GetComponents<EffectInfo>())
            {
                Object.Destroy(script);
            }

            SmokeEffect effect = effectObject.AddComponent<SmokeEffect>();

            effect.m_canUseBezier = false;
            effect.m_canUseMeshData = false;
            effect.m_canUsePositions = false;
            effect.m_extraRadius = template.m_extraRadius;
            effect.m_intensityCurve = template.m_intensityCurve;
            effect.m_maxVisibilityDistance = template.m_maxVisibilityDistance;
            effect.m_renderDuration = template.m_renderDuration;
            effect.m_useSimulationTime = template.m_useSimulationTime;
            effect.m_minLifeTime = MIN_LIFETIME;
            effect.m_maxLifeTime = MAX_LIFETIME;
            effect.m_minStartSpeed = MIN_START_SPEED;
            effect.m_maxStartSpeed = MAX_START_SPEED;
            effect.m_minSpawnAngle = MIN_SPAWN_ANGLE;
            effect.m_maxSpawnAngle = MAX_SPAWN_ANGLE;

            effect.InitializeEffect();

            Logging.Message("SmokeEffect: created from template " + template.name);
            return effect;
        }

        /// <summary>
        /// Releases the effect and destroys its object (including every particle still alive).
        /// </summary>
        public static void DestroySmokeEffect(SmokeEffect effect)
        {
            if (effect == null)
            {
                return;
            }

            effect.ReleaseEffect();
            Object.Destroy(effect.gameObject);
        }

        /// <summary>
        /// Emits smoke at the origin of <paramref name="matrix"/>. The matrix's local +Z is the direction the smoke
        /// plume points in (the ground normal, for tire smoke).
        /// </summary>
        /// <param name="matrix">Spawn point and plume orientation (world space).</param>
        /// <param name="velocity">Velocity the particles start with, before the random plume spread.</param>
        /// <param name="intensity">0..1 emission density; 1 is PARTICLES_PER_SECOND.</param>
        /// <param name="sizeScale">Scales particle size and spawn radius (bigger wheels, bigger smoke).</param>
        /// <param name="timeDelta">Simulation time since the last emit call, in seconds.</param>
        public void EmitSmoke(Matrix4x4 matrix, Vector3 velocity, float intensity, float sizeScale, float timeDelta, RenderManager.CameraInfo cameraInfo, Color color)
        {
            if (m_particleSystem == null || intensity <= 0.0f || timeDelta <= 0.0f)
            {
                return;
            }

            Vector3 origin = matrix.MultiplyPoint(Vector3.zero);
            if (!cameraInfo.CheckRenderDistance(origin, m_maxVisibilityDistance) || !cameraInfo.Intersect(origin, 100.0f))
            {
                return;
            }

            if (!m_particleSystem.isPlaying)
            {
                m_particleSystem.Play();
            }

            // Stochastic rounding keeps the average rate right even when a frame only wants a fraction of a particle.
            int count = Mathf.Min(Mathf.FloorToInt(PARTICLES_PER_SECOND * intensity * timeDelta + Random.value), MAX_PARTICLES_PER_EMIT);
            for (int i = 0; i < count; i++)
            {
                // Uniform direction inside a cone around local +Z.
                float angle = Mathf.Deg2Rad * Mathf.Lerp(m_minSpawnAngle, m_maxSpawnAngle, Random.value);
                float azimuth = 2.0f * Mathf.PI * Random.value;
                float sinAngle = Mathf.Sin(angle);
                Vector3 localDirection = new Vector3(sinAngle * Mathf.Cos(azimuth), sinAngle * Mathf.Sin(azimuth), Mathf.Cos(angle));
                Vector2 disc = Random.insideUnitCircle * (SPAWN_RADIUS * sizeScale);

                ParticleSystem.EmitParams emitParams = default(ParticleSystem.EmitParams);
                emitParams.position = origin + matrix.MultiplyVector(new Vector3(disc.x, disc.y, 0.0f));
                emitParams.velocity = velocity + matrix.MultiplyVector(localDirection) * Mathf.Lerp(m_minStartSpeed, m_maxStartSpeed, Random.value);
                emitParams.startLifetime = Mathf.Lerp(m_minLifeTime, m_maxLifeTime, Random.value);
                emitParams.startSize = START_SIZE * sizeScale;
                emitParams.startColor = color;
                m_particleSystem.Emit(emitParams, 1);
            }
        }

        // Particle effects are not all in EffectCollection, so fall back to a scene search like VehicleEffects does.
        private static ParticleEffect FindTemplate(string effectName)
        {
            EffectInfo info = EffectCollection.FindEffect(effectName);
            if (info == null)
            {
                GameObject found = GameObject.Find(effectName);
                if (found != null)
                {
                    info = found.GetComponent<EffectInfo>();
                }
            }
            return info as ParticleEffect;
        }

        protected override void CreateEffect()
        {
            if (m_effectObject == null)
            {
                // We are already a scene object, so there is no prefab to spawn a second copy of.
                m_effectObject = gameObject;
                m_effectComponent = this;
                m_particleSystems = gameObject.GetComponentsInChildren<ParticleSystem>();
                m_particleSystem = gameObject.GetComponent<ParticleSystem>();

                // The template emits on its own; we only want the particles we emit by hand.
                ParticleSystem.EmissionModule emission = m_particleSystem.emission;
                emission.enabled = false;
            }

            base.CreateEffect();
        }

        protected override void DestroyEffect()
        {
            // Not a prefab-spawned copy, so the base class must not destroy our own object. Teardown() does that.
            if (m_effectObject != null)
            {
                m_effectObject = null;
            }

            base.DestroyEffect();
        }
    }
}
