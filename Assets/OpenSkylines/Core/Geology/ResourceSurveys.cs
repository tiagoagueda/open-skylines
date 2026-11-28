using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Geology
{
    /// <summary>How a survey looks into the ground.</summary>
    public enum SurveyMethod : byte
    {
        /// <summary>Gravity, magnetics, resistivity and seismic lines from the surface: cheap, quick, wide and rough.</summary>
        Geophysics = 0,

        /// <summary>A grid of cored boreholes, logged and assayed: dear, slow, small and close to the truth.</summary>
        Boreholes = 1,
    }

    /// <summary>One commissioned survey: a disc of ground worked through over its days.</summary>
    public sealed class SurveyJob
    {
        public int Id;
        public SurveyMethod Method;
        public float X, Z, Radius;

        /// <summary>Calendar day number it was commissioned on.</summary>
        public long StartDay;

        /// <summary>Days it takes; 0 is done at once.</summary>
        public int Days;

        /// <summary>What it cost (paid when commissioned).</summary>
        public long CostCents;

        /// <summary>The 32 m cells it covers, and how many of them it has surveyed so far.</summary>
        public int Cells, CellsDone;

        public long EndDay => StartDay + Days;
        public bool Done => CellsDone >= Cells;
    }

    /// <summary>
    /// Surveying natural resources (issue #133; docs/GEOLOGY.md "Surveying"):
    /// until someone looks, what is in the ground is unknown. The city
    /// commissions a survey over a disc of ground, pays for it at once, and the
    /// survey works through the disc's 32 m cells over its days, recording each
    /// cell's estimate of every kind (<see cref="ResourceDeposits.RecordSurvey"/>)
    /// as it goes: <see cref="SurveyMethod.Geophysics"/> is cheap and quick
    /// over a wide area but rough (± 35 %), <see cref="SurveyMethod.Boreholes"/>
    /// dear and slow over a small one but close (± 6 %). A rougher survey never
    /// spoils a better one.
    ///
    /// Plain C#, deterministic: what a survey records depends only on the map,
    /// the method and the cell, and how far it has got only on the calendar
    /// day. Saved by the game's <c>geology.surveys</c> section
    /// (<see cref="Write"/>, <see cref="Read"/>); the estimates themselves are
    /// the saved number layers of <see cref="ResourceDeposits"/>.
    /// </summary>
    public sealed class ResourceSurveys
    {
        /// <summary>Layout version of <see cref="Write"/>.</summary>
        public const int Format = 1;

        /// <summary>Longest a survey may take, days.</summary>
        public const int MaxDays = 365;

        /// <summary>Smallest radius surveyed, metres (about one cell).</summary>
        public const float MinRadius = 16f;

        public readonly List<SurveyJob> Jobs = new List<SurveyJob>();

        /// <summary>Id the next survey gets.</summary>
        public int NextId = 1;

        /// <summary>Surveys finished, all time (for the console).</summary>
        public int Finished;

        // ---- The methods ---------------------------------------------------

        /// <summary>Widest disc one survey may cover, metres.</summary>
        public static float MaxRadius(SurveyMethod method) => method == SurveyMethod.Boreholes ? 500f : 2_000f;

        /// <summary>The radius a survey of this method is commissioned with when none is given, metres.</summary>
        public static float DefaultRadius(SurveyMethod method) => method == SurveyMethod.Boreholes ? 200f : 1_000f;

        /// <summary>How far off its estimates may be, per mille of the truth.</summary>
        public static int UncertaintyPermille(SurveyMethod method) => method == SurveyMethod.Boreholes ? 60 : 350;

        /// <summary>Mobilising the crew and equipment, cents: €15,000 for geophysics, €40,000 for a drilling rig.</summary>
        public static long SetUpCents(SurveyMethod method) => method == SurveyMethod.Boreholes ? 4_000_000 : 1_500_000;

        /// <summary>
        /// Per 32 m cell (0.1 ha), cents: geophysics €40 (a few km of lines and
        /// stations per km²), boreholes €600 (a cored hole every hectare or so at
        /// about €6,000 drilled, logged and assayed).
        /// </summary>
        public static long PerCellCents(SurveyMethod method) => method == SurveyMethod.Boreholes ? 60_000 : 4_000;

        /// <summary>Days before the first results: planning, permits, getting there.</summary>
        public static int SetUpDays(SurveyMethod method) => method == SurveyMethod.Boreholes ? 7 : 3;

        /// <summary>Cells a crew covers a day.</summary>
        public static int CellsPerDay(SurveyMethod method) => method == SurveyMethod.Boreholes ? 25 : 400;

        public static string Id(SurveyMethod method) => method == SurveyMethod.Boreholes ? "boreholes" : "geophysics";

        /// <summary>The method with that id (or enum name, any case).</summary>
        public static bool TryParse(string id, out SurveyMethod method)
        {
            foreach (SurveyMethod m in new[] { SurveyMethod.Geophysics, SurveyMethod.Boreholes })
            {
                if (string.Equals(Id(m), id, StringComparison.OrdinalIgnoreCase) || string.Equals(m.ToString(), id, StringComparison.OrdinalIgnoreCase))
                {
                    method = m;
                    return true;
                }
            }

            method = SurveyMethod.Geophysics;
            return false;
        }

        public static float ClampRadius(SurveyMethod method, float radius) =>
            float.IsNaN(radius) ? DefaultRadius(method) : Math.Max(MinRadius, Math.Min(MaxRadius(method), radius));

        /// <summary>What a survey of so many cells costs and how many days it takes.</summary>
        public static void Quote(SurveyMethod method, int cells, out long cents, out int days)
        {
            cells = Math.Max(0, cells);
            cents = SetUpCents(method) + PerCellCents(method) * cells;
            int perDay = CellsPerDay(method);
            days = Math.Min(MaxDays, SetUpDays(method) + (cells + perDay - 1) / perDay);
        }

        /// <summary>What a survey of a disc costs, its days and its cells.</summary>
        public static int Quote(ResourceDeposits deposits, SurveyMethod method, float x, float z, float radius, out long cents, out int days)
        {
            int cells = deposits.CellsAround(x, z, ClampRadius(method, radius)).Count;
            Quote(method, cells, out cents, out days);
            return cells;
        }

        // ---- Running them --------------------------------------------------

        /// <summary>
        /// Starts a survey of the disc on <paramref name="today"/> (a calendar
        /// day number). <paramref name="instant"/> records it all at once (the
        /// scenario editor, the instant construction cheat); <paramref name="free"/>
        /// costs nothing (the scenario editor). The caller pays
        /// <see cref="SurveyJob.CostCents"/>.
        /// </summary>
        public SurveyJob Commission(ResourceDeposits deposits, SurveyMethod method, float x, float z, float radius, long today, bool instant = false, bool free = false)
        {
            radius = ClampRadius(method, radius);
            int cells = Quote(deposits, method, x, z, radius, out long cents, out int days);
            var job = new SurveyJob
            {
                Id = NextId++, Method = method, X = x, Z = z, Radius = radius, StartDay = today,
                Days = instant ? 0 : days, CostCents = free ? 0 : cents, Cells = cells,
            };
            Jobs.Add(job);
            if (instant) Step(deposits, today);
            return job;
        }

        /// <summary>
        /// Brings every survey up to <paramref name="today"/>: each has
        /// surveyed its cells (by Z then X) in proportion to the days gone, and
        /// a finished one leaves the list. Returns the cells surveyed now.
        /// </summary>
        public int Step(ResourceDeposits deposits, long today)
        {
            int surveyed = 0;
            for (int n = 0; n < Jobs.Count; n++)
            {
                SurveyJob job = Jobs[n];
                int due = Due(job, today);
                if (due > job.CellsDone)
                {
                    List<(int i, int j)> cells = deposits.CellsAround(job.X, job.Z, job.Radius);
                    due = Math.Min(due, cells.Count);
                    for (int c = job.CellsDone; c < due; c++)
                    {
                        SurveyCell(deposits, job.Method, cells[c].i, cells[c].j);
                        surveyed++;
                    }

                    job.CellsDone = Math.Max(job.CellsDone, due);
                    if (cells.Count < job.Cells) job.Cells = cells.Count;
                }

                if (job.Done)
                {
                    Jobs.RemoveAt(n--);
                    Finished++;
                }
            }

            return surveyed;
        }

        /// <summary>How many of a survey's cells are done by <paramref name="today"/>.</summary>
        public static int Due(SurveyJob job, long today)
        {
            if (job.Days <= 0 || today >= job.EndDay) return job.Cells;
            long gone = today - job.StartDay;
            if (gone <= 0) return 0;
            return (int)(job.Cells * gone / job.Days);
        }

        /// <summary>Records a survey of every kind in a cell. Returns the kinds it knows better now.</summary>
        public static int SurveyCell(ResourceDeposits deposits, SurveyMethod method, int i, int j)
        {
            int uncertainty = UncertaintyPermille(method);
            int better = 0;
            foreach (ResourceKind kind in ResourceDeposits.Kinds)
            {
                if (deposits.RecordSurvey(kind, i, j, uncertainty)) better++;
            }

            return better;
        }

        // ---- Saving --------------------------------------------------------

        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(NextId);
            w.Write(Finished);
            w.Write(Jobs.Count);
            foreach (SurveyJob job in Jobs)
            {
                w.Write(job.Id);
                w.Write((byte)job.Method);
                w.Write(job.X);
                w.Write(job.Z);
                w.Write(job.Radius);
                w.Write(job.StartDay);
                w.Write(job.Days);
                w.Write(job.CostCents);
                w.Write(job.Cells);
                w.Write(job.CellsDone);
            }
        }

        public static ResourceSurveys Read(BinaryReader r)
        {
            int format = r.ReadInt32();
            if (format < 1 || format > Format) throw new InvalidDataException($"Resource surveys format {format} is newer than this build reads ({Format}).");
            var surveys = new ResourceSurveys { NextId = r.ReadInt32(), Finished = r.ReadInt32() };
            int count = r.ReadInt32();
            for (int n = 0; n < count; n++)
            {
                surveys.Jobs.Add(new SurveyJob
                {
                    Id = r.ReadInt32(),
                    Method = (SurveyMethod)r.ReadByte(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    Radius = r.ReadSingle(),
                    StartDay = r.ReadInt64(),
                    Days = r.ReadInt32(),
                    CostCents = r.ReadInt64(),
                    Cells = r.ReadInt32(),
                    CellsDone = r.ReadInt32(),
                });
            }

            return surveys;
        }
    }
}
