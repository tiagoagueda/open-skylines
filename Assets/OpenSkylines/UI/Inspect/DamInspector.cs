using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The dam's info panel as a selected card of its own (issue #581,
    /// design/DAMS.md "The reservoir as a water account"): a click on a dam's
    /// wall with no tool in hand. On top the wall, how full the reservoir is
    /// against its target and the days of supply; then tabs: the water
    /// account (inflows, each outflow, the order the purposes are served in,
    /// and how it is operated, with buttons for the mode and the gates,
    /// through <see cref="SetDamRulesCommand"/> as the dam tool's M and Y
    /// keys), the past year as a drawn chart, and every other line
    /// <see cref="DamSession.Describe"/> gives (power, drinking water,
    /// safety, what it drowns). <see cref="InspectTarget.Id"/> is the dam's id.
    /// </summary>
    public sealed class DamInspector : IInspector
    {
        public static readonly DamInspector Instance = new DamInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How far from a wall's line a click still picks the dam, metres.</summary>
        const float PickRadius = 30f;

        /// <summary>Opens the card on a dam (from a river's card, or anything else that names one).</summary>
        public static void Open(int damId)
        {
            InspectPanel panel = Object.FindAnyObjectByType<InspectPanel>();
            if (panel != null) panel.Show(Instance, new InspectTarget(Entity.Null, damId));
        }

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (DamSession.Current == null || float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            Dam d = DamSession.At(new float2(p.x, p.z), PickRadius);
            if (d == null) return false;
            target = new InspectTarget(Entity.Null, d.Id);
            // The wall stands over the ground: in front of the roads and rivers there, behind buildings.
            distance = groundDistance - 1f;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target) => DamSession.Current?.Get((int)target.Id) != null;

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            Dam d = DamSession.Current?.Get((int)target.Id);
            if (d == null) return;
            string name = DamName(d);
            view.Title(IconKind.Water, name, Translations.T("{0} · {1}", Translations.T(DamDesign.StageName(d.Stage)),
                Translations.T("{0} long, {1} high", DisplayUnits.Length(d.LengthM), DisplayUnits.Height(d.HeightM))));
            view.GoTo(new float3(d.BedX, d.CrestLevel, d.BedZ));
            view.Lens(RiverFlowOverlay.Id);   // the river it holds back, by its flow (#581)
            view.Edit("water.dam");
            view.Role("water.dam");

            WaterBody body = d.BodyId != 0 ? MapSession.Current?.PlayWater.Get(d.BodyId) : null;
            float level = body?.Level ?? d.BedLevel;
            if (d.Built)
            {
                FactTone tone = d.Drought ? FactTone.Bad : d.FullPermille < d.TargetPermille ? FactTone.Warning : FactTone.Good;
                view.Row(IconKind.Water, Translations.T("{0} full (target {1}): {2} of {3}", DisplayUnits.Permille(d.FullPermille), DisplayUnits.Permille(d.TargetPermille),
                    DisplayUnits.Volume(d.VolumeM3), DisplayUnits.Volume(d.FullVolumeM3)), null, tone);
                view.Row(IconKind.Raise, Translations.T("Level {0}; full at {1}", DisplayUnits.Height(level), DisplayUnits.Height(d.FullLevel)));
                double days = d.DaysOfSupply;
                view.Row(IconKind.Calendar, double.IsInfinity(days) || double.IsNaN(days)
                    ? Translations.T("The reservoir is not going down.")
                    : Translations.T("{0} days of water left at this use.", DisplayUnits.Count((long)System.Math.Floor(days))), null,
                    !double.IsInfinity(days) && days < 60 ? FactTone.Warning : FactTone.Normal);
                if (d.Drought) view.Row(IconKind.Warning, Translations.T("Drought: the reservoir is far below its target."), null, FactTone.Bad);
                else if (DamSession.DroughtNoticed(d)) view.Row(IconKind.Warning, Translations.T("Still under the drought warning until it is back near its target."), null, FactTone.Warning);
            }

            view.Tab("Water");
            Water(d, view);
            view.Tab("Past year");
            PastYear(d, view);
            view.Tab("Details");
            foreach (string line in DamSession.Describe(d).Split('\n'))
            {
                if (!string.IsNullOrWhiteSpace(line)) view.Row(IconKind.Info, line);
            }
        }

        /// <summary>A dam's name: what a real map calls it, else its type and number.</summary>
        public static string DamName(Dam d)
        {
            MapDamInfo info = MapDamSession.Info(d);
            if (info != null && !string.IsNullOrEmpty(info.Name)) return info.Name;
            return Translations.T("{0} {1}", Translations.T(DamDesign.Name(d.Type)), d.Id);
        }

        static string Flow(double m3s) => Translations.T("{0} m³/s", DisplayUnits.Number(m3s, "0.###"));

        /// <summary>Inflows and outflows, the order of the purposes, and how it is operated, with the buttons that change it.</summary>
        static void Water(Dam d, InspectView view)
        {
            if (!d.Built)
            {
                view.Note(Translations.T("The water account starts once the wall is built and the reservoir fills."));
                return;
            }

            view.Section(IconKind.Import, Translations.T("In"));
            view.Row(IconKind.Water, Translations.T("River: {0}", Flow(d.InflowM3s)));
            view.Row(IconKind.Rain, Translations.T("Rain on the reservoir: {0}", Flow(d.RainM3s)));
            view.Section(IconKind.Export, Translations.T("Out"));
            view.Row(IconKind.Water, Translations.T("Minimum flow: {0} of {1}", Flow(d.MinimumReleasedM3s), Flow(d.MinimumM3s)), null,
                d.MinimumReleasedM3s + 1e-6 < d.MinimumM3s ? FactTone.Warning : FactTone.Normal);
            view.Row(IconKind.Tank, Translations.T("Drinking water and irrigation: {0}", Flow(d.DrawnM3s)));
            view.Row(IconKind.Electric, Translations.T("Turbines: {0}", Flow(d.PowerM3s)));
            view.Row(IconKind.Outfall, Translations.T("Released: {0}; spilled: {1}", Flow(d.RuleReleaseM3s), Flow(d.SpillM3s)));
            view.Row(IconKind.Sun, Translations.T("Evaporation: {0}; seepage: {1}", Flow(d.EvaporationM3s), Flow(d.SeepageM3s)));
            view.Row(IconKind.Water, Translations.T("The river below carries {0}.", Flow(d.ReleaseM3s)));
            view.Note(DamReadout.Order(d.Rules));

            // How it is operated: the dam tool's M and Y, as buttons.
            view.Section(IconKind.Settings, Translations.T("Operation"));
            float2 at = new float2(d.BedX, d.BedZ);
            DamMode next = NextMode(d.Rules.Mode);
            VisualElement mode = view.Row(IconKind.Automatic, Translations.T("Operated: {0}", Translations.T(DamReadout.ModeName(d.Rules.Mode))));
            mode.Add(Ui.Box("os-grow"));
            mode.Add(new Button(() => SentCommands.Send(new SetDamRulesCommand(at, PickRadius) { Mode = next }))
            {
                text = Translations.T("Switch to {0}", Translations.T(DamReadout.ModeName(next))),
            });
            if (d.Safety != null && d.Safety.Gated)
            {
                DamGateMode gates = d.Safety.GateMode;
                DamGateMode other = gates == DamGateMode.AheadOfFlood ? DamGateMode.RuleCurve : DamGateMode.AheadOfFlood;
                VisualElement row = view.Row(IconKind.Water, gates == DamGateMode.AheadOfFlood
                    ? Translations.T("The spillway's gates open ahead of a flood.")
                    : Translations.T("The spillway's gates hold the full level and open as a flood fills it."));
                row.Add(Ui.Box("os-grow"));
                row.Add(new Button(() => SentCommands.Send(new SetDamRulesCommand(at, PickRadius) { GateMode = other })) { text = Translations.T("Change") });
            }
        }

        static DamMode NextMode(DamMode mode) => mode switch
        {
            DamMode.Automatic => DamMode.Conserve,
            DamMode.Conserve => DamMode.FloodSpace,
            DamMode.FloodSpace => DamMode.Manual,
            _ => DamMode.Automatic,
        };

        /// <summary>How full the reservoir was each day of the past year, drawn, with the days the river below went short.</summary>
        static void PastYear(Dam d, InspectView view)
        {
            int n = d.HistoryCount;
            if (n == 0)
            {
                view.Note(Translations.T("Nothing recorded yet: a figure a day once the reservoir is in use."));
                return;
            }

            // A point every few days (about 120 over a year), oldest first, ending today; a day short of the minimum flow marks its point.
            int step = System.Math.Max(1, (n + 119) / 120);
            int points = (n - 1) / step + 1;
            var full = new double[points];
            var shortDays = new double[points];
            var labels = new List<string>(points);
            var titles = new List<string>(points);
            for (int k = 0; k < points; k++)
            {
                int ago = (points - 1 - k) * step;
                (int permille, bool shortOfMinimum) = d.History(ago);
                for (int s = 1; s < step && ago + s < n && !shortOfMinimum; s++) shortOfMinimum = d.History(ago + s).shortOfMinimum;
                full[k] = permille / 10.0;
                shortDays[k] = shortOfMinimum ? permille / 10.0 : double.NaN;
                labels.Add(ago == 0 ? Translations.T("today") : Translations.T("-{0} d", ago));
                titles.Add(ago == 0 ? Translations.T("Today") : Translations.N(ago, "{0} day ago", "{0} days ago"));
            }

            var chart = new Chart { Format = v => Translations.T("{0} %", DisplayUnits.Number(v, "0")) };
            chart.AddToClassList("os-frame-chart");
            chart.SetData(ChartKind.Line, labels, titles,
                new ChartSeries("How full", full), new ChartSeries("River below short of its minimum flow", shortDays));
            view.Add(chart);
            int shortCount = d.ShortDays;
            if (shortCount > 0)
            {
                view.Row(IconKind.Warning, Translations.T("The river below went short of its minimum flow on {0} days of the past year.", DisplayUnits.Count(shortCount)), null, FactTone.Warning);
            }
        }
    }
}
