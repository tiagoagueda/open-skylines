namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>Kind of road, for rules (speed limits, who builds it, design limits) and junction control. Append only.</summary>
    public enum RoadClass : byte
    {
        /// <summary>A street serving the buildings along it.</summary>
        Local,
        /// <summary>Collects local streets towards the main roads.</summary>
        Collector,
        /// <summary>A main urban road or avenue.</summary>
        Arterial,
        /// <summary>A road between towns.</summary>
        Rural,
        /// <summary>Grade-separated, state owned in the default rules.</summary>
        Motorway,
        /// <summary>Pedestrian street or path.</summary>
        Footway,
        /// <summary>A national or regional through road (trunk road), state owned in the default rules.</summary>
        Trunk,
    }
}
