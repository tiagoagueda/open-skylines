using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets public transport fares: the single ticket and monthly pass (or
    /// the ruleset's, without <see cref="Custom"/>), what each zone beyond the
    /// first adds, and the fare zones as rings round a centre (none: one zone).
    /// Only whoever runs the buses by the ruleset's <c>networks.transit</c>
    /// sets them: refused, with <see cref="Reason"/>, where that is not the
    /// municipality. While politics runs, a player's change goes through it
    /// first (decision kind <c>fees</c>, like municipal fees): where the
    /// ruleset wants a vote, the command becomes a proposal and its approved
    /// copy applies once enacted. The scenario editor and approved copies
    /// apply at once. See docs/TRANSIT.md.
    /// </summary>
    public sealed class SetTransitFaresCommand : ISimCommand, IProposalPayload, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly bool Custom;
        public readonly long SingleCents;
        public readonly long MonthlyPassCents;
        public readonly long PerZoneCents;
        public readonly float CentreX;
        public readonly float CentreZ;

        /// <summary>Outer radius of each fare zone ring, metres, innermost first; empty for one zone.</summary>
        public readonly float[] Rings;

        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Already approved by politics: apply without asking.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>Why it was refused (English, marked for translation), or null.</summary>
        public string Reason { get; private set; }

        /// <summary>Politics took it as a proposal: nothing changed yet.</summary>
        public bool Proposed { get; private set; }

        public SetTransitFaresCommand(FarePolicy policy) : this(policy, GameSession.IsScenarioEditor)
        {
        }

        public SetTransitFaresCommand(FarePolicy policy, bool editor, bool approved = false)
            : this(policy.Custom, policy.SingleCents, policy.MonthlyPassCents, policy.PerZoneCents,
                policy.Zones?.CentreX ?? 0f, policy.Zones?.CentreZ ?? 0f, policy.Zones?.Rings.ToArray(), editor, approved)
        {
        }

        public SetTransitFaresCommand(bool custom, long singleCents, long monthlyPassCents, long perZoneCents, float centreX, float centreZ, IEnumerable<float> rings,
            bool editor, bool approved)
        {
            Custom = custom;
            SingleCents = singleCents;
            MonthlyPassCents = monthlyPassCents;
            PerZoneCents = perZoneCents;
            CentreX = centreX;
            CentreZ = centreZ;
            Rings = rings == null ? new float[0] : new List<float>(rings).ToArray();
            Editor = editor;
            Approved = approved;
        }

        /// <summary>The fares this command sets.</summary>
        public FarePolicy Policy()
        {
            var p = new FarePolicy { Custom = Custom, SingleCents = SingleCents, MonthlyPassCents = MonthlyPassCents, PerZoneCents = PerZoneCents };
            if (Rings.Length > 0)
            {
                p.Zones = new FareZones { CentreX = CentreX, CentreZ = CentreZ };
                p.Zones.Rings.AddRange(Rings);
            }

            return p;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            FarePolicy policy = Policy();
            Reason = FareState.OwnerReason(Editor) ?? policy.Check();
            if (Reason == null && !policy.SameAs(FareState.Policy(entityManager)))
            {
                long nowSingle = FareState.Effective(entityManager, TransitRules.Current.Fares).SingleFor(0f);
                long single = policy.Apply(TransitRules.Current.Fares).SingleFor(0f);
                long pass = policy.Apply(TransitRules.Current.Fares).MonthlyPassCents;
                if (!Approved && !Editor && PoliticsSession.Current != null && !PoliticalGate.TransitFares(this, nowSingle, single, pass))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Proposed: the new fares apply once they are approved.");
                    return;
                }

                FareState.Set(entityManager, policy);
            }

            if (Approved && Reason != null)
            {
                // Approved some time ago: the player is no longer at the panel to read why.
                NotificationFeed.Post(RulesCommandUtil.CalendarMs(entityManager), NotificationArea.Politics, Importance.Warning,
                    Translations.T("The approved fares could not be set"), Translations.T(Reason), source: "politics");
            }
        }

        public SetTransitFaresCommand AsApproved() =>
            new SetTransitFaresCommand(Custom, SingleCents, MonthlyPassCents, PerZoneCents, CentreX, CentreZ, Rings, Editor, approved: true);

        // Kept in saved games while its proposal is open (PoliticalGate.TransitFares).
        public string PayloadId => "transport.fares";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Custom);
            o.Write(SingleCents);
            o.Write(MonthlyPassCents);
            o.Write(PerZoneCents);
            o.Write(CentreX);
            o.Write(CentreZ);
            o.Write(Rings.Length);
            foreach (float r in Rings) o.Write(r);
            o.Write(Editor);
            o.Write(Approved);
        }

        [ProposalPayloadReader("transport.fares")]
        static SetTransitFaresCommand ReadPayload(BinaryReader i)
        {
            bool custom = i.ReadBoolean();
            long single = i.ReadInt64(), pass = i.ReadInt64(), perZone = i.ReadInt64();
            float x = i.ReadSingle(), z = i.ReadSingle();
            var rings = new float[global::OpenSkylines.Core.Saving.BoundedRead.Count(i, 4, what: "the fare rings")];
            for (int k = 0; k < rings.Length; k++) rings[k] = i.ReadSingle();
            return new SetTransitFaresCommand(custom, single, pass, perZone, x, z, rings, i.ReadBoolean(), i.ReadBoolean());
        }
    }
}
