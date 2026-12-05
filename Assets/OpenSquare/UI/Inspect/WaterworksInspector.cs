using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The selected card of a wall, levee, quay or canal (issues #38, #569):
    /// what it is and holds, and its gates and repairs as buttons, through the
    /// same commands the click tools send (<see cref="FloodGateCommand"/>,
    /// <see cref="RepairWallCommand"/>, <see cref="RemoveWallCommand"/>,
    /// <see cref="RemoveCanalCommand"/>), each priced on the button. A wall's
    /// <see cref="InspectTarget.Id"/> is its id, a canal's the negative of its
    /// id. A new gate goes where the wall was clicked.
    /// </summary>
    public sealed class WaterworksInspector : IInspector
    {
        public static readonly WaterworksInspector Instance = new WaterworksInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How far from a wall's or canal's line a click on the ground still picks it, metres.</summary>
        const float PickRadius = 12f;

        /// <summary>A new gate's width, metres, as the gate tool's.</summary>
        const float GateWidthM = 10f;

        // Where each wall was last clicked: a new gate goes there.
        readonly Dictionary<int, float2> m_Clicked = new Dictionary<int, float2>();
        ISimCommand m_Pending;
        string m_Said;
        long m_SaidFor;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            Waterworks works = WaterworksSession.Current;
            if (works == null || float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            if (works.WallAt(p.x, p.z, PickRadius) is WaterWall w)
            {
                m_Clicked[w.Id] = new float2(p.x, p.z);
                target = new InspectTarget(Entity.Null, w.Id);
            }
            else if (works.CanalAt(p.x, p.z, PickRadius) is WaterCanal c)
            {
                target = new InspectTarget(Entity.Null, -c.Id);
            }
            else
            {
                return false;
            }

            // A little in front of the ground, so a road along the wall's top does not hide it; behind what stands there.
            distance = groundDistance - 0.25f;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target)
        {
            Waterworks works = WaterworksSession.Current;
            if (works == null || target.Id == 0) return false;
            return target.Id > 0 ? works.Wall((int)target.Id) != null : works.Canal((int)-target.Id) != null;
        }

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            Waterworks works = WaterworksSession.Current;
            if (works == null) return;
            if (m_SaidFor != target.Id) m_Said = null;
            CollectResult(target.Id);
            if (target.Id > 0) FillWall(works.Wall((int)target.Id), view);
            else FillCanal(works.Canal((int)-target.Id), view);
            if (!string.IsNullOrEmpty(m_Said)) view.Note(m_Said);
        }

        static string Money(long cents) => DisplayUnits.Money(cents / 100.0);

        /// <summary>A button with text already translated.</summary>
        static Button Act(string text, System.Action clicked, params string[] classes)
        {
            var button = new Button(clicked) { text = text };
            foreach (string c in classes) button.AddToClassList(c);
            return button;
        }

        static float3 Middle(float[] xs, float[] zs)
        {
            if (xs == null || xs.Length == 0) return float3.zero;
            int m = xs.Length / 2;
            float x = xs.Length % 2 == 1 ? xs[m] : (xs[m - 1] + xs[m]) * 0.5f;
            float z = zs.Length % 2 == 1 ? zs[m] : (zs[m - 1] + zs[m]) * 0.5f;
            return new float3(x, MapSession.GroundHeight(x, z), z);
        }

        void FillWall(WaterWall w, InspectView view)
        {
            if (w == null) return;
            string kind = Translations.T(WaterworksSession.KindName(w.Kind));
            view.Title(w.Kind == WallKind.Quay ? IconKind.Water : IconKind.Building, Translations.T("{0} {1}", kind, w.Id),
                Translations.T("{0} long, {1} high at most", DisplayUnits.Length(w.LengthM), DisplayUnits.Height(w.MaxHeightM)));
            view.GoTo(Middle(w.Xs, w.Zs));
            view.Lens("flood-depth");
            bool gated = w.Kind == WallKind.FloodWall || w.Kind == WallKind.Levee;
            view.Edit(gated ? "waterworks.gate.add" : null);
            view.Role("waterworks.gate.add");

            view.Row(IconKind.Raise, Translations.T("Top at {0}, {1} over the ground on average", DisplayUnits.Height(w.TopY), DisplayUnits.Height(w.MeanHeightM)));
            if (w.HoldsWater && !float.IsNaN(w.WaterY)) view.Row(IconKind.Water, Translations.T("Holds water up to {0}", DisplayUnits.Height(w.WaterY)));
            if (w.Kind == WallKind.Quay)
            {
                view.Row(IconKind.Lower, Translations.T("Berth {0} deep at low water: ships drawing up to {1}", DisplayUnits.Height(w.LeastDepthM), DisplayUnits.Height(w.MaxDraughtM)));
            }

            view.Row(IconKind.Money, Translations.T("Cost {0}; upkeep {1} a month", Money(w.CostCents), Money(w.StateOwned ? w.UpkeepCentsPerMonth : Difficulty.Upkeep(w.UpkeepCentsPerMonth))),
                w.StateOwned ? Translations.T("The state's: it builds and keeps it.") : null);
            if (w.MaxOvertopM > 0f) view.Row(IconKind.Warning, Translations.T("Overtopped by up to {0}", DisplayUnits.Height(w.MaxOvertopM)), null, FactTone.Warning);

            // Repairs (#569): a breach is mended for half as much again as the length rebuilt.
            if (w.Breached)
            {
                VisualElement row = view.Row(IconKind.Critical, Translations.T("Breached over {0}", DisplayUnits.Length(w.BreachWidthM)), null, FactTone.Bad);
                int id = w.Id;
                row.Add(Ui.Box("os-grow"));
                row.Add(Act(Translations.T("Repair for {0}", Money(Waterworks.RepairCents(w))), () => Send(new RepairWallCommand(id), id)));
            }

            // Gates (#569): each opened or closed, all at once, and a new one where the wall was clicked.
            if (gated)
            {
                view.Section(IconKind.Water, Translations.T("Gates"));
                int id = w.Id;
                for (int g = 0; g < w.Gates.Count; g++)
                {
                    WallGate gate = w.Gates[g];
                    int index = g;
                    bool closed = gate.Closed;
                    VisualElement row = view.Row(closed ? IconKind.Ban : IconKind.Connection,
                        Translations.T("Gate {0}, {1} wide: {2}", g + 1, DisplayUnits.Length(gate.WidthM), closed ? Translations.T("closed") : Translations.T("open")));
                    row.Add(Ui.Box("os-grow"));
                    row.Add(Act(closed ? Translations.T("Open") : Translations.T("Close"), () => Send(new FloodGateCommand(id, index, !closed), id)));
                }

                var buttons = Ui.Box("os-row", "os-wrap-items");
                if (w.Gates.Count > 1)
                {
                    bool anyOpen = false;
                    foreach (WallGate g in w.Gates) anyOpen |= !g.Closed;
                    buttons.Add(Act(anyOpen ? Translations.T("Close them all") : Translations.T("Open them all"), () => Send(new FloodGateCommand(id, -1, anyOpen), id)));
                }

                long gateCents = w.LengthM > 0 ? (long)math.round(w.CostCents * math.min(1.0, GateWidthM / w.LengthM) * 2.0) : 0;
                float2 at = m_Clicked.TryGetValue(id, out float2 clicked) ? clicked : Middle(w.Xs, w.Zs).xz;
                string price = w.StateOwned ? string.Empty : " " + Money(gateCents);
                buttons.Add(Act(Translations.T("Add a gate where it was clicked") + price, () => Send(new FloodGateCommand(id, at, GateWidthM), id)));
                view.Add(buttons);
                if (w.Gates.Count == 0) view.Note(Translations.T("A gate lets a road or a river through; closed, it holds the water like the wall."));
            }

            var remove = Ui.Box("os-row");
            int wallId = w.Id;
            remove.Add(Act(Translations.T("Remove"), () => Send(new RemoveWallCommand(wallId), wallId), "os-quiet"));
            view.Add(remove);
        }

        void FillCanal(WaterCanal c, InspectView view)
        {
            if (c == null) return;
            view.Title(IconKind.Water, Translations.T("Canal {0}", c.Id),
                Translations.T("{0} long, {1} wide and {2} deep at least", DisplayUnits.Length(c.LengthM), DisplayUnits.Length(c.MinWidthM), DisplayUnits.Height(c.MinDepthM)));
            view.GoTo(Middle(c.Xs, c.Zs));
            view.Lens("flood-depth");
            view.Role("waterworks.remove.canal");
            view.Row(IconKind.Building, c.Bank == CanalBank.Walled ? Translations.T("Walled banks") : Translations.T("Earth banks"));
            if (c.Navigable)
            {
                int locks = 0;
                foreach (CanalLock l in c.Locks) if (l.Navigable) locks++;
                view.Row(IconKind.Freight, Translations.T("Navigable: boats up to {0} wide drawing {1} (class {2}); {3} locks", DisplayUnits.Length(c.MaxBeamM),
                    DisplayUnits.Height(c.MaxDraughtM), c.WaterwayClass, locks));
            }
            else
            {
                view.Row(IconKind.Water, Translations.T("Not navigable: weirs step it down; {0} drops", c.Locks.Count));
            }

            if (!float.IsNaN(c.SourceLevel)) view.Row(IconKind.WaterSource, Translations.T("Fed at {0}", DisplayUnits.Height(c.SourceLevel)));
            view.Row(IconKind.Money, Translations.T("Cost {0}; upkeep {1} a month", Money(c.CostCents), Money(c.StateOwned ? c.UpkeepCentsPerMonth : Difficulty.Upkeep(c.UpkeepCentsPerMonth))),
                c.StateOwned ? Translations.T("The state's: it builds and keeps it.") : null);
            var remove = Ui.Box("os-row");
            int id = c.Id;
            remove.Add(Act(Translations.T("Fill it in"), () => Send(new RemoveCanalCommand(id), -id), "os-quiet"));
            view.Add(remove);
        }

        void Send(ISimCommand command, long target)
        {
            SentCommands.Send(command);   // in a session the copy that applies carries the result (issue #544)
            m_Pending = command;
            m_SaidFor = target;
            m_Said = null;
        }

        // What the last button's command said, shown under the card until another is pressed.
        void CollectResult(long target)
        {
            if (m_Pending == null || m_SaidFor != target) return;
            switch (SentCommands.Result(m_Pending))
            {
                case FloodGateCommand g when g.Close.HasValue:
                    // Opening or closing says nothing unless refused (the card shows the gates as they are).
                    if (g.Reason != null)
                    {
                        m_Said = Translations.T(g.Reason);
                        m_Pending = null;
                    }

                    break;
                case FloodGateCommand g when g.Reason != null || g.GateIndex >= 0:
                    m_Said = g.Reason != null ? Translations.T(g.Reason)
                        : Translations.T("Gate {0} is built.", g.GateIndex + 1) + (g.CostCents > 0 ? " " + Money(g.CostCents) : string.Empty);
                    m_Pending = null;
                    break;
                case RepairWallCommand r when r.Reason != null || r.CostCents > 0:
                    m_Said = r.Reason != null ? Translations.T(r.Reason) : Translations.T("Repaired.") + " " + Money(r.CostCents);
                    m_Pending = null;
                    break;
                case RemoveWallCommand r when r.Reason != null || r.Removed:
                    m_Said = r.Reason != null ? Translations.T(r.Reason) : null;
                    m_Pending = null;
                    break;
                case RemoveCanalCommand r when r.Reason != null || r.Removed:
                    m_Said = r.Reason != null ? Translations.T(r.Reason) : null;
                    m_Pending = null;
                    break;
            }
        }
    }
}
