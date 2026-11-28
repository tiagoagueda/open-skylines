using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// What a neighbour governed by players runs besides its government
    /// (issue #442): a budget of its own (taxes, fees, loans, what its
    /// players build is paid from it), politics of its own (its assembly,
    /// proposals, votes, elections, its electorate the households on its
    /// land) and its census, counted on its land. They are made at a tick
    /// boundary on every machine (<see cref="EnsureNeighbourWorlds"/>), never
    /// when something only looks, and saved in the <c>governance</c> section
    /// after each neighbour's government (layout 6). While one of its
    /// commands applies, <see cref="EnterMunicipality"/> makes them the
    /// economy's budget and the running politics.
    /// </summary>
    public static partial class GovernanceSession
    {
        /// <summary>The largest saved budget or politics of a neighbour read back (a save holding more is refused).</summary>
        public const int MaxWorldBytes = 64 << 20;

        sealed class NeighbourWorld
        {
            public MunicipalBudget Budget;
            public byte[] PendingBudget;
            public PoliticsWorld Politics;
            public byte[] PendingPolitics;
            public int PendingPoliticsVersion;
            public MunicipalCensus Census = new MunicipalCensus();
            public int ElectionPlayer = GovernanceActors.Ai;
            public bool? WasMayor;
        }

        static readonly SortedDictionary<byte, NeighbourWorld> s_Worlds = new SortedDictionary<byte, NeighbourWorld>();

        /// <summary>The territory layer's value at a map point (the municipality's number there); set by the government system, which can reach the map. Null: nobody lives on any neighbour's land.</summary>
        public static Func<MapPoint, byte> TerritoryAt;

        /// <summary>Called when a neighbour's own politics enacts a proposal: the government system sets it and carries the proposal out in that municipality.</summary>
        public static Action<byte, Proposal> NeighbourEnacted;

        static NeighbourWorld WorldOf(byte municipality)
        {
            if (!s_Neighbours.ContainsKey(municipality))
            {
                return null;
            }

            if (!s_Worlds.TryGetValue(municipality, out NeighbourWorld w))
            {
                w = new NeighbourWorld();
                s_Worlds[municipality] = w;
            }

            return w;
        }

        /// <summary>A neighbour's own budget, or null (the governed municipality, a neighbour without a government, or no economy yet). Never makes one.</summary>
        public static MunicipalBudget BudgetOf(byte municipality) =>
            s_Worlds.TryGetValue(municipality, out NeighbourWorld w) ? w.Budget : null;

        /// <summary>A neighbour's own politics, or null. Never makes one.</summary>
        public static PoliticsWorld PoliticsOf(byte municipality) =>
            s_Worlds.TryGetValue(municipality, out NeighbourWorld w) ? w.Politics : null;

        /// <summary>A neighbour's census, or null (not governed by players).</summary>
        public static MunicipalCensus CensusOf(byte municipality) =>
            s_Neighbours.ContainsKey(municipality) && s_Worlds.TryGetValue(municipality, out NeighbourWorld w) ? w.Census : null;

        /// <summary>The person a neighbour's elections are about (its head seated in the lobby), or <see cref="GovernanceActors.Ai"/>.</summary>
        public static int ElectionPlayerOf(byte municipality) =>
            s_Worlds.TryGetValue(municipality, out NeighbourWorld w) ? w.ElectionPlayer : GovernanceActors.Ai;

        /// <summary>Sets the person a neighbour's elections are about (the lobby's head of it). False for a neighbour without a government.</summary>
        public static bool SetElectionPlayer(byte municipality, int player)
        {
            NeighbourWorld w = WorldOf(municipality);
            if (w == null)
            {
                return false;
            }

            w.ElectionPlayer = GovernanceActors.IsHuman(player) ? player : GovernanceActors.Ai;
            return true;
        }

        /// <summary>The month's count of a neighbour's land (the government system's, from the full simulation).</summary>
        public static void SetCensus(byte municipality, MunicipalCensus census)
        {
            NeighbourWorld w = WorldOf(municipality);
            if (w != null && census != null)
            {
                w.Census = census;
            }
        }

        /// <summary>
        /// Gives every neighbour government its budget (with the economy's
        /// fiscal rules) and its politics (under the governed municipality's
        /// political rules) when they are missing, from the save when it held
        /// them. Called by the government system each tick, the same on every
        /// machine; does nothing for what cannot be made yet.
        /// </summary>
        public static void EnsureNeighbourWorlds(long calendarMs)
        {
            foreach (byte n in s_Neighbours.Keys)
            {
                NeighbourWorld w = WorldOf(n);
                if (w.Budget == null && EconomySession.Rules != null)
                {
                    var budget = new MunicipalBudget(EconomySession.Rules, calendarMs);
                    if (w.PendingBudget != null)
                    {
                        using (var reader = new BinaryReader(new MemoryStream(w.PendingBudget)))
                        {
                            budget.Read(reader);
                        }

                        w.PendingBudget = null;
                    }

                    w.Budget = budget;
                }

                PoliticsWorld home = PoliticsSession.Home;
                if (w.Politics == null && home != null)
                {
                    var services = new PoliticsServices { Voters = new TerritoryVoters(() => PoliticsSession.Services.Voters, n), City = new NeighbourCity(n) };
                    PoliticsWorld politics;
                    if (w.PendingPolitics != null)
                    {
                        using (var reader = new BinaryReader(new MemoryStream(w.PendingPolitics)))
                        {
                            politics = PoliticsWorld.Read(reader, home.Rules, services, w.PendingPoliticsVersion);
                        }

                        w.PendingPolitics = null;
                        w.WasMayor = politics.PlayerIsMayor;   // a loaded game already holds its offices
                    }
                    else
                    {
                        politics = new PoliticsWorld(home.Rules, services, unchecked(home.Seed * 31u + n), calendarMs);
                    }

                    politics.PlayerKeepsOffice = home.PlayerKeepsOffice;
                    politics.PlayerActsAsState = home.PlayerActsAsState;
                    byte number = n;
                    politics.Enacted += p => NeighbourEnacted?.Invoke(number, p);
                    w.Politics = politics;
                }
            }
        }

        /// <summary>
        /// A day of each neighbour's politics, and its elections followed: the
        /// person the elections are about (<see cref="ElectionPlayerOf"/>)
        /// wins the head office or sits in the opposition, as in the governed
        /// municipality. Called by the government system each tick.
        /// </summary>
        public static void StepNeighbourPolitics(long calendarMs, long dayNumber)
        {
            foreach (KeyValuePair<byte, NeighbourWorld> pair in s_Worlds)
            {
                NeighbourWorld w = pair.Value;
                if (w.Politics == null || !s_Neighbours.TryGetValue(pair.Key, out GovernanceState government))
                {
                    continue;
                }

                if (!w.Politics.Started || w.Politics.Day < dayNumber)
                {
                    using (EnterMunicipality(pair.Key))
                    {
                        w.Politics.StepDay(calendarMs);
                    }
                }

                bool mayor = w.Politics.PlayerIsMayor;
                if (w.WasMayor != mayor)
                {
                    if (GovernanceActors.IsHuman(w.ElectionPlayer))
                    {
                        government.SyncElection(w.ElectionPlayer, mayor);
                    }

                    w.WasMayor = mayor;
                }
            }
        }

        /// <summary>
        /// Closes the month of each neighbour's budget: its residents' local
        /// taxes and fees under its own rates (from its census), the state's
        /// transfers, its upkeep and its loans. Called by the government system
        /// on the first tick of a month, after the census.
        /// </summary>
        public static void CloseNeighbourMonths(long calendarMs)
        {
            foreach (KeyValuePair<byte, NeighbourWorld> pair in s_Worlds)
            {
                MunicipalBudget budget = pair.Value.Budget;
                if (budget == null || !s_Neighbours.ContainsKey(pair.Key))
                {
                    continue;
                }

                MunicipalCensus census = pair.Value.Census;
                if (census.LocalTaxCents > 0)
                {
                    budget.Receive("tax:residents", census.LocalTaxCents);
                }

                budget.CloseMonth(calendarMs, census.Residents, _ => false);
            }
        }

        /// <summary>
        /// While the returned handle lives, <paramref name="municipality"/>'s
        /// budget is the economy's (<see cref="BudgetScope"/>) and its politics
        /// the running politics (<see cref="PoliticsSession.Scoped"/>), so a
        /// command of one of its players is paid from its budget and put to its
        /// assembly. The governed municipality, or a neighbour without them:
        /// the governed municipality's, as always. Main thread; dispose in reverse order.
        /// </summary>
        public static IDisposable EnterMunicipality(byte municipality)
        {
            MunicipalBudget budget = null;
            PoliticsWorld politics = null;
            if (municipality != HomeMunicipality && s_Neighbours.ContainsKey(municipality) && s_Worlds.TryGetValue(municipality, out NeighbourWorld w))
            {
                budget = w.Budget;
                politics = w.Politics;
            }

            if (budget == BudgetScope.Override && politics == PoliticsSession.Scoped)
            {
                return NoScope.Instance;
            }

            var scope = new Scope(BudgetScope.Override, PoliticsSession.Scoped);
            BudgetScope.Override = budget;
            PoliticsSession.Scoped = politics;
            return scope;
        }

        sealed class NoScope : IDisposable
        {
            public static readonly NoScope Instance = new NoScope();

            public void Dispose()
            {
            }
        }

        sealed class Scope : IDisposable
        {
            readonly MunicipalBudget m_Budget;
            readonly PoliticsWorld m_Politics;
            bool m_Done;

            public Scope(MunicipalBudget budget, PoliticsWorld politics)
            {
                m_Budget = budget;
                m_Politics = politics;
            }

            public void Dispose()
            {
                if (m_Done) return;
                m_Done = true;
                BudgetScope.Override = m_Budget;
                PoliticsSession.Scoped = m_Politics;
            }
        }

        static void ClearWorlds()
        {
            s_Worlds.Clear();
            BudgetScope.Override = null;
            PoliticsSession.Scoped = null;
        }

        // ---- saving (municipalities layout 2) ----------------------------------------

        static void WriteWorld(BinaryWriter o, byte municipality)
        {
            s_Worlds.TryGetValue(municipality, out NeighbourWorld w);
            o.Write(w?.ElectionPlayer ?? GovernanceActors.Ai);

            byte[] budget = w?.PendingBudget;
            if (w?.Budget != null)
            {
                using var m = new MemoryStream();
                using (var b = new BinaryWriter(m)) w.Budget.Write(b);
                budget = m.ToArray();
            }

            WriteBlob(o, budget);

            byte[] politics = w?.PendingPolitics;
            int version = w?.PendingPoliticsVersion ?? 0;
            if (w?.Politics != null)
            {
                using var m = new MemoryStream();
                using (var b = new BinaryWriter(m)) w.Politics.Write(b);
                politics = m.ToArray();
                version = PoliticsWorld.SaveVersion;
            }

            o.Write(politics != null ? version : 0);
            WriteBlob(o, politics);
            (w?.Census ?? new MunicipalCensus()).Write(o);
        }

        static void ReadWorld(BinaryReader i, byte municipality)
        {
            var w = new NeighbourWorld { ElectionPlayer = i.ReadInt32() };
            if (!GovernanceActors.IsHuman(w.ElectionPlayer) && w.ElectionPlayer != GovernanceActors.Ai)
            {
                throw new InvalidDataException($"neighbour {municipality}'s elections are about actor {w.ElectionPlayer}");
            }

            w.PendingBudget = ReadBlob(i);
            int version = i.ReadInt32();
            w.PendingPolitics = ReadBlob(i);
            if (w.PendingPolitics != null && (version < 1 || version > PoliticsWorld.SaveVersion))
            {
                throw new InvalidDataException($"neighbour {municipality}'s politics has layout {version}");
            }

            w.PendingPoliticsVersion = version;
            w.Census = MunicipalCensus.Read(i);
            s_Worlds[municipality] = w;
        }

        static void WriteBlob(BinaryWriter o, byte[] bytes)
        {
            o.Write(bytes != null);
            if (bytes == null) return;
            o.Write(bytes.Length);
            o.Write(bytes);
        }

        static byte[] ReadBlob(BinaryReader i)
        {
            if (!i.ReadBoolean()) return null;
            int length = i.ReadInt32();
            if (length < 0 || length > MaxWorldBytes)
            {
                throw new InvalidDataException($"a neighbour's saved block of {length} bytes");
            }

            byte[] bytes = i.ReadBytes(length);
            if (bytes.Length != length)
            {
                throw new EndOfStreamException("a neighbour's saved block is cut short");
            }

            return bytes;
        }
    }
}
