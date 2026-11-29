using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Paints a zone (or removes zoning, with a null id) within a radius. Only
    /// cells where the land-use plan allows the zone change, and in a game
    /// only inside the governed municipality.
    /// </summary>
    public sealed class PaintZoneCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 1f, MaxRadius);

        public const float MaxRadius = 1000f;

        public readonly float2 Centre;
        public readonly float Radius;

        /// <summary>Zone id from the ruleset, or null to remove zoning.</summary>
        public readonly string ZoneId;

        /// <summary>Cells changed when applied; -1 when the zone id is unknown, -2 when the scenario has not unlocked it yet.</summary>
        public int CellsChanged { get; private set; }

        /// <summary>Whether it was made in the scenario editor (which may zone outside the municipality), captured when the command was made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        public PaintZoneCommand(float2 centre, float radius, string zoneId)
            : this(centre, radius, zoneId, GameSession.IsScenarioEditor)
        {
        }

        public PaintZoneCommand(float2 centre, float radius, string zoneId, bool inScenarioEditor)
        {
            Centre = centre;
            Radius = math.clamp(radius, 1f, MaxRadius);
            ZoneId = zoneId;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            ZoneRules zone = null;
            if (ZoneId != null && (zone = ZoneCatalog.Find(ZoneId)) == null)
            {
                CellsChanged = -1;
                Reason = Translations.Mark("The rules have no such zone.");
                return;
            }

            if (zone != null && !Core.Rules.RulesStateAccess.IsUnlocked(entityManager, Core.Rules.Features.ZonePrefix + zone.Id))
            {
                CellsChanged = -2;
                Reason = Translations.Mark("The scenario has not unlocked this zone yet.");
                return;
            }

            CellsChanged = ZoningMap.Paint(MapSession.Current, Centre, Radius, zone, InScenarioEditor);
            if (CellsChanged == 0)
            {
                Reason = !TerritoryLayer.MayPlan(MapSession.Current, Centre, InScenarioEditor)
                    ? Translations.Mark("Outside the city's boundary.")
                    : ZoningMap.Refusal(MapSession.Current, zone, Centre);
            }
        }

        /// <summary>
        /// When nothing was zoned, why not (English, marked for translation):
        /// no such zone, one the scenario still locks, or, at the brush's centre,
        /// the city's boundary, a protected area or the land-use plan. Null when
        /// something changed or there was nothing to change.
        /// </summary>
        public string Reason { get; private set; }
    }

    /// <summary>
    /// Zones an area at once (issue #687), or removes its zoning with a null
    /// id: a rectangle from <see cref="A"/> to <see cref="B"/>, a strip along
    /// the road at <see cref="A"/> out to <see cref="Depth"/> metres (the side
    /// A is on, both from the carriageway), or the closed block around A. Which
    /// cells that is comes from the roads and water when it applies
    /// (<see cref="ZoneAreas"/>); each cell then follows the rules the brush
    /// follows (<see cref="ZoningMap.Allowed"/>, the city's boundary).
    /// </summary>
    public sealed class ZoneAreaCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits the tool keeps to, checked again for a peer's copy (issue #500).</summary>
        public string Validate() => CommandLimits.First(
            Shape == ZoneShape.Rectangle || Shape == ZoneShape.Strip || Shape == ZoneShape.Fill ? null : $"Shape {(int)Shape} is not an area",
            CommandLimits.Range("Depth", Depth, ZoneSelection.MinDepth, ZoneSelection.MaxDepth),
            Shape != ZoneShape.Rectangle ? null : CommandLimits.First(
                CommandLimits.Range("width", math.abs(B.x - A.x), 0f, AreaSelection.MaxSide + 0.5f),
                CommandLimits.Range("depth of the rectangle", math.abs(B.y - A.y), 0f, AreaSelection.MaxSide + 0.5f)));

        public readonly ZoneShape Shape;

        /// <summary>A corner of the rectangle, or the point on the road or in the block.</summary>
        public readonly float2 A;

        /// <summary>The rectangle's other corner; unused otherwise.</summary>
        public readonly float2 B;

        /// <summary>A strip's depth beyond the road's edge, metres.</summary>
        public readonly float Depth;

        /// <summary>Zone id from the ruleset, or null to remove zoning.</summary>
        public readonly string ZoneId;

        /// <summary>Whether it was made in the scenario editor, captured when the command was made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        /// <summary>Cells changed when applied; -1 when the zone id is unknown, -2 when the scenario has not unlocked it yet.</summary>
        public int CellsChanged { get; private set; }

        /// <summary>Why nothing was zoned (English, marked for translation), or null.</summary>
        public string Reason { get; private set; }

        public ZoneAreaCommand(ZoneShape shape, float2 a, float2 b, float depth, string zoneId)
            : this(shape, a, b, depth, zoneId, GameSession.IsScenarioEditor)
        {
        }

        public ZoneAreaCommand(ZoneShape shape, float2 a, float2 b, float depth, string zoneId, bool inScenarioEditor)
        {
            Shape = shape;
            A = a;
            B = shape == ZoneShape.Rectangle ? math.clamp(b, a - AreaSelection.MaxSide, a + AreaSelection.MaxSide) : a;
            Depth = math.clamp(depth, ZoneSelection.MinDepth, ZoneSelection.MaxDepth);
            ZoneId = zoneId;
            InScenarioEditor = inScenarioEditor;
        }

        public static ZoneAreaCommand Rectangle(float2 from, float2 to, string zoneId) =>
            new ZoneAreaCommand(ZoneShape.Rectangle, from, to, ZoneSelection.DefaultDepth, zoneId);

        public static ZoneAreaCommand Strip(float2 point, float depth, string zoneId) =>
            new ZoneAreaCommand(ZoneShape.Strip, point, point, depth, zoneId);

        public static ZoneAreaCommand Fill(float2 point, string zoneId) =>
            new ZoneAreaCommand(ZoneShape.Fill, point, point, ZoneSelection.DefaultDepth, zoneId);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            ZoneRules zone = null;
            if (ZoneId != null && (zone = ZoneCatalog.Find(ZoneId)) == null)
            {
                CellsChanged = -1;
                Reason = Translations.Mark("The rules have no such zone.");
                return;
            }

            if (zone != null && !Core.Rules.RulesStateAccess.IsUnlocked(entityManager, Core.Rules.Features.ZonePrefix + zone.Id))
            {
                CellsChanged = -2;
                Reason = Translations.Mark("The scenario has not unlocked this zone yet.");
                return;
            }

            TerrainMap map = MapSession.Current;
            var areas = new ZoneAreas(PlotService.RoadsOverride ?? new EcsRoadFrontage(entityManager));
            var cells = new List<int2>();
            Reason = areas.Select(map, Shape, A, B, Depth, cells);
            if (Reason != null)
            {
                return;
            }

            byte value = zone == null ? ZoningMap.NotZoned : (byte)(zone.Index + 1);
            var allowed = new List<int2>(cells.Count);
            bool refused = false;
            float2 refusedAt = A;
            foreach (int2 cell in cells)
            {
                float2 at = map.Zoning.CellPosition(0, cell.x, cell.y);
                if (ZoningMap.Allowed(map, zone, at) && TerritoryLayer.MayPlan(map, at, InScenarioEditor))
                {
                    allowed.Add(cell);
                }
                else if (!refused)
                {
                    refused = true;
                    refusedAt = at;
                }
            }

            CellsChanged = map.Zoning.SetCells(allowed, value);
            if (CellsChanged == 0 && refused && allowed.Count == 0)
            {
                Reason = !TerritoryLayer.MayPlan(map, refusedAt, InScenarioEditor)
                    ? Translations.Mark("Outside the city's boundary.")
                    : ZoningMap.Refusal(map, zone, refusedAt);
            }
        }
    }

    /// <summary>
    /// The cells an area command takes, from the roads and water as they are
    /// (issue #687): what <see cref="ZoneAreaCommand"/> zones and the zoning
    /// tool previews. Keeps what the roads cover until they change.
    /// </summary>
    public sealed class ZoneAreas
    {
        /// <summary>Roads are cut into straight pieces about this long, metres.</summary>
        const float Piece = 4f;

        readonly IRoadFrontageSource m_Roads;
        readonly List<RoadEdge> m_Edges = new List<RoadEdge>();
        readonly HashSet<int> m_Covered = new HashSet<int>();
        uint m_Version;
        bool m_Collected, m_CoverBuilt;

        public ZoneAreas(IRoadFrontageSource roads) => m_Roads = roads;

        public static ZoneGrid GridOf(TerrainMap map)
        {
            CategoryLayer zoning = map.Zoning;
            return new ZoneGrid(map.Definition.Min.x, map.Definition.Min.y, zoning.CellSize, zoning.CellsX(0), zoning.CellsZ(0));
        }

        void Refresh()
        {
            if (m_Collected && m_Version == m_Roads.Version) return;
            m_Version = m_Roads.Version;
            m_Collected = true;
            m_CoverBuilt = false;
            m_Edges.Clear();
            m_Roads.CollectEdges(m_Edges);
            m_Edges.Sort((a, b) => a.Key.CompareTo(b.Key));
        }

        static List<(float X, float Z)> LineOf(in RoadEdge edge)
        {
            int pieces = math.clamp((int)math.ceil(edge.Curve.Length() / Piece), 1, 2000);
            var line = new List<(float X, float Z)>(pieces + 1);
            for (int k = 0; k <= pieces; k++)
            {
                float3 p = edge.Curve.Position(k / (float)pieces);
                line.Add((p.x, p.z));
            }

            return line;
        }

        /// <summary>
        /// The road a strip at <paramref name="point"/> runs along: the one whose
        /// edge is nearest, within <paramref name="depth"/> of it. Gives its key
        /// and the side the point is on (+1 right, -1 left, 0 on the road).
        /// </summary>
        public bool StripAt(float2 point, float depth, out RoadEdge edge, out int side)
        {
            Refresh();
            edge = default;
            side = 0;
            float best = float.MaxValue;
            foreach (RoadEdge candidate in m_Edges)
            {
                // The curve lies within its control points: far roads cost four comparisons.
                float reach = candidate.HalfWidth + depth;
                Bezier3 c = candidate.Curve;
                float2 lo = math.min(math.min(c.A.xz, c.B.xz), math.min(c.C.xz, c.D.xz)) - reach;
                float2 hi = math.max(math.max(c.A.xz, c.B.xz), math.max(c.C.xz, c.D.xz)) + reach;
                if (math.any(point < lo) || math.any(point > hi)) continue;

                int at = ZoneSelection.SideAt(LineOf(candidate), point.x, point.y, candidate.HalfWidth, out float distance);
                float beyondEdge = distance - candidate.HalfWidth;
                if (beyondEdge > depth || beyondEdge >= best) continue;
                best = beyondEdge;
                edge = candidate;
                side = at;
            }

            return best < float.MaxValue;
        }

        /// <summary>
        /// Adds the cells of an area to <paramref name="cells"/>. Returns why
        /// there are none (English, marked for translation), or null.
        /// </summary>
        public string Select(TerrainMap map, ZoneShape shape, float2 a, float2 b, float depth, List<int2> cells)
        {
            cells.Clear();
            ZoneGrid grid = GridOf(map);
            List<(int X, int Z)> found;
            switch (shape)
            {
                case ZoneShape.Rectangle:
                {
                    AreaSelection area = AreaSelection.Drag(a.x, a.y, b.x, b.y);
                    found = ZoneSelection.Rectangle(grid, area.MinX, area.MinZ, area.MaxX, area.MaxZ);
                    break;
                }

                case ZoneShape.Strip:
                {
                    if (!StripAt(a, depth, out RoadEdge edge, out int side))
                    {
                        return Translations.Mark("Point at a road, or beside one, to zone along it.");
                    }

                    found = ZoneSelection.Strip(grid, LineOf(edge), edge.HalfWidth, depth, side);
                    break;
                }

                case ZoneShape.Fill:
                {
                    Refresh();
                    if (!m_CoverBuilt)
                    {
                        m_Covered.Clear();
                        foreach (RoadEdge edge in m_Edges)
                        {
                            ZoneSelection.Cover(grid, LineOf(edge), edge.HalfWidth, m_Covered);
                        }

                        m_CoverBuilt = true;
                    }

                    found = new List<(int X, int Z)>();
                    (int x, int z) = grid.CellAt(a.x, a.y);
                    ZoneFillResult result = ZoneSelection.Fill(grid, x, z, (i, j) => m_Covered.Contains(grid.Index(i, j)),
                        (i, j) => map.IsWater(map.Zoning.CellPosition(0, i, j)), found);
                    if (result == ZoneFillResult.NotInABlock) return Translations.Mark("Point inside a block, off the roads and the water.");
                    if (result == ZoneFillResult.NotEnclosed) return Translations.Mark("This land is not closed in by roads and water, or it is too large to fill.");
                    break;
                }

                default:
                    return null;
            }

            foreach ((int x, int z) in found)
            {
                cells.Add(new int2(x, z));
            }

            return null;
        }
    }

    /// <summary>
    /// Changes the land-use plan within a radius of one point or along a brush
    /// stroke (several points). In a game only a political decision may do
    /// this (<see cref="PlanAuthority.Politics"/>); the scenario editor may
    /// always. A player's request (<see cref="PlanAuthority.Player"/>, the
    /// land-use plan tool) goes through politics first where the ruleset says
    /// (decision kind <c>land_use_plan_change</c>): it becomes a proposal
    /// (<see cref="Proposed"/>) and its approved copy changes the plan once
    /// enacted. Zoning the new plan no longer allows is cleared; standing
    /// buildings stay. What the changed cells were is kept in
    /// <see cref="Before"/>, for undo (<see cref="RestoreLandUsePlanCommand"/>).
    /// </summary>
    public sealed class ChangeLandUsePlanCommand : ISimCommand, IProposalPayload, IValidatedCommand, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(Centres == null || Centres.Length == 0 ? "Centres is empty" : null, CommandLimits.Count("Centres", Centres, 10_000), CommandLimits.Range("Radius", Radius, 1f, PaintZoneCommand.MaxRadius));

        public readonly float2 Centre;

        /// <summary>The brush stroke: every point painted around (<see cref="Centre"/> is the first).</summary>
        public readonly float2[] Centres;

        public readonly float Radius;
        public readonly LandUse Use;
        [Net.RulesOnly(PlanAuthority.Player)] public readonly PlanAuthority Authority;

        /// <summary>Whether the change was made in the scenario editor, captured when the command was made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        /// <summary>Plan cells changed; -1 when the change was refused.</summary>
        public int CellsChanged { get; private set; }

        /// <summary>Politics took it as a proposal: nothing changed yet.</summary>
        public bool Proposed { get; private set; }

        /// <summary>English, shown to the player when it was proposed or refused; null otherwise.</summary>
        public string Reason { get; private set; }

        /// <summary>It has been applied (whatever came of it).</summary>
        public bool Applied { get; private set; }

        /// <summary>What each changed cell was before, once applied.</summary>
        public IReadOnlyList<PlanCell> Before => m_Before;

        readonly List<PlanCell> m_Before = new List<PlanCell>();

        public ChangeLandUsePlanCommand(float2 centre, float radius, LandUse use, PlanAuthority authority)
            : this(centre, radius, use, authority, GameSession.IsScenarioEditor)
        {
        }

        public ChangeLandUsePlanCommand(float2 centre, float radius, LandUse use, PlanAuthority authority, bool inScenarioEditor)
            : this(new[] { centre }, radius, use, authority, inScenarioEditor)
        {
        }

        public ChangeLandUsePlanCommand(IEnumerable<float2> centres, float radius, LandUse use, PlanAuthority authority, bool inScenarioEditor)
        {
            Centres = new List<float2>(centres).ToArray();
            if (Centres.Length == 0)
            {
                throw new System.ArgumentException("A plan change needs at least one point.", nameof(centres));
            }

            Centre = Centres[0];
            Radius = math.clamp(radius, 1f, PaintZoneCommand.MaxRadius);
            Use = use;
            Authority = authority;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Applied = true;
            if (!MapSession.HasMap)
            {
                return;
            }

            TerrainMap map = MapSession.Current;
            PlanAuthority authority = Authority;
            if (Authority == PlanAuthority.Player)
            {
                if (InScenarioEditor)
                {
                    authority = PlanAuthority.ScenarioEditor;
                }
                else
                {
                    List<PlanCell> cells = LandUsePlanning.CellsToChange(map, Centres, Radius, Use, governedOnly: true);
                    if (cells.Count == 0)
                    {
                        return;
                    }

                    if (!PoliticalGate.LandUsePlanChange(map, Use, cells, AsApproved(), CommandSponsor.Of(this)))
                    {
                        Proposed = true;
                        Reason = Translations.Mark("Proposed: the plan changes once it is approved.");
                        return;
                    }

                    authority = PlanAuthority.Politics;
                }
            }

            CellsChanged = LandUsePlanning.Change(map, Centres, Radius, Use, authority, InScenarioEditor, m_Before);
            if (CellsChanged < 0)
            {
                Reason = Translations.Mark("In a game the plan changes only through politics.");
            }
        }

        /// <summary>The copy politics carries out once it approves the change.</summary>
        public ChangeLandUsePlanCommand AsApproved() => new ChangeLandUsePlanCommand(Centres, Radius, Use, PlanAuthority.Politics, InScenarioEditor);

        // Kept in saved games while its proposal is open (PoliticalGate.LandUsePlanChange).
        public string PayloadId => "landuse.change";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Centres.Length);
            foreach (float2 c in Centres)
            {
                o.Write(c.x);
                o.Write(c.y);
            }

            o.Write(Radius);
            o.Write((byte)Use);
            o.Write((byte)Authority);
            o.Write(InScenarioEditor);
        }

        [ProposalPayloadReader("landuse.change")]
        static ChangeLandUsePlanCommand ReadPayload(BinaryReader i)
        {
            var centres = new float2[global::OpenSkylines.Core.Saving.BoundedRead.Count(i, 8, what: "the zoning centres")];
            for (int k = 0; k < centres.Length; k++) centres[k] = new float2(i.ReadSingle(), i.ReadSingle());
            float radius = i.ReadSingle();
            var use = (LandUse)i.ReadByte();
            var authority = (PlanAuthority)i.ReadByte();
            return new ChangeLandUsePlanCommand(centres, radius, use, authority, i.ReadBoolean());
        }
    }

    /// <summary>
    /// Puts plan cells back to what they were: the land-use plan tool's undo.
    /// Governed like <see cref="ChangeLandUsePlanCommand"/>: free in the
    /// scenario editor, through politics in a game where the ruleset says.
    /// Zoning the change cleared does not come back.
    /// </summary>
    public sealed class RestoreLandUsePlanCommand : ISimCommand, IProposalPayload, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly PlanCell[] Cells;
        [Net.RulesOnly(PlanAuthority.Player)] public readonly PlanAuthority Authority;
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        public int CellsChanged { get; private set; }
        public bool Proposed { get; private set; }
        public string Reason { get; private set; }
        public bool Applied { get; private set; }

        public RestoreLandUsePlanCommand(IEnumerable<PlanCell> cells, PlanAuthority authority, bool inScenarioEditor)
        {
            Cells = new List<PlanCell>(cells).ToArray();
            Authority = authority;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Applied = true;
            if (!MapSession.HasMap || Cells.Length == 0)
            {
                return;
            }

            TerrainMap map = MapSession.Current;
            PlanAuthority authority = Authority;
            if (Authority == PlanAuthority.Player)
            {
                if (InScenarioEditor)
                {
                    authority = PlanAuthority.ScenarioEditor;
                }
                else if (!PoliticalGate.LandUsePlanChange(map, null, Cells, AsApproved(), CommandSponsor.Of(this)))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Proposed: the plan changes once it is approved.");
                    return;
                }
                else
                {
                    authority = PlanAuthority.Politics;
                }
            }

            CellsChanged = LandUsePlanning.Restore(map, Cells, authority, InScenarioEditor);
            if (CellsChanged < 0)
            {
                Reason = Translations.Mark("In a game the plan changes only through politics.");
            }
        }

        public RestoreLandUsePlanCommand AsApproved() => new RestoreLandUsePlanCommand(Cells, PlanAuthority.Politics, InScenarioEditor);

        public string PayloadId => "landuse.restore";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Cells.Length);
            foreach (PlanCell c in Cells)
            {
                o.Write(c.Cell.x);
                o.Write(c.Cell.y);
                o.Write((byte)c.Use);
            }

            o.Write((byte)Authority);
            o.Write(InScenarioEditor);
        }

        [ProposalPayloadReader("landuse.restore")]
        static RestoreLandUsePlanCommand ReadPayload(BinaryReader i)
        {
            var cells = new PlanCell[global::OpenSkylines.Core.Saving.BoundedRead.Count(i, 9, what: "the land-use cells")];
            for (int k = 0; k < cells.Length; k++) cells[k] = new PlanCell(new int2(i.ReadInt32(), i.ReadInt32()), (LandUse)i.ReadByte());
            var authority = (PlanAuthority)i.ReadByte();
            return new RestoreLandUsePlanCommand(cells, authority, i.ReadBoolean());
        }
    }

    /// <summary>
    /// The land-use plan changes waiting for politics: the open proposals that
    /// carry a <see cref="ChangeLandUsePlanCommand"/> or a
    /// <see cref="RestoreLandUsePlanCommand"/>, which the land-use plan tool
    /// shows striped over the plan. Read from the proposals and the plan as
    /// they are, so nothing of it is saved apart from the proposals themselves.
    /// </summary>
    public static class PendingLandUsePlan
    {
        /// <summary>Whether a proposal is an open land-use plan change.</summary>
        public static bool IsPending(Proposal p) =>
            p != null && p.IsOpen && (p.Payload is ChangeLandUsePlanCommand || p.Payload is RestoreLandUsePlanCommand);

        /// <summary>How many land-use plan changes are waiting for a decision.</summary>
        public static int Count(IEnumerable<Proposal> proposals)
        {
            int count = 0;
            if (proposals == null) return 0;
            foreach (Proposal p in proposals)
            {
                if (IsPending(p)) count++;
            }

            return count;
        }

        /// <summary>
        /// The cells the open proposals would change and the class each would
        /// get, each cell once: where proposals overlap, the newest (the last in
        /// <paramref name="proposals"/>, which are in order) wins. Cells already
        /// of the proposed class are left out.
        /// </summary>
        public static List<PlanCell> Cells(IEnumerable<Proposal> proposals, TerrainMap map)
        {
            var at = new Dictionary<int2, int>();
            var cells = new List<PlanCell>();
            if (proposals == null || map == null) return cells;

            CategoryLayer plan = map.LandUsePlan;
            void Put(PlanCell c)
            {
                if (c.Cell.x < 0 || c.Cell.y < 0 || c.Cell.x >= plan.CellsX(0) || c.Cell.y >= plan.CellsZ(0)) return;
                if (at.TryGetValue(c.Cell, out int index))
                {
                    cells[index] = c;
                }
                else
                {
                    at[c.Cell] = cells.Count;
                    cells.Add(c);
                }
            }

            foreach (Proposal p in proposals)
            {
                if (!IsPending(p)) continue;
                if (p.Payload is ChangeLandUsePlanCommand change)
                {
                    foreach (PlanCell c in LandUsePlanning.CellsToChange(map, change.Centres, change.Radius, change.Use, governedOnly: !change.InScenarioEditor)) Put(c);
                }
                else if (p.Payload is RestoreLandUsePlanCommand restore)
                {
                    foreach (PlanCell c in restore.Cells) Put(c);
                }
            }

            // Cells already of the class (or that a newer proposal puts back to what they are now) have nothing pending.
            cells.RemoveAll(c => plan.Get(0, c.Cell.x, c.Cell.y) == (byte)c.Use);
            return cells;
        }
    }

    /// <summary>
    /// Starts a building on the free plot under a point: generated from the
    /// zone's rules, placed at once, finished after its build time. Addressed
    /// by position so replays do not depend on entity ids.
    /// </summary>
    public sealed class PlaceBuildingCommand : ISimCommand
    {
        public readonly float2 Point;

        public Entity Placed { get; private set; }

        /// <summary>Why nothing was started (translatable), or null.</summary>
        public string Reason { get; private set; }

        public PlaceBuildingCommand(float2 point) => Point = point;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TerrainMap map = MapSession.Current;
            PlotLayout layout = PlotService.Get(entityManager, map);
            if (layout == null)
            {
                return;
            }

            int index = layout.PlotAt(Point);
            if (index < PlotService.OccupiedCount)
            {
                Reason = Translations.Mark("There is no free plot there.");
                return;
            }

            using EntityQuery query = entityManager.CreateEntityQuery(typeof(SimClock));
            SimClock clock = query.GetSingleton<SimClock>();
            Placed = BuildingPlacement.Place(entityManager, layout.Plots[index], clock, map);
        }
    }

    /// <summary>
    /// Starts demolishing the building or building site under a point (it
    /// comes down over real time; see BuildingPlacement.Demolish). In a game a
    /// protected historic building (<see cref="ExpropriationOps.IsProtectedHeritage"/>)
    /// first goes to politics (<c>heritage_demolition</c>, issue #324) and
    /// costs <see cref="HeritageDemolition.CostCents"/> besides; its approved
    /// copy pulls it down once enacted. God mode skips the vote; the scenario
    /// editor neither votes nor pays.
    /// </summary>
    public sealed class DemolishBuildingCommand : ISimCommand, IProposalPayload, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly float2 Point;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Politics approved pulling down a protected building (the copy carried out once enacted).</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>The protected building's persistent id the approval was for; 0 otherwise.</summary>
        public readonly ulong BuildingId;

        public bool Removed { get; private set; }

        /// <summary>Politics took it as a proposal: nothing comes down until it is approved.</summary>
        public bool Proposed { get; private set; }

        /// <summary>Why it was refused or proposed (English, marked), or null.</summary>
        public string Reason { get; private set; }

        /// <summary>What pulling down a protected building cost, cents (0 for any other).</summary>
        public long CostCents { get; private set; }

        public DemolishBuildingCommand(float2 point) : this(point, GameSession.IsScenarioEditor)
        {
        }

        public DemolishBuildingCommand(float2 point, bool editor, bool approved = false, ulong buildingId = 0)
        {
            Point = point;
            Editor = editor;
            Approved = approved;
            BuildingId = buildingId;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!ExpropriationOps.HeritageGate(entityManager, this, out long cost, out bool proposed, out string reason))
            {
                Proposed = proposed;
                Reason = reason;
                ExpropriationOps.Tell(entityManager, reason);
                return;
            }

            Removed = BuildingPlacement.Demolish(entityManager, Point);
            if (!Removed) Reason = Translations.Mark("There is no building to demolish there.");   // issue #632
            if (Removed && cost > 0) CostCents = ExpropriationOps.PayHeritageDemolition(cost);
        }

        /// <summary>The copy politics carries out once it approves pulling down the protected building <paramref name="buildingId"/>.</summary>
        public DemolishBuildingCommand AsApproved(ulong buildingId) => new DemolishBuildingCommand(Point, Editor, approved: true, buildingId: buildingId);

        // Kept in saved games while its proposal is open (heritage demolition).
        public string PayloadId => "buildings.demolish";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Point.x);
            o.Write(Point.y);
            o.Write(Editor);
            o.Write(BuildingId);
        }

        [ProposalPayloadReader("buildings.demolish")]
        static DemolishBuildingCommand ReadPayload(BinaryReader i)
        {
            var point = new float2(i.ReadSingle(), i.ReadSingle());
            bool editor = i.ReadBoolean();
            return new DemolishBuildingCommand(point, editor, approved: true, buildingId: i.ReadUInt64());
        }
    }
}

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Turns "clear ruins automatically" on or off (issue #690,
    /// <c>GameSetup.ClearRuins</c>): while on, abandoned, burnt-out and
    /// destroyed buildings are pulled down once a game day
    /// (<c>Simulation.Zoning.RuinClearanceSystem</c>).
    /// </summary>
    public sealed class SetClearRuinsCommand : ISimCommand
    {
        public readonly bool Clear;

        public SetClearRuinsCommand(bool clear) => Clear = clear;

        public void Apply(EntityManager entityManager, ulong tick) => Core.Setup.GameSetup.Current.ClearRuins = Clear;
    }

    /// <summary>
    /// Cheat and developer demo: moves every building site back in time by a
    /// random number of days up to a maximum (one seeded stream), so some
    /// finish at once and the rest are part-built. Construction otherwise
    /// always takes its real time. Demolition sites move too, after the
    /// building sites, so a demo shows every stage of both.
    /// </summary>
    public sealed class AdvanceConstructionCommand : ISimCommand
    {
        public const uint Stream = 0x7A0E1003u;

        public readonly int MaxDays;

        public int SitesMoved { get; private set; }

        public AdvanceConstructionCommand(int maxDays) => MaxDays = maxDays;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            using EntityQuery clockQuery = entityManager.CreateEntityQuery(typeof(SimClock));
            if (!clockQuery.TryGetSingleton(out SimClock clock) || MaxDays <= 0) return;

            using EntityQuery query = entityManager.CreateEntityQuery(typeof(Building), typeof(UnderConstruction));
            using var entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
            var order = new System.Collections.Generic.List<(ulong key, Entity entity)>();
            foreach (Entity e in entities) order.Add((entityManager.GetComponentData<Building>(e).PlotKey, e));
            order.Sort((a, b) => a.key.CompareTo(b.key));

            Random random = SimRandom.ForTick(clock.WorldSeed, Stream, tick);
            foreach (var (_, e) in order)
            {
                UnderConstruction site = entityManager.GetComponentData<UnderConstruction>(e);
                long shift = random.NextInt(0, MaxDays + 1) * Core.Calendar.GameCalendar.MsPerDay;
                site.StartMs -= shift;
                site.EndMs -= shift;
                entityManager.SetComponentData(e, site);
                SitesMoved++;
            }

            using EntityQuery demolitions = entityManager.CreateEntityQuery(typeof(Building), typeof(UnderDemolition));
            using var doomed = demolitions.ToEntityArray(Unity.Collections.Allocator.Temp);
            order.Clear();
            foreach (Entity e in doomed) order.Add((entityManager.GetComponentData<Building>(e).PlotKey, e));
            order.Sort((a, b) => a.key.CompareTo(b.key));
            foreach (var (_, e) in order)
            {
                UnderDemolition work = entityManager.GetComponentData<UnderDemolition>(e);
                long days = (work.EndMs - work.StartMs) / Core.Calendar.GameCalendar.MsPerDay;
                long shift = random.NextInt(0, (int)math.min(MaxDays, days) + 1) * Core.Calendar.GameCalendar.MsPerDay;
                work.StartMs -= shift;
                work.EndMs -= shift;
                entityManager.SetComponentData(e, work);
                SitesMoved++;
            }
        }
    }
}
