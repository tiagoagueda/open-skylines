using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Geology;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Simulation.Economy;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// A deposit's selected card (issue #614): with a mineral map mode up
    /// (geology, natural resources or resource amounts) and nothing in hand, a
    /// click on the ground shows what lies under it (in a game only what
    /// surveys found), the extraction permits over the spot, waiting or
    /// granted, with buttons to ask for one and to give one up, and, where the
    /// ground has been dug, what restoring the pit would cost each way, with
    /// buttons that do it (<see cref="RestorePitCommand"/>).
    /// <see cref="InspectTarget.Id"/> is the spot, whole metres (<see cref="IdOf"/>).
    /// </summary>
    public sealed class DepositInspector : IInspector
    {
        /// <summary>The radius a pit is restored within from the card, metres (the console's default).</summary>
        const float PitRadius = 150f;

        static readonly string[] s_Maps = { "geology", "resources", "resource-amounts" };

        // Above Instance (read while it is built).
        readonly int[] m_Confirming = new int[1];

        public static readonly DepositInspector Instance = new DepositInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        static long IdOf(float2 at) => ((long)(int)math.round(at.x) << 32) | (uint)(int)math.round(at.y);

        static float2 At(long id) => new float2((int)(id >> 32), (int)id);

        static MapPoint Point(float2 at) => new MapPoint((int)at.x, (int)at.y);

        /// <summary>What the player knows: the truth in the scenario editor and with unlimited resources, else what surveys found (as the resource amounts map).</summary>
        static ResourceView View =>
            GameSession.IsScenarioEditor || (GameSetup.Current?.Has(Cheats.UnlimitedResources) ?? false) ? ResourceView.True : ResourceView.Known;

        static ResourceDeposits Deposits =>
            MapSession.HasMap && MapGeology.Current != null ? ResourceDeposits.Of(MapGeology.Current, MapSession.Current.NumberLayers) : null;

        static bool MapUp()
        {
            foreach (HudOverlay overlay in HudRegistry.Overlays)
            {
                if (s_Maps.Contains(overlay.Id) && overlay.IsShown()) return true;
            }

            return false;
        }

        /// <summary>How much of a kind the player knows of in the cell at <paramref name="at"/>; 0 for none or not surveyed.</summary>
        static float Amount(ResourceDeposits deposits, ResourceKind kind, float2 at)
        {
            deposits.CellOf(at.x, at.y, out int i, out int j);
            if (View == ResourceView.True) return deposits.DepositsAt(kind, i, j).Length == 0 ? 0f : deposits.Remaining(kind, i, j);
            return deposits.IsSurveyed(kind, i, j) ? deposits.KnownRemaining(kind, i, j) : 0f;
        }

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (!MapSession.HasMap || float.IsInfinity(groundDistance) || groundDistance <= 0f || !MapUp()) return false;
            Vector3 hit = ray.GetPoint(groundDistance);
            float2 at = math.round(new float2(hit.x, hit.z));
            ResourceDeposits deposits = Deposits;
            bool any = ExtractionPermitSession.Current.At(Point(at)) != null;
            if (!any && deposits != null)
            {
                foreach (ResourceKind kind in ResourceDeposits.Kinds)
                {
                    if (Amount(deposits, kind, at) <= 0f) continue;
                    any = true;
                    break;
                }
            }

            if (!any) any = ExtractionPermitsView.Items().Any(i => i.Contains(Point(at)));
            if (!any) return false;
            target = new InspectTarget(Entity.Null, IdOf(at));
            // The ground itself: anything standing on it or lying along it wins.
            distance = groundDistance + 0.5f;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target) => MapSession.HasMap;

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            if (!MapSession.HasMap) return;
            float2 at = At(target.Id);
            view.Title(IconKind.Resources, Translations.T("Under the ground here"), Translations.T("At ({0}, {1})", (int)at.x, (int)at.y));
            view.GoTo(new float3(at.x, MapSession.Current.HeightAt(at), at.y));
            view.Lens("resource-amounts");
            view.Role("terrain.geology");

            ResourceDeposits deposits = Deposits;
            var wanted = new System.Collections.Generic.List<string>();
            if (deposits != null)
            {
                foreach (ResourceKind kind in ResourceDeposits.Kinds)
                {
                    float amount = Amount(deposits, kind, at);
                    if (amount <= 0f) continue;
                    string shown = ResourceDeposits.UnitOf(kind) == ResourceUnit.MegawattHours
                        ? Translations.T("{0} MWh", DisplayUnits.Number(amount, "#,0"))
                        : DisplayUnits.Mass(amount, "#,0");
                    view.Row(IconKind.Resources, Translations.T("{0}: {1} left in this {2} cell", Translations.T(GeologyUnits.Label(kind)), shown,
                        DisplayUnits.Length(deposits.Grid.CellSize)));
                    string resource = ExtractionPermits.ResourceFor(kind);
                    if (resource != null && !wanted.Contains(resource)) wanted.Add(resource);
                }
            }

            Permits(at, wanted, view);
            Pit(at, view);
        }

        /// <summary>The permits over the spot, waiting or granted, and a button for each resource here that has neither.</summary>
        void Permits(float2 at, System.Collections.Generic.List<string> wanted, InspectView view)
        {
            view.Section(IconKind.Zoning, Translations.T("Extraction permits"));
            bool listed = false;
            foreach (ExtractionPermitsView.Item item in ExtractionPermitsView.Items())
            {
                if (!item.Contains(Point(at))) continue;
                listed = true;
                view.Note(item.Text);
                if (item.PermitId != 0) view.Add(ExtractionPermitsView.GiveUpButton(item.PermitId, m_Confirming));
                if (item.Resource != null) wanted.Remove(item.Resource);
            }

            if (listed) view.Note(ExtractionPermitsView.CommonTerms());
            else view.Note(Translations.T("No permit here: no quarry, mine or well can open on this spot."));

            string refusal = ExtractionPermitsView.Refusal();
            foreach (string resource in wanted)
            {
                string r = resource;
                var ask = new Button(() => SentCommands.Send(new RequestExtractionPermitCommand(r, at)))
                {
                    text = Translations.T("Ask for a permit for {0} ({1} around)", Translations.T(ExtractionPermits.Label(r)),
                        DisplayUnits.Length(ExtractionPermits.DefaultRadiusM)),
                    tooltip = refusal,
                };
                ask.name = "permit.ask." + r;
                ask.SetEnabled(refusal == null);
                view.Add(ask);
            }

            if (wanted.Count == 0 && !listed) view.Note(Translations.T("Survey the ground to learn what could be dug here, or ask from the geology map's legend."));
        }

        /// <summary>Where the ground was dug within <see cref="PitRadius"/>: each way of restoring it, with its price, or why not.</summary>
        static void Pit(float2 at, InspectView view)
        {
            var ground = new TerrainPitGround(MapSession.Current);
            bool free = GameSession.IsScenarioEditor;
            PitRestorationPlan fill = OpenPits.PlanRestoration(ground, at.x, at.y, PitRadius, PitRestoration.Fill, float.NaN, free);
            if (fill.Refusal != null) return;

            view.Section(IconKind.Restore, Translations.T("Dug ground within {0}", DisplayUnits.Length(PitRadius)));
            bool working = OpenPits.WorkingSiteWithin(EconomySession.Current?.Firms, at.x, at.y, PitRadius);
            string office = Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.TerrainShape)
                ? null
                : Core.Politics.GovernanceText.Missing(Core.Politics.Permissions.TerrainShape);
            if (working) view.Note(Translations.T("A quarry still works this pit: it can be restored once it closes."));
            Restore(view, at, PitRestoration.Fill, fill, working, office);
            Restore(view, at, PitRestoration.Landscape,
                OpenPits.PlanRestoration(ground, at.x, at.y, PitRadius, PitRestoration.Landscape, float.NaN, free), working, office);
            Restore(view, at, PitRestoration.Lake,
                OpenPits.PlanRestoration(ground, at.x, at.y, PitRadius, PitRestoration.Lake, RestorePitCommand.WaterTableAt(at), free), working, office);
        }

        static void Restore(InspectView view, float2 at, PitRestoration method, PitRestorationPlan plan, bool working, string office)
        {
            string name = method == PitRestoration.Fill ? Translations.T("Backfill the pit")
                : method == PitRestoration.Landscape ? Translations.T("Landscape the pit")
                : Translations.T("Flood the pit as a lake");
            string why = office ?? (plan.Refusal != null ? Translations.T(plan.Refusal) : null);
            var button = new Button(() => SentCommands.Send(new RestorePitCommand(method, at, PitRadius)))
            {
                text = plan.Refusal != null ? name : Translations.T("{0}: {1}", name, DisplayUnits.Money(plan.CostCents / 100.0)),
                tooltip = why,
            };
            button.SetEnabled(!working && why == null);
            view.Add(button);
            if (plan.Refusal != null) view.Note(Translations.T(plan.Refusal));
        }
    }
}
