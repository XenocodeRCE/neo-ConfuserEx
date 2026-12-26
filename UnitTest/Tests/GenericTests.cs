using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace UnitTest
{
    internal static class GenericTests
    {
        public static void Methods(TestContext ctx)
        {
            ctx.Equal("identity.int", 42, GenericHelper.Identity(42));
            ctx.Equal("identity.string", "text", GenericHelper.Identity("text"));
            ctx.Equal("identity.point", new SimplePoint(1, 2), GenericHelper.Identity(new SimplePoint(1, 2)));
            ctx.Value("repeat.int", GenericHelper.Repeat(7, 4));
            ctx.Value("repeat.string", GenericHelper.Repeat("ab", 3));
            ctx.Equal("max.int", 9, GenericHelper.Max(4, 9));
            ctx.Equal("max.string", "pear", GenericHelper.Max("apple", "pear"));
            ctx.Equal("max.date", new DateTime(2021, 6, 1), GenericHelper.Max(new DateTime(2020, 1, 1), new DateTime(2021, 6, 1)));

            int a = 3;
            int b = 8;
            GenericHelper.Swap(ref a, ref b);
            ctx.Value("swap", new[] { a, b });

            ctx.Equal("transform.square", 26, GenericHelper.Transform(5, x => x * x + 1));
            ctx.Equal("transform.typeChange", 5, GenericHelper.Transform(12345, x => x.ToString(CultureInfo.InvariantCulture).Length));

            int parsed;
            bool ok = GenericHelper.TryParse("123", out parsed);
            ctx.Value("tryParse", ok + "/" + parsed.ToString(CultureInfo.InvariantCulture));
            ok = GenericHelper.TryParse("nope", out parsed);
            ctx.Value("tryParseBad", ok + "/" + parsed.ToString(CultureInfo.InvariantCulture));

            ctx.Value("default.int", GenericHelper.DefaultOf<int>());
            ctx.Value("default.string", GenericHelper.DefaultOf<string>());
            ctx.True("isValueType.int", GenericHelper.IsValueType<int>());
            ctx.False("isValueType.string", GenericHelper.IsValueType<string>());
            ctx.False("isValueType.array", GenericHelper.IsValueType<int[]>());

            ctx.Value("structEcho", GenericHelper.StructEcho(new SimplePoint(2, 3)));
            ctx.Value("newInstance.newable", GenericHelper.NewInstance<Newable>().X);
            ctx.Value("newInstance.comparable", GenericHelper.NewInstance<ComparableThing>().Rank);
            ctx.Equal("compareTo.int", -1, GenericHelper.CompareTo(4, 9));
            ctx.Equal("compareTo.string", -1, GenericHelper.CompareTo("a", "b"));

            ctx.Value("describe.one", GenericHelper.Describe(5));
            ctx.Value("describe.two", GenericHelper.Describe(5, 6));
            ctx.Value("describe.many", GenericHelper.DescribeMany(new[] { 1, 2, 3 }));

            var outer = new Outer<int>.Inner<string>(4, "x");
            ctx.Value("nestedGeneric.first", outer.First);
            ctx.Value("nestedGeneric.second", outer.Second);
            ctx.Value("nestedGeneric.combine", outer.Combine());

            var wrapped = new GenericStruct<int>(42);
            ctx.Value("genericStruct", wrapped.Get());
            var defaultWrapped = default(GenericStruct<string>);
            ctx.Value("genericStructDefault", defaultWrapped.Get());

            var first = new ComparableThing(3);
            var second = new ComparableThing(9);
            ctx.Value("comparable.max", GenericHelper.Max(first, second).Rank);
        }

        public static void Types(TestContext ctx)
        {
            var box = new Box<int>(5);
            ctx.Value("box.value", box.Value);
            ctx.Value("box.map", box.Map(x => x * 3).Value);
            ctx.True("box.same", box.Same(new Box<int>(5)));
            ctx.False("box.different", box.Same(new Box<int>(6)));
            ctx.Value("box.string.map", new Box<string>("hello").Map(s => s.Length).Value);
            ctx.Value("box.point.map", box.Map(x => new SimplePoint(x, x + 1)));

            var pair = new Pair<string, int>("age", 30);
            ctx.Value("pair", pair);
            ctx.Equal("pair.key", "age", pair.Key);
            ctx.Equal("pair.value", 30, pair.Value);

            IConverter<int, string> intToString = new IntToStringConverter();
            ctx.Equal("converter.interface", "42", intToString.Convert(42));
            var delegateConverter = new DelegateConverter<int, int>(x => x + 100);
            ctx.Equal("converter.delegate", 105, delegateConverter.Convert(5));
            ctx.Value("converter.convertAll", ConverterRunner.ConvertAll(new[] { 1, 2, 3 }, delegateConverter));

            IProducer<string> stringProducer = new StringProducer("produced");
            IProducer<object> objectProducer = stringProducer;
            ctx.Equal("covariance", "produced", objectProducer.Produce());

            var trace = new List<string>();
            IConsumer<object> objectConsumer = new ObjectConsumer(trace);
            IConsumer<string> stringConsumer = objectConsumer;
            stringConsumer.Consume("abc");
            ctx.Value("contravariance", trace);

            Transformer<object, string> objectToString = o => "obj:" + ValueFormatter.Format(o);
            Transformer<string, object> upcast = objectToString;
            ctx.Value("delegateVariance", upcast("x"));

            ctx.Value("genericStatic.default.int", GenericStatic<int>.Default);
            ctx.True("genericStatic.isDefault.string", GenericStatic<string>.IsDefault(null));
            ctx.False("genericStatic.isDefault.int", GenericStatic<int>.IsDefault(5));

            var list = new CustomList<int>();
            list.Add(10);
            list.Add(20);
            list.Add(30);
            ctx.Value("customList", list.ToArray());
            ctx.Equal("customList.second", 20, list.Second);

            var tree = new TreeNode<int>(
                1,
                new TreeNode<int>(2, null, null),
                new TreeNode<int>(3, new TreeNode<int>(4, null, null), null));
            ctx.Equal("tree.count", 4, TreeNode<int>.Count(tree));
            ctx.Value("tree.inOrder", TreeNode<int>.InOrder(tree).ToArray());

            var stringTree = new TreeNode<string>(
                "b",
                new TreeNode<string>("a", null, null),
                new TreeNode<string>("c", null, null));
            ctx.Value("stringTree.inOrder", TreeNode<string>.InOrder(stringTree).ToArray());
        }

        public static void Linq(TestContext ctx)
        {
            int[] data = { 5, 3, 9, 1, 7, 3, 8, 2, 6, 4 };

            ctx.Value("where", data.Where(x => x % 2 == 0).ToArray());
            ctx.Value("select", data.Select(x => x * 10).ToArray());
            ctx.Value("selectMany", new[] { new[] { 1, 2 }, new[] { 3 }, new[] { 4, 5 } }.SelectMany(x => x).ToArray());
            ctx.Value("orderBy", data.OrderBy(x => x).ToArray());
            ctx.Value("orderByDescending", data.OrderByDescending(x => x).ToArray());

            var pairs = new[]
            {
                new Pair<string, int>("b", 2),
                new Pair<string, int>("a", 8),
                new Pair<string, int>("a", 3)
            };
            ctx.Value("thenBy", pairs.OrderBy(p => p.Key).ThenBy(p => p.Value).Select(p => p.Key + p.Value).ToArray());

            ctx.Value("groupBy", data.GroupBy(x => x % 3)
                .Select(g => g.Key.ToString(CultureInfo.InvariantCulture) + ":" + string.Join(",", g.OrderBy(v => v).ToArray()))
                .ToArray());

            ctx.Equal("aggregate", 48, data.Aggregate(0, (acc, x) => acc + x));
            ctx.Equal("sum", 48, data.Sum());
            ctx.Equal("average", 4.8, data.Average());
            ctx.Equal("min", 1, data.Min());
            ctx.Equal("max", 9, data.Max());
            ctx.Equal("count", 10, data.Count());
            ctx.Equal("countPredicate", 4, data.Count(x => x % 2 == 0));
            ctx.True("any", data.Any(x => x == 9));
            ctx.False("all", data.All(x => x > 1));

            ctx.Value("zip", new[] { 1, 2, 3 }.Zip(new[] { "a", "b", "c" }, (n, s) => n.ToString(CultureInfo.InvariantCulture) + s).ToArray());
            ctx.Value("distinct", data.Distinct().OrderBy(x => x).ToArray());
            ctx.Value("distinctComparer", new[] { 1, 4, 2, 5, 3, 6 }.Distinct(new ModuloComparer(3)).ToArray());
            ctx.Value("union", new[] { 1, 2, 3 }.Union(new[] { 3, 4, 5 }).ToArray());
            ctx.Value("intersect", new[] { 1, 2, 3, 4 }.Intersect(new[] { 3, 4, 5 }).ToArray());
            ctx.Value("except", new[] { 1, 2, 3, 4 }.Except(new[] { 3, 4, 5 }).ToArray());
            ctx.Value("concat", new[] { 1, 2 }.Concat(new[] { 3, 4 }).ToArray());
            ctx.Value("reverse", new[] { 1, 2, 3 }.Reverse().ToArray());
            ctx.Value("skipTake", data.Skip(2).Take(4).ToArray());
            ctx.Value("first", data.First());
            ctx.Value("firstOrDefaultEmpty", new int[0].FirstOrDefault());
            ctx.Equal("single", 7, new[] { 7 }.Single());
            ctx.Value("defaultIfEmpty", new int[0].DefaultIfEmpty(99).ToArray());
            ctx.Value("range", Enumerable.Range(1, 5).ToArray());
            ctx.Value("repeat", Enumerable.Repeat("x", 3).ToArray());
            ctx.Value("ofType", new object[] { 1, "two", 3, "four", null }.OfType<string>().ToArray());
            ctx.Equal("cast.sum", 6, new object[] { 1, 2, 3 }.Cast<int>().Sum());
            ctx.True("sequenceEqual", new[] { 1, 2, 3 }.SequenceEqual(new[] { 1, 2, 3 }));
            ctx.Value("orderByComparer", data.OrderBy(x => x, new DescendingIntComparer()).ToArray());

            Dictionary<string, int> lookup = data.Distinct().OrderBy(x => x).ToDictionary(x => "k" + x.ToString(CultureInfo.InvariantCulture), x => x * x);
            ctx.Value("toDictionary", lookup.OrderBy(kv => kv.Key).Select(kv => kv.Key + ":" + kv.Value).ToArray());

            ctx.Value("toLookup", data.ToLookup(x => x % 3)
                .Select(g => g.Key.ToString(CultureInfo.InvariantCulture) + "=" + g.Count().ToString(CultureInfo.InvariantCulture))
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray());
        }
    }
}
