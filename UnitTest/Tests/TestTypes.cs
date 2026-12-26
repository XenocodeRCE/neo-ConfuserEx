using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace UnitTest
{
    internal static class ConstantCatalog
    {
        public const sbyte SByteMin = sbyte.MinValue;
        public const byte ByteMax = byte.MaxValue;
        public const short ShortMin = short.MinValue;
        public const ushort UShortMax = ushort.MaxValue;
        public const int IntMin = int.MinValue;
        public const int IntMax = int.MaxValue;
        public const uint UIntMax = uint.MaxValue;
        public const long LongMin = long.MinValue;
        public const long LongMax = long.MaxValue;
        public const ulong ULongMax = ulong.MaxValue;
        public const float FloatPi = 3.14159265f;
        public const double DoubleE = 2.718281828459045;
        public const decimal DecimalValue = 1234567890.1234567890123456789m;
        public const char CharSnowman = '\u2603';
        public const bool BoolTrue = true;
        public const string Greeting = "const-greeting";
        public const string PartA = "fold-";
        public const string PartB = "me";
        public const string NullString = null;
        public static readonly int StaticReadOnly = 0x12345678;
        public static readonly string StaticReadOnlyString = "static-readonly";
        public static readonly DateTime StaticEpoch = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    }

    internal enum Color
    {
        Red = 0,
        Green = 1,
        Blue = 2
    }

    [Flags]
    internal enum Access
    {
        None = 0,
        Read = 1,
        Write = 2,
        Execute = 4,
        All = Read | Write | Execute
    }

    internal enum ByteEnum : byte
    {
        Zero = 0,
        Seven = 7,
        Value250 = 250
    }

    internal enum LongEnum : long
    {
        Neg = -5,
        Big = 1099511627776L
    }

    internal struct SimplePoint : IEquatable<SimplePoint>, IComparable<SimplePoint>
    {
        public int X;
        public int Y;

        public SimplePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public int MagnitudeSquared
        {
            get { return X * X + Y * Y; }
        }

        public void Translate(int dx, int dy)
        {
            X += dx;
            Y += dy;
        }

        public static SimplePoint operator +(SimplePoint a, SimplePoint b)
        {
            return new SimplePoint(a.X + b.X, a.Y + b.Y);
        }

        public static SimplePoint operator -(SimplePoint a, SimplePoint b)
        {
            return new SimplePoint(a.X - b.X, a.Y - b.Y);
        }

        public static SimplePoint operator *(SimplePoint point, int factor)
        {
            return new SimplePoint(point.X * factor, point.Y * factor);
        }

        public bool Equals(SimplePoint other)
        {
            return X == other.X && Y == other.Y;
        }

        public override bool Equals(object obj)
        {
            return obj is SimplePoint && Equals((SimplePoint)obj);
        }

        public override int GetHashCode()
        {
            return X * 397 ^ Y;
        }

        public int CompareTo(SimplePoint other)
        {
            int result = X.CompareTo(other.X);
            return result != 0 ? result : Y.CompareTo(other.Y);
        }

        public override string ToString()
        {
            return ValueFormatter.Format(new[] { X, Y });
        }
    }

    internal struct MutableStruct
    {
        public int Value;

        public MutableStruct(int value)
        {
            Value = value;
        }

        public void Increment()
        {
            Value++;
        }
    }

    internal struct GenericStruct<T>
    {
        readonly T value;

        public GenericStruct(T value)
        {
            this.value = value;
        }

        public T Get()
        {
            return value;
        }
    }

    internal abstract class Animal
    {
        public string Name { get; private set; }

        protected Animal(string name)
        {
            Name = name;
        }

        public virtual string Sound()
        {
            return "...";
        }

        public abstract int Legs { get; }

        public string Describe()
        {
            return Name + " says " + Sound() + " (" + Legs + " legs)";
        }
    }

    internal interface IVoice
    {
        string Speak();
    }

    internal class Dog : Animal, IVoice
    {
        public Dog(string name) : base(name) { }

        public override string Sound()
        {
            return "bark";
        }

        public override int Legs
        {
            get { return 4; }
        }

        public string Speak()
        {
            return "woof";
        }
    }

    internal class Puppy : Dog
    {
        public Puppy(string name) : base(name) { }

        public override string Sound()
        {
            return "yip " + base.Sound();
        }
    }

    internal class Cat : Animal
    {
        public Cat(string name) : base(name) { }

        public override string Sound()
        {
            return "meow";
        }

        public override int Legs
        {
            get { return 4; }
        }
    }

    internal class Snake : Animal, IVoice
    {
        public Snake(string name) : base(name) { }

        public override string Sound()
        {
            return "sss";
        }

        public override int Legs
        {
            get { return 0; }
        }

        string IVoice.Speak()
        {
            return "hiss";
        }
    }

    internal class HidingBase
    {
        public virtual string Name()
        {
            return "base";
        }
    }

    internal class HidingDerived : HidingBase
    {
        public new string Name()
        {
            return "derived";
        }
    }

    internal interface IStartable
    {
        string Start();
    }

    internal interface IStoppable
    {
        string Stop();
    }

    internal class Machine : IStartable, IStoppable
    {
        bool running;

        string IStartable.Start()
        {
            running = true;
            return "started";
        }

        string IStoppable.Stop()
        {
            running = false;
            return "stopped";
        }

        public string Status()
        {
            return running ? "on" : "off";
        }
    }

    internal class ItemBag
    {
        readonly Dictionary<string, int> items = new Dictionary<string, int>();

        public int this[string key]
        {
            get
            {
                int value;
                return items.TryGetValue(key, out value) ? value : 0;
            }
            set
            {
                items[key] = value;
            }
        }

        public int Count
        {
            get { return items.Count; }
        }

        public int Total
        {
            get
            {
                int total = 0;
                foreach (int value in items.Values)
                    total += value;
                return total;
            }
        }

        public void Add(string key, int amount)
        {
            this[key] = this[key] + amount;
        }
    }

    internal class Account
    {
        public Account(int balance)
        {
            Balance = balance;
        }

        public int Balance { get; private set; }

        public void Deposit(int amount)
        {
            Balance += amount;
        }

        public bool TryWithdraw(int amount)
        {
            if (amount > Balance)
                return false;
            Balance -= amount;
            return true;
        }
    }

    internal struct Money : IEquatable<Money>, IComparable<Money>, IFormattable
    {
        public readonly int Amount;

        public Money(int amount)
        {
            Amount = amount;
        }

        public static Money operator +(Money a, Money b)
        {
            return new Money(a.Amount + b.Amount);
        }

        public static Money operator -(Money a, Money b)
        {
            return new Money(a.Amount - b.Amount);
        }

        public static Money operator *(Money money, int factor)
        {
            return new Money(money.Amount * factor);
        }

        public static bool operator ==(Money a, Money b)
        {
            return a.Amount == b.Amount;
        }

        public static bool operator !=(Money a, Money b)
        {
            return a.Amount != b.Amount;
        }

        public static implicit operator int(Money money)
        {
            return money.Amount;
        }

        public static implicit operator Money(int amount)
        {
            return new Money(amount);
        }

        public bool Equals(Money other)
        {
            return Amount == other.Amount;
        }

        public override bool Equals(object obj)
        {
            return obj is Money && Equals((Money)obj);
        }

        public override int GetHashCode()
        {
            return Amount;
        }

        public int CompareTo(Money other)
        {
            return Amount.CompareTo(other.Amount);
        }

        public override string ToString()
        {
            return Amount.ToString(CultureInfo.InvariantCulture);
        }

        public string ToString(string format, IFormatProvider formatProvider)
        {
            return Amount.ToString(format, formatProvider ?? CultureInfo.InvariantCulture);
        }
    }

    internal class StaticInitProbe
    {
        public static readonly string Marker;

        static StaticInitProbe()
        {
            Marker = "init:" + Compute();
        }

        static int Compute()
        {
            return 7;
        }
    }

    internal class ChainedConstructors
    {
        public int Value { get; private set; }
        public string Tag { get; private set; }

        public ChainedConstructors() : this(0, "default") { }

        public ChainedConstructors(int value) : this(value, "value") { }

        public ChainedConstructors(int value, string tag)
        {
            Value = value;
            Tag = tag;
        }
    }

    internal class OuterClass
    {
        internal enum NestedEnum
        {
            Alpha = 1,
            Beta = 2
        }

        internal class NestedClass
        {
            readonly int value;

            public NestedClass(int value)
            {
                this.value = value;
            }

            public int Twice()
            {
                return value * 2;
            }
        }
    }

    internal sealed class CustomTestException : Exception
    {
        public int Code { get; private set; }

        public CustomTestException(string message, int code) : base(message)
        {
            Code = code;
        }
    }

    internal sealed class DisposableProbe : IDisposable
    {
        readonly List<string> trace;
        readonly string name;

        public DisposableProbe(List<string> trace, string name)
        {
            this.trace = trace;
            this.name = name;
            trace.Add("create:" + name);
        }

        public void Work()
        {
            trace.Add("work:" + name);
        }

        public void Dispose()
        {
            trace.Add("dispose:" + name);
        }
    }

    internal class Outer<T>
    {
        internal class Inner<U>
        {
            readonly T first;
            readonly U second;

            public Inner(T first, U second)
            {
                this.first = first;
                this.second = second;
            }

            public T First
            {
                get { return first; }
            }

            public U Second
            {
                get { return second; }
            }

            public string Combine()
            {
                return ValueFormatter.Format(first) + ":" + ValueFormatter.Format(second);
            }
        }
    }

    internal sealed class Box<T>
    {
        public T Value { get; private set; }

        public Box(T value)
        {
            Value = value;
        }

        public Box<TResult> Map<TResult>(Func<T, TResult> mapper)
        {
            return new Box<TResult>(mapper(Value));
        }

        public bool Same(Box<T> other)
        {
            return other != null && EqualityComparer<T>.Default.Equals(Value, other.Value);
        }
    }

    internal struct Pair<TKey, TValue>
    {
        public readonly TKey Key;
        public readonly TValue Value;

        public Pair(TKey key, TValue value)
        {
            Key = key;
            Value = value;
        }

        public override string ToString()
        {
            return "(" + ValueFormatter.Format(Key) + "," + ValueFormatter.Format(Value) + ")";
        }
    }

    internal interface IConverter<TIn, TOut>
    {
        TOut Convert(TIn input);
    }

    internal sealed class IntToStringConverter : IConverter<int, string>
    {
        public string Convert(int input)
        {
            return input.ToString(CultureInfo.InvariantCulture);
        }
    }

    internal sealed class DelegateConverter<TIn, TOut> : IConverter<TIn, TOut>
    {
        readonly Func<TIn, TOut> func;

        public DelegateConverter(Func<TIn, TOut> func)
        {
            this.func = func;
        }

        public TOut Convert(TIn input)
        {
            return func(input);
        }
    }

    internal static class ConverterRunner
    {
        public static TOut[] ConvertAll<TIn, TOut>(IEnumerable<TIn> input, IConverter<TIn, TOut> converter)
        {
            var result = new List<TOut>();
            foreach (TIn item in input)
                result.Add(converter.Convert(item));
            return result.ToArray();
        }
    }

    internal interface IProducer<out T>
    {
        T Produce();
    }

    internal sealed class StringProducer : IProducer<string>
    {
        readonly string value;

        public StringProducer(string value)
        {
            this.value = value;
        }

        public string Produce()
        {
            return value;
        }
    }

    internal interface IConsumer<in T>
    {
        void Consume(T value);
    }

    internal sealed class ObjectConsumer : IConsumer<object>
    {
        readonly List<string> trace;

        public ObjectConsumer(List<string> trace)
        {
            this.trace = trace;
        }

        public void Consume(object value)
        {
            trace.Add("consumed:" + ValueFormatter.Format(value));
        }
    }

    internal delegate TOut Transformer<in TIn, out TOut>(TIn input);

    internal static class GenericStatic<T>
    {
        public static readonly T Default = default(T);

        public static bool IsDefault(T value)
        {
            return EqualityComparer<T>.Default.Equals(value, Default);
        }
    }

    internal static class GenericHelper
    {
        public static T Identity<T>(T value)
        {
            return value;
        }

        public static T[] Repeat<T>(T value, int count)
        {
            T[] result = new T[count];
            for (int i = 0; i < count; i++)
                result[i] = value;
            return result;
        }

        public static T Max<T>(T a, T b) where T : IComparable<T>
        {
            return a.CompareTo(b) >= 0 ? a : b;
        }

        public static void Swap<T>(ref T a, ref T b)
        {
            T temp = a;
            a = b;
            b = temp;
        }

        public static TResult Transform<TInput, TResult>(TInput value, Func<TInput, TResult> transform)
        {
            return transform(value);
        }

        public static bool TryParse(string text, out int value)
        {
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        public static T DefaultOf<T>()
        {
            return default(T);
        }

        public static bool IsValueType<T>()
        {
            return typeof(T).IsValueType;
        }

        public static T StructEcho<T>(T value) where T : struct
        {
            return value;
        }

        public static T NewInstance<T>() where T : new()
        {
            return new T();
        }

        public static int CompareTo<T>(T a, T b) where T : IComparable<T>
        {
            return a.CompareTo(b);
        }

        public static string Describe<T>(T value)
        {
            return "one:" + ValueFormatter.Format(value);
        }

        public static string Describe<T>(T a, T b)
        {
            return "two:" + ValueFormatter.Format(a) + "/" + ValueFormatter.Format(b);
        }

        public static string DescribeMany<T>(IEnumerable<T> values)
        {
            var formatted = new List<string>();
            foreach (T value in values)
                formatted.Add(ValueFormatter.Format(value));
            return "many:" + string.Join(";", formatted.ToArray());
        }
    }

    internal sealed class Newable
    {
        public int X;

        public Newable()
        {
            X = 7;
        }
    }

    internal sealed class ComparableThing : IComparable<ComparableThing>
    {
        public int Rank { get; private set; }

        public ComparableThing()
        {
            Rank = 3;
        }

        public ComparableThing(int rank)
        {
            Rank = rank;
        }

        public int CompareTo(ComparableThing other)
        {
            return Rank.CompareTo(other.Rank);
        }
    }

    internal sealed class TreeNode<T>
    {
        public T Value { get; private set; }
        public TreeNode<T> Left { get; private set; }
        public TreeNode<T> Right { get; private set; }

        public TreeNode(T value, TreeNode<T> left, TreeNode<T> right)
        {
            Value = value;
            Left = left;
            Right = right;
        }

        public static int Count(TreeNode<T> node)
        {
            if (node == null)
                return 0;
            return 1 + Count(node.Left) + Count(node.Right);
        }

        public static IEnumerable<T> InOrder(TreeNode<T> node)
        {
            if (node == null)
                yield break;
            foreach (T value in InOrder(node.Left))
                yield return value;
            yield return node.Value;
            foreach (T value in InOrder(node.Right))
                yield return value;
        }
    }

    internal sealed class CustomList<T> : List<T>
    {
        public T Second
        {
            get { return Count > 1 ? this[1] : default(T); }
        }
    }

    internal sealed class DescendingIntComparer : IComparer<int>
    {
        public int Compare(int x, int y)
        {
            return y.CompareTo(x);
        }
    }

    internal sealed class ModuloComparer : IEqualityComparer<int>
    {
        readonly int modulo;

        public ModuloComparer(int modulo)
        {
            this.modulo = modulo;
        }

        public bool Equals(int x, int y)
        {
            return x % modulo == y % modulo;
        }

        public int GetHashCode(int obj)
        {
            return obj % modulo;
        }
    }

    internal sealed class CounterRange
    {
        readonly int count;

        public CounterRange(int count)
        {
            this.count = count;
        }

        public CounterEnumerator GetEnumerator()
        {
            return new CounterEnumerator(count);
        }
    }

    internal struct CounterEnumerator
    {
        readonly int count;
        int current;

        public CounterEnumerator(int count)
        {
            this.count = count;
            current = 0;
        }

        public int Current
        {
            get { return current; }
        }

        public bool MoveNext()
        {
            if (current >= count)
                return false;
            current++;
            return true;
        }
    }

    internal sealed class MyEventArgs : EventArgs
    {
        public int Value { get; private set; }

        public MyEventArgs(int value)
        {
            Value = value;
        }
    }

    internal sealed class EventPublisher
    {
        public event EventHandler<MyEventArgs> Changed;

        public void Raise(int value)
        {
            EventHandler<MyEventArgs> handler = Changed;
            if (handler != null)
                handler(this, new MyEventArgs(value));
        }
    }

    internal sealed class ExpressionHost
    {
        public int Value { get; set; }

        public int DoubleIt(int value)
        {
            return value * 2;
        }
    }

    internal static class StaticMethods
    {
        public static string Upper(string value)
        {
            return value.ToUpperInvariant();
        }

        public static int OptionalMethod(int a, int b = 10, int c = 100)
        {
            return a + b + c;
        }

        public static int SumParams(params int[] values)
        {
            int sum = 0;
            foreach (int value in values)
                sum += value;
            return sum;
        }

        public static void ModifyRefOut(ref int value, out int doubled)
        {
            value += 5;
            doubled = value * 2;
        }
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    internal sealed class TestInfoAttribute : Attribute
    {
        public TestInfoAttribute(string tag)
        {
            Tag = tag;
        }

        public string Tag { get; private set; }
        public int Number { get; set; }
    }

    [TestInfo("marker", Number = 42)]
    internal sealed class AttributeTarget
    {
    }

    [Obfuscation(Exclude = true, ApplyToMembers = true)]
    internal sealed class ReflectionProbe
    {
        public static readonly string Marker = "probe-ok";
        public int Value { get; set; }

        public ReflectionProbe()
        {
            Value = 0;
        }

        public ReflectionProbe(int value)
        {
            Value = value;
        }

        public static int Add(int a, int b)
        {
            return a + b;
        }
    }
}
