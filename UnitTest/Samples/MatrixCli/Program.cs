using System;
using System.IO;
using System.Reflection;
using System.Text;
using MatrixShared;

namespace MatrixCli {
	internal static class Program {
		static string ReadResource() {
			using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("matrix-resource.txt")) {
				if (stream == null)
					return "<missing>";
				using (var reader = new StreamReader(stream, Encoding.UTF8))
					return reader.ReadToEnd().Trim();
			}
		}

		static int Main() {
			string output = MatrixLogic.Run(ReadResource());
			Console.Out.Write(output);
			Console.Out.Flush();
			return 0;
		}
	}
}
