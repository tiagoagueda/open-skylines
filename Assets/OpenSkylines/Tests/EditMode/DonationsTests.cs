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
    /// variants have no ground and differ only in their module colour (black
    /// for the light theme, white for the dark one), and that README.md,
    /// CONTRIBUTING.md, .github/FUNDING.yml and .forgejo/FUNDING.yml lead
    /// there. The code itself was checked to decode back to the payment link
    /// when it was made.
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
            string account = "buy_me_a_coffee: " + Donations.BuyMeACoffeeUrl.Substring(Donations.BuyMeACoffeeUrl.LastIndexOf('/') + 1);
            string yml = File.ReadAllText(Path.Combine(root, ".github", "FUNDING.yml"));
            StringAssert.Contains(account, yml);
            StringAssert.Contains("/FUNDING.md", yml);

            // Forgejo's own donation button (#835): the same account, and the page on Forgejo,
            // the one the game's Credits opens. Forgejo reads this file instead of GitHub's.
            string[] forgejo = File.ReadAllLines(Path.Combine(root, ".forgejo", "FUNDING.yml"))
                .Where(line => !line.StartsWith("#")).ToArray();
            Assert.That(forgejo, Has.Member(account));
            Assert.That(forgejo, Has.Member("custom: [\"" + Donations.FundingPageUrl + "\"]"));
            Assert.That(string.Join("\n", forgejo), Does.Not.Contain("github.com"));

            int n = Donations.BitcoinQr.Length;
            const int quiet = 4;

            // Both variants are the same modules: one source, two colours, no
            // ground. Black for the light theme, white for the dark one (#822).
            string light = Svg(Path.Combine(root, "docs", "images", "donate-bitcoin.svg"));
            string dark = Svg(Path.Combine(root, "docs", "images", "donate-bitcoin-dark.svg"));
            Assert.AreEqual(Modules(light, n, quiet), Modules(dark, n, quiet), "The variants show different codes.");
            StringAssert.Contains(Donations.BitcoinUri, light);
            StringAssert.Contains(Donations.BitcoinUri, dark);
            CollectionAssert.AreEqual(new[] { "#000000" }, Fills(light), "The light theme's code is black, on no ground.");
            CollectionAssert.AreEqual(new[] { "#ffffff" }, Fills(dark), "The dark theme's code is white, on no ground.");
            foreach (string svg in new[] { light, dark })
            {
                StringAssert.DoesNotContain("<rect", svg);
                StringAssert.DoesNotContain("style", svg);
            }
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

        /// <summary>Every colour the SVG fills with, once each.</summary>
        static string[] Fills(string svg) => Regex.Matches(svg, "fill=\"([^\"]*)\"")
            .Cast<Match>().Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().ToArray();
    }
}
