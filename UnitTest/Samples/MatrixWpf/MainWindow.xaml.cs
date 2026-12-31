using System.Globalization;
using System.Windows;

namespace MatrixWpf {
	public partial class MainWindow : Window {
		int clicks;

		public MainWindow() {
			InitializeComponent();
		}

		void OnActionClick(object sender, RoutedEventArgs e) {
			clicks++;
			StatusText.Text = "clicked:" + clicks.ToString(CultureInfo.InvariantCulture) + ":" + Banner.Text;
		}
	}
}
