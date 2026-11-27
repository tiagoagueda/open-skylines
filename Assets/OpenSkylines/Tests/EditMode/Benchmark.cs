using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using NUnit.Framework;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Times the simulation's hot paths on fixed seeded scenarios and checks
    /// them against the budgets in docs/PERFORMANCE.md (issue #378).
    /// Every benchmark test carries the <see cref="Category"/> category, so a
    /// run can leave them out. By default a benchmark fails only when it is
    /// <see cref="Slack"/> times over its budget, which no working machine
    /// reaches unless something became far slower; with the environment
    /// variable <see cref="StrictVariable"/> set to 1 the budget itself is the
    /// limit (for the reference machine). Set <see cref="ReportVariable"/> to a
    /// file path to have every result appended to it as a CSV line.
    /// Pure C#: the same helper runs in .NET and in Unity's Test Runner.
    /// </summary>
    public static class Benchmark
    {
        public const string Category = "Benchmark";
        public const string StrictVariable = "OPENSKYLINES_BENCH_STRICT";
        public const string ReportVariable = "OPENSKYLINES_BENCH_REPORT";

        /// <summary>How many times over its budget a benchmark may be outside strict mode.</summary>
        public const double Slack = 25.0;

        public static bool Strict => Environment.GetEnvironmentVariable(StrictVariable) == "1";

        /// <summary>One measured hot path: times per run, in milliseconds.</summary>
        public readonly struct Result
        {
            public readonly string Name;
            public readonly int Runs;
            public readonly double MedianMs;
            public readonly double MinMs;
            public readonly double MaxMs;
            public readonly double MeanMs;
            public readonly double BudgetMs;

            public Result(string name, int runs, double median, double min, double max, double mean, double budget)
            {
                Name = name;
                Runs = runs;
                MedianMs = median;
                MinMs = min;
                MaxMs = max;
                MeanMs = mean;
                BudgetMs = budget;
            }

            public override string ToString() => string.Format(CultureInfo.InvariantCulture,
                "[benchmark] {0}: median {1:0.000} ms, mean {2:0.000}, min {3:0.000}, max {4:0.000} over {5} runs; budget {6:0.###} ms ({7:0}% of it)",
                Name, MedianMs, MeanMs, MinMs, MaxMs, Runs, BudgetMs, BudgetMs > 0 ? 100.0 * MedianMs / BudgetMs : 0.0);
        }

        /// <summary>
        /// Runs <paramref name="run"/> <paramref name="warmup"/> times untimed,
        /// then <paramref name="runs"/> times timed, reports the result and
        /// checks its median against <paramref name="budgetMs"/>.
        /// </summary>
        public static Result Measure(string name, double budgetMs, int warmup, int runs, Action run)
        {
            for (int i = 0; i < warmup; i++)
            {
                run();
            }

            var times = new double[runs];
            double total = 0;
            for (int i = 0; i < runs; i++)
            {
                long start = Stopwatch.GetTimestamp();
                run();
                times[i] = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                total += times[i];
            }

            Array.Sort(times);
            double median = runs % 2 == 1 ? times[runs / 2] : (times[runs / 2 - 1] + times[runs / 2]) / 2;
            var result = new Result(name, runs, median, times[0], times[runs - 1], total / runs, budgetMs);
            Report(result);
            Check(result);
            return result;
        }

        static void Report(Result result)
        {
            TestContext.Out.WriteLine(result.ToString());
            string path = Environment.GetEnvironmentVariable(ReportVariable);
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                bool header = !File.Exists(path);
                using var w = new StreamWriter(path, append: true);
                if (header)
                {
                    w.WriteLine("utc,name,runs,median_ms,mean_ms,min_ms,max_ms,budget_ms");
                }

                w.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:o},{1},{2},{3:0.0000},{4:0.0000},{5:0.0000},{6:0.0000},{7}",
                    DateTime.UtcNow, result.Name, result.Runs, result.MedianMs, result.MeanMs, result.MinMs, result.MaxMs, result.BudgetMs));
            }
            catch (IOException e)
            {
                TestContext.Out.WriteLine($"[benchmark] could not append to {path}: {e.Message}");
            }
        }

        static void Check(Result result)
        {
            double limit = Strict ? result.BudgetMs : result.BudgetMs * Slack;
            Assert.That(result.MedianMs, Is.LessThanOrEqualTo(limit),
                $"{result.Name} took {result.MedianMs:0.000} ms (median), over its {(Strict ? "budget" : "allowance")} of {limit:0.###} ms; see docs/PERFORMANCE.md");
        }

        /// <summary>
        /// A small seeded generator (SplitMix64) for building benchmark
        /// scenarios, so they are the same on every runtime.
        /// </summary>
        public sealed class Seeded
        {
            ulong m_State;

            public Seeded(ulong seed)
            {
                m_State = seed;
            }

            public ulong Next()
            {
                ulong z = m_State += 0x9E3779B97F4A7C15UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }

            /// <summary>A number in [0, <paramref name="max"/>).</summary>
            public int Range(int max) => (int)(Next() % (ulong)max);

            /// <summary>A number in [<paramref name="min"/>, <paramref name="max"/>).</summary>
            public int Range(int min, int max) => min + Range(max - min);
        }
    }
}
