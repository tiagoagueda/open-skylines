using System;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>A tunnel to equip: its length, bores and what runs in it.</summary>
    public struct TunnelBrief
    {
        /// <summary>Length between the portals.</summary>
        public float Length;

        /// <summary>Of <see cref="Length"/>, metres under open water, where no shaft or exit can reach the surface.</summary>
        public float UnderWater;

        /// <summary>Mean and greatest depth of the road or rails below the surface over the dry part.</summary>
        public float MeanDepth;
        public float MaxDepth;

        /// <summary>Steepest grade inside.</summary>
        public float Grade;

        public TunnelSection Section;

        /// <summary>Rail rather than road.</summary>
        public bool Rail;

        /// <summary>A bore carries traffic both ways (a single bore of a two-way road, or a single-track rail bore worked both ways).</summary>
        public bool TwoWayBore;

        /// <summary>The carriageway has a hard shoulder (no lay-bys needed).</summary>
        public bool HardShoulder;
    }

    /// <summary>The safety equipment, systems, price and running of one tunnel.</summary>
    public struct TunnelEquipment
    {
        public bool Lit;

        /// <summary>Lit inside all day; otherwise only the portals are.</summary>
        public bool LitInside;

        public int JetFanPairs;
        public int VentilationShafts;
        public float ShaftDepth;

        /// <summary>Cross-passages between twin bores.</summary>
        public int CrossPassages;

        /// <summary>Stair shafts from a single bore to the surface.</summary>
        public int ExitShafts;

        /// <summary>Metres of escape gallery alongside a single bore.</summary>
        public float EscapeGallery;

        public int EmergencyStations;
        public int LayBys;
        public int Portals;

        /// <summary>Price of the fit-out and the safety works, cents.</summary>
        public long CostCents;

        /// <summary>Mean electric load while open (lighting and the ventilation's duty), kW.</summary>
        public float LoadKw;

        /// <summary>Upkeep a year before energy, cents.</summary>
        public long UpkeepPerYearCents;

        /// <summary>Highest speed inside, km/h (0 for rail: the line's own).</summary>
        public int SpeedLimitKmh;

        /// <summary>Why it cannot be built, in English (translated when shown), or null.</summary>
        public string Problem;
    }

    /// <summary>
    /// Equips a tunnel by the rules: lighting, jet fans and ventilation shafts,
    /// emergency exits (cross-passages between twin bores; stair shafts or an
    /// escape gallery for a single bore), emergency stations, lay-bys and
    /// portals; checks the length and grade limits; prices it and works out its
    /// electric load and upkeep.
    /// </summary>
    public static class TunnelSafety
    {
        public static TunnelEquipment Equip(in TunnelBrief t, TunnelRules rules = null)
        {
            rules ??= TunnelRules.Current;
            var e = new TunnelEquipment { Portals = 2 };
            float length = Math.Max(0f, t.Length);
            int bores = Math.Max(1, t.Section.Bores);
            float boreLength = length * bores;
            float dry = Math.Max(0f, length - t.UnderWater);

            // Limits.
            if (!t.Rail)
            {
                if (length > rules.RoadMaxLength)
                {
                    e.Problem = Translations.Mark("Longer than the rules allow for a road tunnel.");
                }
                else if (t.TwoWayBore && length > rules.SingleBoreTwoWayMaxLength)
                {
                    e.Problem = Translations.Mark("Too long for traffic both ways in one bore; build twin bores.");
                }
                else if (t.Grade > rules.RoadMaxGrade + 0.0005f)
                {
                    e.Problem = Translations.Mark("Too steep for a road tunnel.");
                }
            }

            // Lighting.
            e.Lit = true;
            e.LitInside = length >= rules.LightingFrom;
            e.LoadKw += e.Portals * rules.ThresholdZoneKw * (t.Rail ? 0f : 1f);
            if (e.LitInside)
            {
                e.LoadKw += boreLength * rules.LightingKwPerMetre;
            }

            // Ventilation. Trains push their own air; long rail tunnels still get shafts for smoke.
            float duty = rules.VentilationDutyBp / 10_000f;
            if (!t.Rail && length >= rules.MechanicalVentilationFrom)
            {
                e.JetFanPairs = bores * Math.Max(1, (int)Math.Floor(length / rules.JetFanSpacing));
                e.LoadKw += e.JetFanPairs * rules.JetFanPairKw * duty;
            }

            if (length > rules.VentilationShaftFrom)
            {
                // Shafts go where the ground is dry; a stretch under water is ventilated from its ends.
                int wanted = (int)Math.Ceiling(length / rules.VentilationShaftSpacing) - 1;
                int possible = Math.Max(0, (int)Math.Floor(dry / rules.VentilationShaftSpacing));
                e.VentilationShafts = Math.Min(wanted, possible);
                if (t.UnderWater > rules.VentilationShaftFrom)
                {
                    // Too long between the shores: like the Channel Tunnel, a service bore alongside carries air and people.
                    e.EscapeGallery = length;
                }

                e.ShaftDepth = Math.Max(t.MeanDepth, 1f);
                e.LoadKw += e.VentilationShafts * rules.ShaftFansKw * duty;
            }

            // Emergency exits.
            if (length >= rules.EmergencyExitsFrom)
            {
                int gaps = Math.Max(1, (int)Math.Ceiling(length / rules.EmergencyExitSpacing));
                int exits = gaps - 1;
                if (bores >= 2)
                {
                    e.CrossPassages = exits;
                }
                else if (t.UnderWater > 0f || t.MaxDepth > rules.ExitShaftMaxDepth)
                {
                    // No stairs from under the water or from deep: a gallery beside (or below) the bore.
                    e.EscapeGallery = length;
                }
                else
                {
                    e.ExitShafts = exits;
                }
            }

            e.EmergencyStations = (int)Math.Floor(boreLength / rules.EmergencyStationSpacing);
            if (!t.Rail && t.TwoWayBore && !t.HardShoulder && length >= rules.LayByFrom)
            {
                e.LayBys = 2 * (int)Math.Floor(length / rules.LayBySpacing);
            }

            // Price.
            float pillar = t.Section.Bores >= 2 ? Math.Max(1f, t.Section.BoreSpacing - t.Section.OuterWidth) : 0f;
            double cost = boreLength * (double)rules.FitOutPerMetreCents
                + e.JetFanPairs * (double)rules.JetFanPairCents
                + e.VentilationShafts * (rules.ShaftHeadCents + e.ShaftDepth * (double)rules.ShaftPerMetreDeepCents)
                + e.CrossPassages * pillar * (double)rules.CrossPassagePerMetreCents
                + e.ExitShafts * (rules.ExitShaftCents + Math.Max(1f, t.MeanDepth) * (double)rules.ExitShaftPerMetreDeepCents)
                + e.EscapeGallery * (double)rules.EscapeGalleryPerMetreCents
                + e.LayBys * (double)rules.LayByCents
                + e.Portals * (double)rules.PortalCents;
            e.CostCents = (long)Math.Round(cost);
            e.UpkeepPerYearCents = (long)Math.Round(boreLength * (double)rules.UpkeepPerMetreYearCents);
            e.SpeedLimitKmh = t.Rail ? 0 : t.TwoWayBore ? rules.TwoWaySpeedLimitKmh : rules.OneWaySpeedLimitKmh;
            return e;
        }
    }
}
