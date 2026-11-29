using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Presentation.Tools;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The button by the tool's hint (issue #608): while a tool has drawn or
    /// placed something that is the state's to build
    /// (<see cref="StateAsks"/>), "Ask the state to build this" sends the
    /// matching lobbying command. Once asked it says so, and the request's
    /// card opens (<see cref="StateRequestInspector"/>), which follows it.
    /// </summary>
    public static class StateAskHud
    {
        public static VisualElement Build()
        {
            var row = Ui.Box("os-row", "os-hidden");
            row.style.justifyContent = Justify.Center;
            StateAsks.Draft sent = null;
            Button button = Ui.Button("Ask the state to build this", () =>
            {
                StateAsks.Draft draft = StateAsks.Current;
                if (draft == null || StateAsks.Pending(StateAsks.RequestFor(draft))) return;
                SentCommands.Send(draft.Ask());
                sent = draft;
            }, "os-panel");
            row.Add(button);

            void Refresh()
            {
                StateAsks.Draft draft = StateAsks.Current;
                row.SetShown(draft != null);
                if (draft == null)
                {
                    sent = null;
                    return;
                }

                LobbyRequest r = StateAsks.RequestFor(draft);
                button.SetEnabled(!StateAsks.Pending(r));
                button.tooltip = r != null ? Translations.T(PoliticsWorld.LobbyStatus(r)) : null;
                if (sent == draft && r != null)
                {
                    sent = null;
                    StateRequestInspector.Open(r.Id);
                }
            }

            row.schedule.Execute(Refresh).Every(200);
            return row;
        }
    }
}
