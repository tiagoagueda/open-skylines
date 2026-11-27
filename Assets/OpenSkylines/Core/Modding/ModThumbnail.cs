using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// The picture a package shows in the Content listing: <c>thumbnail =
    /// "thumbnail.png"</c> in <c>manifest.toml</c>, a PNG or JPEG inside the
    /// package, 16:9, at most <see cref="MaxWidth"/> by
    /// <see cref="MaxHeight"/> pixels and <see cref="MaxBytes"/> bytes. A
    /// package without one, or with one the game cannot use, shows a
    /// placeholder for its category. The asset editor renders
    /// <see cref="GeneratedFileName"/> when it packs (docs/MODDING.md).
    /// </summary>
    public static class ModThumbnail
    {
        /// <summary>The manifest key.</summary>
        public const string ManifestKey = "thumbnail";

        /// <summary>The file the asset editor writes, and rewrites on every pack. Name your own picture anything else to keep it.</summary>
        public const string GeneratedFileName = "thumbnail.png";

        /// <summary>The largest picture shown, and the size the asset editor renders.</summary>
        public const int MaxWidth = 640, MaxHeight = 360;

        /// <summary>Smaller pictures look blurred in the listing.</summary>
        public const int MinWidth = 160, MinHeight = 90;

        public const int MaxBytes = 512 * 1024;

        /// <summary>How far width / height may be from 16:9, as a share of it.</summary>
        public const double AspectTolerance = 0.02;

        /// <summary>Whether a path names a picture the game can read (.png, .jpg, .jpeg).</summary>
        public static bool IsImagePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = path.ToLowerInvariant();
            return p.EndsWith(".png", StringComparison.Ordinal) || p.EndsWith(".jpg", StringComparison.Ordinal) || p.EndsWith(".jpeg", StringComparison.Ordinal);
        }

        /// <summary>
        /// Reads the pixel size from a PNG or JPEG header without decoding
        /// the picture. False for anything else.
        /// </summary>
        public static bool TryReadSize(byte[] bytes, out int width, out int height)
        {
            width = height = 0;
            if (bytes == null) return false;

            // PNG: signature, then the IHDR chunk with width and height (big-endian).
            if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G'
                && bytes[12] == 'I' && bytes[13] == 'H' && bytes[14] == 'D' && bytes[15] == 'R')
            {
                width = BigEndian32(bytes, 16);
                height = BigEndian32(bytes, 20);
                return width > 0 && height > 0;
            }

            // JPEG: walk the segments to the first start-of-frame.
            if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            {
                int i = 2;
                while (i + 9 < bytes.Length)
                {
                    if (bytes[i] != 0xFF)
                    {
                        return false;
                    }

                    byte marker = bytes[i + 1];
                    if (marker == 0xFF)
                    {
                        i++; // fill byte
                        continue;
                    }

                    if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
                    {
                        i += 2; // no length
                        continue;
                    }

                    int length = (bytes[i + 2] << 8) | bytes[i + 3];
                    bool startOfFrame = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
                    if (startOfFrame)
                    {
                        height = (bytes[i + 5] << 8) | bytes[i + 6];
                        width = (bytes[i + 7] << 8) | bytes[i + 8];
                        return width > 0 && height > 0;
                    }

                    if (length < 2) return false;
                    i += 2 + length;
                }
            }

            return false;
        }

        /// <summary>Every reason the picture cannot be used as a thumbnail, in words; empty when it can.</summary>
        public static List<string> Problems(byte[] bytes)
        {
            var problems = new List<string>();
            if (bytes == null || !TryReadSize(bytes, out int w, out int h))
            {
                problems.Add(Translations.T("The thumbnail is not a PNG or JPEG picture."));
                return problems;
            }

            if (bytes.Length > MaxBytes)
            {
                problems.Add(Translations.T("The thumbnail is {0:N0} KB; the most is {1:N0} KB.", (bytes.Length + 1023) / 1024, MaxBytes / 1024));
            }

            if (w > MaxWidth || h > MaxHeight)
            {
                problems.Add(Translations.T("The thumbnail is {0}×{1} pixels; the most is {2}×{3}.", w, h, MaxWidth, MaxHeight));
            }
            else if (w < MinWidth || h < MinHeight)
            {
                problems.Add(Translations.T("The thumbnail is {0}×{1} pixels; the least is {2}×{3}.", w, h, MinWidth, MinHeight));
            }

            double aspect = w / (double)h, wanted = 16.0 / 9.0;
            if (Math.Abs(aspect - wanted) > AspectTolerance * wanted)
            {
                problems.Add(Translations.T("The thumbnail must be 16:9 wide, such as {0}×{1} pixels.", MaxWidth, MaxHeight));
            }

            return problems;
        }

        /// <summary>
        /// The package's thumbnail bytes, or null when it declares none, the
        /// file is missing or it breaks the rules in <see cref="Problems"/>;
        /// the listing then shows the category's placeholder.
        /// </summary>
        public static byte[] Read(ModPackage package)
        {
            string path = package?.Manifest.Thumbnail;
            if (string.IsNullOrEmpty(path) || !package.Exists(path))
            {
                return null;
            }

            byte[] bytes;
            try
            {
                bytes = package.ReadBytes(path);
            }
            catch (Exception e) when (e is ModException || e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                return null;
            }

            return Problems(bytes).Count == 0 ? bytes : null;
        }

        /// <summary>
        /// Whether a tool that packs should render a fresh thumbnail: when
        /// the manifest names none, or names the generated file.
        /// </summary>
        public static bool ShouldGenerate(string declared) =>
            string.IsNullOrWhiteSpace(declared) || string.Equals(declared.Trim(), GeneratedFileName, StringComparison.Ordinal);

        static int BigEndian32(byte[] b, int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];
    }
}
