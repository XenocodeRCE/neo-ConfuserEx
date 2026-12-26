using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace UnitTest
{
    internal static class StringTests
    {
        const string Unit = "The quick brown fox jumps over the lazy dog. 0123456789 ";
        const string LongLiteral = Unit + Unit + Unit + Unit + Unit;

        public static void Literals(TestContext ctx)
        {
            ctx.Value("empty", "");
            ctx.Value("ascii", "Hello, World!");
            ctx.Value("spaces", "  padded  ");
            ctx.Value("escapes", "line1\r\nline2\ttab\\backslash\"quote\0nul");
            ctx.Value("unicode", "héllo wörld 日本語 \u2603");
            ctx.Value("surrogate", "\U0001F680 rocket");
            ctx.Value("verbatim", @"C:\Program Files\UnitTest\file.txt");
            ctx.Value("long", LongLiteral);
            ctx.Equal("long.length", 280, LongLiteral.Length);
            ctx.Value("constGreeting", ConstantCatalog.Greeting);
            ctx.Value("constFolded", ConstantCatalog.PartA + ConstantCatalog.PartB);
            ctx.Value("constNull", ConstantCatalog.NullString);
            ctx.Value("char.A", 'A');
            ctx.Value("char.z", 'z');
            ctx.Value("char.newline", '\n');
            ctx.Value("char.tab", '\t');
            ctx.Value("char.backslash", '\\');
            ctx.Value("char.quote", '\'');
            ctx.Value("char.zero", '\0');
            ctx.Value("char.eAcute", '\u00E9');
            ctx.Value("char.snowman", ConstantCatalog.CharSnowman);
            ctx.Value("char.codes", new[] { (int)'A', (int)'z', (int)'é', (int)'\u2603' });
            ctx.Equal("char.toUpper", 'É', char.ToUpperInvariant('é'));
            ctx.Equal("char.isDigit", true, char.IsDigit('7'));
            ctx.Equal("char.isLetter", true, char.IsLetter('é'));
            ctx.Equal("char.isWhiteSpace", true, char.IsWhiteSpace('\t'));
        }

        public static void Operations(TestContext ctx)
        {
            string hello = "Hello";
            string world = "World";
            int number = 42;

            ctx.Value("concat", hello + ", " + world + "! #" + number);
            ctx.Value("stringFormat", string.Format(CultureInfo.InvariantCulture, "|{0,-10}|{1,5}|{2:X8}|", "left", 42, -1));
            ctx.Value("interpolation", $"[{hello}:{world}:{number:X4}]");
            ctx.Value("interpolationEscaped", $"{{literal}} {hello}");
            ctx.Value("length", hello.Length + world.Length);
            ctx.Value("newString", new string('=', 10));

            string csv = "alpha,beta,gamma,delta";
            string[] parts = csv.Split(',');
            ctx.Value("split", parts);
            ctx.Value("joined", string.Join("|", parts));
            ctx.Equal("substring", "beta", csv.Substring(6, 4));
            ctx.Equal("remove", "alpha,gamma,delta", csv.Remove(5, 5));
            ctx.Equal("replace", "alpha,beta,GAMMA,delta", csv.Replace("gamma", "GAMMA"));
            ctx.Equal("insert", ">alpha,beta,gamma,delta", csv.Insert(0, ">"));
            ctx.Equal("indexOf", 11, csv.IndexOf("gamma", StringComparison.Ordinal));
            ctx.Equal("lastIndexOf", 16, csv.LastIndexOf(','));
            ctx.True("contains", csv.Contains("beta"));
            ctx.True("startsWith", csv.StartsWith("alpha", StringComparison.Ordinal));
            ctx.True("endsWith", csv.EndsWith("delta", StringComparison.Ordinal));
            ctx.Equal("trim", "padded", "  \t padded \r\n ".Trim());
            ctx.Equal("trimStart", "padded ", "  padded ".TrimStart());
            ctx.Equal("trimEnd", "  padded", "  padded ".TrimEnd());
            ctx.Equal("padLeft", "    7", "7".PadLeft(5));
            ctx.Equal("padRight", "7....", "7".PadRight(5, '.'));
            ctx.Equal("upper", "ABC", "aBc".ToUpperInvariant());
            ctx.Equal("lower", "abc", "aBc".ToLowerInvariant());
            ctx.True("equalsIgnoreCase", string.Equals("hello", "HELLO", StringComparison.OrdinalIgnoreCase));
            ctx.True("compareOrdinal", string.CompareOrdinal("a", "A") > 0);
            ctx.False("compareEqual", string.CompareOrdinal("abc", "abd") >= 0);
            ctx.True("isNullOrEmpty", string.IsNullOrEmpty("") && string.IsNullOrEmpty(null));
            ctx.True("isNullOrWhiteSpace", string.IsNullOrWhiteSpace(" \t\r\n"));
            ctx.False("notNullOrWhiteSpace", string.IsNullOrWhiteSpace(" x "));
            ctx.Equal("concatObjects", "x1Truec", string.Concat("x", 1, true, 'c'));
            ctx.Value("joinObjects", string.Join(",", new object[] { 1, "two", 3.5 }));
            ctx.Equal("charArrayRoundtrip", "hi", new string(new[] { 'h', 'i' }));
            ctx.Value("toCharArray", "abc".ToCharArray());
            ctx.Equal("interned", "interned", string.Intern("interned"));
            ctx.Value("compare", string.Compare("alpha", "beta", StringComparison.Ordinal));

            var builder = new StringBuilder();
            builder.Append("abc").Append('-').Append(123).Append(true);
            builder.Insert(0, ">");
            builder.Replace("abc", "xyz");
            builder.Remove(1, 1);
            ctx.Equal("stringBuilder", ">yz-123True", builder.ToString());
            ctx.Equal("stringBuilder.length", 11, builder.Length);
            ctx.Equal("stringBuilder.index", '>', builder[0]);
            builder.Clear().Append("reset");
            ctx.Equal("stringBuilder.clear", "reset", builder.ToString());

            ctx.Equal("reverse", "dcba", new string(new GenericTest<char[]>().GetReverse(new[] { 'a', 'b', 'c', 'd' }).ToArray()));
            ctx.Equal("reverseString", "olleh", new string(new GenericTest<string>().GetReverse("hello").ToArray()));

            foreach (string input in new[] { "alpha", "beta", "gamma", "", null, "unknown" })
                ctx.Value("wordLength(" + (input ?? "<null>") + ")", WordLength(input));
        }

        public static void Encoding(TestContext ctx)
        {
            string sample = "héllo 日本語 \u2603 \U0001F680";

            byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(sample);
            ctx.Value("utf8.bytes", utf8);
            ctx.Value("utf8.hex", BitConverter.ToString(utf8));
            ctx.Equal("utf8.roundtrip", sample, System.Text.Encoding.UTF8.GetString(utf8));
            ctx.Equal("utf8.byteCount", utf8.Length, System.Text.Encoding.UTF8.GetByteCount(sample));

            byte[] utf16 = System.Text.Encoding.Unicode.GetBytes(sample);
            ctx.Value("utf16.hex", BitConverter.ToString(utf16));
            ctx.Equal("utf16.roundtrip", sample, System.Text.Encoding.Unicode.GetString(utf16));

            byte[] utf32 = System.Text.Encoding.UTF32.GetBytes(sample);
            ctx.Value("utf32.hex", BitConverter.ToString(utf32));
            ctx.Equal("utf32.roundtrip", sample, System.Text.Encoding.UTF32.GetString(utf32));

            byte[] ascii = System.Text.Encoding.ASCII.GetBytes("ASCII-123");
            ctx.Value("ascii.hex", BitConverter.ToString(ascii));
            ctx.Equal("ascii.roundtrip", "ASCII-123", System.Text.Encoding.ASCII.GetString(ascii));

            string base64 = Convert.ToBase64String(utf8);
            ctx.Value("base64", base64);
            ctx.Equal("base64.roundtrip", sample, System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
            ctx.Value("base64.bytes", Convert.FromBase64String("QUJDREVGRw=="));
            ctx.Equal("base64.known", "ABCDEFG", System.Text.Encoding.ASCII.GetString(Convert.FromBase64String("QUJDREVGRw==")));
        }

        static string WordLength(string value)
        {
            switch (value)
            {
                case null:
                    return "null";
                case "":
                    return "empty";
                case "alpha":
                    return "five-alpha";
                case "beta":
                    return "four-beta";
                case "gamma":
                    return "five-gamma";
                default:
                    return "len:" + value.Length.ToString(CultureInfo.InvariantCulture);
            }
        }
    }
}
