using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace UnitTest
{
    internal static class ControlFlowTests
    {
        public static void Branches(TestContext ctx)
        {
            for (int i = -2; i <= 9; i++)
                ctx.Value("classify(" + i.ToString(CultureInfo.InvariantCulture) + ")", Classify(i));

            ctx.Value("nestedPos", NestedBranch(3));
            ctx.Value("nestedNeg", NestedBranch(-3));
            ctx.Value("nestedZero", NestedBranch(0));
            ctx.Value("nestedTwo", NestedBranch(2));
            ctx.Value("nestedFarNeg", NestedBranch(-10));
            ctx.Value("ternary", 5 > 3 ? "yes" : "no");

            string maybeNull = null;
            ctx.Value("coalesce", maybeNull ?? "fallback");
            maybeNull = "value";
            ctx.Value("coalesceValue", maybeNull ?? "fallback");

            object nullObject = null;
            ctx.True("pattern.isNull", nullObject is null);
            ctx.True("pattern.string", ((object)"hello") is string s && s.Length == 5);
            ctx.Value("pattern.int", ((object)42) is int n ? n * 2 : -1);
            object obj = 42;
            ctx.Value("asNull", obj as string ?? "not-a-string");
            obj = "text";
            ctx.Value("asValue", obj as string ?? "not-a-string");

            var trace = new List<string>();
            bool r1 = Mark(trace, "a", false) && Mark(trace, "b", true);
            ctx.Value("and.result", r1);
            ctx.Value("and.trace", trace);

            trace.Clear();
            bool r2 = Mark(trace, "a", true) || Mark(trace, "b", false);
            ctx.Value("or.result", r2);
            ctx.Value("or.trace", trace);

            trace.Clear();
            bool r3 = Mark(trace, "a", true) && Mark(trace, "b", false) || Mark(trace, "c", true);
            ctx.Value("andOr.result", r3);
            ctx.Value("andOr.trace", trace);

            trace.Clear();
            bool r4 = Mark(trace, "a", false) || Mark(trace, "b", true) && Mark(trace, "c", false);
            ctx.Value("orAnd.result", r4);
            ctx.Value("orAnd.trace", trace);

            trace.Clear();
            string chosen = Mark(trace, "cond", true) ? "left" : "right";
            ctx.Value("conditional.result", chosen);
            ctx.Value("conditional.trace", trace);
        }

        public static void Loops(TestContext ctx)
        {
            int sum = 0;
            for (int i = 0; i < 10; i++)
                sum += i;
            ctx.Equal("for.sum", 45, sum);

            int guard = 0;
            int whileSum = 0;
            while (guard < 20)
            {
                guard++;
                if (guard % 3 == 0)
                    continue;
                if (guard > 10)
                    break;
                whileSum += guard;
            }
            ctx.Equal("while.sum", 37, whileSum);
            ctx.Equal("while.guard", 11, guard);

            int doValue = 0;
            do
            {
                doValue += 3;
            } while (doValue < 20);
            ctx.Equal("doWhile", 21, doValue);
            do
            {
                doValue++;
            } while (false);
            ctx.Equal("doWhileOnce", 22, doValue);

            int[] numbers = { 3, 1, 4, 1, 5, 9, 2, 6 };
            int foreachSum = 0;
            foreach (int number in numbers)
                foreachSum += number;
            ctx.Equal("foreach.sum", 31, foreachSum);

            var oddSquares = new List<int>();
            foreach (int number in numbers)
            {
                if (number % 2 == 0)
                    continue;
                oddSquares.Add(number * number);
            }
            ctx.Value("foreach.continue", oddSquares);

            int found = -1;
            for (int i = 0; i < 5; i++)
            {
                for (int j = 0; j < 5; j++)
                {
                    if (i * j == 6)
                    {
                        found = i * 10 + j;
                        goto done;
                    }
                }
            }
            done:
            ctx.Equal("nested.gotoBreak", 23, found);

            int backward = 0;
            int steps = 0;
            again:
            backward += 7;
            steps++;
            if (backward < 50)
                goto again;
            ctx.Value("backwardGoto", backward + "/" + steps.ToString(CultureInfo.InvariantCulture));

            int pairs = 0;
            for (int i = 0, j = 10; i < j; i++, j--)
                pairs++;
            ctx.Equal("twoVars", 5, pairs);

            var forClosures = new List<Func<int>>();
            for (int i = 0; i < 3; i++)
                forClosures.Add(() => i);
            ctx.Value("forClosure", forClosures.Select(f => f()).ToArray());

            var foreachClosures = new List<Func<int>>();
            foreach (int value in new[] { 1, 2, 3 })
            {
                int captured = value;
                foreachClosures.Add(() => captured);
            }
            ctx.Value("foreachClosure", foreachClosures.Select(f => f()).ToArray());
        }

        public static void Switches(TestContext ctx)
        {
            for (int i = -1; i <= 12; i++)
                ctx.Value("dense(" + i.ToString(CultureInfo.InvariantCulture) + ")", DenseSwitch(i));

            int[] sparse = { -100, -5, 0, 1, 2, 50, 100, 1000, 9999 };
            foreach (int value in sparse)
                ctx.Value("sparse(" + value.ToString(CultureInfo.InvariantCulture) + ")", SparseSwitch(value));

            ctx.Value("charSwitch", CharSwitch('b') + "/" + CharSwitch('Z') + "/" + CharSwitch('?'));
            ctx.Value("charSwitchVowel", CharSwitch('e'));

            foreach (string input in new[] { "alpha", "beta", "gamma", "", null, "unknown" })
                ctx.Value("stringSwitch(" + (input ?? "<null>") + ")", StringSwitch(input));

            for (int i = 0; i <= 4; i++)
                ctx.Value("gotoCase(" + i.ToString(CultureInfo.InvariantCulture) + ")", GotoCaseSwitch(i));

            foreach (Color color in new[] { Color.Red, Color.Green, Color.Blue })
                ctx.Value("enumSwitch", EnumSwitch(color));

            int accumulator = 0;
            for (int i = 0; i < 6; i++)
            {
                switch (i % 3)
                {
                    case 0:
                        accumulator += 1;
                        break;
                    case 1:
                        accumulator += 10;
                        break;
                    default:
                        accumulator += 100;
                        break;
                }
            }
            ctx.Equal("switchInLoop", 222, accumulator);
        }

        public static void Exceptions(TestContext ctx)
        {
            ctx.Value("tryFinally", TryFinallyTrace(false));
            ctx.Value("tryFinallyThrow", TryFinallyTrace(true));
            ctx.Value("nestedTry", NestedTry(1));
            ctx.Value("nestedTry2", NestedTry(2));
            ctx.Value("filter1", FilterTrace(1));
            ctx.Value("filter2", FilterTrace(2));
            ctx.Value("filter3", FilterTrace(3));
            ctx.Value("rethrow", RethrowTrace());
            ctx.Value("using", UsingTrace());
            ctx.Value("lock", LockTrace());

            ctx.Throws<DivideByZeroException>("divideByZero", () =>
            {
                int x = 1;
                int y = 0;
                int z = x / y;
                ctx.Value("unreachableDivide", z);
            });
            ctx.Throws<IndexOutOfRangeException>("index", () =>
            {
                int[] array = new int[2];
                int x = array[3];
                ctx.Value("unreachableIndex", x);
            });
            ctx.Throws<NullReferenceException>("nullRef", () =>
            {
                string value = null;
                int x = value.Length;
                ctx.Value("unreachableNullRef", x);
            });
            ctx.Throws<InvalidCastException>("invalidCast", () =>
            {
                object value = "text";
                int x = (int)value;
                ctx.Value("unreachableCast", x);
            });
            ctx.Throws<FormatException>("format", () => int.Parse("not-a-number", CultureInfo.InvariantCulture));
            ctx.Throws<OverflowException>("overflow", () =>
            {
                long big = long.MaxValue;
                int x = checked((int)big);
                ctx.Value("unreachableOverflow", x);
            });
            ctx.Throws<KeyNotFoundException>("keyNotFound", () =>
            {
                var dictionary = new Dictionary<string, int>();
                int x = dictionary["missing"];
                ctx.Value("unreachableKey", x);
            });
            ctx.Throws<ArgumentNullException>("argNull", () => string.Join(",", (string[])null));
            ctx.Throws<InvalidOperationException>("invalidOp", () => new List<int>().First());

            CustomTestException caught = ctx.Throws<CustomTestException>("custom", () =>
            {
                throw new CustomTestException("boom", 7);
            });
            if (caught != null)
            {
                ctx.Equal("custom.code", 7, caught.Code);
                ctx.Equal("custom.message", "boom", caught.Message);
            }
        }

        public static void Recursion(TestContext ctx)
        {
            ctx.Equal("fib(0)", 0, Fibonacci(0));
            ctx.Equal("fib(1)", 1, Fibonacci(1));
            ctx.Equal("fib(10)", 55, Fibonacci(10));
            ctx.Equal("fib(18)", 2584, Fibonacci(18));
            ctx.Equal("fact(0)", 1L, Factorial(0));
            ctx.Equal("fact(10)", 3628800L, Factorial(10));
            ctx.Equal("fact(20)", 2432902008176640000L, Factorial(20));
            ctx.Equal("ackermann(2,3)", 9, Ackermann(2, 3));
            ctx.Equal("ackermann(3,3)", 61, Ackermann(3, 3));
            ctx.True("mutual.even(1000)", IsEven(1000));
            ctx.False("mutual.even(999)", IsEven(999));
            ctx.True("mutual.odd(999)", IsOdd(999));
            ctx.Equal("gcd", 21, Gcd(1071, 462));
            ctx.Equal("intPow", 1024, IntPow(2, 10));
            ctx.Equal("sumDigits", 35, SumDigits(98765));
            ctx.Equal("localFactorial", 720, LocalFactorial(6));
            ctx.Equal("collatz(27)", 111, CollatzSteps(27));
        }

        static string Classify(int value)
        {
            if (value < 0)
                return "negative";
            if (value == 0)
                return "zero";
            if (value % 2 == 0)
                return "even";
            if (value > 5)
                return "big-odd";
            return "small-odd";
        }

        static int NestedBranch(int value)
        {
            if (value > 0)
            {
                if (value > 2)
                    return value * 10;
                if (value == 2)
                    return 20;
                return value;
            }
            if (value == 0)
                return 100;
            if (value < -5)
                return -50;
            return value * -1;
        }

        static bool Mark(List<string> trace, string name, bool result)
        {
            trace.Add(name);
            return result;
        }

        static string DenseSwitch(int value)
        {
            switch (value)
            {
                case 0: return "zero";
                case 1: return "one";
                case 2: return "two";
                case 3: return "three";
                case 4: return "four";
                case 5: return "five";
                case 6: return "six";
                case 7: return "seven";
                case 8: return "eight";
                case 9: return "nine";
                case 10: return "ten";
                case 11: return "eleven";
                case 12: return "twelve";
                default: return "default";
            }
        }

        static int SparseSwitch(int value)
        {
            switch (value)
            {
                case -100: return 1;
                case -5: return 2;
                case 0: return 3;
                case 1: return 4;
                case 2: return 5;
                case 50: return 6;
                case 100: return 7;
                case 1000: return 8;
                default: return -1;
            }
        }

        static string CharSwitch(char value)
        {
            switch (value)
            {
                case 'a':
                case 'e':
                case 'i':
                case 'o':
                case 'u':
                    return "vowel";
                case 'A':
                    return "upper-a";
                case 'Z':
                    return "upper-z";
                case '?':
                    return "question";
                default:
                    return "other";
            }
        }

        static string StringSwitch(string value)
        {
            switch (value)
            {
                case null: return "null";
                case "": return "empty";
                case "alpha": return "a";
                case "beta": return "b";
                case "gamma": return "g";
                default: return "len:" + value.Length.ToString(CultureInfo.InvariantCulture);
            }
        }

        static int GotoCaseSwitch(int value)
        {
            int result = 0;
            switch (value)
            {
                case 0:
                    result += 1;
                    goto case 1;
                case 1:
                    result += 10;
                    goto case 2;
                case 2:
                    result += 100;
                    break;
                case 3:
                    result += 5;
                    goto default;
                default:
                    result += 1000;
                    break;
            }
            return result;
        }

        static string EnumSwitch(Color color)
        {
            switch (color)
            {
                case Color.Red:
                    return "red";
                case Color.Green:
                    return "green";
                case Color.Blue:
                    return "blue";
                default:
                    return "unknown";
            }
        }

        static string TryFinallyTrace(bool doThrow)
        {
            var log = new List<string>();
            try
            {
                log.Add("try");
                if (doThrow)
                    throw new InvalidOperationException("x");
                log.Add("after");
            }
            catch (InvalidOperationException)
            {
                log.Add("catch");
            }
            finally
            {
                log.Add("finally");
            }
            log.Add("end");
            return string.Join(",", log);
        }

        static string NestedTry(int mode)
        {
            var log = new List<string>();
            try
            {
                log.Add("outer-try");
                try
                {
                    log.Add("inner-try");
                    if (mode == 1)
                        throw new ArgumentException();
                    log.Add("inner-end");
                }
                catch (ArgumentException)
                {
                    log.Add("inner-catch");
                    throw new InvalidOperationException();
                }
                finally
                {
                    log.Add("inner-finally");
                }
            }
            catch (InvalidOperationException)
            {
                log.Add("outer-catch");
            }
            finally
            {
                log.Add("outer-finally");
            }
            return string.Join(",", log);
        }

        static string FilterTrace(int mode)
        {
            var log = new List<string>();
            try
            {
                if (mode == 1)
                    throw new InvalidOperationException();
                if (mode == 2)
                    throw new ArgumentException();
                log.Add("no-throw");
            }
            catch (ArgumentException) when (mode == 2)
            {
                log.Add("filtered-arg");
            }
            catch (InvalidOperationException)
            {
                log.Add("invalid-op");
            }
            catch (Exception)
            {
                log.Add("fallback");
            }
            return string.Join(",", log);
        }

        static string RethrowTrace()
        {
            var log = new List<string>();
            try
            {
                try
                {
                    throw new InvalidOperationException("inner");
                }
                catch (InvalidOperationException)
                {
                    log.Add("catch");
                    throw;
                }
            }
            catch (InvalidOperationException)
            {
                log.Add("outer");
            }
            return string.Join(",", log);
        }

        static string UsingTrace()
        {
            var log = new List<string>();
            using (var probe = new DisposableProbe(log, "one"))
            {
                log.Add("inside");
                probe.Work();
            }
            using (var probe = new DisposableProbe(log, "two"))
            {
                log.Add("inside2");
            }
            return string.Join(",", log);
        }

        static string LockTrace()
        {
            var gate = new object();
            var log = new List<string>();
            lock (gate)
            {
                log.Add("a");
                lock (gate)
                {
                    log.Add("b");
                }
                log.Add("c");
            }
            return string.Join(",", log);
        }

        static int Fibonacci(int n)
        {
            if (n <= 1)
                return n;
            return Fibonacci(n - 1) + Fibonacci(n - 2);
        }

        static long Factorial(int n)
        {
            if (n <= 1)
                return 1L;
            return n * Factorial(n - 1);
        }

        static int Ackermann(int m, int n)
        {
            if (m == 0)
                return n + 1;
            if (n == 0)
                return Ackermann(m - 1, 1);
            return Ackermann(m - 1, Ackermann(m, n - 1));
        }

        static bool IsEven(int n)
        {
            if (n == 0)
                return true;
            return IsOdd(n - 1);
        }

        static bool IsOdd(int n)
        {
            if (n == 0)
                return false;
            return IsEven(n - 1);
        }

        static int Gcd(int a, int b)
        {
            return b == 0 ? a : Gcd(b, a % b);
        }

        static int IntPow(int value, int exponent)
        {
            if (exponent == 0)
                return 1;
            if ((exponent & 1) == 0)
            {
                int half = IntPow(value, exponent / 2);
                return half * half;
            }
            return value * IntPow(value, exponent - 1);
        }

        static int SumDigits(int value)
        {
            if (value < 10)
                return value;
            return value % 10 + SumDigits(value / 10);
        }

        static int LocalFactorial(int n)
        {
            int Fact(int x)
            {
                return x <= 1 ? 1 : x * Fact(x - 1);
            }
            return Fact(n);
        }

        static int CollatzSteps(int value)
        {
            int steps = 0;
            while (value != 1)
            {
                value = (value & 1) == 0 ? value / 2 : 3 * value + 1;
                steps++;
            }
            return steps;
        }
    }
}
