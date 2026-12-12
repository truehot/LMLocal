using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace LMLocal.ScriptHost.Api
{
    /// <summary>
    /// Result of one measurement: per-call time statistics, allocations and collection counts.
    /// </summary>
    public sealed class BenchResult
    {
        public string Name { get; internal set; }

        /// <summary>Iterations of one series.</summary>
        public int Iterations { get; internal set; }

        /// <summary>Average time of one call over all series, in milliseconds.</summary>
        public double MeanMilliseconds { get; internal set; }

        /// <summary>Median of the per-call averages of the series, in milliseconds.</summary>
        public double MedianMilliseconds { get; internal set; }

        /// <summary>Fastest series per call, in milliseconds.</summary>
        public double MinMilliseconds { get; internal set; }

        /// <summary>Managed bytes allocated per call, or -1 when the runtime does not report allocations.</summary>
        public long AllocatedBytesPerCall { get; internal set; }

        public int Gen0Collections { get; internal set; }

        public int Gen1Collections { get; internal set; }

        public int Gen2Collections { get; internal set; }

        public override string ToString()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}: {1:0.0000} ms/call (median {2:0.0000}, min {3:0.0000}), {4} B/call, GC {5}/{6}/{7}, {8} iterations",
                Name,
                MeanMilliseconds,
                MedianMilliseconds,
                MinMilliseconds,
                AllocatedBytesPerCall,
                Gen0Collections,
                Gen1Collections,
                Gen2Collections,
                Iterations);
        }
    }

    /// <summary>
    /// In-process micro benchmarks of the script, measured on .NET Framework 4.8 with release-mode code: compare algorithms, not absolute speed.
    /// </summary>
    public static class Bench
    {
        private const int SeriesCount = 5;
        private const double CalibrationMilliseconds = 8.0;
        private const int MaxCalibrationIterations = 8 * 1024 * 1024;

        private static readonly Func<long> AllocatedBytesReader = CreateAllocatedBytesReader();

        /// <summary>Measures an action and prints one line with the result.</summary>
        public static BenchResult Measure(string name, Action action, int iterations = 0)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));

            BenchResult result = MeasureCore(name, action, iterations);
            Console.WriteLine(result.ToString());
            return result;
        }

        /// <summary>Measures a function; the returned value is consumed, so the call is not optimized away.</summary>
        public static BenchResult Measure<T>(string name, Func<T> func, int iterations = 0)
        {
            if (func == null) throw new ArgumentNullException(nameof(func));

            T ignored = func();
            GC.KeepAlive(ignored);

            BenchResult result = MeasureCore(name, () => Consume(func()), iterations);
            Console.WriteLine(result.ToString());
            return result;
        }

        /// <summary>Measures the cases in order and prints a table with the ratio to the fastest one.</summary>
        public static void Compare(params (string name, Action action)[] cases)
        {
            if (cases == null || cases.Length == 0)
                return;

            var results = new List<BenchResult>(cases.Length);
            foreach (var item in cases)
            {
                if (item.action == null)
                    continue;

                results.Add(MeasureCore(item.name, item.action, 0));
            }

            PrintTable(results);
        }

        /// <summary>Measures the function cases in order and prints a table with the ratio to the fastest one.</summary>
        public static void Compare<T>(params (string name, Func<T> func)[] cases)
        {
            if (cases == null || cases.Length == 0)
                return;

            var results = new List<BenchResult>(cases.Length);
            foreach (var item in cases)
            {
                if (item.func == null)
                    continue;

                Func<T> func = item.func;
                results.Add(MeasureCore(item.name, () => Consume(func()), 0));
            }

            PrintTable(results);
        }

        private static void PrintTable(List<BenchResult> results)
        {
            if (results.Count == 0)
                return;

            double fastest = double.MaxValue;
            foreach (BenchResult result in results)
            {
                if (result.MeanMilliseconds > 0 && result.MeanMilliseconds < fastest)
                    fastest = result.MeanMilliseconds;
            }

            Console.WriteLine("name                     mean ms      median ms    min ms       ratio    B/call");
            foreach (BenchResult result in results)
            {
                double ratio = fastest > 0 && result.MeanMilliseconds > 0 ? result.MeanMilliseconds / fastest : 0;
                Console.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0,-24} {1,12:0.0000} {2,12:0.0000} {3,12:0.0000} {4,8:0.00} {5,9}",
                    result.Name,
                    result.MeanMilliseconds,
                    result.MedianMilliseconds,
                    result.MinMilliseconds,
                    ratio,
                    result.AllocatedBytesPerCall));
            }
        }

        private static BenchResult MeasureCore(string name, Action action, int iterations)
        {
            action();

            int count = iterations > 0 ? iterations : Calibrate(action);

            var samples = new double[SeriesCount];

            long allocatedBefore = ReadAllocatedBytes();
            int gen0 = GC.CollectionCount(0);
            int gen1 = GC.CollectionCount(1);
            int gen2 = GC.CollectionCount(2);

            for (int series = 0; series < SeriesCount; series++)
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                for (int i = 0; i < count; i++)
                    action();

                stopwatch.Stop();
                samples[series] = stopwatch.Elapsed.TotalMilliseconds / count;
            }

            long allocatedAfter = ReadAllocatedBytes();

            var result = new BenchResult
            {
                Name = name,
                Iterations = count,
                MeanMilliseconds = Mean(samples),
                MedianMilliseconds = Median(samples),
                MinMilliseconds = Min(samples),
                Gen0Collections = GC.CollectionCount(0) - gen0,
                Gen1Collections = GC.CollectionCount(1) - gen1,
                Gen2Collections = GC.CollectionCount(2) - gen2
            };

            long calls = (long)count * SeriesCount;
            result.AllocatedBytesPerCall = allocatedBefore < 0 || allocatedAfter < 0 || calls == 0
                ? -1
                : (allocatedAfter - allocatedBefore) / calls;

            return result;
        }

        /// <summary>
        /// Doubles the iteration count until one series runs long enough to time reliably, so the measured time is not dominated by the stopwatch.
        /// </summary>
        private static int Calibrate(Action action)
        {
            int count = 1;

            while (count < MaxCalibrationIterations)
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                for (int i = 0; i < count; i++)
                    action();

                stopwatch.Stop();

                if (stopwatch.Elapsed.TotalMilliseconds >= CalibrationMilliseconds)
                    break;

                count *= 2;
            }

            return count;
        }

        private static void Consume<T>(T value)
        {
            GC.KeepAlive(value);
        }

        private static long ReadAllocatedBytes()
        {
            return AllocatedBytesReader == null ? -1 : AllocatedBytesReader();
        }

        private static Func<long> CreateAllocatedBytesReader()
        {
            MethodInfo method = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", BindingFlags.Public | BindingFlags.Static);

            if (method == null || method.ReturnType != typeof(long))
                return null;

            return (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), method);
        }

        private static double Mean(double[] values)
        {
            double sum = 0;
            for (int i = 0; i < values.Length; i++)
                sum += values[i];

            return values.Length == 0 ? 0 : sum / values.Length;
        }

        private static double Min(double[] values)
        {
            double min = double.MaxValue;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] < min)
                    min = values[i];
            }

            return min == double.MaxValue ? 0 : min;
        }

        private static double Median(double[] values)
        {
            if (values.Length == 0)
                return 0;

            var sorted = (double[])values.Clone();
            Array.Sort(sorted);

            int middle = sorted.Length / 2;
            return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
        }
    }
}
