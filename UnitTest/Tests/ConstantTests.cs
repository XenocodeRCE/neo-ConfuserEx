using System;
using System.Collections.Generic;
using System.Globalization;

namespace UnitTest
{
    internal static class ConstantTests
    {
        public static void Numbers(TestContext ctx)
        {
            ctx.Value("sbyte.min", ConstantCatalog.SByteMin);
            ctx.Value("sbyte.max", sbyte.MaxValue);
            ctx.Value("byte.max", ConstantCatalog.ByteMax);
            ctx.Value("short.min", ConstantCatalog.ShortMin);
            ctx.Value("short.max", short.MaxValue);
            ctx.Value("ushort.max", ConstantCatalog.UShortMax);
            ctx.Value("int.min", ConstantCatalog.IntMin);
            ctx.Value("int.max", ConstantCatalog.IntMax);
            ctx.Value("uint.max", ConstantCatalog.UIntMax);
            ctx.Value("long.min", ConstantCatalog.LongMin);
            ctx.Value("long.max", ConstantCatalog.LongMax);
            ctx.Value("ulong.max", ConstantCatalog.ULongMax);

            ctx.Value("int.zero", 0);
            ctx.Value("int.negOne", -1);
            ctx.Value("int.small", new[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            ctx.Value("int.42", 42);
            ctx.Value("int.neg42", -42);
            ctx.Value("int.large", 123456789);
            ctx.Value("int.negLarge", -123456789);
            ctx.Value("int.hex", 0x7FFFFFFF);
            ctx.Value("long.big", 4294967296L);
            ctx.Value("long.negBig", -4294967296L);
            ctx.Value("uint.mid", 2147483648u);
            ctx.Value("ulong.mid", 9223372036854775808UL);

            ctx.Value("float.zero", 0f);
            ctx.Value("float.negZero", -0f);
            ctx.Value("float.one", 1f);
            ctx.Value("float.negOne", -1f);
            ctx.Value("float.pi", ConstantCatalog.FloatPi);
            ctx.Value("float.epsilon", float.Epsilon);
            ctx.Value("float.max", float.MaxValue);
            ctx.Value("float.min", float.MinValue);
            ctx.Value("float.nan", float.NaN);
            ctx.Value("float.posInf", float.PositiveInfinity);
            ctx.Value("float.negInf", float.NegativeInfinity);

            ctx.Value("double.zero", 0d);
            ctx.Value("double.negZero", -0.0);
            ctx.Value("double.one", 1d);
            ctx.Value("double.negOne", -1d);
            ctx.Value("double.pi", 3.141592653589793);
            ctx.Value("double.e", ConstantCatalog.DoubleE);
            ctx.Value("double.epsilon", double.Epsilon);
            ctx.Value("double.max", double.MaxValue);
            ctx.Value("double.min", double.MinValue);
            ctx.Value("double.nan", double.NaN);
            ctx.Value("double.posInf", double.PositiveInfinity);
            ctx.Value("double.negInf", double.NegativeInfinity);

            ctx.Value("decimal.zero", 0m);
            ctx.Value("decimal.one", 1m);
            ctx.Value("decimal.negOne", -1m);
            ctx.Value("decimal.oneHalf", 1.5m);
            ctx.Value("decimal.negative", -2.25m);
            ctx.Value("decimal.scale", 1.00m);
            ctx.Value("decimal.max", decimal.MaxValue);
            ctx.Value("decimal.min", decimal.MinValue);
            ctx.Value("decimal.custom", ConstantCatalog.DecimalValue);

            ctx.Value("bool.true", ConstantCatalog.BoolTrue);
            ctx.Value("bool.false", false);

            ctx.Value("staticReadOnly.int", ConstantCatalog.StaticReadOnly);
            ctx.Value("staticReadOnly.string", ConstantCatalog.StaticReadOnlyString);
            ctx.Value("staticReadOnly.date", ConstantCatalog.StaticEpoch);
            ctx.Value("staticReadOnly.ticks", ConstantCatalog.StaticEpoch.Ticks);

            ctx.Value("arith.add", 17 + 25);
            ctx.Value("arith.sub", 17 - 25);
            ctx.Value("arith.mul", 17 * 25);
            ctx.Value("arith.div", 17 / 5);
            ctx.Value("arith.divNeg", -17 / 5);
            ctx.Value("arith.mod", -17 % 5);
            ctx.Value("arith.shiftLeft", 1 << 30);
            ctx.Value("arith.shiftRight", -1024 >> 3);
            ctx.Value("arith.shiftSign", unchecked((int)0x80000000) >> 31);
            ctx.Value("arith.ulongShift", ulong.MaxValue >> 1);
            ctx.Value("arith.bitAnd", 0xF0F0 & 0x0FF0);
            ctx.Value("arith.bitOr", 0xF0F0 | 0x0FF0);
            ctx.Value("arith.bitXor", 0xF0F0 ^ 0x0FF0);
            ctx.Value("arith.bitNot", ~0x0F0F);
            ctx.Value("arith.uncheckedOverflow", unchecked(int.MaxValue + 17));
            ctx.Value("arith.uncheckedLongOverflow", unchecked(long.MaxValue + 1L));
            ctx.Value("arith.checkedOverflow", TryCheckedAdd());
            ctx.Value("arith.decimalAdd", 0.1m + 0.2m);
            ctx.Value("arith.floatAdd", 0.1f + 0.2f);
            ctx.Value("arith.doubleAdd", 0.1 + 0.2);
            ctx.Value("arith.negZeroDiv", 1.0 / double.NegativeInfinity);
        }

        public static void Arrays(TestContext ctx)
        {
            byte[] bytes = new byte[] { 0x00, 0x01, 0x7F, 0x80, 0xFF, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x81, 0x92, 0xA3, 0xB4 };
            ctx.Value("byte[]", bytes);
            ctx.Equal("byte[].length", 16, bytes.Length);

            int[] ints = new int[] { -1000, -1, 0, 1, 7, 42, 1024, 123456789 };
            ctx.Value("int[]", ints);
            ctx.Equal("int[2]", 0, ints[2]);

            long[] longs = new long[] { long.MinValue, -1L, 0L, 1L, 1L << 40, long.MaxValue };
            ctx.Value("long[]", longs);
            ctx.Equal("long.last", long.MaxValue, longs[longs.Length - 1]);

            float[] floats = new float[] { -1.5f, 0f, 0.25f, 3.14159265f, float.MaxValue };
            ctx.Value("float[]", floats);

            double[] doubles = new double[] { -2.5, 0d, 0.125, 3.141592653589793, double.MaxValue };
            ctx.Value("double[]", doubles);

            char[] chars = new char[] { 'a', 'b', '\u00E9', '\u2603', '\n', '\0', '"' };
            ctx.Value("char[]", chars);

            bool[] bools = new bool[] { true, false, true, true, false, false, true, false };
            ctx.Value("bool[]", bools);

            string[] strings = new string[] { "one", "", null, "four" };
            ctx.Value("string[]", strings);

            decimal[] decimals = new decimal[] { 0m, 1.5m, -2.25m, decimal.MaxValue };
            ctx.Value("decimal[]", decimals);

            int[] empty = new int[0];
            ctx.Value("empty[]", empty);
            ctx.Equal("empty[].length", 0, empty.Length);

            int[][] jagged = new int[][]
            {
                new[] { 1, 2, 3 },
                new int[0],
                new[] { 4, 5, 6, 7 }
            };
            ctx.Value("jagged", jagged);
            ctx.Equal("jagged[2][1]", 5, jagged[2][1]);

            int[,] grid = new int[,] { { 1, 2, 3 }, { 4, 5, 6 } };
            ctx.Value("grid", grid);
            ctx.Equal("grid.dims", "2x3", grid.GetLength(0) + "x" + grid.GetLength(1));
            ctx.Equal("grid[1,2]", 6, grid[1, 2]);

            int[,,] cube = new int[,,] { { { 1, 2 }, { 3, 4 } }, { { 5, 6 }, { 7, 8 } } };
            ctx.Value("cube", cube);
            ctx.Equal("cube[1,0,1]", 6, cube[1, 0, 1]);

            int[] sorted = (int[])ints.Clone();
            Array.Sort(sorted);
            ctx.Value("array.sort", sorted);
            ctx.Equal("array.indexOf", 5, Array.IndexOf(sorted, 42));
            Array.Reverse(sorted);
            ctx.Value("array.reverse", sorted);

            int[] destination = new int[4];
            Array.Copy(ints, 2, destination, 0, 4);
            ctx.Value("array.copy", destination);
            Array.Clear(destination, 1, 2);
            ctx.Value("array.clear", destination);

            ctx.Throws<IndexOutOfRangeException>("array.indexBounds", () =>
            {
                int value = ints[99];
                ctx.Value("unreachable", value);
            });
        }

        static bool TryCheckedAdd()
        {
            try
            {
                checked
                {
                    int value = int.MaxValue;
                    return value + 1 == 0;
                }
            }
            catch (OverflowException)
            {
                return true;
            }
        }
    }
}
