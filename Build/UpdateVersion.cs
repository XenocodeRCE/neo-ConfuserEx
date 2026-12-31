using System;
using System.Diagnostics;
using System.IO;

public static class Program {
	public static int Main(string[] args) {
		if (args.Length != 1) {
			Console.WriteLine("invalid argument length.");
			return -1;
		}

		string dir = args[0];
		string ver = File.ReadAllText(Path.Combine(dir, "VERSION"));
		string tag = null;

		string gitDir = Path.Combine(dir, ".git");
		if (!Directory.Exists(gitDir)) {
			Console.WriteLine("git repository not found.");
		}
		else {
			try {
				var info = new ProcessStartInfo("git", "describe");
				info.RedirectStandardOutput = true;
				info.UseShellExecute = false;
				using (Process ps = Process.Start(info)) {
					tag = ps.StandardOutput.ReadLine();
					string[] infos = tag.Split('-');
					if (infos.Length >= 3)
						ver = ver + "." + infos[infos.Length - 2];
					else
						ver = infos[0].Substring(1);
					ps.WaitForExit();
					if (ps.ExitCode != 0) {
						Console.WriteLine("error when executing git describe: " + ps.ExitCode);
					}
				}
			}
			catch {
				Console.WriteLine("error when executing git describe.");
			}
		}
		tag = tag ?? "v" + ver;

		string template = Path.Combine(dir, "GlobalAssemblyInfo.Template.cs");
		string output = Path.Combine(dir, "GlobalAssemblyInfo.cs");

		string verInfo = File.ReadAllText(template);
		verInfo = verInfo.Replace("{{VER}}", ver);
		verInfo = verInfo.Replace("{{TAG}}", tag);
		WriteAllTextIfChanged(output, verInfo);
		Console.WriteLine("Version updated.");
		return 0;
	}

	static void WriteAllTextIfChanged(string path, string content) {
		for (int attempt = 0; attempt < 10; attempt++) {
			try {
				if (File.Exists(path) && File.ReadAllText(path) == content)
					return;
				string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
				File.WriteAllText(tmp, content);
				if (File.Exists(path))
					File.Replace(tmp, path, null);
				else
					File.Move(tmp, path);
				return;
			}
			catch (IOException) {
				System.Threading.Thread.Sleep(50 * (attempt + 1));
			}
			catch (UnauthorizedAccessException) {
				System.Threading.Thread.Sleep(50 * (attempt + 1));
			}
		}
		File.WriteAllText(path, content);
	}
}