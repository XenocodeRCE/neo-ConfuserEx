using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace UnitTest
{
    internal static class Fnv
    {
        public const ulong Offset = 14695981039346656037UL;
        public const ulong Prime = 1099511628211UL;

        public static ulong Combine(ulong hash, ulong value)
        {
            for (int i = 0; i < 8; i++)
            {
                hash ^= (byte)(value >> (i * 8));
                hash *= Prime;
            }
            return hash;
        }

        public static string Format(ulong hash)
        {
            return "0x" + hash.ToString("X16", CultureInfo.InvariantCulture);
        }
    }

    internal static class ValueFormatter
    {
        const int MaxItems = 64;

        public static string Format(object value)
        {
            var builder = new StringBuilder();
            Append(builder, value, 0);
            return builder.ToString();
        }

        static void Append(StringBuilder builder, object value, int depth)
        {
            if (value == null)
            {
                builder.Append("<null>");
                return;
            }
            if (depth > 8)
            {
                builder.Append("<max-depth>");
                return;
            }

            string text = value as string;
            if (text != null)
            {
                builder.Append('"');
                foreach (char c in text)
                    AppendEscaped(builder, c, false);
                builder.Append('"');
                return;
            }

            if (value is char)
            {
                builder.Append('\'');
                AppendEscaped(builder, (char)value, true);
                builder.Append('\'');
                return;
            }

            if (value is bool)
            {
                builder.Append((bool)value ? "true" : "false");
                return;
            }

            if (value is Enum)
            {
                builder.Append("enum(").Append(FormatEnum((Enum)value)).Append(')');
                return;
            }

            if (value is double)
            {
                builder.Append(FormatDouble((double)value));
                return;
            }

            if (value is float)
            {
                builder.Append(FormatSingle((float)value));
                return;
            }

            if (value is decimal)
            {
                builder.Append(((decimal)value).ToString(CultureInfo.InvariantCulture));
                return;
            }

            var formattable = value as IFormattable;
            if (formattable != null)
            {
                builder.Append(formattable.ToString(null, CultureInfo.InvariantCulture));
                return;
            }

            var dictionary = value as IDictionary;
            if (dictionary != null)
            {
                AppendDictionary(builder, dictionary, depth);
                return;
            }

            var enumerable = value as IEnumerable;
            if (enumerable != null)
            {
                AppendEnumerable(builder, enumerable, depth);
                return;
            }

            Type type = value.GetType();
            if (type.Assembly == typeof(ValueFormatter).Assembly)
            {
                MethodInfo toString = type.GetMethod("ToString", Type.EmptyTypes);
                if (toString == null || toString.DeclaringType == typeof(object))
                {
                    builder.Append("<object>");
                    return;
                }
            }

            builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        static void AppendEnumerable(StringBuilder builder, IEnumerable values, int depth)
        {
            builder.Append('[');
            bool truncated = false;
            int count = 0;
            foreach (object item in values)
            {
                if (count == MaxItems)
                {
                    truncated = true;
                    count++;
                    continue;
                }
                if (count > 0)
                    builder.Append(", ");
                Append(builder, item, depth + 1);
                count++;
            }
            if (truncated)
                builder.Append(", ...(+").Append((count - MaxItems).ToString(CultureInfo.InvariantCulture)).Append(" more)");
            builder.Append(']');
        }

        static void AppendDictionary(StringBuilder builder, IDictionary dictionary, int depth)
        {
            builder.Append('{');
            bool truncated = false;
            int count = 0;
            foreach (DictionaryEntry entry in dictionary)
            {
                if (count == MaxItems)
                {
                    truncated = true;
                    count++;
                    continue;
                }
                if (count > 0)
                    builder.Append(", ");
                Append(builder, entry.Key, depth + 1);
                builder.Append(" => ");
                Append(builder, entry.Value, depth + 1);
                count++;
            }
            if (truncated)
                builder.Append(", ...(+").Append((count - MaxItems).ToString(CultureInfo.InvariantCulture)).Append(" more)");
            builder.Append('}');
        }

        static void AppendEscaped(StringBuilder builder, char c, bool forChar)
        {
            switch (c)
            {
                case '\\': builder.Append("\\\\"); return;
                case '\r': builder.Append("\\r"); return;
                case '\n': builder.Append("\\n"); return;
                case '\t': builder.Append("\\t"); return;
                case '\0': builder.Append("\\0"); return;
                case '"':
                    if (!forChar) { builder.Append("\\\""); return; }
                    break;
                case '\'':
                    if (forChar) { builder.Append("\\'"); return; }
                    break;
            }
            if (c < 0x20 || c >= 0x7F)
                builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            else
                builder.Append(c);
        }

        static string FormatEnum(Enum value)
        {
            Type underlying = Enum.GetUnderlyingType(value.GetType());
            if (underlying == typeof(ulong))
                return Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            if (underlying == typeof(uint))
                return Convert.ToUInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            if (underlying == typeof(ushort))
                return Convert.ToUInt16(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            if (underlying == typeof(byte))
                return Convert.ToByte(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            return Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        }

        static string FormatDouble(double value)
        {
            if (double.IsNaN(value)) return "NaN";
            if (double.IsPositiveInfinity(value)) return "+Inf";
            if (double.IsNegativeInfinity(value)) return "-Inf";
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        static string FormatSingle(float value)
        {
            if (float.IsNaN(value)) return "NaN";
            if (float.IsPositiveInfinity(value)) return "+Inf";
            if (float.IsNegativeInfinity(value)) return "-Inf";
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        public static bool DeepEquals(object expected, object actual)
        {
            if (ReferenceEquals(expected, actual))
                return true;
            if (expected == null || actual == null)
                return false;

            if (expected is string || actual is string)
                return Equals(expected, actual);

            if (expected is double && actual is double)
                return BitConverter.DoubleToInt64Bits((double)expected) == BitConverter.DoubleToInt64Bits((double)actual);
            if (expected is float && actual is float)
                return BitConverter.ToInt32(BitConverter.GetBytes((float)expected), 0) == BitConverter.ToInt32(BitConverter.GetBytes((float)actual), 0);

            var expectedDictionary = expected as IDictionary;
            var actualDictionary = actual as IDictionary;
            if (expectedDictionary != null || actualDictionary != null)
            {
                if (expectedDictionary == null || actualDictionary == null || expectedDictionary.Count != actualDictionary.Count)
                    return false;
                IDictionaryEnumerator a = expectedDictionary.GetEnumerator();
                IDictionaryEnumerator b = actualDictionary.GetEnumerator();
                while (a.MoveNext() && b.MoveNext())
                {
                    if (!DeepEquals(a.Key, b.Key) || !DeepEquals(a.Value, b.Value))
                        return false;
                }
                return true;
            }

            var expectedEnumerable = expected as IEnumerable;
            var actualEnumerable = actual as IEnumerable;
            if (expectedEnumerable != null || actualEnumerable != null)
            {
                if (expectedEnumerable == null || actualEnumerable == null)
                    return false;
                IEnumerator a = expectedEnumerable.GetEnumerator();
                IEnumerator b = actualEnumerable.GetEnumerator();
                while (true)
                {
                    bool hasA = a.MoveNext();
                    bool hasB = b.MoveNext();
                    if (hasA != hasB)
                        return false;
                    if (!hasA)
                        return true;
                    if (!DeepEquals(a.Current, b.Current))
                        return false;
                }
            }

            if (expected.GetType() != actual.GetType())
                return false;
            return expected.Equals(actual);
        }
    }

    internal sealed class TestContext
    {
        readonly List<string> lines = new List<string>();
        ulong hash = Fnv.Offset;
        int checks;
        int failures;

        public IList<string> Lines { get { return lines; } }
        public ulong Hash { get { return hash; } }
        public int Checks { get { return checks; } }
        public int Failures { get { return failures; } }

        public void Log(string text)
        {
            lines.Add(text);
            Mix(text);
        }

        public void Value(string name, object value)
        {
            Log(name + " = " + ValueFormatter.Format(value));
        }

        public void Equal(string name, object expected, object actual)
        {
            checks++;
            if (ValueFormatter.DeepEquals(expected, actual))
            {
                Log("check " + name + " = " + ValueFormatter.Format(actual));
            }
            else
            {
                failures++;
                Log("FAIL  " + name + ": expected " + ValueFormatter.Format(expected) + ", got " + ValueFormatter.Format(actual));
            }
        }

        public void True(string name, bool condition)
        {
            Equal(name, true, condition);
        }

        public void False(string name, bool condition)
        {
            Equal(name, false, condition);
        }

        public TException Throws<TException>(string name, Action action) where TException : Exception
        {
            checks++;
            string expected = ExceptionDisplayName(typeof(TException));
            try
            {
                action();
            }
            catch (TException ex)
            {
                Log("check " + name + " = threw " + expected);
                return ex;
            }
            catch (Exception ex)
            {
                failures++;
                Log("FAIL  " + name + ": expected " + expected + ", got " + ExceptionDisplayName(ex.GetType()));
                return null;
            }
            failures++;
            Log("FAIL  " + name + ": expected " + expected + ", no exception thrown");
            return null;
        }

        static string ExceptionDisplayName(Type type)
        {
            return type.Assembly == typeof(TestContext).Assembly ? "<local exception>" : type.FullName;
        }

        public void Fail(string name, Exception ex)
        {
            checks++;
            failures++;
            Log("FAIL  " + name + ": " + ExceptionDisplayName(ex.GetType()) + ": " + ex.Message);
        }

        void Mix(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                hash ^= (byte)(c & 0xFF);
                hash *= Fnv.Prime;
                hash ^= (byte)(c >> 8);
                hash *= Fnv.Prime;
            }
            hash ^= 0x0A;
            hash *= Fnv.Prime;
        }
    }

    internal sealed class StressOptions
    {
        public int Iterations = 1;
        public bool Warmup;
        public bool WarmupSpecified;
        public bool Pause;
        public string Label = "";
        public string Filter;
        public bool HasError;

        public static StressOptions Parse(string[] args, out bool showHelp)
        {
            var options = new StressOptions();
            showHelp = false;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--help":
                    case "-h":
                    case "/?":
                        showHelp = true;
                        return options;
                    case "--warmup":
                        options.Warmup = true;
                        options.WarmupSpecified = true;
                        break;
                    case "--no-warmup":
                        options.Warmup = false;
                        options.WarmupSpecified = true;
                        break;
                    case "--pause":
                        options.Pause = true;
                        break;
                    case "--iterations":
                    case "-i":
                        if (i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out options.Iterations) || options.Iterations < 1)
                        {
                            Console.Error.WriteLine("Invalid value for " + arg + ".");
                            options.HasError = true;
                            showHelp = true;
                            return options;
                        }
                        i++;
                        break;
                    case "--label":
                        if (i + 1 >= args.Length)
                        {
                            Console.Error.WriteLine("Missing value for --label.");
                            options.HasError = true;
                            showHelp = true;
                            return options;
                        }
                        options.Label = args[++i];
                        break;
                    case "--filter":
                        if (i + 1 >= args.Length)
                        {
                            Console.Error.WriteLine("Missing value for --filter.");
                            options.HasError = true;
                            showHelp = true;
                            return options;
                        }
                        options.Filter = args[++i];
                        break;
                    default:
                        Console.Error.WriteLine("Unknown argument: " + arg);
                        options.HasError = true;
                        showHelp = true;
                        return options;
                }
            }
            if (!options.WarmupSpecified && options.Iterations > 1)
                options.Warmup = true;
            return options;
        }

        public static void PrintHelp()
        {
            Console.WriteLine("Usage: UnitTest.exe [options]");
            Console.WriteLine("  --iterations, -i <n>  Run each test n times (default: 1) to measure obfuscation cost.");
            Console.WriteLine("  --warmup              Run every test once silently before measuring (auto when -i > 1).");
            Console.WriteLine("  --no-warmup           Disable the automatic warmup pass.");
            Console.WriteLine("  --filter <text>       Only run tests whose name contains <text> (case-insensitive).");
            Console.WriteLine("  --label <text>        Label printed in the summary (e.g. before / after).");
            Console.WriteLine("  --pause               Wait for a key press before exiting.");
            Console.WriteLine("  --help, -h            Show this help.");
        }
    }

    internal sealed class TestCase
    {
        public string Name;
        public Action<TestContext> Body;
    }

    internal sealed class TestStats
    {
        public string Name;
        public int Runs;
        public double TotalMs;
        public double AvgMs;
        public double MedianMs;
        public double P95Ms;
        public double MinMs;
        public double MaxMs;
        public double StdDevMs;
        public double RunsPerSecond;
        public long TotalAlloc;
        public long AvgAlloc;
        public int Gc0;
        public int Gc1;
        public int Gc2;
        public int Checks;
        public int Failures;
        public bool Failed;
    }

    internal sealed class StressRunner
    {
        readonly List<TestCase> tests = new List<TestCase>();
        readonly StressOptions options;
        readonly TextWriter output;

        public StressRunner(StressOptions options, TextWriter output)
        {
            this.options = options;
            this.output = output;
        }

        public void Add(string name, Action<TestContext> body)
        {
            tests.Add(new TestCase { Name = name, Body = body });
        }

        public int Run()
        {
            try
            {
                AppDomain.MonitoringIsEnabled = true;
            }
            catch
            {
                // Allocation counters are best effort only.
            }

            List<TestCase> selected = tests
                .Where(t => string.IsNullOrEmpty(options.Filter) || t.Name.IndexOf(options.Filter, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();

            Assembly assembly = Assembly.GetExecutingAssembly();

            output.WriteLine("neo-ConfuserEx UnitTest stress harness");
            output.WriteLine("label          : " + (string.IsNullOrEmpty(options.Label) ? "(none)" : options.Label));
            output.WriteLine("runtime        : " + Environment.Version + " (" + (IntPtr.Size == 8 ? "x64" : "x86") + ")");
            output.WriteLine("assembly       : " + assembly.FullName);
            output.WriteLine("iterations     : " + options.Iterations.ToString(CultureInfo.InvariantCulture));
            output.WriteLine("warmup         : " + (options.Warmup ? "yes" : "no"));
            output.WriteLine("filter         : " + (string.IsNullOrEmpty(options.Filter) ? "(none)" : options.Filter));
            output.WriteLine("chrono         : Stopwatch freq=" + Stopwatch.Frequency.ToString(CultureInfo.InvariantCulture) +
                             " Hz, highResolution=" + (Stopwatch.IsHighResolution ? "yes" : "no"));
            output.WriteLine();

            if (options.Warmup)
            {
                output.WriteLine("Warming up " + selected.Count.ToString(CultureInfo.InvariantCulture) + " test(s)...");
                long warmupStart = Stopwatch.GetTimestamp();
                foreach (TestCase test in selected)
                {
                    var context = new TestContext();
                    try
                    {
                        test.Body(context);
                    }
                    catch
                    {
                        // Real run below reports failures.
                    }
                }
                output.WriteLine("Warmup done in " + TicksToMs(Stopwatch.GetTimestamp() - warmupStart).ToString("F3", CultureInfo.InvariantCulture) + " ms.");
                output.WriteLine();
            }

            int totalChecks = 0;
            int totalFailures = 0;
            int passedTests = 0;
            int failedTests = 0;
            ulong overallHash = Fnv.Offset;
            var allStats = new List<TestStats>();
            int sumGc0 = 0;
            int sumGc1 = 0;
            int sumGc2 = 0;
            int runGc0Start = GC.CollectionCount(0);
            int runGc1Start = GC.CollectionCount(1);
            int runGc2Start = GC.CollectionCount(2);
            double cpuStartMs = GetCpuTimeMs();
            long totalStart = Stopwatch.GetTimestamp();

            for (int index = 0; index < selected.Count; index++)
            {
                TestCase test = selected[index];
                TestContext first = null;
                var times = new double[options.Iterations];
                var allocations = new long[options.Iterations];
                int gc0 = 0;
                int gc1 = 0;
                int gc2 = 0;
                int mismatches = 0;
                ulong firstHash = 0;

                for (int iteration = 0; iteration < options.Iterations; iteration++)
                {
                    var context = new TestContext();
                    long allocBefore = GetAllocatedBytes();
                    int iterationGc0 = GC.CollectionCount(0);
                    int iterationGc1 = GC.CollectionCount(1);
                    int iterationGc2 = GC.CollectionCount(2);
                    long startTicks = Stopwatch.GetTimestamp();
                    try
                    {
                        test.Body(context);
                    }
                    catch (Exception ex)
                    {
                        context.Fail("unexpected exception", ex);
                    }
                    long endTicks = Stopwatch.GetTimestamp();
                    long allocAfter = GetAllocatedBytes();

                    times[iteration] = TicksToMs(endTicks - startTicks);
                    allocations[iteration] = Math.Max(0, allocAfter - allocBefore);
                    gc0 += GC.CollectionCount(0) - iterationGc0;
                    gc1 += GC.CollectionCount(1) - iterationGc1;
                    gc2 += GC.CollectionCount(2) - iterationGc2;

                    if (iteration == 0)
                    {
                        first = context;
                        firstHash = context.Hash;
                    }
                    else if (context.Hash != firstHash)
                    {
                        mismatches++;
                    }
                }

                totalChecks += first.Checks + mismatches;
                totalFailures += first.Failures + mismatches;
                if (first.Failures == 0 && mismatches == 0)
                    passedTests++;
                else
                    failedTests++;

                double totalMs = times.Sum();
                double avgMs = totalMs / times.Length;
                double[] sortedTimes = times.OrderBy(t => t).ToArray();
                double medianMs = Percentile(sortedTimes, 50);
                double p95Ms = Percentile(sortedTimes, 95);
                double minMs = sortedTimes[0];
                double maxMs = sortedTimes[sortedTimes.Length - 1];
                double stdDevMs = StandardDeviation(times, avgMs);
                double runsPerSecond = avgMs > 0 ? 1000.0 / avgMs : 0;
                long totalAlloc = allocations.Sum();
                long avgAlloc = (long)Math.Round(allocations.Average());

                var stats = new TestStats
                {
                    Name = test.Name,
                    Runs = options.Iterations,
                    TotalMs = totalMs,
                    AvgMs = avgMs,
                    MedianMs = medianMs,
                    P95Ms = p95Ms,
                    MinMs = minMs,
                    MaxMs = maxMs,
                    StdDevMs = stdDevMs,
                    RunsPerSecond = runsPerSecond,
                    TotalAlloc = totalAlloc,
                    AvgAlloc = avgAlloc,
                    Gc0 = gc0,
                    Gc1 = gc1,
                    Gc2 = gc2,
                    Checks = first.Checks,
                    Failures = first.Failures,
                    Failed = first.Failures != 0 || mismatches != 0
                };
                allStats.Add(stats);
                sumGc0 += gc0;
                sumGc1 += gc1;
                sumGc2 += gc2;

                output.WriteLine("[" + (index + 1).ToString("00", CultureInfo.InvariantCulture) + "/" +
                                 selected.Count.ToString("00", CultureInfo.InvariantCulture) + "] " + test.Name +
                                 "  (" + first.Checks.ToString(CultureInfo.InvariantCulture) + " checks, " +
                                 first.Failures.ToString(CultureInfo.InvariantCulture) + " failed)");
                output.WriteLine("  chrono: runs=" + options.Iterations.ToString(CultureInfo.InvariantCulture) +
                                 " total=" + FormatMs(totalMs) +
                                 " avg=" + FormatMs(avgMs) +
                                 " median=" + FormatMs(medianMs) +
                                 " p95=" + FormatMs(p95Ms) +
                                 " min=" + FormatMs(minMs) +
                                 " max=" + FormatMs(maxMs) +
                                 " stddev=" + stdDevMs.ToString("F3", CultureInfo.InvariantCulture) + " ms" +
                                 " runs/s=" + runsPerSecond.ToString("F1", CultureInfo.InvariantCulture) +
                                 " allocAvg=" + FormatBytes(avgAlloc) +
                                 " allocTotal=" + FormatBytes(totalAlloc) +
                                 " gc=" + gc0 + "/" + gc1 + "/" + gc2);
                foreach (string line in first.Lines)
                    output.WriteLine("  " + line);
                output.WriteLine("  checksum = " + Fnv.Format(firstHash));
                if (mismatches > 0)
                    output.WriteLine("  FAIL  iteration checksum mismatch on " + mismatches.ToString(CultureInfo.InvariantCulture) +
                                     " of " + (options.Iterations - 1).ToString(CultureInfo.InvariantCulture) + " repeated run(s)");
                output.WriteLine();

                overallHash = Fnv.Combine(overallHash, HashString(test.Name));
                overallHash = Fnv.Combine(overallHash, firstHash);
            }

            long totalTicks = Stopwatch.GetTimestamp() - totalStart;
            double totalWallMs = TicksToMs(totalTicks);
            double cpuMs = Math.Max(0, GetCpuTimeMs() - cpuStartMs);
            int runGc0 = GC.CollectionCount(0) - runGc0Start;
            int runGc1 = GC.CollectionCount(1) - runGc1Start;
            int runGc2 = GC.CollectionCount(2) - runGc2Start;

            output.WriteLine("==== Benchmark ====");
            output.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-26} {1,5} {2,11} {3,10} {4,10} {5,10} {6,10} {7,10} {8,9} {9,9} {10,10} {11,10}",
                "test", "runs", "total(ms)", "avg(ms)", "med(ms)", "p95(ms)", "min(ms)", "max(ms)", "stddev", "runs/s", "alloc/run", "gc0/1/2"));
            foreach (TestStats stats in allStats)
            {
                output.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-26} {1,5} {2,11:F3} {3,10:F3} {4,10:F3} {5,10:F3} {6,10:F3} {7,10:F3} {8,9:F3} {9,9:F1} {10,10} {11,10}",
                    stats.Name, stats.Runs, stats.TotalMs, stats.AvgMs, stats.MedianMs, stats.P95Ms, stats.MinMs, stats.MaxMs,
                    stats.StdDevMs, stats.RunsPerSecond, FormatBytes(stats.AvgAlloc),
                    stats.Gc0 + "/" + stats.Gc1 + "/" + stats.Gc2));
            }
            int totalRuns = allStats.Sum(s => s.Runs);
            double sumTotalMs = allStats.Sum(s => s.TotalMs);
            long sumAlloc = allStats.Sum(s => s.TotalAlloc);
            double overallRunsPerSecond = sumTotalMs > 0 ? totalRuns / (sumTotalMs / 1000.0) : 0;
            output.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-26} {1,5} {2,11:F3} {3,10:F3} {4,10} {5,10} {6,10} {7,10} {8,9} {9,9:F1} {10,10} {11,10}",
                "TOTAL", totalRuns, sumTotalMs, totalRuns > 0 ? sumTotalMs / totalRuns : 0, "-", "-", "-", "-", "-",
                overallRunsPerSecond, FormatBytes(totalRuns > 0 ? (long)Math.Round((double)sumAlloc / totalRuns) : 0),
                sumGc0 + "/" + sumGc1 + "/" + sumGc2));
            output.WriteLine();

            output.WriteLine("==== Summary ====");
            output.WriteLine("label          : " + (string.IsNullOrEmpty(options.Label) ? "(none)" : options.Label));
            output.WriteLine("tests          : " + selected.Count.ToString(CultureInfo.InvariantCulture) + " run, " +
                             passedTests.ToString(CultureInfo.InvariantCulture) + " passed, " +
                             failedTests.ToString(CultureInfo.InvariantCulture) + " failed");
            output.WriteLine("checks         : " + totalChecks.ToString(CultureInfo.InvariantCulture) + " run, " +
                             (totalChecks - totalFailures).ToString(CultureInfo.InvariantCulture) + " passed, " +
                             totalFailures.ToString(CultureInfo.InvariantCulture) + " failed");
            output.WriteLine("checksum       : " + Fnv.Format(overallHash));
            output.WriteLine("total time     : " + totalWallMs.ToString("F3", CultureInfo.InvariantCulture) + " ms (wall, measured run)");
            output.WriteLine("cpu time       : " + cpuMs.ToString("F3", CultureInfo.InvariantCulture) + " ms (process delta)");
            output.WriteLine("runs/s         : " + overallRunsPerSecond.ToString("F1", CultureInfo.InvariantCulture));
            output.WriteLine("gc collections : " + runGc0 + "/" + runGc1 + "/" + runGc2);
            output.WriteLine("iterations     : " + options.Iterations.ToString(CultureInfo.InvariantCulture));
            output.WriteLine();
            output.WriteLine("--- runtime info (informational, excluded from checksum) ---");
            output.WriteLine("runtime        : " + Environment.Version + " (" + (IntPtr.Size == 8 ? "x64" : "x86") + ")");
            try
            {
                string location = assembly.Location;
                output.WriteLine("assembly path  : " + location);
                if (!string.IsNullOrEmpty(location) && File.Exists(location))
                    output.WriteLine("assembly size  : " + new FileInfo(location).Length.ToString(CultureInfo.InvariantCulture) + " bytes");
                int typeCount = 0;
                int methodCount = 0;
                foreach (Type type in assembly.GetTypes())
                {
                    typeCount++;
                    methodCount += type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Length;
                    methodCount += type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static).Length;
                }
                output.WriteLine("assembly types : " + typeCount.ToString(CultureInfo.InvariantCulture));
                output.WriteLine("declared meths : " + methodCount.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                output.WriteLine("assembly info  : unavailable (" + ex.GetType().FullName + ")");
            }
            output.WriteLine("gc total bytes : " + GC.GetTotalMemory(false).ToString(CultureInfo.InvariantCulture));
            try
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    output.WriteLine("working set    : " + process.WorkingSet64.ToString(CultureInfo.InvariantCulture) + " bytes");
                    output.WriteLine("peak work set  : " + process.PeakWorkingSet64.ToString(CultureInfo.InvariantCulture) + " bytes");
                }
            }
            catch
            {
                // Runtime diagnostics are best effort only.
            }

            return totalFailures == 0 ? 0 : 1;
        }

        static long GetAllocatedBytes()
        {
            try
            {
                return AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
            }
            catch
            {
                return 0;
            }
        }

        static double TicksToMs(long ticks)
        {
            return ticks * 1000.0 / Stopwatch.Frequency;
        }

        static double GetCpuTimeMs()
        {
            try
            {
                using (Process process = Process.GetCurrentProcess())
                    return process.TotalProcessorTime.TotalMilliseconds;
            }
            catch
            {
                return 0;
            }
        }

        static double Percentile(double[] sorted, double percentile)
        {
            if (sorted.Length == 0)
                return 0;
            if (sorted.Length == 1)
                return sorted[0];
            double rank = percentile / 100.0 * (sorted.Length - 1);
            int lower = (int)Math.Floor(rank);
            int upper = (int)Math.Ceiling(rank);
            if (lower == upper)
                return sorted[lower];
            double weight = rank - lower;
            return sorted[lower] * (1 - weight) + sorted[upper] * weight;
        }

        static double StandardDeviation(double[] samples, double mean)
        {
            if (samples.Length < 2)
                return 0;
            double sum = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                double diff = samples[i] - mean;
                sum += diff * diff;
            }
            return Math.Sqrt(sum / (samples.Length - 1));
        }

        static string FormatMs(double ms)
        {
            return ms.ToString("F3", CultureInfo.InvariantCulture) + " ms";
        }

        static ulong HashString(string text)
        {
            ulong hash = Fnv.Offset;
            foreach (char c in text)
            {
                hash ^= (byte)(c & 0xFF);
                hash *= Fnv.Prime;
                hash ^= (byte)(c >> 8);
                hash *= Fnv.Prime;
            }
            return hash;
        }

        static string FormatBytes(long bytes)
        {
            if (bytes < 1024)
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            if (bytes < 1024 * 1024)
                return (bytes / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " KB";
            return (bytes / (1024.0 * 1024.0)).ToString("F2", CultureInfo.InvariantCulture) + " MB";
        }
    }
}
