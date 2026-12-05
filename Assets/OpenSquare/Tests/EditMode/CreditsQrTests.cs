using System.Reflection;
using NUnit.Framework;
using OpenSquare.Core.Licences;
using OpenSquare.UI;
using UnityEngine;

namespace OpenSquare.Tests
{
    /// <summary>
    /// The Credits page draws the donation QR code white on a transparent
    /// ground, with a transparent four-module margin, so it sits on the dark
    /// panel (issue #865).
    /// </summary>
    public class CreditsQrTests
    {
        [Test]
        public void TheCodeIsWhiteModulesOnATransparentGround()
        {
            var pixels = (Color32[])typeof(CreditsPage).GetMethod("QrPixels", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            int n = Donations.BitcoinQr.Length;
            const int quiet = 4;
            int size = n + 2 * quiet;
            Assert.That(pixels.Length, Is.EqualTo(size * size));
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int mx = x - quiet, my = y - quiet;
                    bool dark = mx >= 0 && my >= 0 && mx < n && my < n && Donations.IsDark(mx, my);
                    // Texture rows run bottom to top.
                    Color32 c = pixels[(size - 1 - y) * size + x];
                    if (dark) Assert.That((c.r, c.g, c.b, c.a), Is.EqualTo(((byte)255, (byte)255, (byte)255, (byte)255)), $"Module {mx},{my} must be opaque white.");
                    else Assert.That(c.a, Is.EqualTo(0), $"Pixel {x},{y} (a light module or the margin) must be transparent.");
                }
            }
        }
    }
}
