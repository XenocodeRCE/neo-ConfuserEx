using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Confuser.Core.Services;

namespace Confuser.Core.Project {
	/// <summary>
	///     Loads and saves Confuser projects in the JSON format. The JSON format maps to the
	///     same <see cref="ConfuserProject" /> model as the legacy XML <c>.crproj</c> format and
	///     additionally supports the <c>analysis</c> settings (optimization, weights, budgets).
	/// </summary>
	public static class ConfuserProjectJson {
		/// <summary>
		///     Determines whether the path points to a JSON project file.
		/// </summary>
		public static bool IsJsonProject(string path) {
			if (string.IsNullOrEmpty(path))
				return false;
			string extension = Path.GetExtension(path);
			return string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase) ||
			       string.Equals(extension, ".crjson", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		///     Loads a JSON project file.
		/// </summary>
		public static ConfuserProject Load(string path) {
			if (path == null)
				throw new ArgumentNullException("path");
			try {
				return Parse(File.ReadAllText(path));
			}
			catch (JsonParseException ex) {
				throw new ProjectFormatException("Invalid JSON project '" + path + "': " + ex.Message, ex);
			}
		}

		/// <summary>
		///     Saves a project as JSON.
		/// </summary>
		public static void Save(string path, ConfuserProject project, bool indented = true) {
			if (path == null)
				throw new ArgumentNullException("path");
			if (project == null)
				throw new ArgumentNullException("project");
			File.WriteAllText(path, ToJson(project, indented), new UTF8Encoding(false));
		}

		/// <summary>
		///     Parses a project from a JSON string.
		/// </summary>
		public static ConfuserProject Parse(string json) {
			JsonValue root = JsonValue.Parse(json);
			if (root.Kind != JsonKind.Object)
				throw new ProjectFormatException("Project JSON root must be an object.");

			var project = new ConfuserProject {
				Seed = GetOptionalString(root, "seed", null),
				Debug = GetOptionalBool(root, "debug", false),
				OutputDirectory = GetOptionalString(root, "outputDir", "output"),
				BaseDirectory = GetOptionalString(root, "baseDir", "."),
				Packer = ParsePacker(root.Get("packer")),
				Analysis = ParseAnalysis(root.Get("analysis"))
			};

			AddStringArray(project.ProbePaths, root.Get("probePaths"), "probePaths");
			AddStringArray(project.PluginPaths, root.Get("pluginPaths"), "pluginPaths");

			JsonValue rules = root.Get("rules");
			if (rules != null && !rules.IsNull) {
				if (rules.Kind != JsonKind.Array)
					throw new ProjectFormatException("'rules' must be an array.");
				foreach (JsonValue rule in rules.Items) {
					if (rule.Kind != JsonKind.Object)
						throw new ProjectFormatException("Each rule must be an object.");
					project.Rules.Add(ParseRule(rule));
				}
			}

			JsonValue modules = root.Get("modules");
			if (modules != null && !modules.IsNull) {
				if (modules.Kind != JsonKind.Array)
					throw new ProjectFormatException("'modules' must be an array.");
				foreach (JsonValue module in modules.Items) {
					if (module.Kind != JsonKind.Object)
						throw new ProjectFormatException("Each module must be an object.");
					project.Add(ParseModule(module));
				}
			}

			return project;
		}

		/// <summary>
		///     Serializes a project to JSON.
		/// </summary>
		public static string ToJson(ConfuserProject project, bool indented = true) {
			if (project == null)
				throw new ArgumentNullException("project");

			JsonValue root = JsonValue.NewObject();
			if (project.Seed != null)
				root.Add("seed", JsonValue.From(project.Seed));
			root.Add("debug", JsonValue.From(project.Debug));
			root.Add("outputDir", JsonValue.From(project.OutputDirectory ?? "output"));
			root.Add("baseDir", JsonValue.From(project.BaseDirectory ?? "."));
			root.Add("probePaths", ToJsonStringArray(project.ProbePaths));
			root.Add("pluginPaths", ToJsonStringArray(project.PluginPaths));
			if (project.Packer != null)
				root.Add("packer", ToJsonSettingItem(project.Packer));

			JsonValue rules = JsonValue.NewArray();
			foreach (Rule rule in project.Rules)
				rules.Add(ToJsonRule(rule));
			root.Add("rules", rules);

			JsonValue modules = JsonValue.NewArray();
			foreach (ProjectModule module in project)
				modules.Add(ToJsonModule(module));
			root.Add("modules", modules);

			root.Add("analysis", ToJsonAnalysis(project.Analysis ?? new ProjectAnalysisSettings()));
			return root.ToJson(indented);
		}

		static Rule ParseRule(JsonValue value) {
			var rule = new Rule {
				Pattern = GetOptionalString(value, "pattern", "true"),
				Preset = ParsePreset(GetOptionalString(value, "preset", null)),
				Inherit = GetOptionalBool(value, "inherit", true)
			};

			JsonValue protections = value.Get("protections");
			if (protections == null || protections.IsNull)
				protections = value.Get("items");
			if (protections != null && !protections.IsNull) {
				if (protections.Kind != JsonKind.Array)
					throw new ProjectFormatException("'protections' must be an array.");
				foreach (JsonValue item in protections.Items)
					rule.Add(ParseSettingItem<Protection>(item, "protection"));
			}
			return rule;
		}

		static ProjectModule ParseModule(JsonValue value) {
			string path = GetRequiredString(value, "path", "module");
			var module = new ProjectModule {
				Path = path,
				IsExternal = GetOptionalBool(value, "external", false),
				SNKeyPath = GetOptionalString(value, "snKey", null),
				SNKeyPassword = GetOptionalString(value, "snKeyPassword", null)
			};

			JsonValue rules = value.Get("rules");
			if (rules != null && !rules.IsNull) {
				if (rules.Kind != JsonKind.Array)
					throw new ProjectFormatException("'rules' of module '" + path + "' must be an array.");
				foreach (JsonValue rule in rules.Items) {
					if (rule.Kind != JsonKind.Object)
						throw new ProjectFormatException("Each rule must be an object.");
					module.Rules.Add(ParseRule(rule));
				}
			}
			return module;
		}

		static SettingItem<Packer> ParsePacker(JsonValue value) {
			if (value == null || value.IsNull)
				return null;
			return ParseSettingItem<Packer>(value, "packer");
		}

		static SettingItem<T> ParseSettingItem<T>(JsonValue value, string kind) {
			if (value == null || value.Kind != JsonKind.Object)
				throw new ProjectFormatException("Each " + kind + " must be an object.");

			string id = GetRequiredString(value, "id", kind);
			string actionText = GetOptionalString(value, "action", "add");
			SettingItemAction action;
			if (!Enum.TryParse(actionText, true, out action))
				throw new ProjectFormatException("Invalid " + kind + " action '" + actionText + "'.");

			var item = new SettingItem<T>(id, action);
			JsonValue arguments = value.Get("arguments");
			if (arguments != null && !arguments.IsNull) {
				if (arguments.Kind != JsonKind.Object)
					throw new ProjectFormatException("'arguments' of " + kind + " '" + id + "' must be an object.");
				foreach (KeyValuePair<string, JsonValue> argument in arguments.Properties) {
					if (argument.Value.Kind == JsonKind.Object || argument.Value.Kind == JsonKind.Array)
						throw new ProjectFormatException("Argument '" + argument.Key + "' of " + kind + " '" + id + "' must be a scalar value.");
					item.Add(argument.Key, argument.Value.AsString(string.Empty));
				}
			}
			return item;
		}

		static ProjectAnalysisSettings ParseAnalysis(JsonValue value) {
			var settings = new ProjectAnalysisSettings();
			if (value == null || value.IsNull)
				return settings;
			if (value.Kind != JsonKind.Object)
				throw new ProjectFormatException("'analysis' must be an object.");

			settings.Enabled = GetOptionalBool(value, "enabled", true);
			settings.Optimize = GetOptionalBool(value, "optimize", false);

			string presetText = GetOptionalString(value, "preset", null);
			if (!string.IsNullOrEmpty(presetText)) {
				ProtectionPreset preset = ParsePreset(presetText);
				settings.Preset = preset == ProtectionPreset.None ? (ProtectionPreset?)null : preset;
			}

			JsonValue weightsValue = value.Get("weights");
			if (weightsValue != null && !weightsValue.IsNull) {
				if (weightsValue.Kind != JsonKind.Object)
					throw new ProjectFormatException("'analysis.weights' must be an object.");
				var weights = new AnalysisWeights();
				weights.Protection = GetOptionalDouble(weightsValue, "protection", weights.Protection);
				weights.Compatibility = GetOptionalDouble(weightsValue, "compatibility", weights.Compatibility);
				weights.RuntimePerformance = GetOptionalDouble(weightsValue, "runtimePerformance", weights.RuntimePerformance);
				weights.OutputSize = GetOptionalDouble(weightsValue, "outputSize", weights.OutputSize);
				weights.BuildTime = GetOptionalDouble(weightsValue, "buildTime", weights.BuildTime);
				settings.Weights = weights;
			}

			JsonValue budgetValue = value.Get("budgets");
			if (budgetValue == null || budgetValue.IsNull)
				budgetValue = value.Get("budget");
			if (budgetValue != null && !budgetValue.IsNull) {
				if (budgetValue.Kind != JsonKind.Object)
					throw new ProjectFormatException("'analysis.budgets' must be an object.");
				var budget = new AnalysisBudget();
				double? maxGrowth = GetOptionalNullableDouble(budgetValue, "maximumOutputGrowthPercent");
				if (maxGrowth.HasValue) budget.MaximumOutputGrowthPercent = maxGrowth;
				double? maxStartup = GetOptionalNullableDouble(budgetValue, "maximumPredictedStartupCostPercent");
				if (maxStartup.HasValue) budget.MaximumPredictedStartupCostPercent = maxStartup;
				double? maxRisk = GetOptionalNullableDouble(budgetValue, "maximumHighRiskMethods");
				if (maxRisk.HasValue) budget.MaximumHighRiskMethods = (int)Math.Round(maxRisk.Value);
				double? minRename = GetOptionalNullableDouble(budgetValue, "minimumRenameCoveragePercent");
				if (minRename.HasValue) budget.MinimumRenameCoveragePercent = minRename;
				double? threshold = GetOptionalNullableDouble(budgetValue, "highRiskThreshold");
				if (threshold.HasValue) budget.HighRiskThreshold = (int)Math.Round(threshold.Value);
				string confidenceText = GetOptionalString(budgetValue, "minimumConfidence", null);
				if (!string.IsNullOrEmpty(confidenceText)) {
					ConfidenceLevel confidence;
					if (!Enum.TryParse(confidenceText, true, out confidence))
						throw new ProjectFormatException("Invalid confidence level '" + confidenceText + "'.");
					budget.MinimumConfidence = confidence;
				}
				settings.Budget = budget;
			}

			return settings;
		}

		static JsonValue ToJsonRule(Rule rule) {
			JsonValue value = JsonValue.NewObject();
			value.Add("pattern", JsonValue.From(rule.Pattern ?? "true"));
			if (rule.Preset != ProtectionPreset.None)
				value.Add("preset", JsonValue.From(rule.Preset.ToString().ToLowerInvariant()));
			value.Add("inherit", JsonValue.From(rule.Inherit));

			JsonValue protections = JsonValue.NewArray();
			foreach (SettingItem<Protection> item in rule)
				protections.Add(ToJsonSettingItem(item));
			value.Add("protections", protections);
			return value;
		}

		static JsonValue ToJsonModule(ProjectModule module) {
			JsonValue value = JsonValue.NewObject();
			value.Add("path", JsonValue.From(module.Path ?? string.Empty));
			if (module.IsExternal)
				value.Add("external", JsonValue.From(true));
			if (!string.IsNullOrEmpty(module.SNKeyPath))
				value.Add("snKey", JsonValue.From(module.SNKeyPath));
			if (!string.IsNullOrEmpty(module.SNKeyPassword))
				value.Add("snKeyPassword", JsonValue.From(module.SNKeyPassword));

			JsonValue rules = JsonValue.NewArray();
			foreach (Rule rule in module.Rules)
				rules.Add(ToJsonRule(rule));
			if (module.Rules.Count > 0)
				value.Add("rules", rules);
			return value;
		}

		static JsonValue ToJsonSettingItem<T>(SettingItem<T> item) {
			JsonValue value = JsonValue.NewObject();
			value.Add("id", JsonValue.From(item.Id ?? string.Empty));
			if (item.Action != SettingItemAction.Add)
				value.Add("action", JsonValue.From(item.Action.ToString().ToLowerInvariant()));
			if (item.Count > 0) {
				JsonValue arguments = JsonValue.NewObject();
				foreach (KeyValuePair<string, string> argument in item)
					arguments.Add(argument.Key, JsonValue.From(argument.Value ?? string.Empty));
				value.Add("arguments", arguments);
			}
			return value;
		}

		static JsonValue ToJsonAnalysis(ProjectAnalysisSettings settings) {
			JsonValue value = JsonValue.NewObject();
			value.Add("enabled", JsonValue.From(settings.Enabled));
			value.Add("optimize", JsonValue.From(settings.Optimize));
			if (settings.Preset.HasValue)
				value.Add("preset", JsonValue.From(settings.Preset.Value.ToString().ToLowerInvariant()));

			if (settings.Weights != null) {
				JsonValue weights = JsonValue.NewObject();
				weights.Add("protection", JsonValue.From(settings.Weights.Protection));
				weights.Add("compatibility", JsonValue.From(settings.Weights.Compatibility));
				weights.Add("runtimePerformance", JsonValue.From(settings.Weights.RuntimePerformance));
				weights.Add("outputSize", JsonValue.From(settings.Weights.OutputSize));
				weights.Add("buildTime", JsonValue.From(settings.Weights.BuildTime));
				value.Add("weights", weights);
			}

			if (settings.Budget != null) {
				JsonValue budget = JsonValue.NewObject();
				if (settings.Budget.MaximumOutputGrowthPercent.HasValue)
					budget.Add("maximumOutputGrowthPercent", JsonValue.From(settings.Budget.MaximumOutputGrowthPercent.Value));
				if (settings.Budget.MaximumPredictedStartupCostPercent.HasValue)
					budget.Add("maximumPredictedStartupCostPercent", JsonValue.From(settings.Budget.MaximumPredictedStartupCostPercent.Value));
				if (settings.Budget.MaximumHighRiskMethods.HasValue)
					budget.Add("maximumHighRiskMethods", JsonValue.From(settings.Budget.MaximumHighRiskMethods.Value));
				if (settings.Budget.MinimumRenameCoveragePercent.HasValue)
					budget.Add("minimumRenameCoveragePercent", JsonValue.From(settings.Budget.MinimumRenameCoveragePercent.Value));
				if (settings.Budget.MinimumConfidence.HasValue)
					budget.Add("minimumConfidence", JsonValue.From(settings.Budget.MinimumConfidence.Value.ToString().ToLowerInvariant()));
				if (settings.Budget.HighRiskThreshold != 60)
					budget.Add("highRiskThreshold", JsonValue.From(settings.Budget.HighRiskThreshold));
				value.Add("budgets", budget);
			}
			return value;
		}

		static JsonValue ToJsonStringArray(IEnumerable<string> items) {
			JsonValue array = JsonValue.NewArray();
			if (items != null) {
				foreach (string item in items) {
					if (item != null)
						array.Add(JsonValue.From(item));
				}
			}
			return array;
		}

		static void AddStringArray(IList<string> target, JsonValue value, string propertyName) {
			if (value == null || value.IsNull)
				return;
			if (value.Kind != JsonKind.Array)
				throw new ProjectFormatException("'" + propertyName + "' must be an array.");
			foreach (JsonValue item in value.Items) {
				if (item.Kind != JsonKind.String)
					throw new ProjectFormatException("'" + propertyName + "' entries must be strings.");
				target.Add(item.AsString());
			}
		}

		static ProtectionPreset ParsePreset(string value) {
			if (string.IsNullOrEmpty(value))
				return ProtectionPreset.None;
			ProtectionPreset preset;
			if (!Enum.TryParse(value, true, out preset))
				throw new ProjectFormatException("Invalid preset '" + value + "'.");
			return preset;
		}

		static string GetRequiredString(JsonValue obj, string name, string kind) {
			string value = GetOptionalString(obj, name, null);
			if (value == null)
				throw new ProjectFormatException("The " + kind + " is missing required property '" + name + "'.");
			return value;
		}

		static string GetOptionalString(JsonValue obj, string name, string defaultValue) {
			JsonValue value = obj.Get(name);
			if (value == null || value.IsNull)
				return defaultValue;
			if (value.Kind != JsonKind.String)
				throw new ProjectFormatException("Property '" + name + "' must be a string.");
			return value.AsString();
		}

		static bool GetOptionalBool(JsonValue obj, string name, bool defaultValue) {
			JsonValue value = obj.Get(name);
			if (value == null || value.IsNull)
				return defaultValue;
			if (value.Kind != JsonKind.Boolean)
				throw new ProjectFormatException("Property '" + name + "' must be a boolean.");
			return value.AsBool();
		}

		static double GetOptionalDouble(JsonValue obj, string name, double defaultValue) {
			JsonValue value = obj.Get(name);
			if (value == null || value.IsNull)
				return defaultValue;
			if (value.Kind != JsonKind.Number)
				throw new ProjectFormatException("Property '" + name + "' must be a number.");
			return value.AsDouble();
		}

		static double? GetOptionalNullableDouble(JsonValue obj, string name) {
			JsonValue value = obj.Get(name);
			if (value == null || value.IsNull)
				return null;
			if (value.Kind != JsonKind.Number)
				throw new ProjectFormatException("Property '" + name + "' must be a number.");
			return value.AsDouble();
		}
	}

	/// <summary>
	///     Thrown when a project file is malformed.
	/// </summary>
	public class ProjectFormatException : Exception {
		/// <summary>Initializes a new project format exception.</summary>
		public ProjectFormatException(string message) : base(message) { }

		/// <summary>Initializes a new project format exception.</summary>
		public ProjectFormatException(string message, Exception innerException) : base(message, innerException) { }
	}
}
