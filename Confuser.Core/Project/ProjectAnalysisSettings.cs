using Confuser.Core.Services;

namespace Confuser.Core.Project {
	/// <summary>
	///     Analysis and optimization settings attached to a Confuser project.
	///     Serialized by the JSON project format; XML projects use the CLI flags/defaults.
	/// </summary>
	public class ProjectAnalysisSettings {
		/// <summary>Gets or sets whether the static analysis pass runs before protection.</summary>
		public bool Enabled { get; set; }

		/// <summary>Gets or sets whether the preset optimizer applies per-method decisions.</summary>
		public bool Optimize { get; set; }

		/// <summary>Gets or sets the explicit optimization preset, or <c>null</c> to infer it.</summary>
		public ProtectionPreset? Preset { get; set; }

		/// <summary>Gets or sets custom utility weights, or <c>null</c> to use preset defaults.</summary>
		public AnalysisWeights Weights { get; set; }

		/// <summary>Gets or sets release budgets, or <c>null</c> when no budget is enforced.</summary>
		public AnalysisBudget Budget { get; set; }

		/// <summary>Initializes default analysis settings (analysis enabled, optimization off).</summary>
		public ProjectAnalysisSettings() {
			Enabled = true;
			Optimize = false;
		}

		/// <summary>Creates a deep copy of the settings.</summary>
		public ProjectAnalysisSettings Clone() {
			var copy = new ProjectAnalysisSettings {
				Enabled = Enabled,
				Optimize = Optimize,
				Preset = Preset
			};
			if (Weights != null) {
				copy.Weights = new AnalysisWeights {
					Protection = Weights.Protection,
					Compatibility = Weights.Compatibility,
					RuntimePerformance = Weights.RuntimePerformance,
					OutputSize = Weights.OutputSize,
					BuildTime = Weights.BuildTime
				};
			}
			if (Budget != null) {
				copy.Budget = new AnalysisBudget {
					MaximumOutputGrowthPercent = Budget.MaximumOutputGrowthPercent,
					MaximumPredictedStartupCostPercent = Budget.MaximumPredictedStartupCostPercent,
					MaximumHighRiskMethods = Budget.MaximumHighRiskMethods,
					MinimumRenameCoveragePercent = Budget.MinimumRenameCoveragePercent,
					MinimumConfidence = Budget.MinimumConfidence,
					HighRiskThreshold = Budget.HighRiskThreshold
				};
			}
			return copy;
		}
	}
}
