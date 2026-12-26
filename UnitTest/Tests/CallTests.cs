using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;

namespace UnitTest
{
    internal static class CallTests
    {
        public static void Bcl(TestContext ctx)
        {
            ctx.Value("math.abs", Math.Abs(-42));
            ctx.Value("math.absDouble", Math.Abs(-1.5));
            ctx.Value("math.max", Math.Max(3, 9));
            ctx.Value("math.min", Math.Min(3, 9));
            ctx.Value("math.sqrt", Math.Sqrt(144.0));
            ctx.Value("math.pow", Math.Pow(2.0, 10.0));
            ctx.Value("math.floor", Math.Floor(2.9));
            ctx.Value("math.ceiling", Math.Ceiling(2.1));
            ctx.Value("math.round", Math.Round(2.5, MidpointRounding.AwayFromZero));
            ctx.Value("math.truncate", Math.Truncate(-2.9));
            ctx.Value("math.sign", Math.Sign(-55));

            ctx.Value("int.parse", int.Parse("1234", CultureInfo.InvariantCulture));
            int parsed;
            bool parsedOk = int.TryParse("12x", NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed);
            ctx.Value("int.tryParse", parsedOk + "/" + parsed.ToString(CultureInfo.InvariantCulture));
            ctx.Value("convert.toInt32", Convert.ToInt32("123", CultureInfo.InvariantCulture));
            ctx.Value("convert.toStringBase", Convert.ToString(255, 16));
            ctx.Value("bitConverter.toInt32", BitConverter.ToInt32(new byte[] { 1, 0, 0, 0 }, 0));
            ctx.Value("bitConverter.bytes", BitConverter.GetBytes(0x01020304));
            ctx.Value("bitConverter.double", BitConverter.Int64BitsToDouble(0x4000000000000000L));

            ctx.Value("timespan", new TimeSpan(1, 2, 3, 4).ToString());
            ctx.Value("timespan.totalMinutes", new TimeSpan(1, 30, 0).TotalMinutes);
            DateTime date = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            ctx.Value("datetime.ticks", date.AddDays(30).Ticks);
            ctx.Value("datetime.format", date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            ctx.Value("guid", new Guid(new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF }).ToString());
            ctx.Value("version", new Version(1, 2, 3, 4).ToString());

            var list = new List<string> { "c", "a", "b" };
            list.Add("d");
            list.Insert(1, "x");
            list.Remove("c");
            ctx.Value("list", list);
            ctx.Equal("list.indexOf", 2, list.IndexOf("b"));
            list.Sort(StringComparer.Ordinal);
            ctx.Value("list.sorted", list);

            var dictionary = new Dictionary<string, int> { { "one", 1 }, { "two", 2 } };
            dictionary["three"] = 3;
            dictionary["two"] = 22;
            ctx.Value("dict.keys", dictionary.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            ctx.Equal("dict.two", 22, dictionary["two"]);
            ctx.True("dict.containsKey", dictionary.ContainsKey("three"));
            int missingValue;
            bool tryGet = dictionary.TryGetValue("missing", out missingValue);
            ctx.Value("dict.tryGet", tryGet + "/" + missingValue.ToString(CultureInfo.InvariantCulture));

            var set = new HashSet<int> { 1, 2, 2, 3 };
            ctx.Value("set", set.OrderBy(x => x).ToArray());

            var stack = new Stack<int>();
            stack.Push(1);
            stack.Push(2);
            stack.Push(3);
            ctx.Equal("stack.pop", 3, stack.Pop());
            ctx.Value("stack", stack.ToArray());

            var queue = new Queue<string>();
            queue.Enqueue("a");
            queue.Enqueue("b");
            ctx.Equal("queue.dequeue", "a", queue.Dequeue());
            ctx.Value("queue", queue.ToArray());

            var linked = new LinkedList<int>();
            linked.AddLast(1);
            linked.AddLast(2);
            linked.AddFirst(0);
            ctx.Value("linkedList", linked.ToArray());

            var sortedDictionary = new SortedDictionary<string, int> { { "b", 2 }, { "a", 1 }, { "c", 3 } };
            ctx.Value("sortedDictionary", sortedDictionary.Keys.ToArray());

            ctx.Value("arraySegment", new ArraySegment<int>(new[] { 10, 20, 30, 40 }, 1, 2));

            ctx.Equal("optional.default", 115, StaticMethods.OptionalMethod(5));
            ctx.Equal("optional.named", 16, StaticMethods.OptionalMethod(5, c: 1));
            ctx.Equal("params.empty", 0, StaticMethods.SumParams());
            ctx.Equal("params.values", 10, StaticMethods.SumParams(1, 2, 3, 4));
            ctx.Equal("params.array", 11, StaticMethods.SumParams(new[] { 5, 6 }));

            int refValue = 10;
            int doubled;
            StaticMethods.ModifyRefOut(ref refValue, out doubled);
            ctx.Value("refOut", new[] { refValue, doubled });

            var point = new SimplePoint(3, 4);
            ctx.Value("struct", point);
            ctx.Equal("struct.magnitudeSquared", 25, point.MagnitudeSquared);
            ctx.Value("struct.add", point + new SimplePoint(1, 2));
            var mutable = new MutableStruct(5);
            mutable.Increment();
            ctx.Value("mutableStruct", mutable.Value);

            object boxed = point;
            ctx.True("boxed.isPoint", boxed is SimplePoint);
            SimplePoint unboxed = (SimplePoint)boxed;
            ctx.Value("unboxed", unboxed);

            int? nullable = null;
            ctx.False("nullable.hasValue", nullable.HasValue);
            nullable = 42;
            ctx.True("nullable.hasValue2", nullable.HasValue);
            ctx.Equal("nullable.value", 42, nullable.Value);
            ctx.Equal("nullable.coalesce", 43, (nullable ?? 0) + 1);

            ctx.Value("nested", new OuterClass.NestedClass(7).Twice());
            ctx.Value("nestedEnum", OuterClass.NestedEnum.Beta);

            Animal[] animals = { new Dog("Rex"), new Cat("Misty"), new Puppy("Buddy"), new Snake("Sly") };
            ctx.Value("polymorphic.sounds", animals.Select(a => a.Sound()).ToArray());
            ctx.Value("polymorphic.legs", animals.Select(a => a.Legs).ToArray());
            ctx.Value("polymorphic.describe", animals.Select(a => a.Describe()).ToArray());
            IVoice[] voices = animals.OfType<IVoice>().ToArray();
            ctx.Value("voices", voices.Select(v => v.Speak()).ToArray());

            HidingBase hidden = new HidingDerived();
            ctx.Equal("hiding.derived", "derived", new HidingDerived().Name());
            ctx.Equal("hiding.baseReference", "base", hidden.Name());

            IStartable startable = new Machine();
            IStoppable stoppable = (IStoppable)startable;
            ctx.Equal("machine.start", "started", startable.Start());
            ctx.Equal("machine.statusOn", "on", ((Machine)startable).Status());
            ctx.Equal("machine.stop", "stopped", stoppable.Stop());
            ctx.Equal("machine.statusOff", "off", ((Machine)startable).Status());

            var bag = new ItemBag();
            bag["apple"] = 3;
            bag["pear"] = 5;
            ctx.Equal("bag.apple", 3, bag["apple"]);
            ctx.Equal("bag.missing", 0, bag["missing"]);
            ctx.Equal("bag.count", 2, bag.Count);
            bag.Add("apple", 2);
            ctx.Equal("bag.apple2", 5, bag["apple"]);
            ctx.Equal("bag.total", 10, bag.Total);

            var account = new Account(100);
            account.Deposit(50);
            ctx.Equal("account.balance", 150, account.Balance);
            ctx.False("account.failedWithdraw", account.TryWithdraw(1000));
            ctx.True("account.withdraw", account.TryWithdraw(50));
            ctx.Equal("account.balance2", 100, account.Balance);

            var money = new Money(5) + new Money(7);
            ctx.Equal("money.add", 12, money.Amount);
            var money2 = money - new Money(2);
            ctx.Equal("money.sub", 10, money2.Amount);
            ctx.Equal("money.mul", 30, (money2 * 3).Amount);
            ctx.True("money.eq", new Money(10) == money2);
            ctx.True("money.ne", new Money(11) != money2);
            ctx.Equal("money.implicitToInt", 99, (int)new Money(99));
            ctx.Equal("money.implicitFromInt", 42, ((Money)42).Amount);
            ctx.Equal("money.compare", -1, new Money(5).CompareTo(new Money(8)));
            ctx.True("money.equals", new Money(5).Equals(new Money(5)));
            ctx.Equal("money.format", "1,234.00", new Money(1234).ToString("N2", CultureInfo.InvariantCulture));
            ctx.Equal("money.interpolated", "1,234.00", $"{new Money(1234):N2}");

            ctx.Equal("staticInit", "init:7", StaticInitProbe.Marker);
            var chained = new ChainedConstructors(5);
            ctx.Equal("chained", "5/value", chained.Value + "/" + chained.Tag);
            var chainedDefault = new ChainedConstructors();
            ctx.Equal("chainedDefault", "0/default", chainedDefault.Value + "/" + chainedDefault.Tag);
        }

        public static void Delegates(TestContext ctx)
        {
            Func<int, int, int> add = (a, b) => a + b;
            ctx.Equal("func", 7, add(3, 4));

            var log = new List<string>();
            Action<string> first = s => log.Add("first:" + s);
            Action<string> second = s => log.Add("second:" + s);
            Action<string> combined = first + second;
            combined("x");
            ctx.Value("multicast", log);
            combined -= first;
            log.Clear();
            combined("y");
            ctx.Value("multicastRemove", log);

            Predicate<int> isEven = x => x % 2 == 0;
            ctx.Value("predicate", isEven(4) + "/" + isEven(5));

            Comparison<int> descending = (x, y) => y.CompareTo(x);
            int[] numbers = { 3, 1, 4, 1, 5 };
            Array.Sort(numbers, descending);
            ctx.Value("comparison", numbers);

            Converter<int, string> converter = x => "v" + x.ToString(CultureInfo.InvariantCulture);
            ctx.Value("converter", Array.ConvertAll(new[] { 1, 2, 3 }, converter));

            int captured = 10;
            Func<int, int> closure = x => x + captured;
            captured = 20;
            ctx.Equal("closure", 25, closure(5));
            Func<int, Func<int, int>> adder = x => y => x + y;
            ctx.Equal("curry", 7, adder(3)(4));

            Func<int, string> complex = x =>
            {
                if (x < 0)
                    throw new ArgumentOutOfRangeException("x");
                return (x * 2).ToString(CultureInfo.InvariantCulture);
            };
            ctx.Equal("complexLambda", "42", complex(21));
            ctx.Throws<ArgumentOutOfRangeException>("complexLambdaThrow", () => complex(-1));

            Func<string, string> upper = StaticMethods.Upper;
            ctx.Equal("methodGroup", "ABC", upper("abc"));

            string Local(int x)
            {
                return "local:" + x.ToString(CultureInfo.InvariantCulture);
            }
            ctx.Equal("localFunction", "local:9", Local(9));

            var publisher = new EventPublisher();
            var eventLog = new List<string>();
            publisher.Changed += (sender, args) => eventLog.Add("handler1:" + args.Value);
            EventHandler<MyEventArgs> handler2 = (sender, args) => eventLog.Add("handler2:" + args.Value);
            publisher.Changed += handler2;
            publisher.Raise(5);
            publisher.Changed -= handler2;
            publisher.Raise(6);
            ctx.Value("events", eventLog);

            Delegate dynamicDelegate = new Func<int, int>(x => x * x);
            ctx.Value("dynamicInvoke", dynamicDelegate.DynamicInvoke(6));

            var counter = new CounterRange(4);
            var seen = new List<int>();
            foreach (int item in counter)
                seen.Add(item);
            ctx.Value("customEnumerable", seen);

            CounterEnumerator enumerator = counter.GetEnumerator();
            ctx.True("enumerator.firstMove", enumerator.MoveNext());
            ctx.Equal("enumerator.first", 1, enumerator.Current);
            enumerator.MoveNext();
            ctx.Equal("enumerator.second", 2, enumerator.Current);
        }

        public static void Expressions(TestContext ctx)
        {
            Expression<Func<int, int>> square = x => x * x;
            Func<int, int> compiledSquare = square.Compile();
            ctx.Equal("expr.square", 49, compiledSquare(7));
            ctx.Value("expr.nodeType", square.Body.NodeType);
            ctx.Equal("expr.paramCount", 1, square.Parameters.Count);

            var host = new ExpressionHost { Value = 10 };
            Expression<Func<int>> getValue = () => host.Value;
            ctx.Equal("expr.property", 10, getValue.Compile()());
            host.Value = 25;
            ctx.Equal("expr.property2", 25, getValue.Compile()());

            Expression<Func<int, int>> call = x => host.DoubleIt(x) + host.Value;
            ctx.Equal("expr.methodCall", 43, call.Compile()(9));

            ParameterExpression parameter = Expression.Parameter(typeof(int), "n");
            BinaryExpression body = Expression.Add(parameter, Expression.Constant(5));
            Func<int, int> lambda = Expression.Lambda<Func<int, int>>(body, parameter).Compile();
            ctx.Equal("expr.manual", 15, lambda(10));
        }
    }
}
