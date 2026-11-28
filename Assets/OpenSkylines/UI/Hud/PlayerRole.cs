using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Scripting;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The player's role, for the top bar: "God" in god mode, else the office
    /// they hold (the head of government's first, so a mayor reads "Mayor"),
    /// or "Acting …" for one they only run until someone is appointed. Null
    /// when they hold none.
    /// </summary>
    public static class PlayerRole
    {
        public static string Describe(out bool god)
        {
            god = Rules.GodMode;
            if (god)
            {
                return Translations.T("God");
            }

            GovernanceState state = GovernanceSession.Local;   // the local player's municipality's (issue #442)
            if (state == null)
            {
                return null;
            }

            int player = GovernanceSession.LocalPlayer;
            OfficeDefinition held = state.OfficesOf(player).OrderBy(o => o.Id == state.Definition.HeadOffice ? 0 : 1).FirstOrDefault();
            if (held != null)
            {
                return held.Name;
            }

            OfficeDefinition acting = state.ActingFor(player).FirstOrDefault();
            return acting == null ? null : Translations.T("Acting {0}", acting.Name);
        }
    }
}
