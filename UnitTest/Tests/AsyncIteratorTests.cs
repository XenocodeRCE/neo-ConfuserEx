using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace UnitTest
{
    internal static class AsyncIteratorTests
    {
        public static void Tasks(TestContext ctx)
        {
            ctx.Equal("sumAsync", 55, SumAsync(10).GetAwaiter().GetResult());
            ctx.Equal("concatAsync", "a-b-c", ConcatAsync("a", "b", "c").GetAwaiter().GetResult());
            ctx.Equal("yieldLoopAsync", 10, YieldLoopAsync(4).GetAwaiter().GetResult());

            int[] results = Task.WhenAll(SumAsync(3), SumAsync(4), SumAsync(5)).GetAwaiter().GetResult();
            ctx.Value("whenAll", results);

            ctx.Equal("asyncException", "caught:InvalidOperationException", CatchAsync().GetAwaiter().GetResult());
            ctx.Equal("taskResult", 42, Task.FromResult(42).GetAwaiter().GetResult());
            ctx.Equal("taskRun", 25, Task.Run(() => 5 * 5).GetAwaiter().GetResult());
            ctx.Equal("asyncFinally", "try,after-await,finally", AsyncFinallyAsync().GetAwaiter().GetResult());

            int state = 0;
            Task continuation = Task.Run(() => state = 7).ContinueWith(_ => state += 1);
            continuation.Wait();
            ctx.Equal("continuation", 8, state);
        }

        public static void Iterators(TestContext ctx)
        {
            ctx.Value("range", GetRange(2, 5).ToArray());
            ctx.Value("fibonacci", GetFibonacci(8).ToArray());
            ctx.Value("repeatElement", RepeatElement("x", 3).ToArray());
            ctx.Value("flatten", Flatten(new[] { new[] { 1, 2 }, new[] { 3 }, new[] { 4, 5 } }).ToArray());
            ctx.Value("takeWhileSmall", TakeWhileSmall(new[] { 1, 2, 3, 10, 2 }).ToArray());
            ctx.Value("evenNumbers", EvenNumbers(10).ToArray());
            ctx.Value("nestedIterators", OuterIterator(3).ToArray());

            var log = new List<string>();
            foreach (int value in YieldingWithFinally(log))
            {
                log.Add("got:" + value.ToString(CultureInfo.InvariantCulture));
                if (value == 2)
                    break;
            }
            ctx.Value("iterator.finally", log);

            IEnumerator enumerator = GetRange(10, 3).GetEnumerator();
            ctx.True("enumerator.firstMove", enumerator.MoveNext());
            ctx.Equal("enumerator.first", 10, enumerator.Current);
            ctx.True("enumerator.secondMove", enumerator.MoveNext());
            ctx.Equal("enumerator.second", 11, enumerator.Current);
            (enumerator as IDisposable)?.Dispose();
            ctx.Throws<NotSupportedException>("enumerator.reset", () => enumerator.Reset());

            SimplePoint[] points = { new SimplePoint(1, 2), new SimplePoint(3, 4) };
            ctx.Value("genericIterator", SelectMagnitudes(points).ToArray());

            int[] empty = EmptyIterator().ToArray();
            ctx.Equal("emptyIterator.length", 0, empty.Length);
        }

        static async Task<int> SumAsync(int count)
        {
            int sum = 0;
            for (int i = 1; i <= count; i++)
            {
                await Task.Yield();
                sum += i;
            }
            return sum;
        }

        static async Task<string> ConcatAsync(params string[] parts)
        {
            await Task.FromResult(0);
            return string.Join("-", parts);
        }

        static async Task<int> YieldLoopAsync(int value)
        {
            int accumulator = 0;
            while (value > 0)
            {
                accumulator += value;
                value--;
                await Task.Yield();
            }
            return accumulator;
        }

        static async Task<string> CatchAsync()
        {
            try
            {
                await Task.Yield();
                throw new InvalidOperationException("async-boom");
            }
            catch (InvalidOperationException ex)
            {
                return "caught:" + ex.GetType().Name;
            }
        }

        static async Task<string> AsyncFinallyAsync()
        {
            var log = new List<string>();
            try
            {
                log.Add("try");
                await Task.Yield();
                log.Add("after-await");
            }
            finally
            {
                log.Add("finally");
            }
            return string.Join(",", log);
        }

        static IEnumerable<int> GetRange(int start, int count)
        {
            for (int i = 0; i < count; i++)
                yield return start + i;
        }

        static IEnumerable<long> GetFibonacci(int count)
        {
            long a = 0;
            long b = 1;
            for (int i = 0; i < count; i++)
            {
                yield return a;
                long next = a + b;
                a = b;
                b = next;
            }
        }

        static IEnumerable<T> RepeatElement<T>(T value, int count)
        {
            for (int i = 0; i < count; i++)
                yield return value;
        }

        static IEnumerable<T> Flatten<T>(IEnumerable<IEnumerable<T>> source)
        {
            foreach (IEnumerable<T> inner in source)
                foreach (T value in inner)
                    yield return value;
        }

        static IEnumerable<int> TakeWhileSmall(int[] values)
        {
            foreach (int value in values)
            {
                if (value > 5)
                    yield break;
                yield return value;
            }
        }

        static IEnumerable<int> EvenNumbers(int maximum)
        {
            for (int i = 2; i <= maximum; i += 2)
                yield return i;
        }

        static IEnumerable<int> OuterIterator(int count)
        {
            for (int i = 0; i < count; i++)
                foreach (int value in GetRange(i * 10, 2))
                    yield return value;
        }

        static IEnumerable<int> YieldingWithFinally(List<string> log)
        {
            try
            {
                log.Add("start");
                for (int i = 1; i <= 5; i++)
                    yield return i;
                log.Add("end");
            }
            finally
            {
                log.Add("finally");
            }
        }

        static IEnumerable<int> SelectMagnitudes(IEnumerable<SimplePoint> points)
        {
            foreach (SimplePoint point in points)
                yield return point.MagnitudeSquared;
        }

        static IEnumerable<int> EmptyIterator()
        {
            yield break;
        }
    }
}
