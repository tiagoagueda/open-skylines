using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Services
{
    /// <summary>How full one waste facility is (issue #743).</summary>
    public struct WasteFacilityFill
    {
        /// <summary>The facility's <see cref="WasteFacilitySite.Key"/>: a service building's id, or negative for a utility plant.</summary>
        public long Key;
        public WasteFacilityKind Kind;

        /// <summary>Open and staffed.</summary>
        public bool Working;

        /// <summary>Grams: a landfill holds so much of its room in all; the others took so much of a day's yesterday.</summary>
        public long UsedGrams;
        public long CapacityGrams;

        /// <summary>Used over capacity, thousandths, at most 1000; 0 with no capacity.</summary>
        public int FillPermille => CapacityGrams <= 0 ? 0 : (int)Math.Min(1000, Math.Max(0, UsedGrams) * 1000.0 / CapacityGrams);
    }

    /// <summary>
    /// The city's waste in one look (issue #743, docs/design/SERVICES.md
    /// "Waste at a glance"): how well the buildings' waste is collected, where
    /// what was collected has gone since the game began, and how full each
    /// facility is. Only reads the ledger and the facilities.
    /// </summary>
    public sealed class WasteGlance
    {
        /// <summary>Buildings that make waste or hold some.</summary>
        public int Buildings;

        /// <summary>Of them, those whose pile is no more than their bins hold (<see cref="WasteRules.Nuisance"/> 0).</summary>
        public int KeptUp;

        /// <summary>Waste waiting at the buildings, grams, and what they make a day.</summary>
        public long WaitingGrams;
        public long DailyGrams;

        // Where the waste brought back to the depots went since the game began, grams.
        public long Recycled;
        public long Composted;
        public long Incinerated;
        public long Landfilled;

        /// <summary>Out of the map: trucked straight, or through a transfer station.</summary>
        public long SentAway;

        /// <summary>All of the five above.</summary>
        public long Delivered => Recycled + Composted + Incinerated + Landfilled + SentAway;

        /// <summary>The facilities, by key.</summary>
        public readonly List<WasteFacilityFill> Facilities = new List<WasteFacilityFill>();

        /// <summary>Buildings kept up, thousandths; 1000 when no building makes waste.</summary>
        public int CoveragePermille => Buildings == 0 ? 1000 : (int)(KeptUp * 1000L / Buildings);

        public static WasteGlance Of(WasteLedger ledger, WasteFacilities facilities)
        {
            var glance = new WasteGlance();
            if (ledger != null)
            {
                foreach (WasteSite s in ledger.Sites)
                {
                    glance.Buildings++;
                    if (s.Nuisance == 0) glance.KeptUp++;
                    glance.WaitingGrams += s.Grams;
                    glance.DailyGrams += s.DailyGrams;
                }
            }

            if (facilities != null)
            {
                WasteFacilityStats st = facilities.Stats;
                glance.Recycled = st.Recycled;
                glance.Composted = st.Composted;
                glance.Incinerated = st.Incinerated;
                glance.Landfilled = st.Landfilled;
                foreach (WasteFacilitySite s in facilities.Sites)
                {
                    glance.Facilities.Add(new WasteFacilityFill
                    {
                        Key = s.Key,
                        Kind = s.Kind,
                        Working = s.Working,
                        UsedGrams = s.Kind == WasteFacilityKind.Landfill ? facilities.Filled(s.Key) : facilities.Yesterday(s.Key),
                        CapacityGrams = s.CapacityGrams,
                    });
                }
            }

            // What no facility of the city's kept: the trucks' and the trailers' exports, and what a partner took (#579).
            long kept = glance.Recycled + glance.Composted + glance.Incinerated + glance.Landfilled;
            glance.SentAway = Math.Max(0, (ledger?.Stats.DeliveredGrams ?? 0) - kept);
            return glance;
        }
    }
}
