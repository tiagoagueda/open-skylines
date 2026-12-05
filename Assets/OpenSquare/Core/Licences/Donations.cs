namespace OpenSquare.Core.Licences
{
    /// <summary>
    /// How to support the project with a donation (issue #407): the Bitcoin
    /// address, its BIP 21 payment link and that link's QR code, shown on the
    /// Credits page and in FUNDING.md, and the Buy Me a Coffee link. The QR code is
    /// stored as modules rather than as an image, so the game draws it sharp at
    /// any scale and needs no texture asset. docs/images/donate-bitcoin.svg and
    /// donate-bitcoin-dark.svg are the same code for FUNDING.md, black and white
    /// modules on no ground, so the page can pick one by its theme (issue #822);
    /// Tools/ci/bitcoin_qr.py writes both from this array, so no variant can encode
    /// another address. The code was made offline with a standard QR encoder
    /// (zxing-cpp, error correction M) and checked to decode back to
    /// <see cref="BitcoinUri"/>; DonationsTests checks the address's checksum,
    /// the code's structure and both files.
    /// </summary>
    public static class Donations
    {
        /// <summary>The project's Buy Me a Coffee page, the only other way to give (issue #623).</summary>
        public const string BuyMeACoffeeUrl = "https://buymeacoffee.com/tiagoagueda";

        /// <summary>FUNDING.md: the one page with every way to give.</summary>
        public const string FundingPageUrl = "https://source.tiagoagueda.com/tiagoagueda/opensquare/src/branch/main/FUNDING.md";

        /// <summary>The project's Bitcoin address (native SegWit, bech32).</summary>
        public const string BitcoinAddress = "bc1qey658w906vzystkg4946dfngz9azkq4stc84fr";

        /// <summary>The payment link a wallet opens, and the text the QR code holds.</summary>
        public const string BitcoinUri = "bitcoin:" + BitcoinAddress;

        /// <summary>
        /// The QR code of <see cref="BitcoinUri"/> (version 4, 33 by 33), top row
        /// first: '#' is a dark module, '.' a light one. Draw it with a clear
        /// margin of at least four modules on every side, the colour of the light
        /// modules. The Credits page draws the dark modules white on a
        /// transparent ground (issue #865), an inverted code on the dark panel.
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
