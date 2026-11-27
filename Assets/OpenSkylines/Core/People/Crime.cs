using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.People
{
    /// <summary>A cause of crime tied to a place rather than to the people who live there (<see cref="CrimeSource"/>).</summary>
    public enum CrimeCause : byte
    {
        /// <summary>A run-down building (issue #269): broken windows, nobody watching.</summary>
        Dereliction = 0,
        /// <summary>An abandoned building: squats, dealing, vandalism.</summary>
        Abandoned = 1,
        /// <summary>A bar or club open late (issue #272): fights, theft, drink.</summary>
        Nightlife = 2,
        /// <summary>Anything a later system or a mod adds (a stadium, a car park, a transit hub).</summary>
        Other = 3,
    }

    /// <summary>
    /// A place that draws crime around it: <see cref="Points"/> of the crime
    /// index at its centre, falling off smoothly to nothing at
    /// <see cref="Radius"/> metres. <see cref="Id"/> is the owner's persistent
    /// id (0 if none): sources are applied in (cause, id, x, z) order whatever
    /// order they were gathered in.
    /// </summary>
    public readonly struct CrimeSource
    {
        public readonly CrimeCause Cause;
        public readonly ulong Id;
        public readonly float X, Z, Radius, Points;

        public CrimeSource(CrimeCause cause, ulong id, float x, float z, float radius, float points)
        {
            Cause = cause;
            Id = id;
            X = x;
            Z = z;
            Radius = radius;
            Points = points;
        }
    }

    /// <summary>
    /// A household as crime sees it: where it lives (or last lived, when
    /// homeless), how many people, and its <see cref="Risk"/> (people at risk
    /// of offending or being drawn in: <see cref="Crime.HouseholdRisk"/>).
    /// </summary>
    public readonly struct CrimeHousehold
    {
        public readonly uint Id;
        public readonly float X, Z;
        public readonly int People;
        public readonly float Risk;

        public CrimeHousehold(uint id, float x, float z, int people, float risk)
        {
            Id = id;
            X = x;
            Z = z;
            People = people;
            Risk = risk;
        }
    }

    /// <summary>What one month of crime did (<see cref="Crime.StepMonth"/>).</summary>
    public struct CrimeMonth
    {
        /// <summary>Households and place sources counted.</summary>
        public int Households, Places;

        /// <summary>Cells written (non-zero after the step).</summary>
        public int Cells;

        /// <summary>Highest index on the map after the step.</summary>
        public float Peak;
    }

    /// <summary>How bad crime is in a place (<see cref="Crime.LevelOf"/>).</summary>
    public enum CrimeLevel : byte
    {
        Low = 0,
        Moderate = 1,
        High = 2,
        VeryHigh = 3,
    }

    /// <summary>
    /// Crime (issue #287; docs/design/LAYERS.md, "Crime"): a saved number
    /// layer, <see cref="LayerName"/>, on 32 m cells, holding a crime index
    /// from 0 (none) to 100 (as bad as it gets). About 20 is an ordinary
    /// European neighbourhood, 50 a troubled one.
    ///
    /// Once a month every cell moves <see cref="MonthlyRate"/> of the way
    /// towards its target, so crime builds up over months where the causes
    /// stay and fades over months once they go (or police arrive). The target:
    /// <list type="bullet">
    /// <item><b>Social causes</b> (who lives around): the share of residents
    /// within <see cref="NeighbourhoodMetres"/> at risk (job seekers, people
    /// in poor households, rough sleepers and, less, the sheltered), times
    /// <see cref="SocialPoints"/>.</item>
    /// <item><b>Places</b> (<see cref="CrimeSource"/>): run-down and
    /// abandoned buildings, night venues, anything a mod adds; points added
    /// over a disc.</item>
    /// <item><b>Darkness</b> (lack of street lighting, 0 to 1 where given):
    /// the target up to <see cref="DarknessShare"/> more.</item>
    /// <item><b>Police</b>: the <see cref="SafetyEffect"/> service effect
    /// (0 to 100 points, issue #279's coverage; police stations, issue #285,
    /// declare it) takes up to <see cref="PoliceShare"/> off the target.</item>
    /// <item><b>Justice</b>: the courts' and prisons' deterrence (issue #286,
    /// 0 to 100, 100 neutral) adds up to <see cref="ImpunityShare"/>.</item>
    /// </list>
    /// Plain C# and deterministic: fixed source order, cells visited by tile
    /// (Z then X) then cell (Z then X), single-precision +, -, x, / only.
    /// </summary>
    public static class Crime
    {
        public const string LayerName = "crime";

        /// <summary>The service effect that holds crime down (points 0 to 100 at a place: <c>ServiceCoverageMap.Score(x, z, "safety")</c>).</summary>
        public const string SafetyEffect = "safety";

        /// <summary>Cell size asked for, metres: crime varies over a few streets.</summary>
        public const float CellMetres = 32f;

        /// <summary>Highest index.</summary>
        public const float Max = 100f;

        /// <summary>Cells under this go back to none (keeps quiet areas free of tiles).</summary>
        public const float Floor = 0.05f;

        /// <summary>Share of the way to its target a cell moves each month (about two thirds of a change shows in three months).</summary>
        public const float MonthlyRate = 0.3f;

        /// <summary>How far the people of a household count as neighbours, metres.</summary>
        public const float NeighbourhoodMetres = 150f;

        /// <summary>Residents counted at least, so a lone household's troubles do not read as a whole neighbourhood's.</summary>
        public const float MinResidents = 30f;

        /// <summary>Index at a share of 1 (everyone around at risk).</summary>
        public const float SocialPoints = 60f;

        /// <summary>The share counted at most (rough sleepers weigh more than one each).</summary>
        public const float MaxRiskShare = 1.5f;

        // Risk weights per person.
        public const float JobSeekerRisk = 1f;
        public const float PoorRisk = 0.5f;
        public const float RoughSleeperRisk = 2f;
        public const float ShelteredRisk = 0.75f;

        /// <summary>A household under this monthly income per member, euro cents, is poor.</summary>
        public const long PovertyLineCentsPerPerson = 70_000;

        // Place sources.
        public const float AbandonedPoints = 25f, AbandonedRadius = 80f;
        public const float DerelictPoints = 12f, DerelictRadius = 60f;

        /// <summary>A building in worse repair than this (thousandths) draws crime, more the worse it is.</summary>
        public const int DerelictBelowPermille = 300;

        public const float NightlifePoints = 8f, NightlifeRadius = 100f;

        /// <summary>The target in full darkness is this much higher.</summary>
        public const float DarknessShare = 0.3f;

        /// <summary>Full police coverage (100 points of <see cref="SafetyEffect"/>) takes this share off the target.</summary>
        public const float PoliceShare = 0.7f;

        /// <summary>Recent police presence (issue #285: patrols and answered calls, 0 to 100), read by name when it exists.</summary>
        public const string PresenceLayer = "police-presence";

        /// <summary>Safety points a full presence (100) adds on top of the coverage: patrols deter.</summary>
        public const float PresenceWeight = 0.25f;

        /// <summary>The police points at a place: the <see cref="SafetyEffect"/> coverage plus a quarter of the recent presence, at most 100.</summary>
        public static int Safety(int coverage, float presence)
        {
            int extra = presence > 0f ? (int)(Math.Min(100f, presence) * PresenceWeight) : 0;
            return Math.Max(0, Math.Min(100, coverage + extra));
        }

        /// <summary>
        /// With no deterrence at all (justice, issue #286: 0 of 100) the
        /// target is this much higher; at 100 (courts and prisons that work)
        /// unchanged.
        /// </summary>
        public const float ImpunityShare = 0.5f;

        /// <summary>The factor the justice system's deterrence (0 to 100; 100 neutral) puts on every target.</summary>
        public static float ImpunityFactor(int deterrence)
        {
            int d = Math.Max(0, Math.Min(100, deterrence));
            return 1f + ImpunityShare * (100 - d) / 100f;
        }

        /// <summary>Under this index crime harms nothing; at <see cref="High"/> the effects are full.</summary>
        public const float Low = 10f, High = 60f;

        /// <summary>Recorded crimes a year per 1000 residents at index 100 (about 60 at an ordinary 30).</summary>
        public const float IncidentsPerThousandAtMax = 200f;

        /// <summary>The map's crime layer, made empty if there is none. Same settings every time.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Saved, CellMetres, baseline: 0f, min: 0f, max: Max, negligible: 0.01f);

        /// <summary>The map's crime layer if anything has made it yet, else null (no crime anywhere).</summary>
        public static NumberLayer Existing(NumberLayerSet layers) => layers?.Get(LayerName);

        /// <summary>The index at a point, 0 where there is no layer.</summary>
        public static float At(NumberLayerSet layers, float x, float z)
        {
            NumberLayer layer = Existing(layers);
            return layer == null ? 0f : layer.Sample(x, z);
        }

        /// <summary>The colours of the map mode: hidden at or under 5, deep purple at 60 and over.</summary>
        public static NumberRamp Ramp() => NumberRamp.Intensity(high: High, low: 5f);

        public static CrimeLevel LevelOf(float index) =>
            index >= 50f ? CrimeLevel.VeryHigh : index >= 30f ? CrimeLevel.High : index >= 15f ? CrimeLevel.Moderate : CrimeLevel.Low;

        /// <summary>
        /// People at risk in a household: job seekers count one each, every
        /// member of a poor household (income per member under
        /// <see cref="PovertyLineCentsPerPerson"/>) a half; homeless households
        /// count every member as a rough sleeper or a sheltered person instead.
        /// </summary>
        public static float HouseholdRisk(int people, int jobSeekers, long monthlyIncomeCents, Homelessness.State homeless)
        {
            if (people <= 0) return 0f;
            switch (homeless)
            {
                case Homelessness.State.RoughSleeping:
                    return people * RoughSleeperRisk;
                case Homelessness.State.Sheltered:
                    return people * ShelteredRisk;
            }

            float risk = Math.Max(0, jobSeekers) * JobSeekerRisk;
            if (monthlyIncomeCents < PovertyLineCentsPerPerson * people) risk += people * PoorRisk;
            return risk;
        }

        /// <summary>
        /// The place source of a building in this state of repair (condition
        /// in thousandths), if it draws crime: abandoned ones fully, run-down
        /// ones more the worse they are.
        /// </summary>
        public static bool BuildingSource(ulong id, float x, float z, int conditionPermille, bool abandoned, out CrimeSource source)
        {
            if (abandoned)
            {
                source = new CrimeSource(CrimeCause.Abandoned, id, x, z, AbandonedRadius, AbandonedPoints);
                return true;
            }

            if (conditionPermille < DerelictBelowPermille)
            {
                float worse = (DerelictBelowPermille - Math.Max(0, conditionPermille)) / (float)DerelictBelowPermille;
                source = new CrimeSource(CrimeCause.Dereliction, id, x, z, DerelictRadius, DerelictPoints * worse);
                return true;
            }

            source = default;
            return false;
        }

        /// <summary>
        /// The index a cell heads for: social share and place points, made
        /// worse by darkness (0 to 1) and better by police (0 to 100 points).
        /// </summary>
        public static float Target(float residents, float risk, float placePoints, float darkness, int safety, int deterrence = 100)
        {
            float social = 0f;
            if (residents > 0f && risk > 0f)
            {
                float share = risk / Math.Max(residents, MinResidents);
                social = SocialPoints * Math.Min(MaxRiskShare, share);
            }

            float target = social + Math.Max(0f, placePoints);
            if (!(target > 0f)) return 0f;
            if (darkness > 0f) target *= 1f + DarknessShare * Math.Min(1f, darkness);
            if (deterrence < 100) target *= ImpunityFactor(deterrence);
            if (safety > 0) target *= 1f - PoliceShare * Math.Min(100, safety) / 100f;
            return Math.Min(Max, target);
        }

        /// <summary>
        /// One month: works out every cell's target from the households and
        /// places, asks <paramref name="safetyAt"/> (police points at a cell's
        /// centre; null: none) and <paramref name="darknessAt"/> (0 to 1; null:
        /// lit) only where the target is above none, and moves each cell
        /// <see cref="MonthlyRate"/> of the way there.
        /// </summary>
        public static CrimeMonth StepMonth(
            NumberLayer layer, IEnumerable<CrimeHousehold> households, IEnumerable<CrimeSource> places,
            Func<float, float, int> safetyAt = null, Func<float, float, float> darknessAt = null, int deterrence = 100)
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            var month = new CrimeMonth();

            var homes = new List<CrimeHousehold>();
            if (households != null)
            {
                foreach (CrimeHousehold h in households)
                {
                    if (h.People > 0 && !float.IsNaN(h.X) && !float.IsNaN(h.Z)) homes.Add(h);
                }
            }

            homes.Sort((a, b) => a.Id.CompareTo(b.Id));
            var sources = new List<CrimeSource>();
            if (places != null)
            {
                foreach (CrimeSource s in places)
                {
                    if (s.Points > 0f && s.Radius >= 0f && !float.IsNaN(s.X) && !float.IsNaN(s.Z)) sources.Add(s);
                }
            }

            sources.Sort(Compare);
            month.Households = homes.Count;
            month.Places = sources.Count;

            NumberLayer Scratch(string name) => new NumberLayer(name, NumberLayerKind.Derived, layer.OriginX, layer.OriginZ, layer.Width, layer.Length, layer.CellSize, 0, 0f, 0f);
            NumberLayer residents = Scratch("crime-residents");
            NumberLayer risk = Scratch("crime-risk");
            NumberLayer points = Scratch("crime-places");
            foreach (CrimeHousehold h in homes)
            {
                residents.Splat(h.X, h.Z, NeighbourhoodMetres, h.People, NumberFalloff.Smooth);
                if (h.Risk > 0f) risk.Splat(h.X, h.Z, NeighbourhoodMetres, h.Risk, NumberFalloff.Smooth);
            }

            foreach (CrimeSource s in sources) points.Splat(s.X, s.Z, s.Radius, s.Points, NumberFalloff.Smooth);

            float peak = 0f;
            int cells = 0;
            for (int tj = 0; tj < layer.TilesZ; tj++)
            {
                for (int ti = 0; ti < layer.TilesX; ti++)
                {
                    bool here = layer.HasTile(ti, tj);
                    bool social = risk.HasTile(ti, tj);
                    bool place = points.HasTile(ti, tj);
                    if (!here && !social && !place) continue;
                    int i0 = ti << NumberLayer.TileShift, j0 = tj << NumberLayer.TileShift;
                    int i1 = Math.Min(layer.CellsX, i0 + NumberLayer.TileSize), j1 = Math.Min(layer.CellsZ, j0 + NumberLayer.TileSize);
                    for (int j = j0; j < j1; j++)
                    {
                        for (int i = i0; i < i1; i++)
                        {
                            float now = here ? layer.Get(i, j) : 0f;
                            float r = social ? risk.Get(i, j) : 0f;
                            float p = place ? points.Get(i, j) : 0f;
                            if (now <= 0f && r <= 0f && p <= 0f) continue;
                            float target = 0f;
                            if (r > 0f || p > 0f)
                            {
                                float x = layer.CellX(i), z = layer.CellZ(j);
                                float dark = darknessAt != null ? darknessAt(x, z) : 0f;
                                // Police are asked only where there is something to hold down.
                                float unpoliced = Target(residents.Get(i, j), r, p, dark, 0, deterrence);
                                int safety = unpoliced > 0f && safetyAt != null ? safetyAt(x, z) : 0;
                                target = safety > 0 ? Target(residents.Get(i, j), r, p, dark, safety, deterrence) : unpoliced;
                            }

                            float next = now + (target - now) * MonthlyRate;
                            if (next < Floor) next = 0f;
                            if (next != now) layer.Set(i, j, next);
                            if (next > 0f)
                            {
                                cells++;
                                if (next > peak) peak = next;
                            }
                        }
                    }
                }
            }

            layer.Flush();
            layer.Compact();
            month.Cells = cells;
            month.Peak = peak;
            return month;
        }

        static int Compare(CrimeSource a, CrimeSource b)
        {
            int c = a.Cause.CompareTo(b.Cause);
            if (c != 0) return c;
            c = a.Id.CompareTo(b.Id);
            if (c != 0) return c;
            c = a.X.CompareTo(b.X);
            return c != 0 ? c : a.Z.CompareTo(b.Z);
        }

        // ---- Effects --------------------------------------------------------

        /// <summary>How far an index is between <see cref="Low"/> (0) and <see cref="High"/> (1).</summary>
        public static float Severity(float index)
        {
            if (!(index > Low)) return 0f;
            return index >= High ? 1f : (index - Low) / (High - Low);
        }

        /// <summary>Quality-of-life points a household loses to crime around its home: one for every 3 of the index over <see cref="Low"/>, at most 25.</summary>
        public static int QualityPenalty(float index)
        {
            if (!(index > Low)) return 0;
            return Math.Min(25, (int)((index - Low) / 3f));
        }

        /// <summary>
        /// How willing a firm is to take premises here, thousandths (1000: as
        /// anywhere): shops mind most (down to 600 at <see cref="High"/>),
        /// offices less (750), works and farms little (900).
        /// </summary>
        public static int BusinessPermille(float index, bool shops, bool offices)
        {
            float s = Severity(index);
            float loss = shops ? 400f : offices ? 250f : 100f;
            return 1000 - (int)Math.Round(loss * s);
        }

        /// <summary>The same index for politics' voters (<c>VoterHousehold.CrimeBp</c>, 0 to 10 000).</summary>
        public static int VoterBp(float index) => (int)Math.Round(Math.Max(0f, Math.Min(Max, index)) * 100f);

        /// <summary>Recorded crimes a month among <paramref name="residents"/> people living at this index.</summary>
        public static double MonthlyIncidents(float index, int residents) =>
            Math.Max(0, residents) * (double)Math.Max(0f, Math.Min(Max, index)) / Max * IncidentsPerThousandAtMax / 1000.0 / 12.0;
    }
}
