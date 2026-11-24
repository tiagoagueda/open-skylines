using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Assets;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Debugging
{
    /// <summary>
    /// <c>-osmotiondemo</c>: a row of vehicle models beside the start point
    /// showing their moving parts: each twice, doors shut and wheels at rest
    /// beside doors open and wheels turning, so one screenshot shows both;
    /// and a row of people (core.europe-people) standing beside the same
    /// people walking, with cyclists on their bicycles; and a playground,
    /// park gates, a windmill and a fire station shut (as at night) beside
    /// open, swinging and turning. Display only; nothing
    /// in the simulation.
    /// </summary>
    public sealed class MotionDemo : MonoBehaviour
    {
        static readonly string[] Models =
        {
            "core.europe-vehicles/city-bus",
            "core.europe-vehicles/articulated-bus",
            "core.europe-vehicles/trolleybus",
            "core.europe-vehicles/electric-midibus",
            "core.europe-vehicles/tram",
            "core.europe-vehicles/metro-car",
            "core.europe-vehicles/commuter-train-car",
            "core.europe-vehicles/hatchback",
            "core.europe-vehicles/rigid-lorry",
        };

        static readonly string[] People =
        {
            "walker-man-coat", "walker-woman-dress", "walker-man-casual", "walker-woman-trousers", "walker-woman-short",
            "walker-man-tall", "walker-teen", "walker-child", "walker-older-stick", "walker-shopping-bag",
            "walker-business", "walker-backpack", "walker-pushchair", "walker-wheelchair",
        };

        static readonly string[] Riders = { "rider-commuter", "rider-helmet", "rider-summer" };

        /// <summary>Where the row starts, relative to the start point.</summary>
        public static readonly float3 Offset = new float3(650f, 0f, -220f);

        const float Gap = 9f;

        void LateUpdate()
        {
            float3 start = Terrain.MapBootstrap.StartPoint + Offset;
            // Turning slowly enough to see in a still: about a metre of travel a second.
            var moving = new ModelPose(Time.time * 1.1 + 0.25, 1f);
            for (int i = 0; i < Models.Length; i++)
            {
                float x = start.x + i * Gap;
                Place(Models[i], new float3(x, 0f, start.z), default);
                Place(Models[i], new float3(x, 0f, start.z + 36f), moving);
            }

            // People 1.5 m apart, standing (in front of the vehicles) and walking a stride every 1.5 s.
            var walking = new ModelPose(Time.time * 1.0 + 0.4, 0f, 1f);
            for (int i = 0; i < People.Length; i++)
            {
                float x = start.x + i * 1.5f;
                Place("core.europe-people/" + People[i], new float3(x, 0f, start.z - 24f), default);
                Place("core.europe-people/" + People[i], new float3(x, 0f, start.z - 30f), walking);
            }

            var riding = new ModelPose(Time.time * 3.0 + 1.1, 0f, 1f);
            for (int i = 0; i < Riders.Length; i++)
            {
                var at = new float3(start.x + 24f + i * 2.5f, 0f, start.z - 27f);
                Place("core.europe-vehicles/bicycle", at, riding);
                Place("core.europe-people/" + Riders[i], at, riding);
            }

            // Parts that move with the clock, in a row behind the vehicles: shut (night) and open (day).
            var day = new ModelPose(0, 1f, 0f, Time.time + 0.7, 1f);
            for (int i = 0; i < Places.Length; i++)
            {
                float x = start.x + i * 30f;
                Place(Places[i], new float3(x, 0f, start.z + 90f), default);
                Place(Places[i], new float3(x, 0f, start.z + 150f), day);
            }
        }

        static readonly string[] Places =
        {
            "core.europe-parks/playground",
            "core.europe-parks/park-gate",
            "core.europe-landmarks/tower-windmill",
            "core.europe-services/fire-station-small",
        };

        static void Place(string fullId, float3 at, in ModelPose pose)
        {
            Core.Assets.CatalogAsset asset = Core.Assets.AssetCatalog.Current?.Find(fullId);
            if (asset == null) return;
            // Facing +Z (north): the right-hand side, where buses have their doors, is towards +X (east).
            AssetModels.Draw(asset.Key, new Vector3(at.x, MapSession.GroundHeight(at.x, at.z), at.z), 0f, pose);
        }
    }
}
