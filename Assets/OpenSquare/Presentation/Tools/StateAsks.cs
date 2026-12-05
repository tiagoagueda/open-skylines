using System;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSquare.Presentation.Tools
{
    /// <summary>
    /// "Ask the state to build this" (issue #608): where the thing in hand is
    /// the state's to build and the player's office may only lobby for it, a
    /// click does not build but leaves what was drawn here, and the button by
    /// the tool's hint sends the matching lobbying command. The tools (roads,
    /// utilities, public services) offer; the HUD (UI/Hud/StateAskHud.cs)
    /// shows the button, and the share of the cost the city offers to pay
    /// (<see cref="ShareBp"/>, issue #829). This machine's only: nothing here
    /// changes the world.
    /// </summary>
    public static class StateAsks
    {
        /// <summary>A request counts as being for what was drawn when it is of its kind and target within this far, metres.</summary>
        public const int NearM = 60;

        /// <summary>One thing drawn or placed that can be asked of the state.</summary>
        public sealed class Draft
        {
            public object Owner;
            public LobbyKind Kind;

            /// <summary>The request's target: a road preset's id, a line's or station's type id, a service's category.</summary>
            public string Target;

            /// <summary>Where the request will say it is: the middle of a line, the place of a building.</summary>
            public MapPoint At;

            /// <summary>The lobbying command, made when the button is pressed, offering a share of the cost (basis points).</summary>
            public Func<int, ISimCommand> Ask;

            /// <summary>False once the tool no longer holds what this was drawn with.</summary>
            public Func<bool> StillValid;
        }

        static Draft s_Draft;

        /// <summary>The share of the cost the city offers to pay with the next request, basis points (one of <see cref="PoliticsWorld.OfferedSharesBp"/>).</summary>
        public static int ShareBp { get; set; }

        /// <summary>What can be asked for now, or null.</summary>
        public static Draft Current
        {
            get
            {
                if (s_Draft != null && s_Draft.StillValid != null && !s_Draft.StillValid()) s_Draft = null;
                return s_Draft;
            }
        }

        /// <summary>Whether this machine's player can ask the state for anything: a game with politics, and an office that lobbies.</summary>
        public static bool MayAsk =>
            !GameSession.IsScenarioEditor && PoliticsSession.Current != null && GovernanceSession.LocalMay(Permissions.PoliticsLobby);

        /// <summary>Leaves something drawn at (<paramref name="at"/>) to be asked for.</summary>
        public static void Offer(object owner, LobbyKind kind, string target, float2 at, Func<int, ISimCommand> ask, Func<bool> stillValid) =>
            s_Draft = new Draft
            {
                Owner = owner, Kind = kind, Target = target, At = new MapPoint((int)math.round(at.x), (int)math.round(at.y)),
                Ask = ask, StillValid = stillValid,
            };

        /// <summary>The city's request for what a draft shows, or null while it has not been asked for.</summary>
        public static LobbyRequest RequestFor(Draft draft) =>
            draft == null ? null : PoliticsSession.Current?.CityRequestAt(draft.Kind, draft.Target, draft.At, NearM);

        /// <summary>Whether a request leaves nothing to ask: waiting for the state, or granted.</summary>
        public static bool Pending(LobbyRequest r) => r != null && (r.Stage == LobbyStage.Waiting || r.Stage == LobbyStage.Granted);

        /// <summary>The line of a tool's hint about what it has drawn for the state, translated, or null.</summary>
        public static string HintLine(object owner)
        {
            Draft draft = Current;
            if (draft == null || draft.Owner != owner) return null;
            LobbyRequest r = RequestFor(draft);
            return r != null
                ? Translations.T(PoliticsWorld.LobbyStatus(r))
                : Translations.T("Drawn. Press \"Ask the state to build this\" to ask for it.");
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Draft = null;
            ShareBp = 0;
        }
    }
}
