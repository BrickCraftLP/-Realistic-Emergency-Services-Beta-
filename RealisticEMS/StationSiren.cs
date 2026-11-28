using Game.Audio;
using Game.Effects;
using Game.Prefabs;
using Game.Prefabs.Effects;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Audio;

namespace RealisticEMS
{
    /// <summary>
    /// Volunteer fire station alarm: the vanilla Early Disaster Warning siren clip, played once at the station through a
    /// plain 3D AudioSource on the game's Disasters mixer group (so the game's volume sliders and pause fade apply).
    /// </summary>
    internal static class StationSiren
    {
        private const float Seconds = 30f;      // ponytail: real seconds per alarm; real sirens run ~1 min
        private const float MaxDistance = 900f; // metres until silent
        private static AudioClip s_Clip;
        private static bool s_Looked;
        private static AudioMixerGroup s_Group;

        public static void Play(World world, float3 at)
        {
            var clip = Clip(world);
            if (clip == null) return;
            var go = new GameObject("RealisticEMS.StationSiren");
            go.transform.position = new Vector3(at.x, at.y + 15f, at.z); // on the roof
            var src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.loop = clip.length < Seconds;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = 40f;
            src.maxDistance = MaxDistance;
            src.dopplerLevel = 0f;
            src.outputAudioMixerGroup = s_Group ??= Group();
            if (src.outputAudioMixerGroup == null) // no mixer: own volume, does not fade on pause
            {
                var a = Game.Settings.SharedSettings.instance?.audio;
                src.volume = a != null ? a.masterVolume * a.ingameVolume * a.disastersVolume : 0.5f;
            }
            src.Play();
            Object.Destroy(go, math.min(Seconds, src.loop ? Seconds : clip.length + 0.5f));
        }

        // AudioManager keeps its mixer groups private; GetAudioMixerGroup(MixerGroup) maps them (same as vanilla SFX).
        private static AudioMixerGroup Group()
        {
            try
            {
                var m = typeof(AudioManager).GetMethod("GetAudioMixerGroup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                return m?.Invoke(AudioManager.instance, new object[] { MixerGroup.Disasters }) as AudioMixerGroup;
            }
            catch (System.Exception e) { Log.Warn($"station siren: no mixer group ({e.Message}), using own volume"); return null; }
        }

        /// <summary>The disaster warning siren: the SFX effect prefab whose name fits best (looked up once).</summary>
        private static AudioClip Clip(World world)
        {
            if (s_Looked) return s_Clip;
            s_Looked = true;
            var prefabs = world.GetOrCreateSystemManaged<PrefabSystem>();
            using var q = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<AudioEffectData>(), ComponentType.ReadOnly<PrefabData>());
            using var entities = q.ToEntityArray(Allocator.Temp);
            int best = 0;
            var found = new System.Text.StringBuilder();
            foreach (var e in entities)
            {
                if (!prefabs.TryGetPrefab(e, out PrefabBase p) || !p.TryGet(out SFX sfx) || sfx.m_AudioClip == null) continue;
                string name = (p.name + " " + sfx.m_AudioClip.name).ToLowerInvariant();
                if (!name.Contains("siren") && !name.Contains("warning")) continue;
                found.Append(p.name).Append(", ");
                int score = (name.Contains("warning") ? 4 : 0) + (name.Contains("disaster") ? 2 : 0) + (name.Contains("siren") ? 1 : 0)
                    - (name.Contains("police") || name.Contains("ambulance") || name.Contains("fire") || name.Contains("vehicle") ? 8 : 0);
                if (score > best) { best = score; s_Clip = sfx.m_AudioClip; }
            }
            Log.Info($"station siren: clip={(s_Clip != null ? s_Clip.name : "none")} candidates=[{found}]");
            return s_Clip;
        }
    }
}
