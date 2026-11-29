using System.Runtime.CompilerServices;
using OpenSkylines.Commands.Multiplayer;
using OpenSkylines.Commands.Net;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using UnityEngine;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// How a tool or panel reads what its command did (issue #544). In a
    /// multiplayer game the command a tool queues is encoded and sent, and
    /// what applies, on this machine too, is a decoded copy from the session's
    /// turn: the results (a refusal, a cost, a new district) land on that copy.
    /// <see cref="Send"/> queues a command and remembers it;
    /// <see cref="Result{T}"/> gives the copy that applied once it has, and
    /// otherwise the command itself, so a tool polls
    /// <c>SentCommands.Result(m_Pending).Reason</c> where it polled
    /// <c>m_Pending.Reason</c>. Alone, nothing changes: the command applied is
    /// the one queued. Main thread only.
    /// </summary>
    public static class SentCommands
    {
        static readonly SentCommandMatcher s_Matcher = new SentCommandMatcher();
        static ConditionalWeakTable<ISimCommand, ISimCommand> s_Results = new ConditionalWeakTable<ISimCommand, ISimCommand>();
        static ConditionalWeakTable<ISimCommand, object> s_Refused = new ConditionalWeakTable<ISimCommand, object>();
        static bool s_Hooked;

        /// <summary>
        /// Why the game refused something this machine's player did (issue #632),
        /// translated: after any of their commands applies with a reason
        /// (<see cref="CommandRefusalText"/>), or is refused for their office.
        /// The HUD shows it by the pointer, so a tool that only queues its
        /// command gets this for free. Main thread; never changes the simulation.
        /// </summary>
        public static event System.Action<string> RefusalRaised;

        /// <summary>Raises <see cref="RefusalRaised"/> with <paramref name="reason"/> (English marked for translation, or translated); nothing for an empty one or during a replay.</summary>
        public static void Tell(string reason)
        {
            if (string.IsNullOrEmpty(reason) || CommandQueue.IsIsolated)
            {
                return;
            }

            try
            {
                RefusalRaised?.Invoke(Translations.T(reason));
            }
            catch (System.Exception e)
            {
                Debug.LogException(e); // the UI never stops the tick
            }
        }

        /// <summary>
        /// Follows the commands that apply. The game does this as it starts; a
        /// test without the game's start-up calls it.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static void Listen() => Hook();

        /// <summary>Queues <paramref name="command"/> as this machine's player's (<see cref="CommandQueue.Enqueue(ISimCommand)"/>) and follows it.</summary>
        public static void Send(ISimCommand command)
        {
            if (MultiplayerRuntime.InSession && !OpenSkylines.Simulation.SimTickGate.InTick)
            {
                Hook();

                // What ApplyCommandsSystem writes on the copy, so both have the same bytes.
                if (command is IIssuedCommand issued)
                {
                    issued.Issuer = GovernanceSession.LocalPlayer;
                }

                s_Matcher.Track(command, BytesOf(command));
            }

            CommandQueue.Enqueue(command);
        }

        /// <summary>The copy of <paramref name="sent"/> that applied, once it has; else <paramref name="sent"/> itself (alone, the one that applies).</summary>
        public static T Result<T>(T sent) where T : class, ISimCommand
        {
            if (sent != null && s_Results.TryGetValue(sent, out ISimCommand copy) && copy is T typed)
            {
                return typed;
            }

            return sent;
        }

        /// <summary>True once the session applied <paramref name="sent"/>'s copy, or refused it (its issuer's office does not allow it).</summary>
        public static bool Done(ISimCommand sent) => sent != null && (s_Results.TryGetValue(sent, out _) || s_Refused.TryGetValue(sent, out _));

        /// <summary>True when <paramref name="sent"/>'s copy was refused for the issuer's office (the timeline says why).</summary>
        public static bool Refused(ISimCommand sent) => sent != null && s_Refused.TryGetValue(sent, out _);

        static void Hook()
        {
            if (!s_Hooked)
            {
                ApplyCommandsSystem.Applied += OnApplied;
                s_Hooked = true;
            }
        }

        static void OnApplied(ISimCommand command, int issuer, bool applied)
        {
            try
            {
                Collect(command, issuer, applied);
                if (applied && issuer == GovernanceSession.LocalPlayer)
                {
                    // The command that applied (in a session, the decoded copy) holds the results.
                    Tell(CommandRefusalText.Of(command));
                }
            }
            catch (System.Exception e)
            {
                Debug.LogException(e); // the UI's bookkeeping never stops the tick
            }
        }

        static void Collect(ISimCommand command, int issuer, bool applied)
        {
            if (s_Matcher.WaitingCount == 0 || issuer != GovernanceSession.LocalPlayer || !s_Matcher.Waits(command.GetType()))
            {
                return;
            }

            if (!(s_Matcher.Match(command, c => BytesOf((ISimCommand)c)) is ISimCommand sent))
            {
                return;
            }

            if (applied)
            {
                if (ReferenceEquals(sent, command))
                {
                    return; // applied as queued: its own fields say what it did
                }

                s_Results.Remove(sent);
                s_Results.Add(sent, command);
            }
            else
            {
                s_Refused.Remove(sent);
                s_Refused.Add(sent, null);
            }
        }

        static byte[] BytesOf(ISimCommand command)
        {
            try
            {
                return CommandCodec.Encode(command);
            }
            catch (CommandCodecException)
            {
                return null;
            }
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            if (s_Hooked)
            {
                ApplyCommandsSystem.Applied -= OnApplied;
                s_Hooked = false;
            }

            RefusalRaised = null;
            s_Matcher.Clear();
            s_Results = new ConditionalWeakTable<ISimCommand, ISimCommand>();
            s_Refused = new ConditionalWeakTable<ISimCommand, object>();
        }
    }
}
