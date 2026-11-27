namespace OpenSkylines.Core.Licences
{
    /// <summary>
    /// How to support the project with a donation (issue #407): the Bitcoin
    /// address, its BIP 21 payment link and that link's QR code, shown on the
    /// Credits page and in README.md ("Support the project"). The QR code is
    /// stored as modules rather than as an image, so the game draws it sharp at
    /// any scale and needs no texture asset. docs/images/donate-bitcoin.svg is
    /// the same code for the README. Both were made offline with a standard QR
    /// encoder (zxing-cpp, error correction M) and checked to decode back to
    /// <see cref="BitcoinUri"/>; DonationsTests checks the address's checksum
    /// and the code's structure.
    /// </summary>
    public static class Donations
    {
        /// <summary>The project's Bitcoin address (native SegWit, bech32).</summary>
        public const string BitcoinAddress = "bc1qey658w906vzystkg4946dfngz9azkq4stc84fr";

        /// <summary>The payment link a wallet opens, and the text the QR code holds.</summary>
        public const string BitcoinUri = "bitcoin:" + BitcoinAddress;

        /// <summary>
        /// The QR code of <see cref="BitcoinUri"/> (version 4, 33 by 33), top row
        /// first: '#' is a dark module, '.' a light one. Draw it with a light
        /// margin of at least four modules on every side.
        /// </summary>
        public static readonly string[] BitcoinQr =
        {
            "#######..#.####..#.#####..#######",
            "#.....#......###.#...##...#.....#",
            "#.###.#.#.##.#.#######....#.###.#",
            "#.###.#.#..##.###...#.#...#.###.#",
            "#.###.#.###..#.#..#....#..#.###.#",
            "#.....#.#####..###..##....#.....#",
            "#######.#.#.#.#.#.#.#.#.#.#######",
            "........#...#.##..#..####........",
            "#.#####..#..##.###..#...#.#####..",
            ".###.#.....##.#....#.###.###....#",
            "#.#.####.##.#..##.#........#####.",
            "#..#.#..#.#.#.#.#....##.##..###..",
            "#..########.#..#..#......#.###.#.",
            "#.#..#..###..#####..####.##..##.#",
            "...#..#.####.....###..#.#.#....#.",
            "#.#.#..##.#..##.#.####....#####.#",
            "#.#.####.#...##..#.##....#.##....",
            "...###......#...##.#..##..#..##.#",
            ".###..####..######..##....#...##.",
            "...#.....#..###..##..#..#.#####.#",
            "......#.####.##.#..#.....#..#..#.",
            "###.#...###.##.#.##..####.##.#..#",
            "#..#..##.#.##.###.#..##....##..#.",
            "#..#.#.##.##...#...#.##.#.#####.#",
            "#.##.##...###..#.#..#...#####....",
            "........#..###..#..#.####...#.###",
            "#######..#.##.##..#.#####.#.##...",
            "#.....#.##.#.####..###..#...###..",
            "#.###.#.#.#.#.##..#.#.#.#####..#.",
            "#.###.#.###.#.###..##..#.#.######",
            "#.###.#.##.####..##..#..#.#..#...",
            "#.....#....###..#..###.#..#.###..",
            "#######.##.###..##..#.#####.##.#.",
        };

        /// <summary>Whether the module at column <paramref name="x"/>, row <paramref name="y"/> is dark.</summary>
        public static bool IsDark(int x, int y) => BitcoinQr[y][x] == '#';
    }
}
