using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace UnitTest
{
    internal static class TypeTests
    {
        public static void Enums(TestContext ctx)
        {
            ctx.Value("color.red", Color.Red);
            ctx.Value("color.green", Color.Green);
            ctx.Value("color.blue", Color.Blue);

            ctx.Value("access.none", Access.None);
            Access readWrite = Access.Read | Access.Write;
            ctx.Value("access.readWrite", readWrite);
            ctx.True("access.hasRead", (readWrite & Access.Read) == Access.Read);
            ctx.False("access.hasExecute", (readWrite & Access.Execute) == Access.Execute);
            Access all = readWrite | Access.Execute;
            ctx.Value("access.all", all);
            ctx.True("access.equalsAll", all == Access.All);
            ctx.True("access.hasFlagWrite", all.HasFlag(Access.Write));

            ctx.Value("byteEnum.value250", ByteEnum.Value250);
            ctx.Value("longEnum.big", LongEnum.Big);
            ctx.Value("longEnum.neg", LongEnum.Neg);

            ctx.Equal("enum.cast", 2, (int)Color.Blue);
            Color castBack = (Color)1;
            ctx.Value("enum.castBack", castBack);
            ctx.Value("enum.add", (int)(Color.Red + 2));
            ctx.Equal("enum.values.count", 5, Enum.GetValues(typeof(Access)).Length);
            ctx.True("enum.defined", Enum.IsDefined(typeof(Color), Color.Green));
            ctx.Equal("enum.formatNumeric", "1", Enum.Format(typeof(Color), Color.Green, "D"));
            ctx.Value("enum.toObject", Enum.ToObject(typeof(ByteEnum), (byte)7));
            ctx.Value("enum.parseNumeric", Enum.Parse(typeof(Color), "0"));
            ctx.True("enum.underlying", Enum.GetUnderlyingType(typeof(LongEnum)) == typeof(long));
        }

        public static void Attributes(TestContext ctx)
        {
            object[] attributes = typeof(AttributeTarget).GetCustomAttributes(typeof(TestInfoAttribute), false);
            ctx.Equal("attribute.count", 1, attributes.Length);
            TestInfoAttribute info = attributes.Length > 0 ? (TestInfoAttribute)attributes[0] : null;
            if (info != null)
            {
                ctx.Equal("attribute.tag", "marker", info.Tag);
                ctx.Equal("attribute.number", 42, info.Number);
            }
            ctx.True("attribute.isDefined", Attribute.IsDefined(typeof(AttributeTarget), typeof(TestInfoAttribute)));
            ctx.True("attribute.typedIsDefined", typeof(AttributeTarget).IsDefined(typeof(TestInfoAttribute), false));
        }
    }
}
