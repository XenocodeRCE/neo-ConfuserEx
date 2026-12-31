using System.IO;
using System.Reflection;
using System.Text;
using MatrixShared;

namespace MatrixLib {
	public static class Entry {
		public static string Run() {
			string resource = "<missing>";
			using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("matrix-resource.txt")) {
				if (stream != null) {
					using (var reader = new StreamReader(stream, Encoding.UTF8))
						resource = reader.ReadToEnd().Trim();
				}
			}
			return MatrixLogic.Run(resource);
		}
	}
}
