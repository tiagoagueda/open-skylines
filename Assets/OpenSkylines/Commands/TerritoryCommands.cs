using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Redraws the municipal boundary within a radius: the cells become the
    /// governed municipality (<see cref="TerritorySet.Governed"/>), a
    /// neighbour's (2 to 254) or no municipality's (0). Only the scenario
    /// editor may: in a game the boundary is the law's. Changes save with the
    /// scenario or game as layer overrides, like the land-use plan.
    /// </summary>
    public sealed class PaintTerritoryCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 1f, MaxRadius);

        public const float MaxRadius = 2_000f;

        public readonly float2 Centre;
        public readonly float Radius;
        public readonly byte Value;

        /// <summary>Whether it was made in the scenario editor, captured when the command was made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        /// <summary>Territory cells changed; -1 when refused.</summary>
        public int CellsChanged { get; private set; }

        public PaintTerritoryCommand(float2 centre, float radius, byte value)
            : this(centre, radius, value, GameSession.IsScenarioEditor)
        {
        }

        public PaintTerritoryCommand(float2 centre, float radius, byte value, bool inScenarioEditor)
        {
            Centre = centre;
            Radius = math.clamp(radius, 1f, MaxRadius);
            Value = value;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                CellsChanged = -1;
                return;
            }

            CellsChanged = TerritoryLayer.Paint(MapSession.Current, Centre, Radius, Value, InScenarioEditor);
        }
    }

    /// <summary>
    /// A neighbouring municipality comes to be governed, or goes back to a
    /// mayor the game does not simulate (issue #305,
    /// <see cref="NeighbourSet.Govern"/>, <see cref="NeighbourSet.Release"/>):
    /// governed, its land is simulated in full (its roads carry agents, it can
    /// be planned and zoned) and its trade region is retired; released, it is
    /// summed again from <see cref="Population"/> and <see cref="Jobs"/> when
    /// given (else the figures it had when taken over). The scenario editor
    /// and the console issue it, and multiplayer will (a player governing a
    /// neighbour as a municipality of its own). In a game the governed way to
    /// take land over is politics: <see cref="AnnexTerritoryCommand"/> and
    /// <see cref="MergeNeighbourCommand"/> (issue #337), which make the land
    /// the governed municipality's own.
    /// </summary>
    public sealed class GovernNeighbourCommand : ISimCommand
    {
        public readonly byte Neighbour;
        public readonly bool Govern;
        public readonly int Population;
        public readonly int Jobs;

        /// <summary>Whether it changed anything: false without a map, for an unknown neighbour, or one already so.</summary>
        public bool Changed { get; private set; }

        /// <summary>Governing: the people of its record who moved into homes on its land (issue #576).</summary>
        public int Settled { get; private set; }

        /// <summary>Governing: the jobs of its record that firms opened on its land took (issue #576).</summary>
        public int FirmJobs { get; private set; }

        public GovernNeighbourCommand(byte neighbour, bool govern, int population = -1, int jobs = -1)
        {
            Neighbour = neighbour;
            Govern = govern;
            Population = population;
            Jobs = jobs;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TerrainMap map = MapSession.Current;
            Changed = false;
            if (map == null || !TerritorySet.IsNeighbour(Neighbour))
            {
                return;
            }

            SimClock clock;
            using (EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                if (q.CalculateEntityCount() != 1)
                {
                    return;
                }

                clock = q.GetSingleton<SimClock>();
            }

            NeighbourSet neighbours = NeighbourSession.For(map, map.Territory, clock.WorldSeed);
            NeighbourMunicipality record = neighbours.Find(Neighbour);
            if (Govern)
            {
                Changed = neighbours.Govern(Neighbour);
                if (Changed)
                {
                    // Its summed residents move into the homes standing on its land (issue #576).
                    Settled = OpenSkylines.Simulation.People.TerritorySettlement.Settle(entityManager, map, Neighbour, record.Population, default, 0f,
                        OpenSkylines.Simulation.People.TerritorySettlement.CensusFor(map, record.Name), out _);

                    // Its summed jobs become firms on its land, through the economy's own founding (issue #576).
                    Core.Economy.EconomyWorld economy = Core.Economy.EconomySession.Current;
                    if (economy != null)
                    {
                        Municipality land = map.Territory?.Find(Neighbour);
                        var near = land != null && land.HasShape
                            ? new Core.Economy.MapPoint((int)math.round((land.MinX + land.MaxX) * 0.5), (int)math.round((land.MinZ + land.MaxZ) * 0.5))
                            : new Core.Economy.MapPoint(0, 0);
                        byte number = Neighbour;
                        FirmJobs = Core.Economy.NeighbourFirms.Found(economy, p => TerritoryLayer.At(map, new float2(p.X, p.Z)) == number, near, record.Jobs, out _);
                    }
                }
            }
            else
            {
                int population = Population, jobs = Jobs;
                if (record != null && record.Governed && population < 0)
                {
                    // Summed again: the households on its land leave the full simulation for its record (issue #576).
                    population = OpenSkylines.Simulation.People.TerritorySettlement.Unsettle(entityManager, map, Neighbour, out int counted);
                    if (jobs < 0) jobs = counted;
                }

                Changed = neighbours.Release(Neighbour, population, jobs);
            }

            if (Changed)
            {
                Core.People.CityMarkets.Neighbours = neighbours; // what migration compares with: summed neighbours only
            }
        }
    }

    /// <summary>
    /// Annexes the part of a neighbouring municipality within a radius
    /// (issue #337): its cells on the territory layer become the governed
    /// municipality's (<see cref="TerritorySet.Governed"/>), and the
    /// neighbour's residents and jobs shrink with its land
    /// (<see cref="NeighbourSet.Cede"/>; a neighbour left with no land is
    /// merged). Only land that borders the municipality can be annexed. The
    /// player's command goes through politics first (decision kind
    /// <c>annexation</c>, by the ruleset's approvals: the assembly, the
    /// state...); its approved copy (<see cref="Approved"/>, kept by saved
    /// games while the proposal is open) redraws the boundary once enacted,
    /// checking the land again. The changes are layer overrides, saved with
    /// the game like the land-use plan's.
    /// </summary>
    public sealed class AnnexTerritoryCommand : ISimCommand, IProposalPayload, IValidatedCommand, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 1f, MaxRadius);

        public const float MaxRadius = 2_000f;

        public readonly byte Neighbour;
        public readonly float2 Centre;
        public readonly float Radius;

        /// <summary>Politics approved it (the copy a proposal carries): it is carried out without asking again.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>Cells annexed: -1 when refused, 0 while it is on its way as a proposal.</summary>
        public int CellsAnnexed { get; private set; }

        /// <summary>It went to politics as a proposal and waits for its decision.</summary>
        public bool Proposed { get; private set; }

        /// <summary>Why it was refused, translated, or null.</summary>
        public string Error { get; private set; }

        public AnnexTerritoryCommand(byte neighbour, float2 centre, float radius, bool approved = false)
        {
            Neighbour = neighbour;
            Centre = centre;
            Radius = math.clamp(radius, 1f, MaxRadius);
            Approved = approved;
        }

        /// <summary>The copy politics carries out once enacted.</summary>
        public AnnexTerritoryCommand AsApproved() => new AnnexTerritoryCommand(Neighbour, Centre, Radius, approved: true);

        public void Apply(EntityManager em, ulong tick)
        {
            CellsAnnexed = -1;
            Proposed = false;
            Error = null;
            if (!TerritoryChange.TryBegin(em, Neighbour, out TerritoryChange change, out string error))
            {
                Fail(change.NowMs, error);
                return;
            }

            CategoryLayer layer = change.Layer;
            int2 lo = (int2)math.floor((Centre - Radius - layer.Map.Min) / layer.CellSize);
            int2 hi = (int2)math.ceil((Centre + Radius - layer.Map.Min) / layer.CellSize);
            List<TerritoryCell> cells = BoundaryChanges.CellsOf(change.Cell, Neighbour, change.Columns, change.Rows, lo.x, lo.y, hi.x, hi.y,
                (i, j) => math.distance(layer.CellPosition(0, i, j), Centre) <= Radius);
            if (cells.Count == 0)
            {
                Fail(change.NowMs, Translations.T("None of that land belongs to {0}.", change.NameText));
                return;
            }

            if (!BoundaryChanges.Borders(change.Cell, cells, change.Columns, change.Rows))
            {
                Fail(change.NowMs, Translations.T("Only land bordering the municipality can be annexed."));
                return;
            }

            long before = BoundaryChanges.Count(change.Cell, Neighbour, change.Columns, change.Rows);
            int residents = NeighbourSet.ShareOf(change.Record.Population, cells.Count, before);
            if (!Approved)
            {
                // The neighbour's own assembly has its say first (issue #576): on relations, and how much it would lose.
                if (!NeighbourAgrees(em, change, cells.Count, before, residents))
                {
                    Fail(change.NowMs, Translations.T("{0}'s assembly votes against giving up that land.", change.NameText));
                    return;
                }

                var at = new Core.Economy.MapPoint((int)math.round(Centre.x), (int)math.round(Centre.y));
                ProposalRequest request = PlayerRequests.Annexation(CommandSponsor.Of(this), change.Name, Neighbour,
                    BoundaryChanges.Hectares(cells.Count, layer.CellSize), residents, at, (int)math.ceil(Radius), AsApproved());
                if (!PoliticsSession.Gate(request, out _))
                {
                    CellsAnnexed = 0;
                    Proposed = true;
                    return;
                }
            }

            // The residents of the annexed land move into its homes before it changes hands (issue #576).
            if (!change.Record.Governed)
            {
                TerrainMap annexMap = MapSession.Current;
                OpenSkylines.Simulation.People.TerritorySettlement.Settle(em, annexMap, Neighbour, residents, Centre, Radius,
                    OpenSkylines.Simulation.People.TerritorySettlement.CensusFor(annexMap, change.Record.Name), out _);
            }
            change.Redraw(cells);
            if (cells.Count >= before)
            {
                change.Neighbours.Merge(Neighbour);
            }
            else
            {
                change.Neighbours.Cede(Neighbour, cells.Count, before);
            }

            Core.People.CityMarkets.Neighbours = change.Neighbours;
            CellsAnnexed = cells.Count;
            NotificationFeed.Post(change.NowMs, NotificationArea.Planning, Importance.Notable,
                Translations.T("The municipality annexed {0} of {1}", Core.Setup.DisplayUnits.Area(BoundaryChanges.Hectares(cells.Count, layer.CellSize) * 10_000), change.NameText),
                Translations.T("About {0} residents live there now.", residents), new float3(Centre.x, 0f, Centre.y), "territory");
        }

        void Fail(long nowMs, string error)
        {
            Error = error;
            NotificationFeed.Post(nowMs, NotificationArea.Planning, Importance.Info, Translations.T("Not annexed"), error, null, "territory");
        }

        /// <summary>The neighbour's assembly's vote on ceding land (<see cref="BoundaryVotes.AgreesToCede"/>); a governed neighbour's players decide in politics instead.</summary>
        internal static bool NeighbourAgrees(EntityManager em, TerritoryChange change, long cells, long before, int residents)
        {
            if (change.Record == null || change.Record.Governed) return true;
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            uint seed = q.TryGetSingleton(out SimClock clock) ? clock.WorldSeed : 0u;
            int relations = AgreementSession.Of(change.Map)?.Relations(change.Record.Number) ?? 50;
            return BoundaryVotes.AgreesToCede(seed, change.Record.Number, Core.Calendar.GameCalendar.DayNumber(change.NowMs), relations, cells, before, residents);
        }

        // Kept in saved games while its proposal is open.
        public string PayloadId => "territory.annex";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Neighbour);
            o.Write(Centre.x);
            o.Write(Centre.y);
            o.Write(Radius);
        }

        [ProposalPayloadReader("territory.annex")]
        static AnnexTerritoryCommand ReadPayload(BinaryReader i) =>
            new AnnexTerritoryCommand(i.ReadByte(), new float2(i.ReadSingle(), i.ReadSingle()), i.ReadSingle(), approved: true);
    }

    /// <summary>
    /// Merges a whole neighbouring municipality into the governed one (issue
    /// #337): every cell of its land on the territory layer becomes the
    /// governed municipality's, and it leaves the neighbours
    /// (<see cref="NeighbourSet.Merge"/>): no summed figures, trade region or
    /// background traffic of its own any more; its land is simulated in full.
    /// Only a neighbour that borders the municipality. The player's command
    /// goes through politics first (decision kind <c>merger</c>); its approved
    /// copy, or the proposal's effect when a save could not bring the copy
    /// back, carries it out once enacted.
    /// </summary>
    public sealed class MergeNeighbourCommand : ISimCommand, IProposalPayload, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly byte Neighbour;

        /// <summary>Politics approved it (the copy a proposal carries).</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>Cells that became the municipality's: -1 when refused, 0 while it is on its way as a proposal.</summary>
        public int CellsMerged { get; private set; }

        /// <summary>It went to politics as a proposal and waits for its decision.</summary>
        public bool Proposed { get; private set; }

        /// <summary>Why it was refused, translated, or null.</summary>
        public string Error { get; private set; }

        public MergeNeighbourCommand(byte neighbour, bool approved = false)
        {
            Neighbour = neighbour;
            Approved = approved;
        }

        /// <summary>The copy politics carries out once enacted.</summary>
        public MergeNeighbourCommand AsApproved() => new MergeNeighbourCommand(Neighbour, approved: true);

        public void Apply(EntityManager em, ulong tick)
        {
            CellsMerged = -1;
            Proposed = false;
            Error = null;
            if (!TerritoryChange.TryBegin(em, Neighbour, out TerritoryChange change, out string error))
            {
                Fail(change.NowMs, error);
                return;
            }

            List<TerritoryCell> cells = BoundaryChanges.CellsOf(change.Cell, Neighbour, change.Columns, change.Rows, 0, 0, change.Columns - 1, change.Rows - 1);
            if (cells.Count > 0 && !BoundaryChanges.Borders(change.Cell, cells, change.Columns, change.Rows))
            {
                Fail(change.NowMs, Translations.T("Only a neighbour bordering the municipality can merge with it."));
                return;
            }

            int residents = change.Record.Population;
            if (!Approved)
            {
                if (!AnnexTerritoryCommand.NeighbourAgrees(em, change, 1, 4, residents / 4)) // a union, not a loss: weighed as a quarter of its land and people
                {
                    Fail(change.NowMs, Translations.T("{0}'s assembly votes against merging.", change.NameText));
                    return;
                }

                if (!PoliticsSession.Gate(PlayerRequests.Merger(CommandSponsor.Of(this), change.Name, Neighbour, residents, AsApproved()), out _))
                {
                    CellsMerged = 0;
                    Proposed = true;
                    return;
                }
            }

            if (!change.Record.Governed)
            {
                // Its residents move into the homes on its land before it becomes the municipality's (issue #576); a governed one's already live there.
                TerrainMap mergeMap = MapSession.Current;
                OpenSkylines.Simulation.People.TerritorySettlement.Settle(em, mergeMap, Neighbour, residents, default, 0f,
                    OpenSkylines.Simulation.People.TerritorySettlement.CensusFor(mergeMap, change.Record.Name), out _);
            }

            change.Redraw(cells);
            change.Neighbours.Merge(Neighbour);
            Core.People.CityMarkets.Neighbours = change.Neighbours;
            CellsMerged = cells.Count;
            NotificationFeed.Post(change.NowMs, NotificationArea.Planning, Importance.Notable,
                Translations.T("The municipality merged with {0}", change.NameText),
                Translations.T("Its land is the municipality's now; about {0} residents lived there.", residents), null, "territory");
        }

        void Fail(long nowMs, string error)
        {
            Error = error;
            NotificationFeed.Post(nowMs, NotificationArea.Planning, Importance.Info, Translations.T("No merger"), error, null, "territory");
        }

        // Kept in saved games while its proposal is open.
        public string PayloadId => "territory.merge";

        public void WritePayload(BinaryWriter o) => o.Write(Neighbour);

        [ProposalPayloadReader("territory.merge")]
        static MergeNeighbourCommand ReadPayload(BinaryReader i) => new MergeNeighbourCommand(i.ReadByte(), approved: true);
    }

    /// <summary>What annexation and merger both need: the map's territory layer at its finest level, the neighbours and the neighbour's record.</summary>
    struct TerritoryChange
    {
        public TerrainMap Map;
        public CategoryLayer Layer;
        public NeighbourSet Neighbours;
        public NeighbourMunicipality Record;
        public Func<int, int, byte> Cell;
        public int Columns;
        public int Rows;
        public long NowMs;

        /// <summary>The neighbour's name for a proposal's title: its own (not translated), or words for an unnamed one.</summary>
        public object Name;

        /// <summary>The same, as text in the player's language.</summary>
        public string NameText => Name?.ToString() ?? string.Empty;

        public static bool TryBegin(EntityManager em, byte neighbour, out TerritoryChange change, out string error)
        {
            change = default;
            error = null;
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                if (q.CalculateEntityCount() != 1)
                {
                    error = Translations.T("The game has not started yet.");
                    return false;
                }

                SimClock clock = q.GetSingleton<SimClock>();
                change.NowMs = clock.CalendarMs;
                TerrainMap map = MapSession.Current;
                if (map == null)
                {
                    error = Translations.T("No map is open.");
                    return false;
                }

                change.Map = map;
                change.Layer = map.TerritoryCells;
                change.Neighbours = NeighbourSession.For(map, map.Territory, clock.WorldSeed);
            }

            change.Record = TerritorySet.IsNeighbour(neighbour) ? change.Neighbours.Find(neighbour) : null;
            if (change.Record == null || change.Layer == null)
            {
                error = Translations.T("There is no neighbour {0}.", neighbour);
                return false;
            }

            string own = TerritoryLayer.NameOf(change.Map, neighbour);
            change.Name = !string.IsNullOrEmpty(own) ? own : !string.IsNullOrEmpty(change.Record.Name) ? change.Record.Name
                : (object)new LocalText("the neighbouring municipality {0}", neighbour);
            CategoryLayer layer = change.Layer;
            change.Columns = layer.CellsX(0);
            change.Rows = layer.CellsZ(0);
            change.Cell = (i, j) => layer.Get(0, i, j);
            return true;
        }

        /// <summary>Makes the cells the governed municipality's.</summary>
        public void Redraw(List<TerritoryCell> cells)
        {
            var list = new List<int2>(cells.Count);
            foreach (TerritoryCell c in cells) list.Add(new int2(c.I, c.J));
            Layer.SetCells(list, TerritorySet.Governed);
        }
    }
}
