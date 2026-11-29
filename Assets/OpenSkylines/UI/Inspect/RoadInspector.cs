using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a road (issue #566): a click on a street shows its name, its
    /// class, speed limit and length, and renames it (the whole street, as far
    /// as its segments share the old name) through <see cref="RenameStreetCommand"/>.
    /// It picks only where nothing else is nearer (a building, a vehicle).
    /// </summary>
    public sealed class RoadInspector : IInspector
    {
        /// <summary>The lengths of works offered, days. Declared before <see cref="Instance"/>, whose construction reads it.</summary>
        static readonly int[] WorksDays = { 1, 7, 30, 90 };

        public static readonly RoadInspector Instance = new RoadInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How far from a road's centre line a click on the ground still picks it, metres.</summary>
        const float PickRadius = 6f;

        TextField m_Name;
        InspectTarget m_Shown;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            Entity segment = RoadNetworkEditor.FindSegment(em, new float3(p.x, p.y, p.z), PickRadius, out _);
            if (segment == Entity.Null) return false;
            target = new InspectTarget(segment);
            // A little behind the ground, so whatever stands on the road (a vehicle, a stop) is picked first.
            distance = groundDistance + 0.5f;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            target.Entity != Entity.Null && em.Exists(target.Entity) && em.HasComponent<RoadSegment>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            Entity segment = target.Entity;
            string name = StreetNameEditor.Get(em, segment);
            CrossSection section = SegmentCrossSection.Read(em, segment);
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            view.Title(IconKind.Road, name.Length > 0 ? name : Translations.T("Unnamed road"),
                section != null ? Translations.T("{0}, {1}", Translations.T(section.Name ?? "Road"), DisplayUnits.Speed(section.SpeedLimit * 3.6f)) : null);
            view.Row(IconKind.Road, Translations.T("{0} long", DisplayUnits.Length(data.Length)));
            view.GoTo(data.Curve.Position(0.5f));
            view.Lens("traffic");
            view.Edit("road.upgrade");   // build mode on it (#412): the road tool's upgrade
            view.Role("road.upgrade");

            // The name field keeps what the player is typing across the panel's refreshes.
            bool fresh = m_Name == null || !m_Shown.Same(target);
            m_Name ??= new TextField { maxLength = StreetNames.MaxChars };
            if (fresh) m_Name.SetValueWithoutNotify(name);
            m_Shown = target;
            float3 at = data.Curve.Position(0.5f);
            VisualElement row = view.Row(IconKind.Tag, Translations.T("Name"));
            m_Name.AddToClassList("os-grow");
            row.Add(m_Name);
            row.Add(Ui.Button("Rename", () => CommandQueue.Enqueue(new RenameStreetCommand(at, m_Name.value))));
            view.Note(Translations.T("Renaming names the whole street: every road joined to it that had the same name."));

            if (section != null && section.Network != TrackNetwork.Rail && BusStopRules.CarriesBuses(section)) FillTrafficByHour(em, segment, section, data.Length, view);
            if (em.HasComponent<RoadTunnel>(segment)) FillTunnel(em, segment, at, view);
        }

        // ---------- Traffic by hour (#731) ----------

        static string Clock(int hour) => (hour % 24).ToString("00", CultureInfo.InvariantCulture) + ":00";

        /// <summary>
        /// The road's typical day (<see cref="TrafficByHour{TKey}"/>): bars of
        /// the vehicles on it hour by hour, its rush hours, its busiest hour and
        /// the speed then, and a warning near or over capacity.
        /// </summary>
        static void FillTrafficByHour(EntityManager em, Entity segment, CrossSection section, float length, InspectView view)
        {
            view.Section(IconKind.Traffic, Translations.T("Traffic by hour"));
            TrafficByHour<Entity> hours = TrafficByHourSystem.Of(em.World);
            RoadDay day = hours?.DayOf(segment);
            if (day == null)
            {
                view.Note(Translations.T("No traffic counted on this road yet: each hour is counted as the day goes by."));
                return;
            }

            RoadPeak peak = hours.PeakOf(segment);
            var rush = new List<string>();
            foreach ((int from, int to) in TrafficByHour<Entity>.RushHours(day)) rush.Add(Clock(from) + "-" + (to == 24 ? "24:00" : Clock(to)));
            if (rush.Count > 0) view.Row(IconKind.Traffic, Translations.T("Rush hours: {0}", string.Join(", ", rush)));
            int lanes = section.Count(LaneType.Driving, LaneDirection.Forward) + section.Count(LaneType.Driving, LaneDirection.Backward)
                + section.Count(LaneType.Bus, LaneDirection.Forward) + section.Count(LaneType.Bus, LaneDirection.Backward);
            RoadLoad load = RoadCapacity.LoadOf(peak, lanes, length);
            view.Row(IconKind.Traffic, Translations.T("Busiest at {0}: {1} vehicles on it at a time, at {2} % of free speed.",
                Clock(peak.Hour), DisplayUnits.Number(peak.Vehicles, "0.#"), DisplayUnits.Number(math.round(peak.Share * 100f))));
            if (load != RoadLoad.Fine)
            {
                view.Row(IconKind.Warning, load == RoadLoad.Over ? Translations.T("Over capacity then.") : Translations.T("Near capacity then."), null,
                    load == RoadLoad.Over ? FactTone.Bad : FactTone.Warning);
            }

            var labels = new string[24];
            var titles = new string[24];
            var vehicles = new double[24];
            for (int h = 0; h < 24; h++)
            {
                bool seen = hours.Seen(h);
                labels[h] = h.ToString("00", CultureInfo.InvariantCulture);
                titles[h] = !seen ? Translations.T("{0}: not counted yet", Clock(h))
                    : day.Vehicles[h] > 0f ? Translations.T("{0}: at {1} % of free speed", Clock(h), DisplayUnits.Number(math.round(day.Share[h] * 100f)))
                    : Clock(h);
                vehicles[h] = seen ? day.Vehicles[h] : double.NaN;
            }

            var chart = new Chart { Format = v => DisplayUnits.Number(v, "0.#") };
            chart.SetData(ChartKind.Bar, labels, titles, new ChartSeries("Vehicles on the road", vehicles));
            view.Add(chart);
        }

        // ---------- A road tunnel (#617) ----------

        int m_WorksDays = WorksDays[0];

        /// <summary>The last tunnel command sent from the card, and the tunnel it was for: its refusal is shown.</summary>
        ISimCommand m_Sent;
        InspectTarget m_SentFor;

        /// <summary>
        /// On a road in a tunnel: its dangerous-goods category (<see cref="SetTunnelDangerousGoodsCommand"/>),
        /// whether it is closed and why, and closing it for works (<see cref="CloseTunnelForWorksCommand"/>).
        /// All of it holds for the whole tunnel, portal to portal.
        /// </summary>
        void FillTunnel(EntityManager em, Entity segment, float3 at, InspectView view)
        {
            TunnelOperationsSystem.Tunnel tunnel = TunnelOperationsSystem.TunnelOf(em, segment);
            if (tunnel == null || !tunnel.Road) return;
            view.Section(IconKind.Underground, Translations.T("Tunnel {0} long", DisplayUnits.Length(tunnel.Length)));
            if (tunnel.UnderConstruction)
            {
                view.Note(Translations.T("The tunnel is still being built."));
                return;
            }

            // Dangerous goods: the rules' category, or one the traffic office sets.
            TunnelAdr now = TunnelOperationsSystem.CategoryOf(tunnel);
            view.Row(IconKind.Warning, Translations.T("Dangerous goods category {0} ({1}): {2}.", TunnelDangerousGoods.Letter(now),
                tunnel.Built.Adr == TunnelAdr.Auto ? Translations.T("as the tunnel rules suggest") : Translations.T("set by the traffic office"),
                Translations.T(TunnelDangerousGoods.Meaning(now))));
            var categories = Ui.Box("os-row", "os-inspect-row");
            categories.style.flexWrap = Wrap.Wrap;
            InspectTarget shown = m_Shown;
            for (TunnelAdr adr = TunnelAdr.Auto; adr <= TunnelAdr.E; adr++)
            {
                TunnelAdr choice = adr;
                Button b = adr == TunnelAdr.Auto
                    ? Ui.Button("Rules", () => SendTunnel(shown, new SetTunnelDangerousGoodsCommand(at, choice)))
                    : new Button(() => SendTunnel(shown, new SetTunnelDangerousGoodsCommand(at, choice))) { text = TunnelDangerousGoods.Letter(choice) };
                b.SetSelected(tunnel.Built.Adr == choice);
                b.tooltip = choice == TunnelAdr.Auto
                    ? Translations.T("Follow the tunnel rules: by length, and whether it is under water")
                    : Translations.T(TunnelDangerousGoods.Meaning(choice));
                categories.Add(b);
            }

            view.Add(categories);

            // Whether it is closed now: a fire's hours, or road works' days.
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                long nowMs = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
                int daysLeft = 0;
                bool fire = false, phased = false;
                foreach (Entity e in tunnel.Segments)
                {
                    fire |= em.GetComponentData<RoadTunnel>(e).ClosedByFire;
                    if (!em.HasComponent<RoadWorks>(e)) continue;
                    RoadWorks works = em.GetComponentData<RoadWorks>(e);
                    if (works.Kind != RoadWorksKind.TunnelMaintenance && works.Kind != RoadWorksKind.TunnelFireRepair) continue;
                    daysLeft = math.max(daysLeft, works.DaysLeft(nowMs));
                    phased |= works.Phased;
                }

                if (fire) view.Row(IconKind.Warning, Translations.T("Closed after a fire."), null, FactTone.Bad);
                if (daysLeft > 0)
                {
                    view.Row(IconKind.Construction, phased
                        ? Translations.T("Half its lanes closed for works: {0} days left.", daysLeft)
                        : Translations.T("Closed for works: {0} days left.", daysLeft), null, FactTone.Warning);
                }
            }

            var close = Ui.Box("os-row", "os-inspect-row");
            close.style.flexWrap = Wrap.Wrap;
            var days = new Button { text = Translations.T("{0} days", m_WorksDays), tooltip = Translations.T("How long the works take: click for the next") };
            days.clicked += () =>
            {
                m_WorksDays = WorksDays[(System.Array.IndexOf(WorksDays, m_WorksDays) + 1) % WorksDays.Length];
                days.text = Translations.T("{0} days", m_WorksDays);
            };
            close.Add(days);
            close.Add(Ui.Button("Close for works", () => SendTunnel(shown, new CloseTunnelForWorksCommand(at, m_WorksDays))));
            if (tunnel.Twin)
            {
                close.Add(Ui.Button("Close half at a time", () => SendTunnel(shown, new CloseTunnelForWorksCommand(at, m_WorksDays, true))));
            }

            view.Add(close);

            if (m_Sent != null && m_SentFor.Same(shown))
            {
                ISimCommand result = SentCommands.Result(m_Sent);
                string refusal = result is SetTunnelDangerousGoodsCommand adrCommand ? adrCommand.Refusal
                    : result is CloseTunnelForWorksCommand works ? works.Refusal : null;
                if (refusal != null) view.Note(Translations.T(refusal));
            }
        }

        void SendTunnel(InspectTarget shown, ISimCommand command)
        {
            m_Sent = command;
            m_SentFor = shown;
            SentCommands.Send(command);
        }
    }
}
