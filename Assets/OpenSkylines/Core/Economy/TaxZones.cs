namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// Property tax rates that differ by place (issue #319, "taxes by zone"): a district's
    /// policy raises or cuts the rate on the homes and premises in it. The economy asks for
    /// each property tax it charges (<see cref="EconomyServices.TaxZones"/>); null charges
    /// the town's rate everywhere.
    /// </summary>
    public interface ITaxZones
    {
        /// <summary>The rate of a property tax on a home or premises at <paramref name="where"/>, basis points.</summary>
        int PropertyRateBp(in TaxRate tax, MapPoint where);
    }
}
