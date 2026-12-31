using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Xml;
using Confuser.Core;
using Confuser.Core.Project;
using NDesk.Options;

namespace Confuser.CLI {
	internal class Program {
		static int Main(string[] args) {
			ConsoleColor original = Console.ForegroundColor;
			Console.ForegroundColor = ConsoleColor.White;
			string originalTitle = Console.Title;
			Console.Title = "Neo-ConfuserEx";
			try {
				bool noPause = false;
				bool debug = false;
				bool? enableAnalysisOverride = null;
				bool? enableOptimizationOverride = null;
				ProtectionPreset? optimizationPreset = null;
				string outDir = null;
				List<string> probePaths = new List<string>();
				List<string> plugins = new List<string>();
				var p = new OptionSet {
					{
						"n|nopause", "no pause after finishing protection.",
						value => { noPause = (value != null); }
					}, {
						"o|out=", "specifies output directory.",
						value => { outDir = value; }
					}, {
						"probe=", "specifies probe directory.",
						value => { probePaths.Add(value); }
					}, {
						"plugin=", "specifies plugin path.",
						value => { plugins.Add(value); }
					}, {
						"debug", "specifies debug symbol generation.",
						value => { debug = (value != null); }
					}, {
						"no-analysis", "disables the static analysis pass before protection.",
						value => { enableAnalysisOverride = false; }
					}, {
						"optimize", "enables automatic preset-based protection optimization.",
						value => { enableOptimizationOverride = true; }
					}, {
						"optimize-preset=", "optimization preset (minimum|normal|aggressive|maximum) and enables optimization.",
						value => {
							ProtectionPreset parsed;
							if (!Enum.TryParse(value, true, out parsed) || parsed == ProtectionPreset.None)
								throw new ArgumentException("Invalid optimization preset: " + value);
							optimizationPreset = parsed;
							enableOptimizationOverride = true;
						}
					}
				};

				List<string> files;
				try {
					files = p.Parse(args);
					if (files.Count == 0)
						throw new ArgumentException("No input files specified.");
				}
				catch (Exception ex) {
					Console.Write("ConfuserEx.CLI: ");
					Console.WriteLine(ex.Message);
					PrintUsage();
					return -1;
				}

				var parameters = new ConfuserParameters();

				if (files.Count == 1 && IsProjectFile(files[0])) {
					var proj = new ConfuserProject();
					try {
						proj = LoadProjectFile(files[0]);
						if (!string.IsNullOrEmpty(proj.BaseDirectory))
							proj.BaseDirectory = Path.Combine(Path.GetDirectoryName(files[0]), proj.BaseDirectory);
					}
					catch (Exception ex) {
						WriteLineWithColor(ConsoleColor.Red, "Failed to load project:");
						WriteLineWithColor(ConsoleColor.Red, ex.ToString());
						return -1;
					}

					parameters.Project = proj;
				}
				else {
					if (string.IsNullOrEmpty(outDir)) {
						Console.WriteLine("ConfuserEx.CLI: No output directory specified.");
						PrintUsage();
						return -1;
					}

					var proj = new ConfuserProject();

					if (IsProjectFile(files[files.Count - 1])) {
						var templateProj = LoadProjectFile(files[files.Count - 1]);
						files.RemoveAt(files.Count - 1);

						foreach (var rule in templateProj.Rules)
							proj.Rules.Add(rule);
						// Propagate seed from template for deterministic reproducibility
						proj.Seed = templateProj.Seed;
						proj.Debug = templateProj.Debug;
						// Propagate plugin paths so project-embedded plugins are loaded
						foreach (var pluginPath in templateProj.PluginPaths)
							proj.PluginPaths.Add(pluginPath);
						if (templateProj.Analysis != null)
							proj.Analysis = templateProj.Analysis.Clone();
					}

					// Generate a ConfuserProject for input modules
					// Assuming first file = main module
					foreach (var input in files)
						proj.Add(new ProjectModule { Path = input });

					proj.BaseDirectory = Path.GetDirectoryName(files[0]);
					proj.OutputDirectory = outDir;
					foreach (var path in probePaths)
						proj.ProbePaths.Add(path);
					foreach (var path in plugins)
						proj.PluginPaths.Add(path);
					proj.Debug = debug;
					parameters.Project = proj;
				}

				ProjectAnalysisSettings projectAnalysis = parameters.Project != null && parameters.Project.Analysis != null
					? parameters.Project.Analysis
					: new ProjectAnalysisSettings();
				parameters.EnableAnalysis = enableAnalysisOverride ?? projectAnalysis.Enabled;
				parameters.EnableOptimization = enableOptimizationOverride ?? projectAnalysis.Optimize;
				parameters.OptimizationPreset = optimizationPreset ?? projectAnalysis.Preset;
				parameters.AnalysisWeights = projectAnalysis.Weights;
				parameters.AnalysisBudget = projectAnalysis.Budget;
				int retVal = RunProject(parameters);

				if (NeedPause() && !noPause) {
					Console.WriteLine("Press any key to continue...");
					Console.ReadKey(true);
				}

				return retVal;
			}
			finally {
				Console.ForegroundColor = original;
				Console.Title = originalTitle;
			}
		}

		static bool IsProjectFile(string path) {
			if (string.IsNullOrEmpty(path))
				return false;
			if (string.Equals(Path.GetExtension(path), ".crproj", StringComparison.OrdinalIgnoreCase))
				return true;
			return ConfuserProjectJson.IsJsonProject(path);
		}

		static ConfuserProject LoadProjectFile(string path) {
			if (ConfuserProjectJson.IsJsonProject(path))
				return ConfuserProjectJson.Load(path);

			var proj = new ConfuserProject();
			var xmlDoc = new XmlDocument();
			xmlDoc.Load(path);
			proj.Load(xmlDoc);
			return proj;
		}

		static int RunProject(ConfuserParameters parameters) {
			var logger = new ConsoleLogger();
			parameters.Logger = logger;

			Console.Title = "ConfuserEx - Running...";
			ConfuserEngine.Run(parameters).Wait();

			return logger.ReturnValue;
		}

		static bool NeedPause() {
			return Debugger.IsAttached || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PROMPT"));
		}

		static void PrintUsage() {
			WriteLine("Usage:");
			WriteLine("Confuser.CLI -n|noPause <project configuration (.crproj|.json)>");
			WriteLine("Confuser.CLI -n|noPause -o|out=<output directory> <modules> [template.crproj|.json]");
			WriteLine("    -n|noPause : no pause after finishing protection.");
			WriteLine("    -o|out     : specifies output directory.");
			WriteLine("    -probe     : specifies probe directory.");
			WriteLine("    -plugin    : specifies plugin path.");
			WriteLine("    -debug     : specifies debug symbol generation.");
			WriteLine("    -no-analysis : disables the static analysis pass before protection.");
			WriteLine("    -optimize : enables automatic preset-based protection optimization.");
			WriteLine("    -optimize-preset=... : optimization preset (minimum|normal|aggressive|maximum).");
		}

		static void WriteLineWithColor(ConsoleColor color, string txt) {
			ConsoleColor original = Console.ForegroundColor;
			Console.ForegroundColor = color;
			Console.WriteLine(txt);
			Console.ForegroundColor = original;
		}

		static void WriteLine(string txt) {
			Console.WriteLine(txt);
		}

		static void WriteLine() {
			Console.WriteLine();
		}

		class ConsoleLogger : ILogger {
			readonly DateTime begin;

			public ConsoleLogger() {
				begin = DateTime.Now;
			}

			public int ReturnValue { get; private set; }

			public void Debug(string msg) {
				WriteLineWithColor(ConsoleColor.Gray, "[DEBUG] " + msg);
			}

			public void DebugFormat(string format, params object[] args) {
				WriteLineWithColor(ConsoleColor.Gray, "[DEBUG] " + string.Format(format, args));
			}

			public void Info(string msg) {
				WriteLineWithColor(ConsoleColor.White, " [INFO] " + msg);
			}

			public void InfoFormat(string format, params object[] args) {
				WriteLineWithColor(ConsoleColor.White, " [INFO] " + string.Format(format, args));
			}

			public void Warn(string msg) {
				WriteLineWithColor(ConsoleColor.Yellow, " [WARN] " + msg);
			}

			public void WarnFormat(string format, params object[] args) {
				WriteLineWithColor(ConsoleColor.Yellow, " [WARN] " + string.Format(format, args));
			}

			public void WarnException(string msg, Exception ex) {
				WriteLineWithColor(ConsoleColor.Yellow, " [WARN] " + msg);
				WriteLineWithColor(ConsoleColor.Yellow, "Exception: " + ex);
			}

			public void Error(string msg) {
				WriteLineWithColor(ConsoleColor.Red, "[ERROR] " + msg);
			}

			public void ErrorFormat(string format, params object[] args) {
				WriteLineWithColor(ConsoleColor.Red, "[ERROR] " + string.Format(format, args));
			}

			public void ErrorException(string msg, Exception ex) {
				WriteLineWithColor(ConsoleColor.Red, "[ERROR] " + msg);
				WriteLineWithColor(ConsoleColor.Red, "Exception: " + ex);
			}

			public void Progress(int progress, int overall) { }

			public void EndProgress() { }

			public void Finish(bool successful) {
				DateTime now = DateTime.Now;
				string timeString = string.Format(
					"at {0}, {1}:{2:d2} elapsed.",
					now.ToShortTimeString(),
					(int)now.Subtract(begin).TotalMinutes,
					now.Subtract(begin).Seconds);
				if (successful) {
					Console.Title = "ConfuserEx - Success";
					WriteLineWithColor(ConsoleColor.Green, "Finished " + timeString);
					ReturnValue = 0;
				}
				else {
					Console.Title = "ConfuserEx - Fail";
					WriteLineWithColor(ConsoleColor.Red, "Failed " + timeString);
					ReturnValue = 1;
				}
			}
		}
	}
}