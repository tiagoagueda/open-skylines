using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a mobile phone gets at one place: the generation of the best cell in reach and its share of that cell at the busy hour.</summary>
    public struct TelecomSignal
    {
        /// <summary>The generation (None: no signal).</summary>
        public TelecomTechnology Mobile;

        /// <summary>What the phone gets at the busy hour, kbit/s (0 with no signal, or voice only).</summary>
        public long Kbps;
    }

    /// <summary>
    /// Mobile coverage and capacity anywhere, as the last telecom solve left
    /// the cells (issue #578): the masts on the air that year and how many
    /// users each cell carries at the busy hour (homes on a mobile line and
    /// the phones in the street around the buildings). A phone at a place
    /// takes the best cell in reach, as the phones around buildings do
    /// (<see cref="Telecom.BestCell"/>), and gets its share of it
    /// (<see cref="Telecom.CellShare"/>), so a street whose cell is full
    /// shows slow. Read only: it changes nothing, it is rebuilt from what is
    /// built at every solve, and nothing of it is saved. The street coverage
    /// map mode paints it along the streets and the tracks
    /// (<see cref="PaintAlong"/>), in <see cref="Bands"/>.
    /// </summary>
    public sealed class TelecomCoverage
    {
        /// <summary>Name of the derived number layer the map mode paints.</summary>
        public const string LayerName = "phone-coverage";

        /// <summary>Bands of what a phone gets, the layer's values (0: nothing painted there).</summary>
        public const int NoSignal = 1, VoiceOnly = 2, Slow = 3, Basic = 4, Fast = 5, VeryFast = 6;

        /// <summary>The highest band.</summary>
        public const int Bands = 6;

        /// <summary>Upper bounds of <see cref="Slow"/>, <see cref="Basic"/> and <see cref="Fast"/>, kbit/s.</summary>
        public const long SlowBelowKbps = 2_000, BasicBelowKbps = 30_000, FastBelowKbps = 100_000;

        /// <summary>English names of the bands, by band (index 0 unused), for <c>Translations.T</c>.</summary>
        public static readonly string[] BandNames =
        {
            string.Empty,
            Translations.Mark("phone coverage", "No signal"),
            Translations.Mark("phone coverage", "Calls only, no data"),
            Translations.Mark("phone coverage", "Under 2 Mbit/s"),
            Translations.Mark("phone coverage", "2 to 30 Mbit/s"),
            Translations.Mark("phone coverage", "30 to 100 Mbit/s"),
            Translations.Mark("phone coverage", "100 Mbit/s or more"),
        };

        /// <summary>The colours of the bands, from red (no signal) to deep green, hiding unpainted cells.</summary>
        public static NumberRamp Ramp() => NumberRamp.Of(
            0f,
            (NoSignal, 0xC0392B),
            (VoiceOnly, 0xE67E22),
            (Slow, 0xF1C40F),
            (Basic, 0xB8DE6F),
            (Fast, 0x4CAF50),
            (VeryFast, 0x1B6B3A));

        readonly List<TelecomMast> m_Masts;
        readonly Dictionary<(int mast, TelecomTechnology tech), long> m_Users;
        readonly TelecomEras m_Eras;

        /// <summary>The year the cells were solved for.</summary>
        public int Year { get; }

        /// <summary>Masts and transmitters on the air at the solve.</summary>
        public IReadOnlyList<TelecomMast> Masts => m_Masts;

        /// <param name="users">Each cell's users at the busy hour in thousandths, as <see cref="Telecom.Solve"/> left them; kept, not copied.</param>
        /// <param name="travellers">The people travelling the solve loaded the cells with (#578), only counted here for the note.</param>
        public TelecomCoverage(int year, IEnumerable<TelecomMast> masts, Dictionary<(int mast, TelecomTechnology tech), long> users, TelecomEras eras = null,
            IReadOnlyList<TelecomTraveller> travellers = null)
        {
            Year = year;
            m_Masts = new List<TelecomMast>(masts ?? Array.Empty<TelecomMast>());
            m_Users = users ?? new Dictionary<(int mast, TelecomTechnology tech), long>();
            m_Eras = eras ?? TelecomEras.Current;
            if (travellers != null)
            {
                int permille = Telecom.PhonePermille(year, m_Eras);
                foreach (TelecomTraveller t in travellers) TravellerPhones += t.People <= 0 ? 0 : t.People * permille / 1000;
            }
        }

        /// <summary>Phones carried by people travelling (in traffic and on transit) when the cells were solved.</summary>
        public long TravellerPhones { get; }

        /// <summary>What a phone at (<paramref name="x"/>, <paramref name="z"/>) gets.</summary>
        public TelecomSignal At(float x, float z)
        {
            (int mast, TelecomTechnology tech, long peak) best = Telecom.BestCell(Year, m_Masts, x, z, m_Eras);
            if (best.mast < 0)
            {
                return default;
            }

            return new TelecomSignal
            {
                Mobile = best.tech,
                Kbps = best.peak > 0 ? Telecom.CellShare(Year, m_Masts, m_Users, best.mast, best.tech) : 0,
            };
        }

        /// <summary>The band a signal falls in.</summary>
        public static int BandOf(in TelecomSignal s) =>
            s.Mobile == TelecomTechnology.None ? NoSignal
            : s.Kbps <= 0 ? VoiceOnly
            : s.Kbps < SlowBelowKbps ? Slow
            : s.Kbps < BasicBelowKbps ? Basic
            : s.Kbps < FastBelowKbps ? Fast
            : VeryFast;

        /// <summary>
        /// Paints every cell of <paramref name="layer"/> that one of <paramref name="paths"/>
        /// (each a line of points on the ground, x and z) passes through with the band a phone
        /// at the cell's centre gets, after clearing it, and counts the cells painted. Paths are
        /// walked in steps of at most half a cell; a cell is worked out once, so it does not
        /// matter which path reaches it first. Points off the map are left out.
        /// </summary>
        public TelecomCoverageCount PaintAlong(NumberLayer layer, IEnumerable<IReadOnlyList<(float x, float z)>> paths)
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            layer.Clear();
            var count = new TelecomCoverageCount();
            if (paths == null) return count;

            var done = new HashSet<long>();
            float step = Math.Max(0.5f, layer.CellSize * 0.5f);
            void Visit(float x, float z)
            {
                if (!(x >= layer.OriginX && z >= layer.OriginZ && x <= layer.OriginX + layer.Width && z <= layer.OriginZ + layer.Length)) return;
                layer.CellOf(x, z, out int i, out int j);
                if (!done.Add(((long)j << 32) | (uint)i)) return;

                TelecomSignal s = At(layer.CellX(i), layer.CellZ(j));
                int band = BandOf(s);
                layer.Set(i, j, band);
                count.Add(band, s.Mobile);
            }

            foreach (IReadOnlyList<(float x, float z)> path in paths)
            {
                if (path == null || path.Count == 0) continue;
                Visit(path[0].x, path[0].z);
                for (int k = 1; k < path.Count; k++)
                {
                    (float x0, float z0) = path[k - 1];
                    (float x1, float z1) = path[k];
                    double length = Math.Sqrt((x1 - x0) * (double)(x1 - x0) + (z1 - z0) * (double)(z1 - z0));
                    int steps = Math.Max(1, (int)Math.Ceiling(length / step));
                    for (int n = 1; n <= steps; n++)
                    {
                        float t = n / (float)steps;
                        Visit(x0 + (x1 - x0) * t, z0 + (z1 - z0) * t);
                    }
                }
            }

            return count;
        }
    }

    /// <summary>How many cells of the street coverage map fall in each band and each generation.</summary>
    public sealed class TelecomCoverageCount
    {
        /// <summary>Cells by band (<see cref="TelecomCoverage.NoSignal"/> to <see cref="TelecomCoverage.VeryFast"/>; index 0 unused).</summary>
        public readonly int[] ByBand = new int[TelecomCoverage.Bands + 1];

        /// <summary>Cells reached by 2G, 3G, 4G and 5G as their best generation.</summary>
        public int Gsm, Umts, Lte, Nr;

        public int Cells { get; private set; }

        public void Add(int band, TelecomTechnology mobile)
        {
            if (band < 1 || band > TelecomCoverage.Bands) return;
            ByBand[band]++;
            Cells++;
            switch (mobile)
            {
                case TelecomTechnology.Gsm: Gsm++; break;
                case TelecomTechnology.Umts: Umts++; break;
                case TelecomTechnology.Lte: Lte++; break;
                case TelecomTechnology.Nr: Nr++; break;
            }
        }

        /// <summary>A count's share of the cells painted, whole percent (0 with none).</summary>
        public int Percent(int cells) => Cells == 0 ? 0 : (int)Math.Round(cells * 100.0 / Cells, MidpointRounding.AwayFromZero);
    }
}
