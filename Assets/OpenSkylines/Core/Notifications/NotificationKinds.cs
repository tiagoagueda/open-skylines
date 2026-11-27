namespace OpenSkylines.Core.Notifications
{
    // Kept apart from NotificationFeed (which uses Unity.Mathematics) so Unity-free
    // code such as the advisors (Core/Advisors) can name areas and importances.

    /// <summary>How much a notification matters. The timeline filters by a minimum importance.</summary>
    public enum Importance : byte
    {
        /// <summary>Background news and the citizen feed.</summary>
        Info,

        /// <summary>Worth a look: a milestone, a new month's figures.</summary>
        Notable,

        /// <summary>A problem is building up: an advisor's warning.</summary>
        Warning,

        /// <summary>Act now: a disaster, bankruptcy, an election lost.</summary>
        Critical,
    }

    /// <summary>The part of the city a notification is about, for filtering and for advisors.</summary>
    public enum NotificationArea : byte
    {
        General,
        Finance,
        Planning,
        Transport,
        Utilities,
        Services,
        Politics,
        Environment,
        Citizens,
    }
}
