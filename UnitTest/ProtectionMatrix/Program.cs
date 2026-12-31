using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace ProtectionMatrix {
	internal static class Program {
		static int Main(string[] args) {
			Options options;
			string error;
			if (!Options.TryParse(args, out options, out error)) {
				if (!string.IsNullOrEmpty(error))
					Console.Error.WriteLine(error);
				Options.PrintHelp();
				return 2;
			}
			if (options.ShowHelp) {
				Options.PrintHelp();
				return 0;
			}

			return new MatrixRunner(options).Run();
		}
	}

	internal sealed class Options {
		public bool ShowHelp;
		public string RepoRoot;
		public string CliPath;
		public string DotNet = "dotnet";
		public List<string> Frameworks = new List<string> {
			"net20", "net35", "net40", "net45", "net451", "net452", "net46", "net461",
			"net462", "net47", "net471", "net472", "net48", "net481", "net8.0", "net10.0"
		};
		public List<string> AppTypes = new List<string> { "cli", "dll", "wpf", "netstandard" };
		public List<string> Protections = new List<string> {
			"rename", "constants", "ctrl flow", "ref proxy", "resources",
			"anti tamper", "anti tamper jit", "invalid metadata", "combo", "combo jit"
		};
		public int TimeoutSeconds = 180;
		public int Jobs = Math.Min(4, Math.Max(1, Environment.ProcessorCount));
		public bool KeepTemp;
		public string WorkDir;

		public static bool TryParse(string[] args, out Options options, out string error) {
			options = new Options();
			error = null;

			for (int i = 0; i < args.Length; i++) {
				string arg = args[i];
				switch (arg) {
					case "--help":
					case "-h":
					case "/?":
						options.ShowHelp = true;
						return true;
					case "--repo-root":
						if (!TryTake(args, ref i, out options.RepoRoot, out error)) return false;
						break;
					case "--cli":
						if (!TryTake(args, ref i, out options.CliPath, out error)) return false;
						break;
					case "--dotnet":
						if (!TryTake(args, ref i, out options.DotNet, out error)) return false;
						break;
					case "--frameworks":
						if (!TryTake(args, ref i, out var fw, out error)) return false;
						options.Frameworks = SplitList(fw);
						break;
					case "--app-types":
						if (!TryTake(args, ref i, out var appTypes, out error)) return false;
						options.AppTypes = SplitList(appTypes);
						break;
					case "--protections":
						if (!TryTake(args, ref i, out var prots, out error)) return false;
						options.Protections = SplitList(prots);
						break;
					case "--timeout":
						if (!TryTake(args, ref i, out var timeout, out error)) return false;
						if (!int.TryParse(timeout, NumberStyles.Integer, CultureInfo.InvariantCulture, out options.TimeoutSeconds) || options.TimeoutSeconds <= 0) {
							error = "Invalid value for --timeout: " + timeout;
							return false;
						}
						break;
					case "--jobs":
						if (!TryTake(args, ref i, out var jobs, out error)) return false;
						if (!int.TryParse(jobs, NumberStyles.Integer, CultureInfo.InvariantCulture, out options.Jobs) || options.Jobs <= 0) {
							error = "Invalid value for --jobs: " + jobs;
							return false;
						}
						break;
					case "--work-dir":
						if (!TryTake(args, ref i, out options.WorkDir, out error)) return false;
						break;
					case "--keep-temp":
						options.KeepTemp = true;
						break;
					default:
						error = "Unknown argument: " + arg;
						return false;
				}
			}

			if (string.IsNullOrEmpty(options.RepoRoot))
				options.RepoRoot = FindRepoRoot();
			if (string.IsNullOrEmpty(options.RepoRoot)) {
				error = "Could not locate the repository root. Pass --repo-root <path>.";
				return false;
			}

			if (string.IsNullOrEmpty(options.CliPath)) {
				string candidate = Path.Combine(options.RepoRoot, "Release", "bin", "net10.0", "Confuser.CLI.dll");
				if (!File.Exists(candidate))
					candidate = Path.Combine(options.RepoRoot, "Confuser.CLI", "bin", "Release", "net10.0", "Confuser.CLI.dll");
				options.CliPath = candidate;
			}

			var validFrameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
				"net20", "net35", "net40", "net45", "net451", "net452", "net46", "net461",
				"net462", "net47", "net471", "net472", "net48", "net481", "net8.0", "net10.0"
			};
			foreach (var fw in options.Frameworks) {
				if (string.Equals(fw, "net30", StringComparison.OrdinalIgnoreCase)) {
					error = "net30 has no SDK reference assemblies; .NET Framework 3.0 shares the CLR 2.0 runtime and WPF 3.0 API surface covered by net35.";
					return false;
				}
				if (!validFrameworks.Contains(fw)) {
					error = "Unknown framework: " + fw + " (expected net20, net35, net40..net481, net8.0 or net10.0).";
					return false;
				}
			}
			foreach (var appType in options.AppTypes) {
				if (appType != "cli" && appType != "dll" && appType != "wpf" && appType != "netstandard") {
					error = "Unknown app type: " + appType + " (expected cli, dll, wpf or netstandard).";
					return false;
				}
			}

			return true;
		}

		static bool TryTake(string[] args, ref int i, out string value, out string error) {
			error = null;
			if (i + 1 >= args.Length) {
				value = null;
				error = "Missing value for " + args[i];
				return false;
			}
			value = args[++i];
			return true;
		}

		static List<string> SplitList(string value) {
			var result = new List<string>();
			foreach (var part in value.Split(',')) {
				var trimmed = part.Trim();
				if (trimmed.Length > 0)
					result.Add(trimmed);
			}
			return result;
		}

		static string FindRepoRoot() {
			var candidates = new List<string>();
			candidates.Add(Directory.GetCurrentDirectory());
			candidates.Add(AppContext.BaseDirectory);
			foreach (var start in candidates) {
				var dir = start;
				while (!string.IsNullOrEmpty(dir)) {
					if (File.Exists(Path.Combine(dir, "Confuser.CLI", "Confuser.CLI.csproj")))
						return dir;
					var parent = Path.GetDirectoryName(dir);
					if (parent == dir)
						break;
					dir = parent;
				}
			}
			return null;
		}

		public static void PrintHelp() {
			Console.WriteLine("Usage: ProtectionMatrix.exe [options]");
			Console.WriteLine();
			Console.WriteLine("Builds the CLI/DLL/WPF/netstandard matrix samples for each framework, protects them with");
			Console.WriteLine("Confuser.CLI and checks that the protected programs produce the same output.");
			Console.WriteLine();
			Console.WriteLine("Options:");
			Console.WriteLine("  --repo-root <path>     Repository root (auto-detected by default).");
			Console.WriteLine("  --cli <path>           Path to Confuser.CLI.dll (default: Release/bin/net10.0/Confuser.CLI.dll).");
			Console.WriteLine("  --dotnet <path>        dotnet executable (default: dotnet).");
			Console.WriteLine("  --frameworks <list>    Comma list: net20,net35,net40..net481,net8.0,net10.0 (default: all).");
			Console.WriteLine("  --app-types <list>     Comma list: cli,dll,wpf,netstandard (default: all).");
			Console.WriteLine("  --protections <list>   Comma list of protection ids, plus 'combo', 'anti tamper jit' and 'combo jit' (default: core set + combos).");
			Console.WriteLine("  --timeout <seconds>    Timeout for a protect or run step (default: 180).");
			Console.WriteLine("  --jobs <n>             Number of scenarios to run in parallel (default: min(4, CPU count)).");
			Console.WriteLine("  --work-dir <path>      Working directory (default: temp folder).");
			Console.WriteLine("  --keep-temp            Keep the working directory after the run.");
			Console.WriteLine("  --help, -h             Show this help.");
		}
	}
}
