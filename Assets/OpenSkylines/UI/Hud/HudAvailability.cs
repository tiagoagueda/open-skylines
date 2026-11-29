using System;

namespace OpenSkylines.UI
{
    /// <summary>Why a HUD entry that applies here is greyed (issue #602), or <see cref="None"/>.</summary>
    public enum HudBlock
    {
        None,
        /// <summary>The scenario has not unlocked it yet, or an achievement unlocks it.</summary>
        Locked,
        /// <summary>It cannot be built now, for a reason of its own: the date, no vehicle.</summary>
        Refused,
        /// <summary>The state's to build.</summary>
        States,
        /// <summary>Another office's (co-op roles).</summary>
        OtherOffice,
    }

    /// <summary>
    /// The one rule for the HUD's entries (issue #602, docs/UI.md "Hidden,
    /// greyed or refused"): an entry that does not apply here is not
    /// registered or not shown (the other traffic side's, editor and god mode
    /// tools outside those modes); one that applies but cannot be built now
    /// stays, greyed, its tooltip saying why; only what depends on the spot
    /// clicked or the shape drawn is refused at the pointer. With several
    /// reasons the entry says the one that asking for permission would not
    /// lift: a lock first, then its own reason, then who may.
    /// </summary>
    public static class HudAvailability
    {
        /// <param name="lockedByAchievement">An achievement has still to unlock it.</param>
        /// <param name="unlocked">The scenario's feature lock, if it has one, is open.</param>
        /// <param name="refusal">The entry's own reason, or null.</param>
        /// <param name="allowed">The local player may do what <paramref name="permission"/> names.</param>
        /// <param name="permission">The permission it needs, or null; the state's start with "state.".</param>
        public static HudBlock Of(bool lockedByAchievement, bool unlocked, string refusal, bool allowed, string permission)
        {
            if (lockedByAchievement || !unlocked) return HudBlock.Locked;
            if (refusal != null) return HudBlock.Refused;
            if (allowed) return HudBlock.None;
            return permission != null && permission.StartsWith("state.", StringComparison.Ordinal) ? HudBlock.States : HudBlock.OtherOffice;
        }
    }
}
