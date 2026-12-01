using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSkylines.Core.Licences;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The donation address and its QR code (issue #407). A QR decoder is not
    /// available here, so these check what would break a payment: the
    /// address's bech32 checksum, that the QR code is a well-formed version 4
    /// code with valid format information, that FUNDING.md and both SVGs in
    /// docs/images carry the same address and the same code, that the two
    /// variants differ only in their colours and keep a high contrast, and that
    /// README.md, CONTRIBUTING.md and .github/FUNDING.yml lead there. The code
    /// itself was checked to decode back to the payment link when it was made.
    /// </summary>
    public class DonationsTests
    {
        const string Bech32Charset = "qpzry9x8gf2tvdw0s3jn54khce6mua7l";

        static string RepositoryRoot()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    if (File.Exists(Path.Combine(d, "README.md")) && File.Exists(Path.Combine(d, LicenceFiles.GameLicence)))
                    {
                        return d;
                    }
                }
            }

            Assert.Fail("Repository root not found.");
            return null;
        }

        static uint Bech32Polymod(int[] values)
        {
            uint[] generator = { 0x3b6a57b2, 0x26508e6d, 0x1ea119fa, 0x3d4233dd, 0x2a1462b3 };
            uint chk = 1;
            foreach (int v in values)
            {
                uint top = chk >> 25;
                chk = ((chk & 0x1ffffff) << 5) ^ (uint)v;
                for (int i = 0; i < 5; i++)
                {
                    if (((top >> i) & 1) != 0)
                    {
                        chk ^= generator[i];
                    }
                }
            }
            return chk;
        }

        [Test]
        public void AddressIsAValidMainnetBech32Address()
        {
            string address = Donations.BitcoinAddress;
            int separator = address.LastIndexOf('1');
            string hrp = address.Substring(0, separator);
            Assert.AreEqual("bc", hrp);
            int[] data = address.Substring(separator + 1).Select(c => Bech32Charset.IndexOf(c)).ToArray();
            Assert.IsFalse(data.Contains(-1), "Character outside the bech32 alphabet.");
            Assert.AreEqual(0, data[0], "Witness version 0 (bc1q...).");

            int[] expanded = hrp.Select(c => c >> 5).Concat(new[] { 0 }).Concat(hrp.Select(c => c & 31)).Concat(data).ToArray();
            Assert.AreEqual(1u, Bech32Polymod(expanded), "The address's checksum is wrong: a character was mistyped.");
            Assert.AreEqual("bitcoin:" + address, Donations.BitcoinUri);
        }

        [Test]
        public void QrCodeIsAWellFormedVersion4CodeAtLevelM()
        {
            string[] rows = Donations.BitcoinQr;
            int n = rows.Length;
            Assert.AreEqual(33, n);
            foreach (string row in rows)
            {
                Assert.AreEqual(n, row.Length);
                Assert.IsTrue(row.All(c => c == '#' || c == '.'));
            }

            // Finder patterns in three corners: a 7x7 ring, a 3x3 centre, a light separator.
            foreach ((int ox, int oy) in new[] { (0, 0), (n - 7, 0), (0, n - 7) })
            {
                for (int y = -1; y <= 7; y++)
                {
                    for (int x = -1; x <= 7; x++)
                    {
                        int px = ox + x, py = oy + y;
                        if (px < 0 || py < 0 || px >= n || py >= n)
                        {
                            continue;
                        }
                        bool inside = x >= 0 && x <= 6 && y >= 0 && y <= 6;
                        bool ring = inside && (x == 0 || x == 6 || y == 0 || y == 6);
                        bool centre = x >= 2 && x <= 4 && y >= 2 && y <= 4;
                        Assert.AreEqual(ring || centre, Donations.IsDark(px, py), $"Finder module ({px}, {py}).");
                    }
                }
            }

            // Timing patterns alternate between the finders.
            for (int i = 8; i < n - 8; i++)
            {
                Assert.AreEqual(i % 2 == 0, Donations.IsDark(i, 6), $"Timing ({i}, 6).");
                Assert.AreEqual(i % 2 == 0, Donations.IsDark(6, i), $"Timing (6, {i}).");
            }

            // The dark module every code carries next to the lower-left finder.
            Assert.IsTrue(Donations.IsDark(8, n - 8));

            // Both copies of the format information agree, pass their BCH check, and say level M.
            int first = 0, second = 0;
            for (int i = 0; i < 6; i++)
            {
                first = (first << 1) | Bit(i, 8);
            }
            first = (first << 1) | Bit(7, 8);
            first = (first << 1) | Bit(8, 8);
            first = (first << 1) | Bit(8, 7);
            for (int j = 5; j >= 0; j--)
            {
                first = (first << 1) | Bit(8, j);
            }
            for (int j = n - 1; j >= n - 7; j--)
            {
                second = (second << 1) | Bit(8, j);
            }
            for (int i = n - 8; i < n; i++)
            {
                second = (second << 1) | Bit(i, 8);
            }
            Assert.AreEqual(first, second, "The two copies of the format information differ.");

            int format = first ^ 0x5412;
            int data = format >> 10;
            int remainder = data << 10;
            for (int s = 4; s >= 0; s--)
            {
                if (((remainder >> (s + 10)) & 1) != 0)
                {
                    remainder ^= 0x537 << s;
                }
            }
            Assert.AreEqual(format & 0x3ff, remainder, "The format information fails its BCH check.");
            Assert.AreEqual(0, data >> 3, "Error correction level M.");
        }

        static int Bit(int x, int y) => Donations.IsDark(x, y) ? 1 : 0;

        [Test]
        public void TheFundingPageAndSvgsCarryTheSameAddressAndCode()
        {
            string root = RepositoryRoot();
            string funding = File.ReadAllText(Path.Combine(root, "FUNDING.md"));
            StringAssert.Contains(Donations.BitcoinAddress, funding);
            StringAssert.Contains(Donations.BuyMeACoffeeUrl, funding);
            // One picture for each theme, chosen by the page, not by the image
            // (issue #822). Both forks that show FUNDING.md read these suffixes.
            StringAssert.Contains("(docs/images/donate-bitcoin.svg#gh-light-mode-only)", funding);
            StringAssert.Contains("(docs/images/donate-bitcoin-dark.svg#gh-dark-mode-only)", funding);
            StringAssert.Contains("(FUNDING.md)", File.ReadAllText(Path.Combine(root, "README.md")));
            StringAssert.Contains("(FUNDING.md)", File.ReadAllText(Path.Combine(root, "CONTRIBUTING.md")));
            StringAssert.EndsWith("/FUNDING.md", Donations.FundingPageUrl);

            // The mirror's Sponsor button: the same account, and the page for Bitcoin.
            string yml = File.ReadAllText(Path.Combine(root, ".github", "FUNDING.yml"));
            StringAssert.Contains("buy_me_a_coffee: " + Donations.BuyMeACoffeeUrl.Substring(Donations.BuyMeACoffeeUrl.LastIndexOf('/') + 1), yml);
            StringAssert.Contains("/FUNDING.md", yml);

            int n = Donations.BitcoinQr.Length;
            const int quiet = 4;

            // Both variants are the same modules: one source, two grounds. The
            // light one is white, the dark one a soft off-white that keeps the
            // code dark on light, since many scanners read only that way.
            string light = Svg(Path.Combine(root, "docs", "images", "donate-bitcoin.svg"));
            string dark = Svg(Path.Combine(root, "docs", "images", "donate-bitcoin-dark.svg"));
            Assert.AreEqual(Modules(light, n, quiet), Modules(dark, n, quiet), "The variants show different codes.");
            StringAssert.Contains(Donations.BitcoinUri, light);
            StringAssert.Contains(Donations.BitcoinUri, dark);

            // Contrast of the modules against the ground, WCAG 2.1: 4.5:1 is the
            // least a reader needs, 7:1 the level AAA asks for. Both variants
            // clear 7:1 with room to spare (21:1 and 18.8:1 when #822 was done).
            Assert.IsTrue(Contrast(ModuleColour(light), GroundColour(light)) >= 7.0, "The light variant's contrast is under 7:1.");
            Assert.IsTrue(Contrast(ModuleColour(dark), GroundColour(dark)) >= 7.0, "The dark variant's contrast is under 7:1.");
            // Dark modules on a light ground, both of them: inverting the code
            // is only safe once several wallets and cameras read it every time.
            Assert.IsTrue(Luminance(GroundColour(light)) > Luminance(ModuleColour(light)), "The light variant is not dark on light.");
            Assert.IsTrue(Luminance(GroundColour(dark)) > Luminance(ModuleColour(dark)), "The dark variant is not dark on light.");
        }

        static string Svg(string path) => File.ReadAllText(path).Replace("\r\n", "\n");

        /// <summary>The modules of an SVG as "row/col is dark", checked to be exactly the code's.</summary>
        static bool[,] Modules(string svg, int n, int quiet)
        {
            var dark = new bool[n + 2 * quiet, n + 2 * quiet];
            foreach (Match m in Regex.Matches(svg, @"M(\d+) (\d+)h(\d+)v1h-\3z"))
            {
                int x = int.Parse(m.Groups[1].Value), y = int.Parse(m.Groups[2].Value), w = int.Parse(m.Groups[3].Value);
                for (int i = 0; i < w; i++)
                {
                    dark[y, x + i] = true;
                }
            }

            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    Assert.AreEqual(Donations.IsDark(x, y), dark[y + quiet, x + quiet], $"SVG module ({x}, {y}).");
                }
            }

            // The quiet zone stays empty: four light modules on every side.
            for (int y = 0; y < n + 2 * quiet; y++)
            {
                for (int x = 0; x < n + 2 * quiet; x++)
                {
                    bool inside = x >= quiet && x < quiet + n && y >= quiet && y < quiet + n;
                    if (!inside)
                    {
                        Assert.IsFalse(dark[y, x], $"Quiet-zone module ({x}, {y}) is dark.");
                    }
                }
            }

            return dark;
        }

        static string GroundColour(string svg) => FillOf(svg, "rect");

        static string ModuleColour(string svg) => FillOf(svg, "path");

        static string FillOf(string svg, string element)
        {
            Match m = Regex.Match(svg, "<" + element + "[^>]*fill=\"(#[0-9a-fA-F]{6})\"");
            Assert.IsTrue(m.Success, $"The SVG has no {element} with a six-digit fill.");
            return m.Groups[1].Value.ToLowerInvariant();
        }

        /// <summary>Relative luminance of "#rrggbb" (WCAG 2.1).</summary>
        static double Luminance(string colour)
        {
            double[] linear = new double[3];
            for (int i = 0; i < 3; i++)
            {
                double c = Convert.ToInt32(colour.Substring(1 + 2 * i, 2), 16) / 255.0;
                linear[i] = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * linear[0] + 0.7152 * linear[1] + 0.0722 * linear[2];
        }

        /// <summary>The contrast ratio of two "#rrggbb" colours, from 1:1 to 21:1.</summary>
        static double Contrast(string a, string b)
        {
            double la = Luminance(a), lb = Luminance(b);
            double lighter = Math.Max(la, lb), darker = Math.Min(la, lb);
            return (lighter + 0.05) / (darker + 0.05);
        }
    }
}
