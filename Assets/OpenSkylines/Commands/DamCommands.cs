using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Starts building a dam (issue #394): a wall along <see cref="Wall"/>
    /// (bank to bank) with its crest at <see cref="Crest"/>, of
    /// <see cref="Type"/> or the cheapest type the site allows. The game
    /// works the wall and reservoir out from the terrain
    /// (<see cref="DamSession.Plan"/>, the same plan the tool previews);
    /// building takes the plan's days (river diverted, foundations, wall),
    /// then the reservoir fills from the river. Paid from the water sources'
    /// budget when started. A large dam the ruleset leaves to the state needs
    /// the state's permission (<see cref="Permissions.StateGrid"/>, god mode)
    /// and is the state's money; weirs and small dams the municipality's
    /// <see cref="Permissions.UtilitiesBuild"/>.
    /// What the reservoir drowns (issue #399, <see cref="DamClearing"/>):
    /// the land, buildings and moving roads below the full level are bought
    /// with the dam (<see cref="DamLossRules.UpfrontCents"/>); a municipal
    /// dam may not flood protected nature or heritage; one that is large or
    /// drowns homes, buildings or much farmland goes to the assembly as a
    /// contested project first (<see cref="DamApproval"/>) and is built from
    /// its approved copy. The state's dams and god mode skip the vote.
    /// </summary>
    public sealed class BuildDamCommand : ISimCommand, IWorldGovernedCommand, IProposalPayload, IIssuedCommand, IValidatedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly float2[] Wall;
        public readonly float Crest;
        public readonly DamType? Type;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Politics approved it (the copy carried out once enacted): no vote again.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>
        /// The spillway's design flood, a once in so many years (issue #584): one of
        /// <see cref="DamFloodDesign.ReturnPeriods"/>, or 0 for the type's default (as before).
        /// </summary>
        public readonly int ReturnYears;

        /// <summary>Gates on the spillway (issue #584; never on a weir), worked by <see cref="GateMode"/>. False as before.</summary>
        public readonly bool Gated;
        public readonly DamGateMode GateMode;

        /// <summary>Politics took it as a proposal: nothing is built until it is approved.</summary>
        public bool Proposed { get; private set; }

        /// <summary>What the reservoir would drown, as applied (null in the scenario editor).</summary>
        public DamLosses Losses { get; private set; }

        /// <summary>The dam started, 0 until applied or when refused.</summary>
        public int Built { get; private set; }

        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        /// <summary>The plan as applied, for the tool's message.</summary>
        public DamPlan Plan { get; private set; }

        public bool Done => Built != 0 || Reason != null;

        DamPlan m_Checked;

        public BuildDamCommand(float2[] wall, float crest, DamType? type = null) : this(wall, crest, type, GameSession.IsScenarioEditor)
        {
        }

        public BuildDamCommand(float2[] wall, float crest, DamType? type, bool editor, bool approved = false,
            int returnYears = 0, bool gated = false, DamGateMode gateMode = DamGateMode.RuleCurve)
        {
            Wall = wall != null ? (float2[])wall.Clone() : null;
            Crest = crest;
            Type = type;
            Editor = editor;
            Approved = approved;
            ReturnYears = returnYears;
            Gated = gated;
            GateMode = gateMode;
        }

        /// <summary>The spillway's choices within their limits (they come from a peer without a constructor running, issue #500).</summary>
        public string Validate()
        {
            if (ReturnYears != 0 && !DamFloodDesign.IsReturnPeriod(ReturnYears)) return $"design flood of {ReturnYears} years is not one of 100, 1000, 10000";
            if (GateMode != DamGateMode.RuleCurve && GateMode != DamGateMode.AheadOfFlood) return $"gate mode {(byte)GateMode} is unknown";
            return null;
        }

        DamPlan PlanIn(EntityManager em) => DamSession.Plan(em, Wall, Crest, Type, Editor, ReturnYears, Gated, GateMode);

        public string PermissionIn(EntityManager em)
        {
            m_Checked = PlanIn(em);
            return DamSession.StateBuilds(m_Checked) ? Permissions.StateGrid : Permissions.UtilitiesBuild;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            DamPlan plan = m_Checked ?? PlanIn(entityManager);
            m_Checked = null;
            Plan = plan;
            if ((Reason = plan.Reason) != null)
            {
                return;
            }

            bool state = DamSession.StateBuilds(plan);
            bool god = GameSetup.Current.Has(Cheats.GodModeGovernment);
            DamLosses losses = Editor ? null : DamClearing.Losses(entityManager, plan);
            Losses = losses;
            if ((Reason = DamApproval.ProtectionRefusal(losses, state || god)) != null)
            {
                return;
            }

            // The land, the buildings on it and moving the roads and lines below the full level are part of the dam's cost (#399).
            long total = plan.CostCents + DamLossRules.UpfrontCents(losses);
            if (!state && (Reason = PlaceUtilityFacilityCommand.CannotAfford(entityManager, UtilityLayer.WaterSources, total, Editor)) != null)
            {
                return;
            }

            if (!Editor && !Approved && !state && !god && DamApproval.NeedsVote(plan.Large, losses))
            {
                ProposalRequest request = DamApproval.Request(CommandSponsor.Of(this), plan.HeightM, plan.AreaM2, losses, total,
                    plan.BedX, plan.BedZ, (int)math.ceil(math.max(plan.ReachUpstreamM, plan.LengthM)), AsApproved());
                if (!PoliticsSession.Gate(request, out _))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Proposed: a contested project, the dam is built once it is approved.");
                    return;
                }
            }

            Dam dam = DamSession.Build(entityManager, plan, Editor);
            if (!Editor) DamClearing.Track(dam);
            Built = dam.Id;
            CostCents = state ? 0 : PlaceUtilityFacilityCommand.Charge(entityManager, UtilityLayer.WaterSources, total, Editor);
        }

        /// <summary>The copy politics carries out once it approves the dam.</summary>
        public BuildDamCommand AsApproved() => new BuildDamCommand(Wall, Crest, Type, Editor, approved: true, ReturnYears, Gated, GateMode);

        // Kept in saved games while its proposal is open.
        public string PayloadId => "utilities.dam";

        public void WritePayload(System.IO.BinaryWriter o)
        {
            o.Write(Wall?.Length ?? 0);
            if (Wall != null)
            {
                foreach (float2 p in Wall)
                {
                    o.Write(p.x);
                    o.Write(p.y);
                }
            }

            o.Write(Crest);
            o.Write(Type.HasValue);
            o.Write((byte)(Type ?? DamType.Embankment));
            o.Write(Editor);

            // Appended (issue #584): the spillway as chosen. A payload saved before has none: the defaults.
            o.Write(ReturnYears);
            o.Write(Gated);
            o.Write((byte)GateMode);
        }

        [ProposalPayloadReader("utilities.dam")]
        static BuildDamCommand ReadPayload(System.IO.BinaryReader i)
        {
            var wall = new float2[global::OpenSkylines.Core.Saving.BoundedRead.Count(i, 8, what: "a dam wall")];
            for (int k = 0; k < wall.Length; k++) wall[k] = new float2(i.ReadSingle(), i.ReadSingle());
            float crest = i.ReadSingle();
            bool typed = i.ReadBoolean();
            var type = (DamType)i.ReadByte();
            bool editor = i.ReadBoolean();
            if (i.BaseStream.Position >= i.BaseStream.Length)
            {
                return new BuildDamCommand(wall, crest, typed ? type : (DamType?)null, editor, approved: true);
            }

            int years = i.ReadInt32();
            bool gated = i.ReadBoolean();
            var mode = (DamGateMode)i.ReadByte();
            var read = new BuildDamCommand(wall, crest, typed ? type : (DamType?)null, editor, approved: true, years, gated, mode);
            if (read.Validate() is string why) throw new System.IO.InvalidDataException("A saved dam proposal is damaged: " + why);
            return read;
        }
    }

    /// <summary>
    /// Removes the dam whose wall passes near <see cref="Point"/> (issue #394):
    /// one being built goes at once; a finished one first empties its
    /// reservoir through the bottom outlet, then the wall comes down. A dam
    /// the state keeps (<see cref="DamSession.StateOwned"/>) needs the state's
    /// permission (<see cref="Permissions.StateGrid"/>, god mode; issue #827),
    /// any other the town's <see cref="Permissions.UtilitiesRemove"/>.
    /// </summary>
    public sealed class RemoveDamCommand : ISimCommand, IWorldGovernedCommand, IValidatedCommand
    {
        public readonly float2 Point;
        public readonly float Radius;
        [Net.RulesOnly] public readonly bool Editor;

        public bool Removed { get; private set; }
        public string Reason { get; private set; }

        /// <summary>The dam was finished: its reservoir empties first.</summary>
        public bool Emptying { get; private set; }

        public bool Done => Removed || Reason != null;

        public RemoveDamCommand(float2 point, float radius = 30f) : this(point, radius, GameSession.IsScenarioEditor)
        {
        }

        public RemoveDamCommand(float2 point, float radius, bool editor)
        {
            Point = point;
            Radius = radius;
            Editor = editor;
        }

        public string Validate()
        {
            if (!math.all(math.isfinite(Point))) return "the point must be finite";
            if (!(Radius >= 0f && Radius <= 1_000f)) return $"radius {Radius} is out of 0..1000";
            return null;
        }

        /// <summary>By the owner of the very dam <see cref="Apply"/> would remove (issue #827): the same search, with nothing between them.</summary>
        public string PermissionIn(EntityManager em)
        {
            Dam dam = DamSession.At(Point, Radius);
            return DamDesign.RemovePermission(dam != null && DamSession.StateOwned(dam), Editor);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!DamSession.Remove(Point, Radius, out Dam dam))
            {
                Reason = Translations.Mark("No dam there.");
                return;
            }

            Removed = true;
            Emptying = dam.Stage == DamStage.Emptying;
        }
    }

    /// <summary>
    /// Sets how the dam whose wall passes near <see cref="Point"/> is
    /// operated (issue #395): any of the mode, the manual release, one
    /// month's target level (or all months'), the order of purposes when
    /// water is short, and the share of power made below the target. Unset
    /// fields keep what the dam has. A dam the state keeps needs the state's
    /// permission (<see cref="Permissions.StateGrid"/>); the municipality's
    /// <see cref="Permissions.UtilitiesBuild"/>.
    /// </summary>
    public sealed class SetDamRulesCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly float2 Point;
        public readonly float Radius;

        public DamMode? Mode;
        public double? ManualReleaseM3s;

        /// <summary>The month (1 to 12) whose target to set, 0 for every month; with <see cref="TargetPermille"/>.</summary>
        public int TargetMonth;
        public int? TargetPermille;

        public DamPurpose[] Order;
        public int? PowerBelowTargetPermille;

        /// <summary>How a gated spillway's gates are worked (issue #584): by the rule curve, or opened ahead of a flood. Refused on a dam without gates.</summary>
        public DamGateMode? GateMode;

        public bool Done { get; private set; }
        public string Reason { get; private set; }

        /// <summary>The dam changed, 0 when refused.</summary>
        public int DamId { get; private set; }

        /// <summary>The dam by id instead of by its wall (the console), 0 for the wall near <see cref="Point"/>.</summary>
        public readonly int Id;

        public SetDamRulesCommand(float2 point, float radius = 30f)
        {
            Point = point;
            Radius = radius;
        }

        public SetDamRulesCommand(int id)
        {
            Id = id;
        }

        Dam Target() => Id != 0 ? DamSession.Current?.Get(Id) : DamSession.At(Point, Radius);

        public string PermissionIn(EntityManager em)
        {
            Dam dam = Target();
            return dam != null && DamSession.StateOwned(dam) ? Permissions.StateGrid : Permissions.UtilitiesBuild;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            Dam dam = Target();
            if (dam == null)
            {
                Reason = Translations.Mark("No dam there.");
                return;
            }

            DamSafety safety = null;
            if (GateMode is DamGateMode gates)
            {
                safety = dam.Safety ?? DamSafetySession.Current?.Of(dam.Id);
                if (gates != DamGateMode.RuleCurve && gates != DamGateMode.AheadOfFlood)
                {
                    Reason = Translations.Mark("No such way of working the gates.");
                    return;
                }

                if (safety == null || !safety.Gated)
                {
                    Reason = Translations.Mark("This dam's spillway has no gates.");
                    return;
                }
            }

            if (Order != null && !dam.Rules.SetOrder(Order))
            {
                Reason = Translations.Mark("Give each purpose once: drinking water, minimum flow, irrigation, power.");
                return;
            }

            if (TargetPermille is int target)
            {
                if (TargetMonth < 0 || TargetMonth > 12)
                {
                    Reason = Translations.Mark("A month is 1 to 12.");
                    return;
                }

                if (TargetMonth == 0) dam.Rules.SetTargets(target);
                else dam.Rules.SetTarget(TargetMonth, target);
            }

            if (Mode is DamMode mode) dam.Rules.Mode = mode;
            if (ManualReleaseM3s is double release) dam.Rules.ManualReleaseM3s = math.max(0, release);
            if (PowerBelowTargetPermille is int power) dam.Rules.PowerBelowTargetPermille = math.clamp(power, 0, 1000);
            if (GateMode is DamGateMode gateMode && safety != null) safety.GateMode = gateMode;
            DamId = dam.Id;
        }
    }

    /// <summary>
    /// Chooses the site of the new village for the people the reservoir of the dam whose wall passes near
    /// <see cref="Point"/> puts out (issue #583, <see cref="DamClearing.ChooseVillage"/>): above its full level,
    /// within 6 km of the wall. The street, the zoning and the homes follow as one project paid with the dam, and
    /// the resettled move in first. Only a dam started in a game; chosen again until its homes are started.
    /// </summary>
    public sealed class ChooseDamVillageCommand : ISimCommand, IWorldGovernedCommand, IValidatedCommand
    {
        public readonly float2 Point;
        public readonly float Radius;
        public readonly float2 Site;

        public bool Done { get; private set; }
        public string Reason { get; private set; }

        public ChooseDamVillageCommand(float2 point, float2 site, float radius = 40f)
        {
            Point = point;
            Site = site;
            Radius = radius;
        }

        public string Validate()
        {
            if (!math.all(math.isfinite(Point)) || !math.all(math.isfinite(Site))) return "points must be finite";
            if (!(Radius >= 0f && Radius <= 1_000f)) return $"radius {Radius} is out of 0..1000";
            return null;
        }

        public string PermissionIn(EntityManager em)
        {
            Dam dam = DamSession.At(Point, Radius);
            return dam != null && DamSession.StateOwned(dam) ? Permissions.StateGrid : Permissions.UtilitiesBuild;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            Dam dam = DamSession.At(Point, Radius);
            Reason = dam == null ? Translations.Mark("No dam there.") : DamClearing.ChooseVillage(entityManager, dam, Site);
        }
    }
}
