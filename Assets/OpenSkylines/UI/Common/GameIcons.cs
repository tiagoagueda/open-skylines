using System.Collections.Generic;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The game's own pictograms, drawn in Lucide's style (24 by 24 grid,
    /// 2-unit strokes, round ends) for things Lucide has no icon for. Used by
    /// name like a Lucide icon (<see cref="Icon(string)"/>). Original drawings,
    /// MIT like the rest of the game.
    /// </summary>
    public static class GameIcons
    {
        public const string BridgeAuto = "os-bridge-auto";
        public const string BridgeViaduct = "os-bridge-viaduct";
        public const string BridgeGirder = "os-bridge-girder";
        public const string BridgeArch = "os-bridge-arch";
        public const string BridgeCableStayed = "os-bridge-cable-stayed";
        public const string BridgeSuspension = "os-bridge-suspension";
        public const string RoadHeight = "os-road-height";

        public static readonly Dictionary<string, string> Shapes = new Dictionary<string, string>
        {
            // A deck on piers, a spark over it: the game picks.
            [BridgeAuto] = "<path d=\"M2 12h20\" /> <path d=\"M6 12v9\" /> <path d=\"M18 12v9\" /> <path d=\"M12 3v4\" /> <path d=\"M10 5h4\" />",
            // A deck on three piers.
            [BridgeViaduct] = "<path d=\"M2 9h20\" /> <path d=\"M5 9v12\" /> <path d=\"M12 9v12\" /> <path d=\"M19 9v12\" />",
            // A deck on a haunched girder, deep over its two piers.
            [BridgeGirder] = "<path d=\"M2 9h20\" /> <path d=\"M3 15Q12 9 21 15\" /> <path d=\"M4 14v7\" /> <path d=\"M20 14v7\" />",
            // A deck on an arch, with columns up to it.
            [BridgeArch] = "<path d=\"M2 7h20\" /> <path d=\"M3 21Q12 -3 21 21\" /> <path d=\"M7 7v5\" /> <path d=\"M17 7v5\" />",
            // Two pylons with stays fanning down to the deck.
            [BridgeCableStayed] = "<path d=\"M2 16h20\" /> <path d=\"M8 3v18\" /> <path d=\"M16 3v18\" /> <path d=\"M8 4 3 16\" /> <path d=\"M8 4 12 16\" /> <path d=\"M16 4 12 16\" /> <path d=\"M16 4 21 16\" />",
            // Two towers, a main cable sagging between them, hangers down to the deck.
            [BridgeSuspension] = "<path d=\"M2 16h20\" /> <path d=\"M6 3v18\" /> <path d=\"M18 3v18\" /> <path d=\"M2 12 6 4Q12 16 18 4L22 12\" /> <path d=\"M10 9v7\" /> <path d=\"M14 9v7\" />",
            // A road end held up above the ground, with its height marked.
            [RoadHeight] = "<path d=\"M3 21h18\" /> <path d=\"M5 8h10\" /> <path d=\"M10 8v13\" /> <path d=\"M19 4v14\" /> <path d=\"m17 6 2-2 2 2\" /> <path d=\"m17 16 2 2 2-2\" />",
        };
    }
}
