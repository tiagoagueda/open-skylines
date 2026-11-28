using System;
using System.Collections.Generic;
using OpenSkylines.Core.Politics;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// A command done for a neighbour governed by players (issue #442): what
    /// its own politics enacted, the game's monthly duties in its offices.
    /// <see cref="Inner"/> applies with the neighbour's budget and politics in
    /// force (<see cref="GovernanceSession.EnterMunicipality"/>), and
    /// <see cref="ApplyCommandsSystem"/> checks the inner command's
    /// permissions against the neighbour's government. Only the rules and the
    /// game's AI issue it: a player's copy (one decoded from the network) is
    /// refused, since a player's own commands already act in their municipality.
    /// </summary>
    public sealed class InMunicipalityCommand : ISimCommand, IIssuedCommand, IValidatedCommand
    {
        public readonly byte Municipality;

        // Never sent: the wrapper is the game's own, made on every machine at the same tick (a decoded copy holds nothing and does nothing).
        [Net.NotSent] public readonly ISimCommand Inner;

        public InMunicipalityCommand(byte municipality, ISimCommand inner)
        {
            Municipality = municipality;
            Inner = inner;
        }

        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.Rules;

        public string Validate()
        {
            if (Inner == null || Inner is InMunicipalityCommand)
            {
                return "no command, or one nested in another";
            }

            if (!GovernanceSession.IsNeighbour(Municipality))
            {
                return "not a neighbour's number";
            }

            return Inner is IValidatedCommand v ? v.Validate() : null;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (Inner == null || GovernanceActors.IsHuman(Issuer))
            {
                return;
            }

            if (Inner is IIssuedCommand issued && Issuer != GovernanceActors.Rules)
            {
                issued.Issuer = Issuer;
            }

            using (GovernanceSession.EnterMunicipality(Municipality))
            {
                Inner.Apply(entityManager, tick);
            }
        }
    }

    /// <summary>
    /// The city-wide commands a neighbour's player may give in their own
    /// municipality (issue #442): those that act only on its budget and its
    /// politics, which it has of its own. Everything else city-wide (a
    /// service level, a policy, the utilities' operator, the districts'
    /// names) acts on the governed municipality's town and is refused there.
    /// </summary>
    public static class NeighbourCommands
    {
        static readonly HashSet<Type> s_CityWide = new HashSet<Type>
        {
            typeof(SetTaxRateCommand), typeof(SetFeeCommand), typeof(TakeLoanCommand), typeof(RepayLoanCommand),
            typeof(SetPartyVoteCommand), typeof(WithdrawProposalCommand), typeof(DecideProposalCommand),
            typeof(MakePromiseCommand), typeof(SetCampaignSpendingCommand), typeof(NoConfidenceCommand),
            typeof(CreateDistrictCommand),
        };

        /// <summary>True when <paramref name="command"/>, given city-wide by a neighbour's player, acts only on their own municipality.</summary>
        public static bool WorksInNeighbour(ISimCommand command) => command != null && s_CityWide.Contains(command.GetType());

        /// <summary>The types, for docs and tests.</summary>
        public static IEnumerable<Type> CityWide => s_CityWide;
    }
}
