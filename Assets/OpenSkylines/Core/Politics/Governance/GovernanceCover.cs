using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// AI cover for players who drop out of a live game (issue #376,
    /// docs/MULTIPLAYER.md "AI cover"). A dropped player keeps every office
    /// they hold, but while they are away the game runs those offices as if
    /// they were vacant under <see cref="VacancyPolicy.Ai"/>: the office AI
    /// does their monthly duties with their seats' powers
    /// (<see cref="OfficeAi"/>), the AI mayor governs a municipality whose
    /// head dropped, and vacant offices they ran as appointer go to the AI
    /// too. The dropped player may do nothing (<see cref="PermissionsAt"/> is
    /// empty, <see cref="ActsAs"/> false; the command layer refuses their
    /// commands still in flight). On return they take back exactly the
    /// offices they still hold; what the AI decided meanwhile stays.
    /// Changed only by the rules' <c>PlayerDroppedCommand</c> and
    /// <c>PlayerReturnedCommand</c>, so every machine covers at the same tick.
    /// Saved from governance version 4.
    /// </summary>
    public sealed partial class GovernanceState
    {
        readonly SortedSet<int> m_Dropped = new SortedSet<int>();

        /// <summary>Players who dropped out and have not returned, ascending.</summary>
        public IReadOnlyCollection<int> DroppedPlayers => m_Dropped;

        /// <summary>True when <paramref name="player"/> dropped out and the game covers for them.</summary>
        public bool IsDropped(int player) => m_Dropped.Contains(player);

        /// <summary>True when the head office's holder is a person who dropped out: the AI mayor governs for them.</summary>
        public bool HeadCovered
        {
            get
            {
                int head = Head;
                return GovernanceActors.IsHuman(head) && m_Dropped.Contains(head);
            }
        }

        /// <summary>The offices the game runs for <paramref name="player"/> while they are away: those they hold (not ex officio) and the vacant ones they ran as appointer, in script order.</summary>
        public List<OfficeDefinition> CoveredOffices(int player)
        {
            return m_Dropped.Contains(player) ? Covered(player) : new List<OfficeDefinition>();
        }

        // What the player holds, and the vacant offices they would run as appointer were they here.
        List<OfficeDefinition> Covered(int player) =>
            Definition.Offices.Where(o => o.Filling != OfficeFilling.ExOfficio && (Holds(player, o.Id) || ActingPlayersCounting(o.Id, player).Contains(player))).ToList();

        /// <summary>
        /// <paramref name="player"/> dropped out: the game covers their
        /// offices until <see cref="Return"/>. Records a
        /// <see cref="GovernanceEventKind.CoveredByAi"/> event for each office
        /// covered (the notification of who covers). False, changing nothing,
        /// for an actor who is not a person or a player already dropped.
        /// </summary>
        public bool Drop(int player)
        {
            if (!GovernanceActors.IsHuman(player) || m_Dropped.Contains(player))
            {
                return false;
            }

            List<OfficeDefinition> covered = Covered(player);
            m_Dropped.Add(player);
            foreach (OfficeDefinition o in covered)
            {
                Record(GovernanceEventKind.CoveredByAi, o.Id, player, GovernanceActors.Rules);
            }

            return true;
        }

        /// <summary>
        /// <paramref name="player"/> is back: they act again in every office
        /// they still hold (one lost meanwhile by the rules, an election or
        /// the head's term ending, stays lost). Records a
        /// <see cref="GovernanceEventKind.Returned"/> event for each. False
        /// when they had not dropped.
        /// </summary>
        public bool Return(int player)
        {
            if (!m_Dropped.Remove(player))
            {
                return false;
            }

            foreach (OfficeDefinition o in Covered(player))
            {
                Record(GovernanceEventKind.Returned, o.Id, player, GovernanceActors.Rules);
            }

            return true;
        }

        // ---- saving (version 4) -------------------------------------------------

        void WriteCover(BinaryWriter o)
        {
            o.Write(m_Dropped.Count);
            foreach (int p in m_Dropped)
            {
                o.Write(p);
            }
        }

        void ReadCover(BinaryReader i)
        {
            int count = i.ReadInt32();
            if (count < 0 || count > 4096)
            {
                throw new InvalidDataException($"governance save lists {count} dropped players");
            }

            for (int k = 0; k < count; k++)
            {
                int p = i.ReadInt32();
                if (GovernanceActors.IsHuman(p))
                {
                    m_Dropped.Add(p);
                }
            }
        }
    }

    /// <summary>
    /// What the AI mayor goes by while it covers for a mayor who dropped out
    /// (issue #376): the mayor's own party line and open build promises, and
    /// the mayor's decisions coming due. Plain C#, read from saved politics,
    /// so every machine decides the same.
    /// </summary>
    public static class AiCover
    {
        /// <summary>An agenda in <see cref="PoliticsWorld.MayorAgenda"/>'s form for the governing party (the dropped mayor's): its open build promises, then its stances.</summary>
        public static List<string> Agenda(PoliticsWorld w)
        {
            var agenda = new List<string>();
            Party mayor = w?.MayorParty;
            if (mayor == null)
            {
                return agenda;
            }

            foreach (Promise p in w.Promises)
            {
                if (p.PartyId == mayor.Id && p.Status == PromiseStatus.Open && p.Spec.Kind == PromiseKind.Build)
                {
                    agenda.Add("build:" + p.Spec.Target);
                }
            }

            foreach (Axis a in new[] { Axis.Economy, Axis.Environment, Axis.Growth, Axis.Social })
            {
                agenda.Add($"stance:{a.ToString().ToLowerInvariant()}:{mayor.Ideology[a]}");
            }

            return agenda;
        }

        /// <summary>Proposals waiting for the mayor's decision whose deadline is today or tomorrow, by id: the AI decides them rather than let them lapse.</summary>
        public static List<Proposal> DecisionsDue(PoliticsWorld w)
        {
            if (w == null)
            {
                return new List<Proposal>();
            }

            return w.Proposals
                .Where(p => p.IsOpen && p.Stage == ProposalStage.AwaitingDecision && p.Rule.By == Approver.Mayor && w.Day + 1 >= p.StageEndsDay)
                .OrderBy(p => p.Id)
                .ToList();
        }

        /// <summary>How the governing party decides <paramref name="p"/>: by its line, its voters and the neighbours, and for its own proposals.</summary>
        public static bool Approves(PoliticsWorld w, Proposal p)
        {
            Party mayor = w?.MayorParty;
            if (mayor == null || p == null)
            {
                return false;
            }

            int score = mayor.Ideology.Agreement(p.Stance) / 2;
            long electors = Math.Max(1, p.CityFor + p.CityAgainst);
            score += (int)((p.CityFor - p.CityAgainst) * 100 / electors);
            if (p.LocalOppositionBp >= 5_000) score -= 40;
            if (p.SponsorParty == mayor.Id) score += 300;
            return score > 0;
        }
    }
}
