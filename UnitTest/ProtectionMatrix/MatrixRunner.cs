using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ProtectionMatrix {
	internal sealed class MatrixRunner {
		const int ClrInitFailure = unchecked((int)0x80131700);

		readonly Options options;
		readonly object consoleLock = new object();
		readonly string workRoot;
		readonly string runsRoot;
		readonly ConcurrentBag<ScenarioResult> results = new ConcurrentBag<ScenarioResult>();

		public MatrixRunner(Options options) {
			this.options = options;
			workRoot = options.WorkDir;
			if (string.IsNullOrEmpty(workRoot))
				workRoot = Path.Combine(Path.GetTempPath(), "confuser-matrix-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
			workRoot = Path.GetFullPath(workRoot);
			runsRoot = Path.Combine(workRoot, "runs");
		}

		public int Run() {
			Console.WriteLine("neo-ConfuserEx protection matrix");
			Console.WriteLine("repo root      : " + options.RepoRoot);
			Console.WriteLine("confuser cli   : " + options.CliPath);
			Console.WriteLine("frameworks     : " + string.Join(", ", options.Frameworks));
			Console.WriteLine("app types      : " + string.Join(", ", options.AppTypes));
			Console.WriteLine("protections    : " + string.Join(", ", options.Protections));
			Console.WriteLine("jobs           : " + options.Jobs.ToString(CultureInfo.InvariantCulture));
			Console.WriteLine("work dir       : " + workRoot);
			Console.WriteLine();

			if (!File.Exists(options.CliPath)) {
				Console.Error.WriteLine("Confuser CLI not found: " + options.CliPath);
				Console.Error.WriteLine("Build it with: dotnet build .\\Confuser.CLI\\Confuser.CLI.csproj -c Release");
				return 2;
			}

			Directory.CreateDirectory(workRoot);
			Directory.CreateDirectory(runsRoot);

			var stopwatch = Stopwatch.StartNew();
			var baselines = new Dictionary<string, Baseline>(StringComparer.OrdinalIgnoreCase);
			var skippedCombinations = new List<KeyValuePair<string, string>>();

			foreach (var framework in options.Frameworks) {
				foreach (var appType in options.AppTypes) {
					string skipReason = GetSkipReason(appType, framework);
					if (skipReason != null) {
						skippedCombinations.Add(new KeyValuePair<string, string>(appType + "/" + framework, skipReason));
						Console.WriteLine("[SKIP] " + appType + "/" + framework + " : " + skipReason);
						continue;
					}
					var baseline = BuildBaseline(appType, framework);
					baselines[Key(appType, framework)] = baseline;
					if (baseline.Ok) {
						string lineCount = CountLines(baseline.StdOut).ToString(CultureInfo.InvariantCulture);
						Console.WriteLine("[BASE] " + appType + "/" + framework + " : OK (" + lineCount + " lines)");
					}
					else {
						Console.WriteLine("[BASE] " + appType + "/" + framework + " : FAIL - " + baseline.Error);
					}
				}
			}
			Console.WriteLine();

			var scenarios = new List<Scenario>();
			foreach (var framework in options.Frameworks) {
				foreach (var appType in options.AppTypes) {
					Baseline baseline;
					if (!baselines.TryGetValue(Key(appType, framework), out baseline))
						continue;
					foreach (var protection in options.Protections) {
						if (!baseline.Ok) {
							results.Add(new ScenarioResult {
								AppType = appType,
								Framework = framework,
								Protection = protection,
								Passed = false,
								Reason = "baseline failed: " + baseline.Error
							});
						}
						else {
							scenarios.Add(new Scenario {
								AppType = appType,
								Framework = framework,
								Protection = protection,
								Baseline = baseline
							});
						}
					}
				}
			}

			Parallel.ForEach(scenarios, new ParallelOptions { MaxDegreeOfParallelism = options.Jobs }, RunScenario);
			stopwatch.Stop();

			var ordered = results
				.OrderBy(r => r.AppType, StringComparer.Ordinal)
				.ThenBy(r => r.Framework, StringComparer.Ordinal)
				.ThenBy(r => r.Protection, StringComparer.Ordinal)
				.ToList();
			int passed = ordered.Count(r => r.Passed);
			int failed = ordered.Count - passed;

			Console.WriteLine();
			Console.WriteLine("===== Summary =====");
			foreach (var group in ordered.GroupBy(r => r.AppType + "/" + r.Framework)) {
				int groupPassed = group.Count(r => r.Passed);
				int groupFailed = group.Count() - groupPassed;
				Console.WriteLine(group.Key.PadRight(24) + groupPassed + " passed, " + groupFailed + " failed");
			}
			if (failed > 0) {
				Console.WriteLine();
				Console.WriteLine("Failures:");
				foreach (var result in ordered.Where(r => !r.Passed)) {
					Console.WriteLine("  " + result.AppType + "/" + result.Framework + "/" + result.Protection + " : " + result.Reason);
				}
			}
			if (skippedCombinations.Count > 0) {
				Console.WriteLine();
				Console.WriteLine("Skipped combinations:");
				foreach (var skip in skippedCombinations)
					Console.WriteLine("  " + skip.Key + " : " + skip.Value);
			}
			Console.WriteLine();
			Console.WriteLine("Total: " + passed.ToString(CultureInfo.InvariantCulture) + " passed, " +
			                  failed.ToString(CultureInfo.InvariantCulture) + " failed, " +
			                  skippedCombinations.Count.ToString(CultureInfo.InvariantCulture) + " skipped combinations, elapsed " +
			                  stopwatch.Elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture));

			if (!options.KeepTemp)
				TryDeleteDirectory(workRoot);
			else
				Console.WriteLine("Kept work dir: " + workRoot);

			return failed == 0 ? 0 : 1;
		}

		Baseline BuildBaseline(string appType, string framework) {
			string baselineDir = Path.Combine(workRoot, "baseline", appType + "-" + framework);
			var def = SampleDef.Get(options.RepoRoot, appType, framework);
			try {
				if (Directory.Exists(baselineDir))
					Directory.Delete(baselineDir, true);
				Directory.CreateDirectory(baselineDir);

				if (!File.Exists(def.ProjectPath))
					return Baseline.Fail("sample project not found: " + def.ProjectPath);

				var build = RunProcess(options.DotNet,
					new[] {
						"build", def.ProjectPath, "-c", "Release", "-f", def.BuildTfm,
						"-o", baselineDir, "-v:q", "--nologo", "-p:UseSharedCompilation=false"
					},
					options.RepoRoot, options.TimeoutSeconds * 1000);
				if (build.TimedOut)
					return Baseline.Fail("build timed out after " + options.TimeoutSeconds + "s");
				if (build.ExitCode != 0)
					return Baseline.Fail("build failed (exit " + build.ExitCode + "): " + Tail(build.StdErr + "\n" + build.StdOut));

				var run = RunSample(def, baselineDir, 60000);
				if (!def.IsModern && !run.TimedOut && run.ExitCode == ClrInitFailure) {
					// .NET Framework 2.0/3.5 targets require the CLR 2.0 runtime, which may not be
					// installed. Retry on the installed CLR 4.x runtime through a supportedRuntime config.
					WriteLegacyRuntimeConfig(Path.Combine(baselineDir, def.ExeName));
					run = RunSample(def, baselineDir, 60000);
					if (run.ExitCode == 0)
						Console.WriteLine("[INFO] " + appType + "/" + framework + " : CLR 2.0 runtime not installed, running on CLR 4.x");
				}
				if (run.TimedOut)
					return Baseline.Fail("baseline run timed out");
				if (run.ExitCode != 0)
					return Baseline.Fail("baseline run exit " + run.ExitCode + ": " + Tail(run.StdErr + "\n" + run.StdOut));

				string stdout = Normalize(run.StdOut);
				if (stdout.IndexOf("resource=matrix-resource-payload-2026", StringComparison.Ordinal) < 0)
					return Baseline.Fail("baseline output is missing the embedded resource marker: " + Tail(stdout));

				return new Baseline {
					Ok = true,
					Dir = baselineDir,
					Def = def,
					StdOut = stdout
				};
			}
			catch (Exception ex) {
				return Baseline.Fail("exception: " + ex.Message);
			}
		}

		void RunScenario(Scenario scenario) {
			var def = scenario.Baseline.Def;
			string slug = Slug(scenario.Protection);
			string dir = Path.Combine(runsRoot, scenario.AppType + "-" + scenario.Framework + "-" + slug);
			string protectOut = Path.Combine(dir, "protect");
			string runDir = Path.Combine(dir, "run");

			try {
				if (Directory.Exists(dir))
					Directory.Delete(dir, true);
				Directory.CreateDirectory(protectOut);
				CopyDirectory(scenario.Baseline.Dir, runDir);

				string templatePath = Path.Combine(dir, "template.crproj");
				File.WriteAllText(templatePath, BuildTemplate(scenario.Protection), new UTF8Encoding(false));

				string modulePath = Path.Combine(scenario.Baseline.Dir, def.ModuleToProtect);
				if (!File.Exists(modulePath)) {
					Report(scenario, false, "module to protect not found: " + def.ModuleToProtect);
					return;
				}

				var protect = RunProcess(options.DotNet,
					new[] { options.CliPath, "-n", "-o", protectOut, modulePath, templatePath },
					options.RepoRoot, options.TimeoutSeconds * 1000);
				File.WriteAllText(Path.Combine(dir, "protect.log"), protect.StdOut + protect.StdErr);
				if (protect.TimedOut) {
					Report(scenario, false, "protect timed out after " + options.TimeoutSeconds + "s");
					return;
				}
				if (protect.ExitCode != 0) {
					Report(scenario, false, "protect failed (exit " + protect.ExitCode + "): " + ExtractError(protect.StdErr + "\n" + protect.StdOut));
					return;
				}

				string protectedModule = Path.Combine(protectOut, def.ModuleToProtect);
				if (!File.Exists(protectedModule)) {
					Report(scenario, false, "protect did not produce " + def.ModuleToProtect);
					return;
				}

				CopyDirectory(protectOut, runDir);

				var run = RunSample(def, runDir, 60000);
				File.WriteAllText(Path.Combine(dir, "run.log"), run.StdOut + "\n--- STDERR ---\n" + run.StdErr);
				if (run.TimedOut) {
					Report(scenario, false, "protected run timed out");
					return;
				}
				if (run.ExitCode != 0) {
					Report(scenario, false, "protected run exit " + run.ExitCode + ": " + Tail(run.StdErr + "\n" + run.StdOut));
					return;
				}

				string actual = Normalize(run.StdOut);
				if (!string.Equals(actual, scenario.Baseline.StdOut, StringComparison.Ordinal)) {
					Report(scenario, false, "output mismatch: " + FirstDiff(scenario.Baseline.StdOut, actual));
					return;
				}

				Report(scenario, true, null);
			}
			catch (Exception ex) {
				Report(scenario, false, "exception: " + ex.Message);
			}
		}

		ProcessResult RunSample(SampleDef def, string runDir, int timeoutMs) {
			if (!def.IsModern)
				return RunProcess(Path.Combine(runDir, def.ExeName), Array.Empty<string>(), runDir, timeoutMs);
			return RunProcess(options.DotNet, new[] { def.DllName }, runDir, timeoutMs);
		}

		static string GetSkipReason(string appType, string framework) {
			if (appType == "wpf" && (framework == "net20" || framework == "net35"))
				return "WPF requires .NET Framework 4.0+ in the SDK (net35 WPF markup compile is unsupported and .NET 2.0 has no WPF)";
			if (appType == "netstandard") {
				switch (framework) {
					case "net461":
					case "net462":
					case "net47":
					case "net471":
					case "net472":
					case "net48":
					case "net481":
					case "net8.0":
					case "net10.0":
						return null;
					default:
						return ".NET Standard 2.0 libraries require a .NET Framework 4.6.1+ or .NET Core host";
				}
			}
			return null;
		}

		static void WriteLegacyRuntimeConfig(string exePath) {
			const string config = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
			                      "<configuration>\r\n" +
			                      "  <startup>\r\n" +
			                      "    <supportedRuntime version=\"v4.0\" sku=\".NETFramework,Version=v4.8\" />\r\n" +
			                      "  </startup>\r\n" +
			                      "</configuration>\r\n";
			File.WriteAllText(exePath + ".config", config, new UTF8Encoding(false));
		}

		void Report(Scenario scenario, bool passed, string reason) {
			results.Add(new ScenarioResult {
				AppType = scenario.AppType,
				Framework = scenario.Framework,
				Protection = scenario.Protection,
				Passed = passed,
				Reason = reason
			});
			lock (consoleLock) {
				Console.WriteLine((passed ? "[PASS] " : "[FAIL] ") + scenario.AppType + "/" + scenario.Framework + "/" + scenario.Protection +
				                  (passed ? "" : " : " + reason));
			}
		}

		static string Key(string appType, string framework) {
			return appType + "|" + framework;
		}

		static string Slug(string protection) {
			var sb = new StringBuilder();
			foreach (char c in protection) {
				if (char.IsLetterOrDigit(c))
					sb.Append(c);
				else
					sb.Append('-');
			}
			return sb.ToString();
		}

		static string BuildTemplate(string protection) {
			var body = new StringBuilder();
			if (protection == "combo" || protection == "combo jit") {
				body.AppendLine("    <protection id=\"rename\" />");
				body.AppendLine("    <protection id=\"constants\" />");
				body.AppendLine("    <protection id=\"ctrl flow\" />");
				body.AppendLine("    <protection id=\"ref proxy\" />");
				body.AppendLine("    <protection id=\"resources\" />");
				if (protection == "combo jit") {
					body.AppendLine("    <protection id=\"anti tamper\">");
					body.AppendLine("      <argument name=\"mode\" value=\"JIT\" />");
					body.AppendLine("    </protection>");
				}
				else {
					body.AppendLine("    <protection id=\"anti tamper\" />");
				}
			}
			else if (protection == "anti tamper jit") {
				body.AppendLine("    <protection id=\"anti tamper\">");
				body.AppendLine("      <argument name=\"mode\" value=\"JIT\" />");
				body.AppendLine("    </protection>");
			}
			else if (protection == "rename") {
				body.AppendLine("    <protection id=\"rename\" />");
			}
			else {
				body.AppendLine("    <protection id=\"" + protection.Replace("\"", "&quot;") + "\" />");
			}

			return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
			       "<project outputDir=\"out\" baseDir=\".\" seed=\"confuser-matrix-" + Slug(protection) + "\" xmlns=\"http://confuser.codeplex.com\">\n" +
			       "  <rule pattern=\"true\" preset=\"none\">\n" +
			       body +
			       "  </rule>\n" +
			       "</project>\n";
		}

		static ProcessResult RunProcess(string fileName, IReadOnlyList<string> args, string workingDir, int timeoutMs) {
			var result = new ProcessResult();
			var stdout = new StringBuilder();
			var stderr = new StringBuilder();
			var psi = new ProcessStartInfo {
				FileName = fileName,
				WorkingDirectory = workingDir,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8
			};
			foreach (var arg in args)
				psi.ArgumentList.Add(arg);

			using (var process = new Process { StartInfo = psi }) {
				process.OutputDataReceived += (sender, e) => {
					if (e.Data != null) {
						lock (stdout)
							stdout.AppendLine(e.Data);
					}
				};
				process.ErrorDataReceived += (sender, e) => {
					if (e.Data != null) {
						lock (stderr)
							stderr.AppendLine(e.Data);
					}
				};
				process.Start();
				process.BeginOutputReadLine();
				process.BeginErrorReadLine();

				if (!process.WaitForExit(timeoutMs)) {
					result.TimedOut = true;
					result.ExitCode = -1;
					try {
						process.Kill(true);
					}
					catch {
						// Process may have already exited.
					}
				}
				else {
					process.WaitForExit();
					result.ExitCode = process.ExitCode;
				}
			}

			lock (stdout)
				result.StdOut = stdout.ToString();
			lock (stderr)
				result.StdErr = stderr.ToString();
			return result;
		}

		static void CopyDirectory(string sourceDir, string destinationDir) {
			Directory.CreateDirectory(destinationDir);
			foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
				Directory.CreateDirectory(Path.Combine(destinationDir, Path.GetRelativePath(sourceDir, dir)));
			foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories)) {
				string target = Path.Combine(destinationDir, Path.GetRelativePath(sourceDir, file));
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				File.Copy(file, target, true);
			}
		}

		static string Normalize(string text) {
			return text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
		}

		static int CountLines(string text) {
			if (string.IsNullOrEmpty(text))
				return 0;
			return text.Split('\n').Length;
		}

		static string FirstDiff(string expected, string actual) {
			var expectedLines = expected.Split('\n');
			var actualLines = actual.Split('\n');
			int count = Math.Max(expectedLines.Length, actualLines.Length);
			for (int i = 0; i < count; i++) {
				string e = i < expectedLines.Length ? expectedLines[i] : "<missing>";
				string a = i < actualLines.Length ? actualLines[i] : "<missing>";
				if (!string.Equals(e, a, StringComparison.Ordinal))
					return "line " + (i + 1).ToString(CultureInfo.InvariantCulture) + ": expected '" + Truncate(e, 100) + "', got '" + Truncate(a, 100) + "'";
			}
			return "unknown diff";
		}

		static string ExtractError(string text) {
			if (string.IsNullOrEmpty(text))
				return "";
			var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
			var selected = new List<string>();
			foreach (var line in lines) {
				if (line.Contains("Exception:") || line.Contains("[ERROR]")) {
					var trimmed = line.Trim();
					if (!selected.Contains(trimmed))
						selected.Add(trimmed);
				}
				if (selected.Count >= 3)
					break;
			}
			if (selected.Count == 0)
				return Tail(text);
			return string.Join(" | ", selected.ToArray());
		}

		static string Tail(string text) {
			if (string.IsNullOrEmpty(text))
				return "";
			text = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
			if (text.Length > 600)
				text = text.Substring(text.Length - 600);
			return Truncate(text, 600).Replace("\n", " | ");
		}

		static string Truncate(string text, int max) {
			if (text == null)
				return "";
			if (text.Length <= max)
				return text;
			return text.Substring(0, max) + "...";
		}

		static void TryDeleteDirectory(string dir) {
			for (int attempt = 0; attempt < 3; attempt++) {
				try {
					if (Directory.Exists(dir))
						Directory.Delete(dir, true);
					return;
				}
				catch {
					System.Threading.Thread.Sleep(250);
				}
			}
		}
	}

	internal sealed class SampleDef {
		public string AppType;
		public string Framework;
		public string BuildTfm;
		public string ProjectPath;
		public string ExeName;
		public string DllName;
		public string ModuleToProtect;
		public bool IsModern;

		public static SampleDef Get(string repoRoot, string appType, string framework) {
			string samples = Path.Combine(repoRoot, "UnitTest", "Samples");
			bool modern = framework == "net8.0" || framework == "net10.0";
			switch (appType) {
				case "cli":
					return new SampleDef {
						AppType = appType,
						Framework = framework,
						IsModern = modern,
						BuildTfm = framework,
						ProjectPath = Path.Combine(samples, "MatrixCli", "MatrixCli.csproj"),
						ExeName = "MatrixCli.exe",
						DllName = "MatrixCli.dll",
						ModuleToProtect = modern ? "MatrixCli.dll" : "MatrixCli.exe"
					};
				case "dll":
					return new SampleDef {
						AppType = appType,
						Framework = framework,
						IsModern = modern,
						BuildTfm = framework,
						ProjectPath = Path.Combine(samples, "MatrixLibHost", "MatrixLibHost.csproj"),
						ExeName = "MatrixLibHost.exe",
						DllName = "MatrixLibHost.dll",
						ModuleToProtect = "MatrixLib.dll"
					};
				case "wpf": {
					string tfm = modern ? framework + "-windows" : framework;
					return new SampleDef {
						AppType = appType,
						Framework = framework,
						IsModern = modern,
						BuildTfm = tfm,
						ProjectPath = Path.Combine(samples, "MatrixWpf", "MatrixWpf.csproj"),
						ExeName = "MatrixWpf.exe",
						DllName = "MatrixWpf.dll",
						ModuleToProtect = modern ? "MatrixWpf.dll" : "MatrixWpf.exe"
					};
				}
				case "netstandard":
					return new SampleDef {
						AppType = appType,
						Framework = framework,
						IsModern = modern,
						BuildTfm = framework,
						ProjectPath = Path.Combine(samples, "MatrixNetStandardHost", "MatrixNetStandardHost.csproj"),
						ExeName = "MatrixNetStandardHost.exe",
						DllName = "MatrixNetStandardHost.dll",
						ModuleToProtect = "MatrixLib.dll"
					};
				default:
					throw new ArgumentException("Unknown app type: " + appType);
			}
		}
	}

	internal sealed class Baseline {
		public bool Ok;
		public string Dir;
		public SampleDef Def;
		public string StdOut;
		public string Error;

		public static Baseline Fail(string error) {
			return new Baseline { Ok = false, Error = error };
		}
	}

	internal sealed class Scenario {
		public string AppType;
		public string Framework;
		public string Protection;
		public Baseline Baseline;
	}

	internal sealed class ScenarioResult {
		public string AppType;
		public string Framework;
		public string Protection;
		public bool Passed;
		public string Reason;
	}

	internal sealed class ProcessResult {
		public bool TimedOut;
		public int ExitCode;
		public string StdOut;
		public string StdErr;
	}
}
