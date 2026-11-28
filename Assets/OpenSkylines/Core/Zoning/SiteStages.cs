using System;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>The steps of putting a building up, in order.</summary>
    public enum SitePhase : byte
    {
        /// <summary>Hoarding round the plot, cabins in, ground cleared.</summary>
        SetUp = 0,
        /// <summary>Digging the pit for the basements.</summary>
        Excavation = 1,
        /// <summary>Foundations and basement walls up to ground level.</summary>
        Foundations = 2,
        /// <summary>The frame rises a storey at a time inside scaffolding.</summary>
        Structure = 3,
        /// <summary>Walls, windows and roof go on: the building's own look, still in scaffolding.</summary>
        Envelope = 4,
        /// <summary>Scaffolding and crane gone; fit-out and landscaping behind the hoarding.</summary>
        Finishing = 5,
        Done = 6,
    }

    /// <summary>The steps of taking a building down, in order.</summary>
    public enum DemolitionPhase : byte
    {
        /// <summary>Hoarding, scaffolding and debris netting go up; the building is emptied and stripped.</summary>
        StripOut = 0,
        /// <summary>The building comes down from the top, a storey at a time, into a growing heap of rubble.</summary>
        TakeDown = 1,
        /// <summary>Rubble carted away, basements broken out and the pit filled.</summary>
        Clearance = 2,
        Done = 3,
    }

    /// <summary>The sizes of a building that its site depends on, in metres.</summary>
    public struct SiteShape
    {
        public float Width;
        public float Depth;
        /// <summary>Ground to the top of the highest floor (where the frame stops).</summary>
        public float WallHeight;
        /// <summary>Ground to the top of the roof.</summary>
        public float Height;
        public int Floors;
        public int BasementLevels;
        /// <summary>Bottom of the lowest basement below ground.</summary>
        public float BasementDepth;

        public float FloorHeight => Floors <= 0 ? 3f : WallHeight / Floors;
    }

    /// <summary>
    /// What a building or demolition site looks like at a moment: one value
    /// per visible element, all derived from the progress alone, so every
    /// machine draws the same site for the same calendar time. Lengths in
    /// metres; heights above the building's ground level, depths below it.
    /// </summary>
    public struct SiteLook
    {
        public SitePhase Phase;
        public DemolitionPhase Demolition;
        public bool IsDemolition;

        /// <summary>How far through its current phase, 0 to 1.</summary>
        public float PhaseProgress;

        /// <summary>Hoarding round the plot.</summary>
        public bool Hoarding;

        /// <summary>Site cabins standing by the hoarding.</summary>
        public int Cabins;

        /// <summary>Depth of the open pit below ground (0 when there is none).</summary>
        public float PitDepth;

        /// <summary>Basement walls and slab built up from the bottom of the pit to this depth below ground (0 = up to ground level).</summary>
        public float BasementTopDepth;

        /// <summary>Top of the bare frame above ground: whole storeys while it rises.</summary>
        public float FrameHeight;

        /// <summary>Storeys of frame standing.</summary>
        public int FloorsUp;

        /// <summary>The building's finished look is shown (from the envelope on; until take-down for a demolition).</summary>
        public bool ShowBuilding;

        /// <summary>Top of the scaffolding (0 = none). It follows the frame a little above the top deck.</summary>
        public float ScaffoldHeight;

        /// <summary>Scaffolding is wrapped in debris netting (demolition).</summary>
        public bool Netting;

        /// <summary>A tower crane stands beside the building; its hook is this high.</summary>
        public bool TowerCrane;
        public float CraneHeight;

        /// <summary>A mobile crane serves a small building instead.</summary>
        public bool MobileCrane;

        public bool Excavator;
        public bool DemolitionExcavator;
        public bool MixerLorry;
        public bool Skip;
        public bool Materials;

        /// <summary>Height of the rubble heap and the share of the footprint it covers.</summary>
        public float RubbleHeight;
        public float RubbleSpread;
    }

    /// <summary>
    /// The stages of building and demolition sites, from the progress of
    /// <c>UnderConstruction</c> or <c>UnderDemolition</c>. Pure arithmetic, no
    /// state: the view asks again whenever it redraws. See docs/ASSETS.md,
    /// "Building and demolition sites".
    /// </summary>
    public static class SiteStages
    {
        /// <summary>Package of the site kit the view draws (site cabins, plant, materials).</summary>
        public const string KitPackage = "core.europe-construction";

        public const string Cabin = "site-cabin";
        public const string Toilet = "site-toilet";
        public const string SkipAsset = "skip";
        public const string ExcavatorAsset = "excavator";
        public const string DemolitionExcavatorAsset = "demolition-excavator";
        public const string MixerAsset = "mixer-lorry";
        public const string Bricks = "brick-pallets";
        public const string Rebar = "rebar-stack";
        public const string MobileCraneAsset = "mobile-crane";
        /// <summary>The tower crane's slewing top (jib, cab, counter-jib, trolley, hook); its mast is drawn by the view.</summary>
        public const string TowerCraneAsset = "tower-crane";

        /// <summary>Every kit asset the view uses; a test keeps the package in step.</summary>
        public static readonly string[] KitAssets =
        {
            Cabin, Toilet, SkipAsset, ExcavatorAsset, DemolitionExcavatorAsset, MixerAsset, Bricks, Rebar, MobileCraneAsset,
            TowerCraneAsset,
        };

        /// <summary>A tower crane from four storeys or 12 m; smaller buildings make do with a mobile crane.</summary>
        public static bool NeedsTowerCrane(in SiteShape s) => s.Floors >= 4 || s.Height >= 12f;

        /// <summary>
        /// The share of the build time each phase takes, in order SetUp to
        /// Finishing. Digging grows with basements, the frame and envelope with
        /// storeys, in line with the ruleset's construction days.
        /// </summary>
        public static void ConstructionWeights(in SiteShape s, Span<float> weights)
        {
            int floors = Math.Max(1, s.Floors);
            weights[0] = 1f;
            weights[1] = 0.4f + 0.8f * s.BasementLevels;
            weights[2] = 1f + 0.3f * s.BasementLevels;
            weights[3] = 0.8f * floors;
            weights[4] = 1f + 0.5f * floors;
            weights[5] = 1.2f;
            float total = 0f;
            for (int i = 0; i < 6; i++) total += weights[i];
            for (int i = 0; i < 6; i++) weights[i] /= total;
        }

        /// <summary>The site of a building going up, at a progress from 0 (just placed) to 1 (finished).</summary>
        public static SiteLook Construction(in SiteShape s, float progress)
        {
            progress = Clamp01(progress);
            var look = new SiteLook { Phase = SitePhase.Done, Demolition = DemolitionPhase.Done, ShowBuilding = true };
            if (progress >= 1f)
            {
                return look;
            }

            Span<float> w = stackalloc float[6];
            ConstructionWeights(s, w);
            int phase = 0;
            float start = 0f;
            while (phase < 5 && progress >= start + w[phase])
            {
                start += w[phase];
                phase++;
            }

            float t = w[phase] <= 0f ? 1f : Clamp01((progress - start) / w[phase]);
            look.Phase = (SitePhase)phase;
            look.PhaseProgress = t;
            look.Hoarding = true;
            look.ShowBuilding = look.Phase >= SitePhase.Envelope;
            look.Cabins = s.Width * s.Depth * Math.Max(1, s.Floors) >= 1500f ? 2 : 1;
            bool tower = NeedsTowerCrane(s);
            float floorHeight = s.FloorHeight;

            switch (look.Phase)
            {
                case SitePhase.SetUp:
                    look.Materials = t > 0.5f;
                    break;
                case SitePhase.Excavation:
                    // Dig a little first even with no basement: the foundations need a trench.
                    look.PitDepth = Math.Max(0.6f, s.BasementDepth) * Math.Max(0.1f, t);
                    look.BasementTopDepth = look.PitDepth;
                    look.Excavator = true;
                    look.Skip = true;
                    break;
                case SitePhase.Foundations:
                    look.PitDepth = Math.Max(0.6f, s.BasementDepth);
                    look.BasementTopDepth = look.PitDepth * (1f - t);
                    look.MixerLorry = true;
                    look.Materials = true;
                    break;
                case SitePhase.Structure:
                    look.FloorsUp = Math.Max(1, Math.Min(Math.Max(1, s.Floors), (int)Math.Ceiling(t * Math.Max(1, s.Floors))));
                    look.FrameHeight = Math.Min(s.WallHeight, look.FloorsUp * floorHeight);
                    look.ScaffoldHeight = Math.Min(s.WallHeight, look.FrameHeight) + 1f;
                    look.MixerLorry = ((int)(t * 8f) & 1) == 0; // a pour every other storey or so
                    look.Materials = true;
                    look.Skip = true;
                    break;
                case SitePhase.Envelope:
                    look.FloorsUp = Math.Max(1, s.Floors);
                    look.FrameHeight = s.WallHeight;
                    look.ScaffoldHeight = s.WallHeight + 1f;
                    look.Materials = true;
                    look.Skip = true;
                    break;
                case SitePhase.Finishing:
                    look.FloorsUp = Math.Max(1, s.Floors);
                    look.FrameHeight = s.WallHeight;
                    look.Skip = t < 0.6f;
                    break;
            }

            if (look.Phase >= SitePhase.Foundations && look.Phase <= SitePhase.Envelope)
            {
                look.TowerCrane = tower;
                look.MobileCrane = !tower && look.Phase >= SitePhase.Structure;
            }

            look.CraneHeight = CraneHookHeight(s);
            return look;
        }

        /// <summary>
        /// The site of a building coming down, at a progress from 0 (just
        /// started) to 1 (plot clear). <paramref name="standingHeight"/> is
        /// what stands when demolition starts: the whole building, or the frame
        /// of a site abandoned part-built.
        /// </summary>
        public static SiteLook Demolition(in SiteShape s, float progress, float standingHeight)
        {
            progress = Clamp01(progress);
            var look = new SiteLook { IsDemolition = true, Phase = SitePhase.Done, Demolition = DemolitionPhase.Done };
            if (progress >= 1f)
            {
                return look;
            }

            const float strip = 0.15f, clear = 0.25f;
            float takeDown = 1f - strip - clear;
            bool standing = standingHeight > 0.05f;
            look.Hoarding = true;
            look.Cabins = 1;
            float floorHeight = s.FloorHeight;
            int floorsStanding = standing ? Math.Max(1, (int)Math.Ceiling(standingHeight / floorHeight - 0.01f)) : 0;
            float rubbleFull = RubbleHeight(s, standingHeight);

            if (progress < strip && standing)
            {
                look.Demolition = DemolitionPhase.StripOut;
                look.PhaseProgress = progress / strip;
                look.ShowBuilding = standingHeight >= s.WallHeight - 0.05f;
                look.FrameHeight = standingHeight;
                look.FloorsUp = floorsStanding;
                look.ScaffoldHeight = look.PhaseProgress > 0.3f ? standingHeight + 1f : 0f;
                look.Netting = look.ScaffoldHeight > 0f;
                look.Skip = true;
            }
            else if (progress < strip + takeDown && standing)
            {
                float t = (progress - strip) / takeDown;
                look.Demolition = DemolitionPhase.TakeDown;
                look.PhaseProgress = t;
                // A storey at a time from the top: the first comes off as soon as take-down starts.
                int left = Math.Max(0, floorsStanding - 1 - (int)Math.Floor(t * floorsStanding));
                look.FloorsUp = left;
                look.FrameHeight = Math.Min(standingHeight, left * floorHeight);
                look.ScaffoldHeight = left > 0 ? look.FrameHeight + 1f : 0f;
                look.Netting = look.ScaffoldHeight > 0f;
                look.DemolitionExcavator = true;
                look.RubbleHeight = rubbleFull * Clamp01(t * 1.25f);
                look.RubbleSpread = 0.35f + 0.45f * t;
                look.Skip = true;
            }
            else
            {
                float t = standing ? (progress - strip - takeDown) / clear : progress;
                look.Demolition = DemolitionPhase.Clearance;
                look.PhaseProgress = Clamp01(t);
                look.RubbleHeight = rubbleFull * (1f - Clamp01(t * 1.6f));
                look.RubbleSpread = look.RubbleHeight > 0f ? 0.8f : 0f;
                // Basements are broken out, then the pit is filled.
                float pit = Math.Max(0.6f, s.BasementDepth);
                look.PitDepth = t < 0.6f ? pit : pit * (1f - (t - 0.6f) / 0.4f);
                look.Excavator = true;
                look.Skip = t < 0.8f;
            }

            return look;
        }

        /// <summary>Where a tower crane's hook can reach: a good 8 m over the roof, never under 20 m.</summary>
        public static float CraneHookHeight(in SiteShape s) => Math.Max(20f, s.Height + 8f);

        /// <summary>
        /// The heap a building leaves: a building is mostly air, so its
        /// rubble, piled over most of its footprint, stands about a tenth of
        /// its height, up to 6 m (contractors keep it workable).
        /// </summary>
        public static float RubbleHeight(in SiteShape s, float standingHeight) => Math.Min(6f, Math.Max(0.5f, standingHeight * 0.12f));

        /// <summary>
        /// How long demolition takes, in whole days (at least one), from the
        /// ruleset's demolition rates: stripping out and setting up, each storey
        /// taken down, each basement broken out, and carting away per 100 m².
        /// A house takes two to three weeks, a six-storey block about two
        /// months, a tower half a year.
        /// </summary>
        public static int DemolitionDays(float baseDays, float perFloor, float perBasementLevel, float per100m2,
            int floors, int basementLevels, float floorArea)
        {
            double days = baseDays + perFloor * Math.Max(0, floors) + perBasementLevel * Math.Max(0, basementLevels) + per100m2 * Math.Max(0f, floorArea) / 100.0;
            return Math.Max(1, (int)Math.Round(days));
        }

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : float.IsNaN(v) ? 0f : v;
    }
}
