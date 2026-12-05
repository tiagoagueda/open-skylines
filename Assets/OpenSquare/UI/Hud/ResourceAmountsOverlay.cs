using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core.Geology;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Presentation.Terrain;
using OpenSquare.Simulation.Economy;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSquare.UI
{
    /// <summary>
    /// The resource amounts map mode (issue #121): how much of one natural
    /// resource is left in the ground, per square metre, in 32 m cells
    /// (<see cref="ResourceDeposits"/>), drawn from pale to the resource's
    /// colour. The legend picks the resource and whether to show everything
    /// or only what surveys found; its note gives the amounts where the camera
    /// looks. Reading every column of a large map is too slow, so the tint
    /// covers <see cref="WindowMetres"/> around the camera, refilled when the
    /// camera moves on, the resource or view changes, or something is taken
    /// out or surveyed.
    /// </summary>
    public static class ResourceAmountsOverlay
    {
        /// <summary>Side of the square drawn around where the camera looks, metres.</summary>
        public const float WindowMetres = 8_000f;

        static bool s_On;
        static MapLegend s_Legend;
        static ResourceKind s_Kind = ResourceKind.SandGravel;
        static ResourceView s_PickedView = ResourceView.True;
        static bool s_ViewPicked;
        static float2 s_FilledAt;
        static ResourceKind s_FilledKind;
        static ResourceView s_FilledView;
        static uint s_FilledRevision = uint.MaxValue;
        static NumberLayer s_FilledLayer;

        static ResourceDeposits Deposits =>
            MapSession.HasMap && MapGeology.Current != null ? ResourceDeposits.Of(MapGeology.Current, MapSession.Current.NumberLayers) : null;

        /// <summary>
        /// What the map shows: in a game only what surveys have found (issue
        /// #133), in the scenario editor and with the unlimited resources
        /// cheat the truth, until the legend's toggle picks otherwise.
        /// </summary>
        static ResourceView ShownView => s_ViewPicked ? s_PickedView : DefaultView;

        static ResourceView DefaultView =>
            Core.GameSession.IsScenarioEditor || (GameSetup.Current?.Has(Cheats.UnlimitedResources) ?? false) ? ResourceView.True : ResourceView.Known;

        static void PickView(ResourceView view)
        {
            s_PickedView = view;
            s_ViewPicked = true;
        }

        static bool Shown =>
            s_On && TerrainRenderer.Overlay == null &&
            (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == ResourceDeposits.ViewLayerName);

        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "resource-amounts", Name = "Resource amounts", Icon = IconKind.Resources,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Resources, "Resource amounts", () => Show(false), lens: "resource-amounts");
                s_Legend.SetEntries(Entries());
                s_Legend.Root.schedule.Execute(Refresh).Every(500);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "resource-amounts.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_On = true;
                TerrainRenderer.Overlay = null;
                TerrainRenderer.HideNumbers();
                s_FilledLayer = null;
                Draw();
            }
            else
            {
                bool wasShown = Shown;
                s_On = false;
                if (wasShown) TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        static IEnumerable<MapLegend.Entry> Entries()
        {
            foreach (ResourceKind kind in ResourceDeposits.Kinds)
            {
                ResourceKind k = kind;
                yield return new MapLegend.Entry
                {
                    Colour = NumberLegend.ColourOf(ResourceDeposits.Ramp(k).Stops[ResourceDeposits.Ramp(k).Stops.Count - 1].Rgb),
                    Name = Translations.T(GeologyUnits.Label(k)),
                    IsPicked = () => s_Kind == k,
                    Pick = () => { s_Kind = k; Draw(); },
                };
            }

            yield return new MapLegend.Entry
            {
                Colour = new Color(0, 0, 0, 0),
                Name = Translations.T("Only what surveys have found"),
                IsPicked = () => ShownView == ResourceView.Known,
                Pick = () => { PickView(ShownView == ResourceView.Known ? ResourceView.True : ResourceView.Known); Draw(); },
            };

            foreach (SurveyMethod method in new[] { SurveyMethod.Geophysics, SurveyMethod.Boreholes })
            {
                SurveyMethod m = method;
                yield return new MapLegend.Entry
                {
                    Colour = new Color(0, 0, 0, 0),
                    Name = m == SurveyMethod.Boreholes
                        ? Translations.T("Survey by boreholes where the camera looks ({0} around)", DisplayUnits.Length(ResourceSurveys.DefaultRadius(m)))
                        : Translations.T("Survey by geophysics where the camera looks ({0} around)", DisplayUnits.Length(ResourceSurveys.DefaultRadius(m))),
                    Id = m == SurveyMethod.Boreholes ? "survey.boreholes" : "survey.geophysics",
                    IsPicked = () => false,
                    Pick = () => SurveyHere(m),
                };
            }
        }

        /// <summary>Commissions a survey of the default radius around where the camera looks.</summary>
        static void SurveyHere(SurveyMethod method)
        {
            if (!MapSession.HasMap) return;
            CommandQueue.Enqueue(new CommissionSurveyCommand(method, ViewCentre(), ResourceSurveys.DefaultRadius(method)));
        }

        /// <summary>What surveying the default radius here by each method would cost and take.</summary>
        static string Quotes(ResourceDeposits deposits, float2 at)
        {
            ResourceSurveys.Quote(deposits, SurveyMethod.Geophysics, at.x, at.y, ResourceSurveys.DefaultRadius(SurveyMethod.Geophysics), out long geoCents, out int geoDays);
            ResourceSurveys.Quote(deposits, SurveyMethod.Boreholes, at.x, at.y, ResourceSurveys.DefaultRadius(SurveyMethod.Boreholes), out long boreCents, out int boreDays);
            int underWay = ResourceSurveySession.Current.Jobs.Count;
            string quotes = Translations.T("Geophysics here: {0}, {1} days, ± {2} %. Boreholes: {3}, {4} days, ± {5} %.",
                DisplayUnits.Money(geoCents / 100.0), geoDays, ResourceSurveys.UncertaintyPermille(SurveyMethod.Geophysics) / 10,
                DisplayUnits.Money(boreCents / 100.0), boreDays, ResourceSurveys.UncertaintyPermille(SurveyMethod.Boreholes) / 10);
            return underWay == 0 ? quotes : quotes + " " + Translations.T("Surveys under way: {0}.", underWay);
        }

        /// <summary>A number that changes whenever what was taken out or surveyed of the kind shown changes.</summary>
        static uint Revision(NumberLayerSet layers)
        {
            uint r = 17;
            foreach (string name in new[]
                     {
                         ResourceDeposits.ExtractedLayerName(s_Kind), ResourceDeposits.SurveyLayerName(s_Kind), ResourceDeposits.UncertaintyLayerName(s_Kind),
                     })
            {
                NumberLayer layer = layers.Get(name);
                r = r * 31 + (layer == null ? 0u : layer.Revision + 1);
            }

            return r;
        }

        /// <summary>Fills the view layer around the camera when it is out of date and keeps it on the ground.</summary>
        static void Draw()
        {
            ResourceDeposits deposits = Deposits;
            if (deposits == null) return;
            NumberLayer view = deposits.ViewLayer();
            float2 at = ViewCentre();
            uint revision = Revision(deposits.Layers);
            bool stale = view != s_FilledLayer || s_FilledKind != s_Kind || s_FilledView != ShownView || revision != s_FilledRevision ||
                         math.distance(at, s_FilledAt) > WindowMetres / 4f;
            if (stale)
            {
                float half = WindowMetres / 2f;
                deposits.FillView(view, s_Kind, ShownView, new LayerArea(at.x - half, at.y - half, at.x + half, at.y + half));
                s_FilledLayer = view;
                s_FilledKind = s_Kind;
                s_FilledView = ShownView;
                s_FilledRevision = revision;
                s_FilledAt = at;
                TerrainRenderer.ShowNumbers(view, ResourceDeposits.Ramp(s_Kind));
            }
            else if (TerrainRenderer.NumberOverlay != view)
            {
                TerrainRenderer.ShowNumbers(view, ResourceDeposits.Ramp(s_Kind));
            }
        }

        static void Refresh()
        {
            if (s_On && !Shown) s_On = false; // another map mode took the ground
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            Draw();
            s_Legend.SetNote(Note());
            s_Legend.Refresh();
        }

        static string Amount(ResourceKind kind, float amount) =>
            ResourceDeposits.UnitOf(kind) == ResourceUnit.MegawattHours
                ? Translations.T("{0} MWh", DisplayUnits.Number(amount, "#,0"))
                : DisplayUnits.Mass(amount, "#,0");

        static string Note()
        {
            ResourceDeposits deposits = Deposits;
            if (deposits == null) return string.Empty;
            float2 at = ViewCentre();
            deposits.CellOf(at.x, at.y, out int i, out int j);
            string name = Translations.T(GeologyUnits.Label(s_Kind));
            if (ShownView == ResourceView.Known)
            {
                string quotes = Quotes(deposits, at);
                if (!deposits.IsSurveyed(s_Kind, i, j)) return Translations.T("{0} where the camera looks: not surveyed.", name) + "\n" + quotes;
                return Translations.T("{0} where the camera looks, in {1}: about {2} left (± {3} %).", name,
                    DisplayUnits.Length(deposits.Grid.CellSize), Amount(s_Kind, deposits.KnownRemaining(s_Kind, i, j)),
                    Mathf.RoundToInt(deposits.UncertaintyAt(s_Kind, i, j) / 10f)) + "\n" + quotes;
            }

            Deposit[] beds = deposits.DepositsAt(s_Kind, i, j);
            if (beds.Length == 0) return Translations.T("{0} where the camera looks: none.", name);
            float surface = MapSession.Current.HeightAt(at);
            return Translations.T("{0} where the camera looks, in {1}: {2} left of {3}, from {4} to {5} deep.", name,
                DisplayUnits.Length(deposits.Grid.CellSize), Amount(s_Kind, deposits.Remaining(s_Kind, i, j)), Amount(s_Kind, deposits.Original(s_Kind, i, j)),
                DisplayUnits.Height(math.max(0f, surface - beds[0].TopY)), DisplayUnits.Height(surface - beds[beds.Length - 1].BottomY));
        }

        /// <summary>Where the camera looks on the ground.</summary>
        static float2 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null) return float2.zero;
            if (MapSession.HasMap && MapSession.Current.Raycast(camera.transform.position, camera.transform.forward, camera.farClipPlane, out float3 hit)) return hit.xz;
            return new float2(camera.transform.position.x, camera.transform.position.z);
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_On = false;
            s_Legend = null;
            s_Kind = ResourceKind.SandGravel;
            s_PickedView = ResourceView.True;
            s_ViewPicked = false;
            s_FilledLayer = null;
            s_FilledRevision = uint.MaxValue;
        }
#endif
    }
}
