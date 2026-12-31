using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using MatrixShared;

namespace MatrixWpf {
	public partial class App : Application {
		void OnStartup(object sender, StartupEventArgs e) {
			var window = new MainWindow();

			string banner = window.Banner.Text;
			window.ActionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
			string status = window.StatusText.Text;

			string result = MatrixLogic.Run(ReadResource())
			                + "banner=" + banner + "\n"
			                + "status=" + status + "\n";

			Console.Out.Write(result);
			Console.Out.Flush();
			Shutdown(0);
		}

		static string ReadResource() {
			using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("matrix-resource.txt")) {
				if (stream == null)
					return "<missing>";
				using (var reader = new StreamReader(stream, Encoding.UTF8))
					return reader.ReadToEnd().Trim();
			}
		}
	}
}
