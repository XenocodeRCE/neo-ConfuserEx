using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

namespace MatrixShared {
	/// <summary>
	///     Deterministic workload shared by the protection matrix samples.
	///     Uses only APIs available since .NET Framework 2.0 so it runs on every target.
	/// </summary>
	internal static class MatrixLogic {
		const string Greeting = "matrix";
		const int PrimeSeed = 7919;

		public static string Run(string embeddedResource) {
			var sb = new StringBuilder();
			AppendLine(sb, "resource", embeddedResource);
			AppendLine(sb, "literals", "alpha" + "|" + "beta" + "|" + Greeting + "|" + "\u00e9\u65e5\u672c\u8a9e");
			AppendLine(sb, "format", string.Format(CultureInfo.InvariantCulture, "{0}-{1:X8}-{2:F2}", Greeting, -1, 3.5));
			AppendLine(sb, "arith", ComputeLoop(20).ToString(CultureInfo.InvariantCulture));
			AppendLine(sb, "switch", Switchy(4).ToString(CultureInfo.InvariantCulture));
			AppendLine(sb, "branch", Classify(-3) + "," + Classify(0) + "," + Classify(9));
			List<int> list = BuildList();
			AppendLine(sb, "list", JoinInts(list));
			AppendLine(sb, "filter", FilterEvenSquares(list));
			AppendLine(sb, "generic", MaxOf(new[] { 3, 9, 2, 7 }).ToString(CultureInfo.InvariantCulture) + "/" + JoinItems(new[] { "a", "b", "c" }, '+'));
			AppendLine(sb, "exception", CatchFlow(0) + "|" + CatchFlow(1));
			AppendLine(sb, "delegate", RunDelegate(5).ToString(CultureInfo.InvariantCulture));
			AppendLine(sb, "iterator", JoinIterator(Iterate(5)));
			AppendLine(sb, "threads", ParallelSum(8).ToString(CultureInfo.InvariantCulture));
			AppendLine(sb, "reflection", typeof(MatrixLogic).Assembly.GetName().Name.Length.ToString(CultureInfo.InvariantCulture) + ":" + Enum.GetValues(typeof(DayOfWeek)).Length.ToString(CultureInfo.InvariantCulture));
			AppendLine(sb, "event", EventProbe.Run());
			return sb.ToString();
		}

		static void AppendLine(StringBuilder sb, string key, string value) {
			sb.Append(key).Append('=').Append(value).Append('\n');
		}

		static int ComputeLoop(int n) {
			int sum = 0;
			for (int i = 0; i < n; i++) {
				if ((i % 3) == 0)
					sum += i * PrimeSeed;
				else if ((i & 1) == 0)
					sum -= i * 5;
				else
					sum ^= i * 17;
			}
			return sum;
		}

		static int Switchy(int v) {
			switch (v) {
				case 0: return 11;
				case 1: return 23;
				case 2: return 37;
				case 3: return 53;
				case 4: return 71;
				default: return -1;
			}
		}

		static string Classify(int v) {
			if (v < 0) return "neg";
			if (v == 0) return "zero";
			return v > 5 ? "big" : "small";
		}

		static List<int> BuildList() {
			var list = new List<int>();
			for (int i = 0; i < 10; i++)
				list.Add(i * 3 - 4);
			return list;
		}

		static string JoinInts(List<int> values) {
			var parts = new List<string>();
			for (int i = 0; i < values.Count; i++)
				parts.Add(values[i].ToString(CultureInfo.InvariantCulture));
			return string.Join(",", parts.ToArray());
		}

		static string FilterEvenSquares(List<int> values) {
			var parts = new List<string>();
			for (int i = 0; i < values.Count; i++) {
				int n = values[i];
				if ((n & 1) == 0)
					parts.Add((n * n).ToString(CultureInfo.InvariantCulture));
			}
			return string.Join(";", parts.ToArray());
		}

		static T MaxOf<T>(T[] values) where T : IComparable<T> {
			T max = values[0];
			for (int i = 1; i < values.Length; i++)
				if (values[i].CompareTo(max) > 0)
					max = values[i];
			return max;
		}

		static string JoinItems<T>(IEnumerable<T> items, char sep) {
			var parts = new List<string>();
			foreach (T item in items)
				parts.Add(item == null ? "" : item.ToString());
			return string.Join(sep.ToString(), parts.ToArray());
		}

		static string CatchFlow(int mode) {
			string log = "";
			try {
				log += "try";
				if (mode == 0)
					throw new InvalidOperationException("boom");
				log += ":ok";
			}
			catch (InvalidOperationException ex) {
				log += ":caught(" + ex.Message + ")";
			}
			finally {
				log += ":fin";
			}
			return log;
		}

		delegate int IntTransform(int value);

		static int RunDelegate(int x) {
			IntTransform f = delegate(int n) { return n * n + 1; };
			IntTransform g = delegate(int n) { return f(n) + n; };
			return g(x);
		}

		static IEnumerable<int> Iterate(int count) {
			int a = 0, b = 1;
			for (int i = 0; i < count; i++) {
				yield return a;
				int t = a + b;
				a = b;
				b = t;
			}
		}

		static string JoinIterator(IEnumerable<int> items) {
			var parts = new List<string>();
			foreach (int item in items)
				parts.Add(item.ToString(CultureInfo.InvariantCulture));
			return string.Join(",", parts.ToArray());
		}

		sealed class Worker {
			public int Value;
			public int Result;

			public void Run() {
				Result = Value * Value + 1;
			}
		}

		static int ParallelSum(int n) {
			var workers = new Worker[n];
			var threads = new Thread[n];
			for (int i = 0; i < n; i++) {
				var worker = new Worker();
				worker.Value = i;
				workers[i] = worker;
				threads[i] = new Thread(new ThreadStart(worker.Run));
				threads[i].Start();
			}
			for (int i = 0; i < n; i++)
				threads[i].Join();
			int sum = 0;
			for (int i = 0; i < n; i++)
				sum += workers[i].Result;
			return sum;
		}

		delegate void ValueChangedHandler(int value);

		sealed class Counter {
			int value;

			public event ValueChangedHandler Changed;

			public void Increment() {
				value++;
				ValueChangedHandler handler = Changed;
				if (handler != null)
					handler(value);
			}
		}

		static class EventProbe {
			public static string Run() {
				var counter = new Counter();
				var seen = new List<string>();
				counter.Changed += delegate(int v) { seen.Add("v" + v.ToString(CultureInfo.InvariantCulture)); };
				counter.Increment();
				counter.Increment();
				return string.Join(",", seen.ToArray());
			}
		}
	}
}
