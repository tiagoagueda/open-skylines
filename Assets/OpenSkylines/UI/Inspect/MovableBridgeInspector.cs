using System;
using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a movable bridge (#39, #564): a click on its span shows where
    /// it is in its cycle and what its openings have cost the traffic, and
    /// sets its opening rules (<see cref="OpeningRules"/>) through
    /// <see cref="SetMovableBridgeRulesCommand"/>: whether it opens on a
    /// boat's request, whether a waiting train and an emergency vehicle hold
    /// an opening back, and for how long at most (5 minutes by default).
    /// Bans and timetables stay with the console (<c>bridge rules</c>).
    /// </summary>
    public sealed class MovableBridgeInspector : IInspector
    {
        public static readonly MovableBridgeInspector Instance = new MovableBridgeInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How far past the span's ends and its sides a click still picks it, metres.</summary>
        const float PickAlong = 6f, PickAcross = 2f;

        /// <summary>The longest holds offered for priority traffic, seconds.</summary>
        static readonly int[] Holds = { 60, 120, 300, 600 };

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            bool found = false;
            foreach (MovableBridge b in MovableBridgeSession.Bridges.All)
            {
                MovableBridgeSite s = b.Site;
                // Where the ray crosses the deck's height, else where it meets the ground (the water under the span).
                float t = Math.Abs(ray.direction.y) > 1e-4f ? (s.Y - ray.origin.y) / ray.direction.y : -1f;
                if (t <= 0f || (!float.IsInfinity(groundDistance) && groundDistance > 0f && t > groundDistance + 1f)) t = groundDistance;
                if (float.IsInfinity(t) || t <= 0f || t >= distance) continue;
                Vector3 p = ray.GetPoint(t);
                (float ax, float az) = s.Along;
                float dx = p.x - s.X, dz = p.z - s.Z;
                float along = dx * ax + dz * az, across = dx * az - dz * ax;
                if (Math.Abs(along) > s.Span * 0.5f + PickAlong || Math.Abs(across) > s.Width * 0.5f + PickAcross) continue;
                distance = t;
                target = new InspectTarget(Entity.Null, b.Id);
                found = true;
            }

            return found;
        }

        public bool Exists(EntityManager em, in InspectTarget target) => MovableBridgeSession.Bridges.Find((int)target.Id) != null;

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            MovableBridge b = MovableBridgeSession.Bridges.Find((int)target.Id);
            if (b == null) return;
            view.Title(IconKind.Road, KindName(b.Site.Kind), PhaseText(b));
            view.Row(IconKind.Water, Translations.T("Clearance {0} shut, {1} open", DisplayUnits.Height(b.Site.ClosedClearance), DisplayUnits.Height(b.Site.OpenClearance)));
            view.Row(IconKind.Clock, Translations.T("{0} openings; traffic stopped {1} minutes in all", b.Openings, b.StoppedSeconds / 60),
                Translations.T("Boats through: {0}. Most vehicles held at once: {1}.", b.BoatsPassed, b.PeakHeld));
            float3 at = new float3(b.Site.X, b.Site.Y, b.Site.Z);
            if (b.ManualRequest)
            {
                view.Note(Translations.T("An opening has been asked for: it opens once the span is clear and its rules allow."));
            }
            else
            {
                // One opening now, as the bridge-keeper would for a boat (#617).
                Button open = Ui.Button("Open now", () => CommandQueue.Enqueue(new OpenMovableBridgeCommand(at)));
                open.tooltip = Translations.T("Open once: the barriers come down, it opens when its span is clear and its rules allow, and shuts again");
                view.Add(open);
            }

            view.Section(IconKind.Clock, Translations.T("When it opens"));
            OpeningRules rules = b.Rules;
            view.Row(IconKind.Water, Translations.T("For boats")).Add(Ui.ToggleGroup(
                new List<(bool, string)> { (true, "When a boat asks"), (false, "Only at its timetable") },
                () => rules.OnRequest, on => Send(at, rules, r => r.OnRequest = on)));
            view.Row(IconKind.Train, Translations.T("A waiting train holds an opening back")).Add(Ui.ToggleGroup(
                new List<(bool, string)> { (true, "Yes"), (false, "No") },
                () => rules.TrainPriority, on => Send(at, rules, r => r.TrainPriority = on)));
            view.Row(IconKind.Hospital, Translations.T("An emergency vehicle holds an opening back")).Add(Ui.ToggleGroup(
                new List<(bool, string)> { (true, "Yes"), (false, "No") },
                () => rules.EmergencyPriority, on => Send(at, rules, r => r.EmergencyPriority = on)));
            view.Row(IconKind.Clock, Translations.T("Held back at most")).Add(Ui.ToggleGroup(
                new List<(int, string)> { (Holds[0], "1 min"), (Holds[1], "2 min"), (Holds[2], "5 min"), (Holds[3], "10 min") },
                () => NearestHold(rules.MaxPriorityHoldSeconds), s => Send(at, rules, r => r.MaxPriorityHoldSeconds = s)));
            if (rules.Bans.Count > 0 || rules.Timetable.Count > 0)
            {
                view.Note(Translations.T("It has {0} bans and {1} timetabled openings a day; the console's bridge commands change them.", rules.Bans.Count, rules.Timetable.Count));
            }
        }

        /// <summary>The bridge's rules with one change, sent as a command (it is applied at the next tick, on every machine).</summary>
        static void Send(float3 at, OpeningRules current, Action<OpeningRules> change)
        {
            OpeningRules next = current.Clone();
            change(next);
            CommandQueue.Enqueue(new SetMovableBridgeRulesCommand(at, next));
        }

        static int NearestHold(int seconds)
        {
            int best = Holds[0];
            foreach (int h in Holds)
            {
                if (Math.Abs(h - seconds) < Math.Abs(best - seconds)) best = h;
            }

            return best;
        }

        static string KindName(MovableKind kind) => kind switch
        {
            MovableKind.Bascule => Translations.T("Bascule bridge"),
            MovableKind.Swing => Translations.T("Swing bridge"),
            MovableKind.VerticalLift => Translations.T("Vertical lift bridge"),
            _ => Translations.T("Movable bridge"),
        };

        static string PhaseText(MovableBridge b) => b.Phase switch
        {
            MovablePhase.Closed => Translations.T("Shut, carrying traffic"),
            MovablePhase.Warning => Translations.T("Barriers down: the span is clearing"),
            MovablePhase.Opening => Translations.T("Opening"),
            MovablePhase.Open => Translations.T("Open for boats"),
            _ => Translations.T("Closing"),
        };
    }
}
