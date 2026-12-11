using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Unity.Mathematics;
using UnityEngine;

namespace RealisticEMS
{
    /// <summary>
    /// Parking spots taught in game (SidewalkParkingSystem.Teach), per building prefab, in the building's local frame:
    /// one taught house teaches every copy of it in every save. One tab-separated line per spot:
    /// prefab, kind (0 ambulance, 1 NEF, 2 police, 3 other), x, y, z, yaw (radians).
    /// </summary>
    internal static class SceneSpots
    {
        internal class Spot { public string Prefab; public int Kind; public float3 Local; public float Yaw; }

        private static string FilePath => Path.Combine(Application.persistentDataPath, "ModsData", "RealisticEMS", "scene-spots.tsv");
        private static List<Spot> s_All;
        internal static List<Spot> All => s_All ??= Load();

        internal static IEnumerable<Spot> For(string prefab, int kind)
        {
            foreach (var s in All) if (s.Prefab == prefab && s.Kind == kind) yield return s;
        }

        private static List<Spot> Load()
        {
            var list = new List<Spot>();
            try
            {
                if (!File.Exists(FilePath)) return list;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var p = line.Split('\t');
                    if (p.Length != 6) continue;
                    // A bad line is skipped alone: the next Save writes only what was read here.
                    var n = new float[6];
                    bool ok = true;
                    for (int i = 1; i < 6; i++) ok &= float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]);
                    if (!ok) { Log.Warn($"scene spots: line skipped: {line}"); continue; }
                    list.Add(new Spot { Prefab = p[0], Kind = (int)n[1], Local = new float3(n[2], n[3], n[4]), Yaw = n[5] });
                }
            }
            catch (Exception ex) { Log.Warn($"scene spots unreadable: {ex.Message}"); }
            return list;
        }

        /// <summary>One JSON line per taught spot with what was around it (SidewalkParkingSystem.Context): the
        /// examples automatic rules get derived from later. Append-only, never read by the mod.</summary>
        internal static void AppendContext(string json)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.AppendAllText(Path.Combine(Path.GetDirectoryName(FilePath), "scene-spots-context.jsonl"), json + "\n");
            }
            catch (Exception ex) { Log.Warn($"scene spot context not saved: {ex.Message}"); }
        }

        internal static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var lines = new List<string>();
                string S(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);
                foreach (var s in All) lines.Add($"{s.Prefab}\t{s.Kind}\t{S(s.Local.x)}\t{S(s.Local.y)}\t{S(s.Local.z)}\t{S(s.Yaw)}");
                File.WriteAllLines(FilePath, lines);
            }
            catch (Exception ex) { Log.Warn($"scene spots not saved: {ex.Message}"); }
        }

        /// <summary>World position/rotation of a local spot on a building at (<paramref name="pos"/>, <paramref name="rot"/>).</summary>
        internal static (float3, quaternion) ToWorld(Spot s, float3 pos, quaternion rot)
            => (pos + math.rotate(rot, s.Local), math.mul(rot, quaternion.RotateY(s.Yaw)));

        /// <summary>Local offset and yaw of a world pose relative to the building.</summary>
        internal static (float3, float) ToLocal(float3 world, quaternion worldRot, float3 pos, quaternion rot)
        {
            var inv = math.inverse(rot);
            float3 f = math.rotate(math.mul(inv, worldRot), new float3(0, 0, 1));
            return (math.rotate(inv, world - pos), math.atan2(f.x, f.z));
        }

        internal static void SelfCheck()
        {
            var rot = quaternion.RotateY(1.1f); var pos = new float3(10, 2, -5);
            var (l, yaw) = ToLocal(new float3(14, 2, -1), quaternion.RotateY(1.6f), pos, rot);
            var (w, wr) = ToWorld(new Spot { Local = l, Yaw = yaw }, pos, rot);
            if (math.distance(w, new float3(14, 2, -1)) > 0.01f || math.abs(yaw - 0.5f) > 0.01f) Log.Warn("SceneSpots self-check failed");
        }
    }
}
