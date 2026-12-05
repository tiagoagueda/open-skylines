using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenSquare.Commands;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Geology;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Setup;
using OpenSquare.Presentation.Tools;
using OpenSquare.Simulation.Economy;
using Unity.Mathematics;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The environmental permits from the HUD (issue #614): the geology
    /// legend's section (ask for one by picking the resource and clicking the
    /// map; the permits granted and waiting, with their terms; give one up) and
    /// the wording the deposit's card (<see cref="DepositInspector"/>) shares
    /// with it. Everything goes through the commands the console uses.
    /// </summary>
    public static class ExtractionPermitsView
    {
        /// <summary>One line of the list: a permit granted (its id) or a request politics has not settled (id 0).</summary>
        public readonly struct Item
        {
            public readonly int PermitId;
            public readonly string Resource;
            public readonly MapPoint Centre;
            public readonly int RadiusM;
            public readonly string Text;

            public Item(int permitId, string resource, MapPoint centre, int radiusM, string text)
            {
                PermitId = permitId;
                Resource = resource;
                Centre = centre;
                RadiusM = radiusM;
                Text = text;
            }

            public bool Contains(MapPoint at)
            {
                long dx = (long)at.X - Centre.X, dz = (long)at.Z - Centre.Z, r = RadiusM;
                return dx * dx + dz * dz <= r * r;
            }
        }

        /// <summary>Why this machine's player may not ask for or give up a permit, translated, or null.</summary>
        public static string Refusal() =>
            GovernanceSession.AllowsAt(GovernanceSession.LocalPlayer, Permissions.PlanningLandUsePlan, GovernedPlace.CityWide)
                ? null
                : GovernanceText.Missing(Permissions.PlanningLandUsePlan);

        /// <summary>A granted permit's terms in words.</summary>
        public static string Terms(ExtractionPermit p)
        {
            string what = Translations.T("Permit {0}: {1} within {2} of ({3}, {4}).", p.Id, Translations.T(ExtractionPermits.Label(p.Resource)),
                DisplayUnits.Length(p.RadiusM), p.Centre.X, p.Centre.Z);
            string since = p.Grandfathered
                ? Translations.T("Given to a site already working before permits.")
                : Translations.T("Granted on {0}.", GameDates.Day(p.GrantedDay * GameCalendar.MsPerDay));
            return what + " " + since;
        }

        /// <summary>What every permit allows and how it ends.</summary>
        public static string CommonTerms() => Translations.T(
            "A permit does not lapse. Given up, no new site opens there; sites already working carry on until they close.");

        /// <summary>A request still with politics, in words.</summary>
        static string Waiting(Proposal p, RequestExtractionPermitCommand c)
        {
            string text = Translations.T("Waiting: {0}. {1}.", p.Title.ToString(), PoliticsHud.StageName(p.Stage));
            if (c == null) return text;
            return text + " " + Translations.T("For {0} within {1} of ({2}, {3}).", Translations.T(ExtractionPermits.Label(c.Resource)),
                DisplayUnits.Length(c.RadiusM), (int)c.Centre.x, (int)c.Centre.y);
        }

        /// <summary>The permits granted on the open map, then the requests waiting for politics.</summary>
        public static List<Item> Items()
        {
            var items = new List<Item>();
            foreach (ExtractionPermit p in ExtractionPermitSession.Current.All)
            {
                items.Add(new Item(p.Id, p.Resource, p.Centre, p.RadiusM, Terms(p)));
            }

            PoliticsWorld politics = PoliticsSession.Current;
            if (politics == null) return items;
            foreach (Proposal p in politics.OpenProposals)
            {
                if (p.Kind != Decisions.EnvironmentalPermit) continue;
                var c = p.Payload as RequestExtractionPermitCommand;
                items.Add(new Item(0, c?.Resource, c != null ? new MapPoint((int)c.Centre.x, (int)c.Centre.y) : p.Location,
                    c?.RadiusM ?? 0, Waiting(p, c)));
            }

            return items;
        }

        /// <summary>
        /// A "Give up" button for a permit: the first click asks to confirm
        /// (<paramref name="confirming"/> remembers which, across refreshes), the second revokes it.
        /// </summary>
        public static Button GiveUpButton(int permitId, int[] confirming)
        {
            bool sure = confirming[0] == permitId;
            string refusal = Refusal();
            Button button = null;
            button = new Button(() =>
            {
                if (confirming[0] == permitId)
                {
                    confirming[0] = 0;
                    SentCommands.Send(new RevokeExtractionPermitCommand(permitId));
                }
                else
                {
                    confirming[0] = permitId;
                    button.text = Translations.T("Click again to give it up");
                }
            })
            {
                text = sure ? Translations.T("Click again to give it up") : Translations.T("Give up"),
                tooltip = refusal ?? CommonTerms(),
            };
            button.name = "permit.giveup." + permitId;
            button.SetEnabled(refusal == null);
            return button;
        }

        /// <summary>The geology legend's section: ask for a permit on the map, and the list.</summary>
        public static VisualElement LegendSection(GeologyTool tool)
        {
            var section = Ui.Box("os-col", "os-mt-s");
            section.Add(Ui.Text("Extraction permits", "os-h3"));
            Label why = Ui.Raw(string.Empty, "os-note", "os-legend-note");
            section.Add(why);

            string[] resources = ExtractionPermits.Resources.ToArray();
            var choice = new DropdownField(resources.Select(r => Translations.T(ExtractionPermits.Label(r))).ToList(), 0) { name = "permit.resource" };
            section.Add(choice);

            var row = Ui.Box("os-row");
            Button ask = Ui.Button("Ask for a permit on the map", () =>
                tool.PickPermit(tool.PermitResource == null ? resources[math.max(0, choice.index)] : null), "os-quiet", "os-grow");
            ask.name = "permit.ask";
            row.Add(ask);
            Button smaller = Ui.IconButton(IconKind.Minus, "Smaller area ([)", () => tool.ResizePermit(false), "os-quiet");
            smaller.name = "permit.smaller";
            row.Add(smaller);
            Label radius = Ui.Raw(string.Empty, "os-legend-name");
            row.Add(radius);
            Button larger = Ui.IconButton(IconKind.Plus, "Larger area (])", () => tool.ResizePermit(true), "os-quiet");
            larger.name = "permit.larger";
            row.Add(larger);
            section.Add(row);

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.maxHeight = 220;
            section.Add(scroll);

            var confirming = new int[1];
            string shown = null;

            void Refresh()
            {
                if (tool == null || !tool.Shown) return;
                string refusal = Refusal();
                why.text = refusal ?? string.Empty;
                why.SetShown(refusal != null);
                ask.SetEnabled(refusal == null);
                ask.SetSelected(tool.PermitResource != null);
                radius.text = DisplayUnits.Length(tool.PermitRadius);

                // Rebuilt only when it says something else, so a button is not replaced under the pointer.
                List<Item> items = Items();
                var key = new StringBuilder().Append(refusal).Append('|').Append(confirming[0]);
                foreach (Item item in items) key.Append('|').Append(item.Text);
                if (key.ToString() == shown) return;
                shown = key.ToString();
                scroll.Clear();
                if (items.Count == 0)
                {
                    scroll.Add(Ui.Raw(Translations.T("No environmental permits: no quarry, mine or field can open."), "os-note"));
                    return;
                }

                foreach (Item item in items)
                {
                    scroll.Add(Ui.Raw(item.Text, "os-note"));
                    if (item.PermitId != 0) scroll.Add(GiveUpButton(item.PermitId, confirming));
                }
            }

            section.schedule.Execute(Refresh).Every(500);
            Refresh();
            return section;
        }
    }
}
