using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Saving;

namespace OpenSquare.Core.Politics
{
    // Saving and loading the politics of a game. Everything that changes is
    // written field by field in a fixed order (lists by id, dictionaries by
    // key), so the same politics always saves to the same bytes. What is
    // derived (the households' lives, read again each day) is not saved.
    //
    // A proposal's Payload is saved while the proposal is open when it is an
    // IProposalPayload (the player's commands are): its id and bytes, read
    // back by the reader registered for the id (ProposalPayloads). Any other
    // payload, or one whose reader is gone (a mod removed), loads as null and
    // the proposal is carried out from its Effect, or by the requester
    // watching PoliticsWorld.Enacted for its proposal id.
    //
    // Versions: 1 had no payloads; 2 adds them at the very end, so version 1
    // bytes are version 2 bytes with an empty payload list. 3 adds the
    // outages politics is watching (issue #316, RealCityReports.cs) after the
    // payloads; older saves start with none (an ongoing outage is noticed
    // again at the next utility solve). 4 ends with a flag (issue #314): the
    // households' opinions are of the electorate politics reads now (the
    // people model's households). Older saves' were of the stand-in's
    // invented households, so they are dropped on load and the real
    // households form theirs afresh at the next refresh. 5 adds, after that
    // flag, the state's budget and the requests made to the state (issue
    // #325, Lobbying.cs); older saves have none and the budget is set on the
    // next day played. 6 adds, after the lobbying, the settled proposals
    // kept beyond the window (issue #560, SettledHistory); older saves have
    // none, and on load their proposals settled long ago move there (the
    // latest 200 kept). 7 adds, after that, the state's own projects and
    // what the state spent (issue #579): for each lobbying request with any,
    // its id, whether it is the state's own project, whether the city
    // objected, and what the state really spent; older saves have none. 8 adds,
    // after that, the monthly polls by topic (issue #755: day, approval and
    // each topic's satisfaction) and why the parties voted as they did (issue
    // #763: for each proposal that recorded it, its id and each party's seats,
    // basis, loyalty and points); older saves have neither, the polls start on
    // the next day played and their votes show without reasons. 9 adds,
    // after that, the state's works under way (issue #829): for each
    // lobbying request whose works are, its id and the day they end; older
    // saves have none, and their granted requests read as built. 10 adds, after that,
    // what moved the voters of each referendum that recorded it (issue #763: its
    // proposal id, then for those who voted yes and those who voted no their
    // electors and the average points of outlook, town and street); older saves
    // have none and their referendums show without reasons.

    public sealed partial class PoliticsWorld
    {
        /// <summary>The layout version of <see cref="Write"/>; bump it when the layout changes.</summary>
        public const int SaveVersion = 10;

        readonly List<string> m_LoadWarnings = new List<string>();

        /// <summary>What could not be restored when this politics was read from a save (payloads nothing knows any more), in English.</summary>
        public IReadOnlyList<string> LoadWarnings => m_LoadWarnings;

        PoliticsWorld(IPoliticalRules rules, PoliticsServices services, uint seed, int startYear)
        {
            m_Rules = rules ?? throw new ArgumentNullException(nameof(rules));
            m_Services = services ?? new PoliticsServices();
            m_Seed = seed;
            m_StartYear = startYear;
            m_Parties = new List<Party>();
            Electorate = new Electorate(seed);
            News = new NewsFeed();
            National = new NationalGovernment();
        }

        /// <summary>Writes the whole state of politics.</summary>
        public void Write(BinaryWriter o)
        {
            o.Write(m_Seed);
            o.Write(m_StartYear);
            o.Write(Day);
            o.Write(m_Started);
            o.Write(MayorPartyId);
            o.Write(MayorTerms);
            o.Write(NextElectionDay);
            o.Write(PlayerKeepsOffice);
            o.Write(PlayerActsAsState);
            o.Write(Scandals);
            o.Write(m_NextProposalId);
            o.Write(m_NextPromiseId);

            o.Write(m_Parties.Count);
            foreach (Party p in m_Parties) WriteParty(o, p);
            o.Write(m_Poll.Length);
            foreach (long v in m_Poll) o.Write(v);
            WriteInts(o, m_Coalition.OrderBy(x => x).ToList());

            o.Write(m_Seats.Count);
            foreach (KeyValuePair<string, int[]> s in m_Seats.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                o.Write(s.Key);
                WriteInts(o, s.Value);
            }

            o.Write(m_Built.Count);
            foreach (KeyValuePair<string, int> b in m_Built.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                o.Write(b.Key);
                o.Write(b.Value);
            }

            o.Write(m_MayorAgenda.Count);
            foreach (string a in m_MayorAgenda) o.Write(a);

            o.Write(m_Proposals.Count);
            foreach (Proposal p in m_Proposals) WriteProposal(o, p);
            o.Write(m_Promises.Count);
            foreach (Promise p in m_Promises) WritePromise(o, p);
            o.Write(m_Elections.Count);
            foreach (ElectionResult e in m_Elections) WriteElection(o, e);

            o.Write(National.Name ?? string.Empty);
            WriteIdeology(o, National.Ideology);
            o.Write(National.NextElectionDay);
            o.Write(National.TransferFactorBp);

            News.Write(o);
            Electorate.Write(o);
            WritePayloads(o);
            WriteOutages(o);
            o.Write(true); // version 4: the opinions are of the electorate read now (issue #314)
            WriteLobbying(o); // version 5: the state's budget and lobbying (issue #325)
            o.Write(m_SettledHistory.Count); // version 6: settled proposals beyond the window (issue #560)
            foreach (Proposal p in m_SettledHistory) WriteProposal(o, p);
            WriteLobbyFlags(o); // version 7: the state's projects, objections and real spending (issue #579)
            WriteTopicPolls(o); // version 8: opinion over time (issue #755)
            WriteBallots(o); // version 8: why the parties voted as they did (issue #763)
            WriteLobbyWorks(o); // version 9: the state's works under way (issue #829)
            WriteReferendumReasons(o); // version 10: what moved the voters of a referendum (issue #763)
        }

        void WriteTopicPolls(BinaryWriter o)
        {
            o.Write(m_TopicPolls.Count);
            foreach (TopicPoll t in m_TopicPolls)
            {
                o.Write(t.Day);
                o.Write(t.ApprovalBp);
                WriteInts(o, t.SatisfactionBp);
            }
        }

        void ReadTopicPolls(BinaryReader i)
        {
            int count = i.ReadInt32();
            if (count < 0 || count > MaxTopicPolls)
            {
                throw new InvalidDataException($"politics save has {count} monthly polls");
            }

            for (int k = 0; k < count; k++)
            {
                var t = new TopicPoll { Day = i.ReadInt64(), ApprovalBp = i.ReadInt32() };
                int[] topics = ReadInts(i);
                Array.Copy(topics, t.SatisfactionBp, Math.Min(topics.Length, t.SatisfactionBp.Length));
                m_TopicPolls.Add(t);
            }
        }

        /// <summary>The bytes of one saved <see cref="PartyBallot"/>: seats, basis, loyalty and four kinds of points.</summary>
        const int BallotBytes = sizeof(int) + 2 + 4 * sizeof(int);

        void WriteBallots(BinaryWriter o)
        {
            List<Proposal> explained = m_Proposals.Concat(m_SettledHistory).Where(p => p.Vote != null && p.Vote.Ballots.Length > 0).ToList();
            o.Write(explained.Count);
            foreach (Proposal p in explained)
            {
                o.Write(p.Id);
                o.Write(p.Vote.Ballots.Length);
                foreach (PartyBallot b in p.Vote.Ballots)
                {
                    o.Write(b.Seats);
                    o.Write((byte)b.Basis);
                    o.Write((byte)b.Loyalty);
                    o.Write(b.Programme);
                    o.Write(b.Voters);
                    o.Write(b.Neighbours);
                    o.Write(b.Government);
                }
            }
        }

        void ReadBallots(BinaryReader i)
        {
            var byId = new Dictionary<int, Proposal>();
            foreach (Proposal p in m_Proposals.Concat(m_SettledHistory)) byId[p.Id] = p;
            int count = i.ReadInt32();
            if (count < 0 || count > byId.Count)
            {
                throw new InvalidDataException($"politics save explains {count} votes of {byId.Count} proposals");
            }

            for (int k = 0; k < count; k++)
            {
                int id = i.ReadInt32();
                if (!byId.TryGetValue(id, out Proposal p) || p.Vote == null)
                {
                    throw new InvalidDataException($"politics save explains a vote on proposal {id}, which it does not have");
                }

                var ballots = new PartyBallot[BoundedRead.Count(i, BallotBytes, what: "a vote's reasons")];
                for (int n = 0; n < ballots.Length; n++)
                {
                    ballots[n] = new PartyBallot
                    {
                        Seats = i.ReadInt32(),
                        Basis = (VoteBasis)i.ReadByte(),
                        Loyalty = (VoteLoyalty)i.ReadByte(),
                        Programme = i.ReadInt32(),
                        Voters = i.ReadInt32(),
                        Neighbours = i.ReadInt32(),
                        Government = i.ReadInt32(),
                    };
                }

                p.Vote.Ballots = ballots;
            }
        }

        void WriteReferendumReasons(BinaryWriter o)
        {
            List<Proposal> explained = m_Proposals.Concat(m_SettledHistory).Where(p => p.Vote != null && p.Vote.Why != null).ToList();
            o.Write(explained.Count);
            foreach (Proposal p in explained)
            {
                o.Write(p.Id);
                WriteGroup(o, p.Vote.Why.Yes);
                WriteGroup(o, p.Vote.Why.No);
            }
        }

        static void WriteGroup(BinaryWriter o, in ReferendumGroup g)
        {
            o.Write(g.Electors);
            o.Write(g.Outlook);
            o.Write(g.Town);
            o.Write(g.Street);
        }

        static ReferendumGroup ReadGroup(BinaryReader i) => new ReferendumGroup
        {
            Electors = i.ReadInt64(),
            Outlook = i.ReadInt32(),
            Town = i.ReadInt32(),
            Street = i.ReadInt32(),
        };

        void ReadReferendumReasons(BinaryReader i)
        {
            var byId = new Dictionary<int, Proposal>();
            foreach (Proposal p in m_Proposals.Concat(m_SettledHistory)) byId[p.Id] = p;
            int count = i.ReadInt32();
            if (count < 0 || count > byId.Count)
            {
                throw new InvalidDataException($"politics save explains {count} referendums of {byId.Count} proposals");
            }

            for (int k = 0; k < count; k++)
            {
                int id = i.ReadInt32();
                if (!byId.TryGetValue(id, out Proposal p) || p.Vote == null)
                {
                    throw new InvalidDataException($"politics save explains a referendum on proposal {id}, which it does not have");
                }

                p.Vote.Why = new ReferendumReasons { Yes = ReadGroup(i), No = ReadGroup(i) };
            }
        }

        void WriteLobbyFlags(BinaryWriter o)
        {
            List<LobbyRequest> marked = m_Lobbies.Where(r => r.FromState || r.Objected || r.SpentCents != 0).ToList();
            o.Write(marked.Count);
            foreach (LobbyRequest r in marked)
            {
                o.Write(r.Id);
                o.Write((byte)((r.FromState ? 1 : 0) | (r.Objected ? 2 : 0)));
                o.Write(r.SpentCents);
            }
        }

        void WriteLobbyWorks(BinaryWriter o)
        {
            List<LobbyRequest> building = m_Lobbies.Where(r => r.WorksUnderWay).ToList();
            o.Write(building.Count);
            foreach (LobbyRequest r in building)
            {
                o.Write(r.Id);
                o.Write(r.WorksEndDay);
            }
        }

        void ReadLobbyWorks(BinaryReader i)
        {
            int count = i.ReadInt32();
            if (count < 0 || count > m_Lobbies.Count)
            {
                throw new InvalidDataException($"politics save has works under way for {count} of {m_Lobbies.Count} lobbying requests");
            }

            for (int k = 0; k < count; k++)
            {
                int id = i.ReadInt32();
                long end = i.ReadInt64();
                LobbyRequest r = m_Lobbies.FirstOrDefault(x => x.Id == id) ?? throw new InvalidDataException($"politics save has works for lobbying request {id}, which it does not have");
                r.WorksUnderWay = true;
                r.WorksEndDay = end;
            }
        }

        void ReadLobbyFlags(BinaryReader i)
        {
            int count = i.ReadInt32();
            if (count < 0 || count > m_Lobbies.Count)
            {
                throw new InvalidDataException($"politics save marks {count} of {m_Lobbies.Count} lobbying requests");
            }

            for (int k = 0; k < count; k++)
            {
                int id = i.ReadInt32();
                byte flags = i.ReadByte();
                long spent = i.ReadInt64();
                LobbyRequest r = m_Lobbies.FirstOrDefault(x => x.Id == id) ?? throw new InvalidDataException($"politics save marks lobbying request {id}, which it does not have");
                r.FromState = (flags & 1) != 0;
                r.Objected = (flags & 2) != 0;
                r.SpentCents = spent;
            }
        }

        /// <summary>
        /// Rebuilds politics written by <see cref="Write"/>, under the rules and
        /// services of the loaded game. <paramref name="version"/> is the
        /// layout the bytes were written with (<see cref="SaveVersion"/> or older).
        /// </summary>
        public static PoliticsWorld Read(BinaryReader i, IPoliticalRules rules, PoliticsServices services, int version = SaveVersion)
        {
            if (version < 1 || version > SaveVersion)
            {
                throw new InvalidDataException($"politics save version {version} is not one this game reads (1 to {SaveVersion})");
            }

            uint seed = i.ReadUInt32();
            int startYear = i.ReadInt32();
            var w = new PoliticsWorld(rules, services, seed, startYear);
            w.Day = i.ReadInt64();
            w.m_Started = i.ReadBoolean();
            w.MayorPartyId = i.ReadInt32();
            w.MayorTerms = i.ReadInt32();
            w.NextElectionDay = i.ReadInt64();
            w.PlayerKeepsOffice = i.ReadBoolean();
            w.PlayerActsAsState = i.ReadBoolean();
            w.Scandals = i.ReadInt32();
            w.m_NextProposalId = i.ReadInt32();
            w.m_NextPromiseId = i.ReadInt32();

            int parties = i.ReadInt32();
            for (int k = 0; k < parties; k++) w.m_Parties.Add(ReadParty(i));
            w.m_Poll = new long[BoundedRead.Count(i, sizeof(long), what: "the poll")];
            for (int k = 0; k < w.m_Poll.Length; k++) w.m_Poll[k] = i.ReadInt64();
            foreach (int id in ReadInts(i)) w.m_Coalition.Add(id);

            int bodies = i.ReadInt32();
            for (int k = 0; k < bodies; k++)
            {
                string id = i.ReadString();
                w.m_Seats[id] = ReadInts(i);
            }

            int built = i.ReadInt32();
            for (int k = 0; k < built; k++)
            {
                string tag = i.ReadString();
                w.m_Built[tag] = i.ReadInt32();
            }

            int agenda = i.ReadInt32();
            for (int k = 0; k < agenda; k++) w.m_MayorAgenda.Add(i.ReadString());

            int proposals = i.ReadInt32();
            for (int k = 0; k < proposals; k++) w.m_Proposals.Add(ReadProposal(i));
            int promises = i.ReadInt32();
            for (int k = 0; k < promises; k++) w.m_Promises.Add(ReadPromise(i));
            int elections = i.ReadInt32();
            for (int k = 0; k < elections; k++) w.m_Elections.Add(ReadElection(i));

            w.National.Name = i.ReadString();
            w.National.Ideology = ReadIdeology(i);
            w.National.NextElectionDay = i.ReadInt64();
            w.National.TransferFactorBp = i.ReadInt32();

            w.News.Read(i);
            w.Electorate.Read(i);
            if (version >= 2)
            {
                w.ReadPayloads(i);
            }

            if (version >= 3)
            {
                w.ReadOutages(i);
            }

            // Before version 4 (issue #314) the opinions were the stand-in electorate's invented
            // households, whose ids would be mistaken for real ones: the real households start afresh.
            if (version < 4 || !i.ReadBoolean())
            {
                w.Electorate.ForgetOpinions();
            }

            if (version >= 5)
            {
                w.ReadLobbying(i);
            }

            if (version >= 6)
            {
                int history = i.ReadInt32();
                if (history < 0 || history > MaxSettledHistory)
                {
                    throw new InvalidDataException($"politics save has {history} settled proposals in its history");
                }

                for (int k = 0; k < history; k++) w.m_SettledHistory.Add(ReadProposal(i));
            }

            if (version >= 7)
            {
                w.ReadLobbyFlags(i);
            }

            if (version >= 8)
            {
                w.ReadTopicPolls(i);
                w.ReadBallots(i);
            }

            if (version >= 9)
            {
                w.ReadLobbyWorks(i);
            }

            if (version >= 10)
            {
                w.ReadReferendumReasons(i);
            }

            // The open index, and (a save from before version 6) proposals settled long ago into the history.
            w.IndexProposals();
            w.RetireProposals();
            return w;
        }

        /// <summary>The payloads of open proposals that can be saved, by proposal id, in proposal order.</summary>
        void WritePayloads(BinaryWriter o)
        {
            List<Proposal> kept = m_Proposals.Where(p => p.IsOpen && p.Payload is IProposalPayload).ToList();
            o.Write(kept.Count);
            foreach (Proposal p in kept)
            {
                o.Write(p.Id);
                ProposalPayloads.Write(o, (IProposalPayload)p.Payload);
            }
        }

        void ReadPayloads(BinaryReader i)
        {
            int count = i.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                int id = i.ReadInt32();
                object payload = ProposalPayloads.Read(i, out string warning);
                if (warning != null)
                {
                    m_LoadWarnings.Add(warning);
#if UNITY_5_3_OR_NEWER
                    UnityEngine.Debug.LogWarning("OpenSquare: " + warning);
#endif
                }

                Proposal p = m_Proposals.FirstOrDefault(x => x.Id == id);
                if (p != null)
                {
                    p.Payload = payload;
                }
            }
        }

        // ---------- pieces ----------

        static void WriteParty(BinaryWriter o, Party p)
        {
            o.Write(p.Id);
            o.Write(p.Name ?? string.Empty);
            o.Write(p.ShortName ?? string.Empty);
            o.Write((byte)p.Colour);
            WriteIdeology(o, p.Ideology);
            o.Write(p.IsPlayer);
            o.Write(p.TrustBp);
            o.Write(p.FundsCents);
            o.Write(p.LastVotes);
            o.Write(p.CampaignCents);
            o.Write(p.Goals.Count);
            foreach (PromiseSpec g in p.Goals) WriteSpec(o, g);
        }

        static Party ReadParty(BinaryReader i)
        {
            var p = new Party
            {
                Id = i.ReadInt32(),
                Name = i.ReadString(),
                ShortName = i.ReadString(),
                Colour = (PartyColour)i.ReadByte(),
                Ideology = ReadIdeology(i),
                IsPlayer = i.ReadBoolean(),
                TrustBp = i.ReadInt32(),
                FundsCents = i.ReadInt64(),
                LastVotes = i.ReadInt64(),
                CampaignCents = i.ReadInt64(),
            };
            int goals = i.ReadInt32();
            for (int k = 0; k < goals; k++) p.Goals.Add(ReadSpec(i));
            return p;
        }

        static void WriteSpec(BinaryWriter o, PromiseSpec s)
        {
            o.Write((byte)s.Kind);
            WriteString(o, s.Target);
            o.Write((byte)s.Topic);
            WriteIdeology(o, s.Stance);
            WriteString(o, s.Text);
            WriteString(o, s.TargetName);
        }

        static PromiseSpec ReadSpec(BinaryReader i) => new PromiseSpec
        {
            Kind = (PromiseKind)i.ReadByte(),
            Target = ReadString(i),
            Topic = (Topic)i.ReadByte(),
            Stance = ReadIdeology(i),
            Text = ReadString(i),
            TargetName = ReadString(i),
        };

        static void WritePromise(BinaryWriter o, Promise p)
        {
            o.Write(p.Id);
            o.Write(p.PartyId);
            WriteSpec(o, p.Spec);
            o.Write(p.MadeDay);
            o.Write(p.DueDay);
            o.Write(p.Baseline);
            o.Write((byte)p.Status);
            o.Write(p.SettledDay);
            o.Write(p.CoalitionTerm);
            o.Write(p.WithParty);
        }

        static Promise ReadPromise(BinaryReader i) => new Promise
        {
            Id = i.ReadInt32(),
            PartyId = i.ReadInt32(),
            Spec = ReadSpec(i),
            MadeDay = i.ReadInt64(),
            DueDay = i.ReadInt64(),
            Baseline = i.ReadInt64(),
            Status = (PromiseStatus)i.ReadByte(),
            SettledDay = i.ReadInt64(),
            CoalitionTerm = i.ReadBoolean(),
            WithParty = i.ReadInt32(),
        };

        static void WriteProposal(BinaryWriter o, Proposal p)
        {
            o.Write(p.Id);
            WriteString(o, p.Kind);
            WriteText(o, p.Title);
            o.Write(p.CostCents);
            o.Write(p.HasLocation);
            o.Write(p.Location.X);
            o.Write(p.Location.Z);
            o.Write(p.RadiusM);
            WriteInts(o, p.LocalImpactBp);
            WriteInts(o, p.CityImpactBp);
            WriteIdeology(o, p.Stance);
            o.Write(p.Contested);
            WriteString(o, p.Effect.Kind);
            WriteString(o, p.Effect.Target);
            o.Write(p.Effect.Value);
            o.Write(p.SponsorParty);

            o.Write((byte)p.Rule.By);
            WriteString(o, p.Rule.BodyId);
            o.Write((byte)p.Rule.Majority);
            o.Write(p.Rule.ConsultationDays);
            o.Write(p.Rule.StateOpinion);
            o.Write(p.Rule.ReferendumAllowed);

            o.Write((byte)p.Stage);
            o.Write(p.SubmittedDay);
            o.Write(p.StageEndsDay);
            o.Write(p.GoesToReferendum);
            o.Write(p.StateOpinion);
            o.Write(p.LocalOpposed);
            o.Write(p.LocalElectors);
            o.Write(p.CityFor);
            o.Write(p.CityAgainst);
            o.Write(p.SettledDay);
            o.Write(p.PlayerVote.HasValue);
            o.Write((byte)(p.PlayerVote ?? Vote.Abstain));
            o.Write(p.DelayDays);

            o.Write(p.Petition != null);
            if (p.Petition != null)
            {
                Petition t = p.Petition;
                o.Write(t.StartedDay);
                o.Write(t.Signatures);
                o.Write(t.Needed);
                o.Write(t.ForReferendum);
                o.Write(t.Delivered);
                o.Write(t.ByPlayer);
                o.Write(t.Protests);
                o.Write(t.LastProtestDay);
            }

            o.Write(p.Vote != null);
            if (p.Vote != null)
            {
                VoteRecord v = p.Vote;
                o.Write(v.Day);
                WriteString(o, v.BodyId);
                o.Write(v.Referendum);
                o.Write(v.For);
                o.Write(v.Against);
                o.Write(v.Abstain);
                o.Write(v.Total);
                o.Write(v.Passed);
                o.Write(v.ByParty.Length);
                foreach (Vote b in v.ByParty) o.Write((byte)b);
            }
        }

        static Proposal ReadProposal(BinaryReader i)
        {
            var p = new Proposal
            {
                Id = i.ReadInt32(),
                Kind = ReadString(i),
                Title = ReadText(i),
                CostCents = i.ReadInt64(),
                HasLocation = i.ReadBoolean(),
            };
            int x = i.ReadInt32(), z = i.ReadInt32();
            p.Location = new MapPoint(x, z);
            p.RadiusM = i.ReadInt32();
            p.LocalImpactBp = ReadInts(i);
            p.CityImpactBp = ReadInts(i);
            p.Stance = ReadIdeology(i);
            p.Contested = i.ReadBoolean();
            p.Effect = new ProposalEffect { Kind = ReadString(i), Target = ReadString(i), Value = i.ReadInt64() };
            p.SponsorParty = i.ReadInt32();
            p.Rule = new ApprovalRule
            {
                By = (Approver)i.ReadByte(),
                BodyId = ReadString(i),
                Majority = (VoteMajority)i.ReadByte(),
                ConsultationDays = i.ReadInt32(),
                StateOpinion = i.ReadBoolean(),
                ReferendumAllowed = i.ReadBoolean(),
            };
            p.Stage = (ProposalStage)i.ReadByte();
            p.SubmittedDay = i.ReadInt64();
            p.StageEndsDay = i.ReadInt64();
            p.GoesToReferendum = i.ReadBoolean();
            p.StateOpinion = i.ReadInt32();
            p.LocalOpposed = i.ReadInt64();
            p.LocalElectors = i.ReadInt64();
            p.CityFor = i.ReadInt64();
            p.CityAgainst = i.ReadInt64();
            p.SettledDay = i.ReadInt64();
            bool hasVote = i.ReadBoolean();
            var vote = (Vote)i.ReadByte();
            p.PlayerVote = hasVote ? vote : (Vote?)null;
            p.DelayDays = i.ReadInt32();

            if (i.ReadBoolean())
            {
                p.Petition = new Petition
                {
                    StartedDay = i.ReadInt64(),
                    Signatures = i.ReadInt64(),
                    Needed = i.ReadInt64(),
                    ForReferendum = i.ReadInt64(),
                    Delivered = i.ReadBoolean(),
                    ByPlayer = i.ReadBoolean(),
                    Protests = i.ReadInt32(),
                    LastProtestDay = i.ReadInt64(),
                };
            }

            if (i.ReadBoolean())
            {
                var v = new VoteRecord
                {
                    Day = i.ReadInt64(),
                    BodyId = ReadString(i),
                    Referendum = i.ReadBoolean(),
                    For = i.ReadInt64(),
                    Against = i.ReadInt64(),
                    Abstain = i.ReadInt64(),
                    Total = i.ReadInt64(),
                    Passed = i.ReadBoolean(),
                };
                v.ByParty = new Vote[BoundedRead.Count(i, 1, what: "a vote")];
                for (int k = 0; k < v.ByParty.Length; k++) v.ByParty[k] = (Vote)i.ReadByte();
                p.Vote = v;
            }

            return p;
        }

        static void WriteElection(BinaryWriter o, ElectionResult e)
        {
            o.Write(e.Day);
            o.Write(e.Electors);
            o.Write(e.Turnout);
            o.Write(e.Votes.Length);
            foreach (long v in e.Votes) o.Write(v);
            o.Write(e.Seats.Count);
            foreach (KeyValuePair<string, int[]> s in e.Seats.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                o.Write(s.Key);
                WriteInts(o, s.Value);
            }

            o.Write(e.MayorParty);
            o.Write(e.PlayerWon);
        }

        static ElectionResult ReadElection(BinaryReader i)
        {
            var e = new ElectionResult { Day = i.ReadInt64(), Electors = i.ReadInt64(), Turnout = i.ReadInt64() };
            e.Votes = new long[BoundedRead.Count(i, sizeof(long), what: "an election")];
            for (int k = 0; k < e.Votes.Length; k++) e.Votes[k] = i.ReadInt64();
            int bodies = i.ReadInt32();
            for (int k = 0; k < bodies; k++)
            {
                string id = i.ReadString();
                e.Seats[id] = ReadInts(i);
            }

            e.MayorParty = i.ReadInt32();
            e.PlayerWon = i.ReadBoolean();
            return e;
        }

        // ---------- small values ----------

        internal static void WriteIdeology(BinaryWriter o, Ideology v)
        {
            o.Write((sbyte)v.Economy);
            o.Write((sbyte)v.Environment);
            o.Write((sbyte)v.Growth);
            o.Write((sbyte)v.Social);
        }

        internal static Ideology ReadIdeology(BinaryReader i) => new Ideology(i.ReadSByte(), i.ReadSByte(), i.ReadSByte(), i.ReadSByte());

        internal static void WriteInts(BinaryWriter o, IReadOnlyList<int> values)
        {
            o.Write(values.Count);
            foreach (int v in values) o.Write(v);
        }

        internal static int[] ReadInts(BinaryReader i)
        {
            var v = new int[BoundedRead.Count(i, sizeof(int), what: "a list of numbers")];
            for (int k = 0; k < v.Length; k++) v[k] = i.ReadInt32();
            return v;
        }

        /// <summary>A string that may be null.</summary>
        internal static void WriteString(BinaryWriter o, string s)
        {
            o.Write(s != null);
            if (s != null) o.Write(s);
        }

        internal static string ReadString(BinaryReader i) => i.ReadBoolean() ? i.ReadString() : null;

        internal static void WriteText(BinaryWriter o, LocalText t)
        {
            o.Write(t.English ?? string.Empty);
            WriteArgs(o, t.Args);
        }

        internal static LocalText ReadText(BinaryReader i)
        {
            string english = i.ReadString();
            return new LocalText(english, ReadArgs(i));
        }

        /// <summary>Text values: names, numbers and nested texts.</summary>
        internal static void WriteArgs(BinaryWriter o, object[] args)
        {
            args = args ?? Array.Empty<object>();
            o.Write(args.Length);
            foreach (object a in args)
            {
                switch (a)
                {
                    case null: o.Write((byte)0); break;
                    case string s: o.Write((byte)1); o.Write(s); break;
                    case LocalText t: o.Write((byte)3); WriteText(o, t); break;
                    case int n: o.Write((byte)2); o.Write((long)n); break;
                    case long n: o.Write((byte)2); o.Write(n); break;
                    default: o.Write((byte)1); o.Write(Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)); break;
                }
            }
        }

        internal static object[] ReadArgs(BinaryReader i)
        {
            var args = new object[BoundedRead.Count(i, 1, 256, "a proposal's arguments")];
            for (int k = 0; k < args.Length; k++)
            {
                switch (i.ReadByte())
                {
                    case 0: args[k] = null; break;
                    case 1: args[k] = i.ReadString(); break;
                    case 2: args[k] = i.ReadInt64(); break;
                    default: args[k] = ReadText(i); break;
                }
            }

            return args;
        }
    }

    public sealed partial class NewsFeed
    {
        internal void Write(BinaryWriter o)
        {
            o.Write(m_NextId);
            o.Write(m_Items.Count);
            foreach (NewsItem n in m_Items)
            {
                o.Write(n.Id);
                o.Write(n.Day);
                o.Write((byte)n.Kind);
                o.Write(n.Headline ?? string.Empty);
                PoliticsWorld.WriteArgs(o, n.Args);
                PoliticsWorld.WriteString(o, n.Body);
                o.Write(n.PartyId);
                o.Write(n.Sentiment);
                o.Write(n.HasLocation);
                o.Write(n.Location.X);
                o.Write(n.Location.Z);
                o.Write(n.RadiusM);
                o.Write(n.DecayDays);
                o.Write(n.Importance);
            }
        }

        internal void Read(BinaryReader i)
        {
            m_NextId = i.ReadInt64();
            int count = i.ReadInt32();
            m_Items.Clear();
            for (int k = 0; k < count; k++)
            {
                var n = new NewsItem
                {
                    Id = i.ReadInt64(),
                    Day = i.ReadInt64(),
                    Kind = (NewsKind)i.ReadByte(),
                    Headline = i.ReadString(),
                    Args = PoliticsWorld.ReadArgs(i),
                    Body = PoliticsWorld.ReadString(i),
                    PartyId = i.ReadInt32(),
                    Sentiment = i.ReadInt32(),
                    HasLocation = i.ReadBoolean(),
                };
                int x = i.ReadInt32(), z = i.ReadInt32();
                n.Location = new MapPoint(x, z);
                n.RadiusM = i.ReadInt32();
                n.DecayDays = i.ReadInt32();
                n.Importance = i.ReadInt32();
                m_Items.Add(n);
            }
        }
    }

    public sealed partial class Electorate
    {
        internal void Write(BinaryWriter o)
        {
            o.Write(Electors);
            o.Write(ApprovalBp);
            PoliticsWorld.WriteInts(o, TopicSatisfaction);
            List<HouseholdOpinion> all = m_ById.Values.OrderBy(h => h.Id).ToList();
            o.Write(all.Count);
            foreach (HouseholdOpinion h in all)
            {
                o.Write(h.Id);
                PoliticsWorld.WriteIdeology(o, h.Ideology);
                PoliticsWorld.WriteInts(o, h.Satisfaction);
                PoliticsWorld.WriteInts(o, h.Weight);
                o.Write(h.MoodBp);
                o.Write(h.ApprovalBp);
                o.Write(h.Intention);
                o.Write(h.Initialised);
            }
        }

        /// <summary>
        /// Drops every household's opinion (a save from before issue #314,
        /// whose opinions were the stand-in's): the households read at the next
        /// refresh form theirs afresh. The city-wide figures stay until then.
        /// </summary>
        internal void ForgetOpinions()
        {
            m_ById.Clear();
            m_Opinions.Clear();
            m_Voters.Clear();
        }

        internal void Read(BinaryReader i)
        {
            Electors = i.ReadInt64();
            ApprovalBp = i.ReadInt32();
            int[] topics = PoliticsWorld.ReadInts(i);
            Array.Copy(topics, TopicSatisfaction, Math.Min(topics.Length, TopicSatisfaction.Length));
            int count = i.ReadInt32();
            m_ById.Clear();
            for (int k = 0; k < count; k++)
            {
                var h = new HouseholdOpinion { Id = i.ReadInt32(), Ideology = PoliticsWorld.ReadIdeology(i) };
                int[] s = PoliticsWorld.ReadInts(i);
                int[] w = PoliticsWorld.ReadInts(i);
                Array.Copy(s, h.Satisfaction, Math.Min(s.Length, h.Satisfaction.Length));
                Array.Copy(w, h.Weight, Math.Min(w.Length, h.Weight.Length));
                h.MoodBp = i.ReadInt32();
                h.ApprovalBp = i.ReadInt32();
                h.Intention = i.ReadInt32();
                h.Initialised = i.ReadBoolean();
                m_ById[h.Id] = h;
            }
        }
    }
}
