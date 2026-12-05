using OpenSquare.Commands;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Presentation.Tools;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The button by the tool's hint (issue #608): while a tool has drawn or
    /// placed something that is the state's to build
    /// (<see cref="StateAsks"/>), "Ask the state to build this" sends the
    /// matching lobbying command. Once asked it says so, and the request's
    /// card opens (<see cref="StateRequestInspector"/>), which follows it.
    /// The coin beside it (issue #829) is the share of the cost the city
    /// offers to pay: each click the next of
    /// <see cref="PoliticsWorld.OfferedSharesBp"/> (none, 10, 25, 50 %).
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
                SentCommands.Send(draft.Ask(StateAsks.ShareBp));
                sent = draft;
            }, "os-panel");
            button.name = "state.ask"; // for scripted runs (-osuiscript)

            Label shareText = Ui.Raw(string.Empty);
            Button share = new Button(() => StateAsks.ShareBp = PoliticsWorld.NextOfferedShareBp(StateAsks.ShareBp));
            share.AddToClassList("os-panel");
            share.AddToClassList("os-row");
            share.name = "state.ask.share";
            share.Add(new Icon(IconKind.Money).Classes("os-lead-sm"));
            share.Add(shareText);
            row.Add(share);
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
                bool pending = StateAsks.Pending(r);
                button.SetEnabled(!pending);
                button.tooltip = r != null ? Translations.T(PoliticsWorld.LobbyStatus(r)) : null;
                share.SetShown(!pending);
                shareText.text = Translations.T("{0} %", StateAsks.ShareBp / 100);
                share.tooltip = Translations.T("The share of the cost the city offers to pay: the more, the likelier the state agrees. The city pays it if the state does. Click for another.");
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
