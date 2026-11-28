using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Assets;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a placed asset with roles (#418): a section per role it
    /// declares. Structure: the road and rail it carries and their speeds,
    /// and whether works close it. Broadcast: what it transmits and how far.
    /// Attraction: its terms, who runs it, today's visitors and the tickets
    /// so far. Commerce: each business unit, the firm in it or vacant, and
    /// who lets it. An asset without roles shows its name only.
    /// </summary>
    public sealed class PlacedAssetInspector : IInspector
    {
        public static readonly PlacedAssetInspector Instance = new PlacedAssetInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            AssetCatalog catalog = AssetCatalog.Current;
            if (catalog == null) return false;
            Vector3 ground = ray.GetPoint(groundDistance);
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<PlacedAsset>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<PlacedAsset> assets = q.ToComponentDataArray<PlacedAsset>(Allocator.Temp);
            float best = float.MaxValue;
            for (int i = 0; i < assets.Length; i++)
            {
                AssetDefinition def = catalog.Find(assets[i].AssetKey)?.Definition;
                if (def == null || !HasRoles(def)) continue;
                if (!AssetAttraction.OnFootprint(assets[i].Position.x, assets[i].Position.y, def.WidthMetres, def.DepthMetres, assets[i].Yaw, ground.x, ground.z)) continue;
                float d = math.distance(assets[i].Position, new float2(ground.x, ground.z));
                if (d >= best) continue;
                best = d;
                target = new InspectTarget(entities[i]);
            }

            if (best == float.MaxValue) return false;
            distance = groundDistance;
            return true;
        }

        static bool HasRoles(AssetDefinition d) =>
            d.Type == BuildingType.Landmark || d.Attraction != null || d.Commerce != null || (d.Broadcast != null && d.Broadcast.IsSet) || (d.Structure != null && d.Structure.IsSet);

        public bool Exists(EntityManager em, in InspectTarget target) => em.Exists(target.Entity) && em.HasComponent<PlacedAsset>(target.Entity);

        static string OwnerName(AttractionOwner owner) => owner switch
        {
            AttractionOwner.State => Translations.T("the state"),
            AttractionOwner.Private => Translations.T("a private owner"),
            _ => Translations.T("the city"),
        };

        static string KindName(CommerceKind kind) => kind switch
        {
            CommerceKind.Restaurant => Translations.T("Restaurant"),
            CommerceKind.Cafe => Translations.T("Café"),
            CommerceKind.Bar => Translations.T("Bar"),
            _ => Translations.T("Shop"),
        };

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            PlacedAsset placed = em.GetComponentData<PlacedAsset>(target.Entity);
            AssetDefinition def = AssetCatalog.Current?.Find(placed.AssetKey)?.Definition;
            if (def == null)
            {
                view.Title(IconKind.Notable, Translations.T("Placed asset"));
                return;
            }

            view.Title(IconKind.Notable, Translations.T(def.Name), string.IsNullOrEmpty(def.RealName) ? null : def.RealName);

            if (def.Structure != null && def.Structure.IsSet)
            {
                view.Section(IconKind.Road, Translations.T("Networks it carries"));
                if (def.Structure.RoadSpeedKmh > 0) view.Row(IconKind.Road, Translations.T("Road: {0} km/h", DisplayUnits.Number(def.Structure.RoadSpeedKmh)));
                if (def.Structure.RailSpeedKmh > 0) view.Row(IconKind.Train, Translations.T("Railway: {0} km/h", DisplayUnits.Number(def.Structure.RailSpeedKmh)));
            }

            if (def.Broadcast != null && def.Broadcast.IsSet)
            {
                view.Section(IconKind.RadioTower, Translations.T("Transmitter"));
                foreach (BroadcastService s in def.Broadcast.Services.Where(s => s.IsSet))
                {
                    string what = s.Kind == BroadcastKind.Tv ? Translations.T("Television") : s.Kind == BroadcastKind.Radio ? Translations.T("Radio") : Translations.T("Mobile phones");
                    view.Row(IconKind.RadioTower, Translations.T("{0}: {1} km", what, DisplayUnits.Number(s.RangeKm)),
                        Translations.T("It covers its area whether visitors come or not."));
                }
            }

            AttractionSpec spec = AssetAttraction.Of(def);
            if (spec != null)
            {
                view.Section(IconKind.Ticket, Translations.T("Visitors"));
                view.Row(IconKind.Clock, Translations.T("Open {0}", spec.Hours.ToString()));
                view.Row(IconKind.Ticket, spec.TicketCents > 0
                    ? Translations.T("Ticket {0}, run by {1}", DisplayUnits.Money(spec.TicketCents / 100.0), OwnerName(spec.Owner))
                    : Translations.T("Free, run by {0}", OwnerName(spec.Owner)),
                    spec.Owner == AttractionOwner.Municipal ? Translations.T("Its tickets come in on the city's budget.") : Translations.T("Its tickets are its owner's, not the city's."));
                AttractionTotals totals = TourismSystem.Log(em).Of(-(long)placed.Id - 1);
                view.Row(IconKind.Residents, Translations.T("{0} visitors so far, {1} in tickets", DisplayUnits.Number(totals.Visitors), DisplayUnits.Money(totals.TicketCents / 100.0)));
                if (spec.ClosesInStorms) view.Note(Translations.T("It closes on days of storms."));
                if (def.Structure != null && def.Structure.IsSet) view.Note(Translations.T("Works that close its roads close its visits too."));
            }
            else if (def.Attraction != null && def.Attraction.None)
            {
                view.Section(IconKind.Ticket, Translations.T("Visitors"));
                view.Row(IconKind.EyeOff, Translations.T("Not open to visitors"));
            }

            if (def.Commerce != null)
            {
                view.Section(IconKind.Shop, Translations.T("Businesses inside, let by {0}", OwnerName(def.Commerce.Owner)));
                EconomyWorld economy = EconomySession.Current;
                List<CommerceUnit> units = AssetCommerceUnits.Of(em, target.Entity);
                if (units.Count == 0) view.Note(Translations.T("Its premises open on the next tick."));
                foreach (CommerceUnit u in units)
                {
                    Firm firm = u.FirmId >= 0 ? economy?.FirmById(u.FirmId) : null;
                    view.Row(IconKind.Shop, firm != null
                        ? Translations.T("{0}, {1}: {2}", KindName(u.Kind), DisplayUnits.Area(u.FloorAreaM2), Translations.T(firm.Industry.Name))
                        : Translations.T("{0}, {1}: vacant", KindName(u.Kind), DisplayUnits.Area(u.FloorAreaM2)));
                }
            }
        }
    }
}
