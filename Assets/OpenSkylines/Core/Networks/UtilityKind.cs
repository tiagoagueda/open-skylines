namespace OpenSkylines.Core.Networks
{
    /// <summary>
    /// The utility a cable, pipe or duct carries. Part of the save format:
    /// append new kinds, never renumber.
    /// </summary>
    public enum UtilityKind : byte
    {
        None = 0,
        Water = 1,
        Power = 2,
        Sewage = 3,
        Heating = 4,
        Fibre = 5,
        Gas = 6,
        /// <summary>Rainwater from roofs and streets, in storm drains separate from the sewers.</summary>
        Storm = 7,
    }
}
