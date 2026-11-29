using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Notifications
{
    /// <summary>Which kinds of alert the player has chosen to pause the game for (issue #709).</summary>
    public readonly struct PauseChoices
    {
        public readonly bool DisasterWarnings;
        public readonly bool Elections;
        public readonly bool BankruptcyWarnings;

        public PauseChoices(bool disasterWarnings, bool elections, bool bankruptcyWarnings)
        {
            DisasterWarnings = disasterWarnings;
            Elections = elections;
            BankruptcyWarnings = bankruptcyWarnings;
        }

        public bool Includes(AlertKind alert) => alert switch
        {
            AlertKind.DisasterWarning => DisasterWarnings,
            AlertKind.Election => Elections,
            AlertKind.BankruptcyWarning => BankruptcyWarnings,
            _ => false,
        };

        /// <summary>
        /// Whether a new notification pauses this machine's game: one of the
        /// chosen alerts, while the game runs, for a player who may set the
        /// pace (in a multiplayer game, only the one who may pause it for
        /// everyone).
        /// </summary>
        public bool ShouldPause(AlertKind alert, bool paused, bool mayPause) => !paused && mayPause && Includes(alert);
    }

    /// <summary>The importance "run to the next notification" stops at (issue #710).</summary>
    public static class RunTargets
    {
        /// <summary>The choice after this one: Notable, Warnings, Critical, Everything, round again.</summary>
        public static Importance Next(Importance importance) =>
            importance >= Importance.Critical ? Importance.Info : importance + 1;
    }

    /// <summary>The words of the "paused" banner (issue #639).</summary>
    public static class PauseBanner
    {
        /// <param name="mayResume">False for a multiplayer player who may not set the shared pace.</param>
        /// <param name="reason">The title of the notification that paused the game, or null.</param>
        public static string Words(bool mayResume, string reason)
        {
            if (string.IsNullOrEmpty(reason))
            {
                return mayResume ? Translations.T("Paused: press Space to run") : Translations.T("Paused");
            }

            return mayResume
                ? Translations.T("Paused ({0}): press Space to run", reason)
                : Translations.T("Paused ({0})", reason);
        }
    }
}
