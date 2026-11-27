using System.Collections.Generic;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Services;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Wellbeing in the game in progress (issue #126; <see cref="Wellbeing"/>,
    /// docs/design/LAYERS.md "Wellbeing"): gathers the households, the public
    /// services and the nature reserves, and builds the derived
    /// <c>wellbeing</c> layer for the map mode and the household inspector.
    /// Nothing in the simulation reads it, so it is built on demand (at most
    /// every <see cref="RefreshSeconds"/> of real time), never in the tick, and
    /// never saved.
    /// </summary>
    public static class WellbeingSession
    {
        /// <summary>Real seconds a built map is used before it is built again.</summary>
        public const float RefreshSeconds = 5f;

        /// <summary>The service effects that count for wellbeing (safety counts through crime).</summary>
        public static readonly string[] ServiceEffectsCounted =
        {
            ServiceEffects.School, ServiceEffects.Healthcare, ServiceEffects.Leisure, ServiceEffects.Quality,
        };

        /// <summary>How far round a place a nature reserve counts as near, metres.</summary>
        public const float NatureReach = 200f;

        static Wellbeing s_Map;
        static TerrainMap s_For;
        static float s_BuiltAt = float.MinValue;

        /// <summary>
        /// The wellbeing map of the current map, built again when older than
        /// <see cref="RefreshSeconds"/> (or another map opened), the layer
        /// repainted with it; null without a map.
        /// </summary>
        public static Wellbeing Current(EntityManager em)
        {
            if (!MapSession.HasMap) return null;
            TerrainMap map = MapSession.Current;
            if (s_Map == null || s_For != map || Time.realtimeSinceStartup - s_BuiltAt >= RefreshSeconds)
            {
                s_Map = Build(em, map);
                s_For = map;
                s_BuiltAt = Time.realtimeSinceStartup;
                s_Map.Paint(Wellbeing.Layer(map.NumberLayers));
            }

            return s_Map;
        }

        /// <summary>Forgets the built map, so the next <see cref="Current"/> builds it again.</summary>
        public static void Invalidate() => s_Map = null;

        /// <summary>A wellbeing map of <paramref name="map"/> from the city now.</summary>
        public static Wellbeing Build(EntityManager em, TerrainMap map)
        {
            var inputs = new WellbeingInputs { Layers = map.NumberLayers, Homes = Homes(em) };

            ServiceCoverageMap coverage = ServiceBuildings.Coverage(em);
            if (coverage != null)
            {
                var effects = new List<string>();
                foreach (string effect in ServiceEffectsCounted)
                {
                    if (coverage.AnyWith(effect)) effects.Add(effect);
                }

                if (effects.Count > 0)
                {
                    inputs.ServicesAt = (x, z) =>
                    {
                        int sum = 0;
                        foreach (string effect in effects) sum += coverage.Score(x, z, effect);
                        return sum / (float)effects.Count;
                    };
                }
            }

            if (map.ProtectedCells != null) inputs.NatureNear = (x, z) => NatureNear(map, x, z);
            return new Wellbeing(inputs);
        }

        static bool NatureNear(TerrainMap map, float x, float z)
        {
            if (Nature(map, x, z)) return true;
            for (int k = 0; k < 8; k++)
            {
                float angle = k * (math.PI / 4f);
                if (Nature(map, x + NatureReach * math.cos(angle), z + NatureReach * math.sin(angle))) return true;
            }

            return false;
        }

        static bool Nature(TerrainMap map, float x, float z) =>
            (ProtectedAreas.At(map, new float2(x, z)) & ProtectedKind.Nature) != 0;

        /// <summary>Every housed household: its home, people and satisfaction.</summary>
        public static List<WellbeingHome> Homes(EntityManager em)
        {
            var list = new List<WellbeingHome>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Household> data = query.ToComponentDataArray<Household>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                Household h = data[i];
                if (h.IsHomeless) continue;
                int people = em.GetBuffer<Person>(entities[i], true).Length;
                if (people == 0) continue;
                list.Add(new WellbeingHome(h.HomePosition.x, h.HomePosition.z, people, h.Satisfaction));
            }

            return list;
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Map = null;
            s_For = null;
            s_BuiltAt = float.MinValue;
        }
    }
}
