using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The selected card of a request to the state, or of a project the state
    /// announced (issue #608): what it is, how it stands (asked, accepted and
    /// building, built, refused), its price and the city's share, and what the
    /// city can still do about it: meet the government or take the request
    /// back, or object to the state's own project. It opens when the request
    /// is made from a tool, and on a click on the ground where it was asked
    /// for. <see cref="InspectTarget.Id"/> is the request's id.
    /// </summary>
    public sealed class StateRequestInspector : IInspector
    {
        /// <summary>How near its place a click on the ground picks a request, metres.</summary>
        const int PickRadius = 40;

        public static readonly StateRequestInspector Instance = new StateRequestInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        public static void Open(int requestId)
        {
            InspectPanel panel = Object.FindAnyObjectByType<InspectPanel>();
            if (panel != null) panel.Show(Instance, new InspectTarget(Entity.Null, requestId));
        }

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            PoliticsWorld w = PoliticsSession.Current;
            if (w == null || float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            LobbyRequest r = w.RequestNear(new Core.Economy.MapPoint((int)math.round(p.x), (int)math.round(p.z)), PickRadius);
            if (r == null) return false;
            target = new InspectTarget(Entity.Null, r.Id);
            // On the ground: anything standing there wins; a deposit under it does not.
            distance = groundDistance + 0.4f;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target) => PoliticsSession.Current?.Lobby((int)target.Id) != null;

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            PoliticsWorld w = PoliticsSession.Current;
            LobbyRequest r = w?.Lobby((int)target.Id);
            if (r == null) return;
            view.Title(IconKind.Politics, r.Title.ToString(),
                r.FromState ? Translations.T("A project of the state's") : Translations.T("Asked of the state"));
            if (r.HasLocation && MapSession.HasMap)
            {
                view.GoTo(new float3(r.Location.X, MapSession.GroundHeight(r.Location.X, r.Location.Z), r.Location.Z));
            }

            FactTone tone = r.Stage == LobbyStage.Granted ? FactTone.Good : r.Stage == LobbyStage.Refused ? FactTone.Bad : FactTone.Normal;
            view.Row(IconKind.Politics, Translations.T(PoliticsWorld.LobbyStatus(r)), null, tone);
            view.Row(IconKind.Finance, Translations.T("Costs {0}, of which the city pays {1}.", DisplayUnits.Money(r.CostCents / 100.0),
                DisplayUnits.Money(r.CityShareCents / 100.0)));

            int id = r.Id;
            if (r.Stage == LobbyStage.Waiting)
            {
                view.Add(Action(Translations.T("Meet the government about it ({0} from the party)", DisplayUnits.Money(w.LobbyMeetingCostCents / 100.0)),
                    w.PlayerIsMayor, () => SentCommands.Send(new LobbyMeetingCommand(id))));
                view.Add(Action(Translations.T("Withdraw the request"), w.PlayerIsMayor, () => SentCommands.Send(new WithdrawLobbyCommand(id))));
            }
            else if (r.Stage == LobbyStage.Announced && !r.Objected)
            {
                view.Add(Action(Translations.T("Object to it"), w.PlayerIsMayor, () => SentCommands.Send(new ObjectToStateProjectCommand(id))));
            }
        }

        static Button Action(string text, bool mayors, System.Action clicked)
        {
            var button = new Button(clicked) { text = text, tooltip = mayors ? null : Translations.T("Only the mayor's office lobbies the state.") };
            button.SetEnabled(mayors);
            return button;
        }
    }
}
