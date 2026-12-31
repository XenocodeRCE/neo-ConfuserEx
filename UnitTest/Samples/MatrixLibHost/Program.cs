using System;

namespace MatrixLibHost {
	internal static class Program {
		static int Main() {
			Console.Out.Write(MatrixLib.Entry.Run());
			Console.Out.Flush();
			return 0;
		}
	}
}
