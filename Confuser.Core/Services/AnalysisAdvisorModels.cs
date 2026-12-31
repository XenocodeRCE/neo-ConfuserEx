using System.Collections.Generic;

namespace Confuser.Core.Services {
	/// <summary>
	///     User optimization weights used to compute the protection utility score.
	/// </summary>
	public sealed class AnalysisWeights {
		/// <summary>Initializes default weights.</summary>
		public AnalysisWeights() {
			Protection = 0.45;
			Compatibility = 0.30;
			RuntimePerformance = 0.15;
			OutputSize = 0.05;
			BuildTime = 0.05;
		}

		/// <summary>Gets or sets the security benefit weight.</summary>
		public double Protection { get; set; }

		/// <summary>Gets or sets the compatibility risk weight.</summary>
		public double Compatibility { get; set; }

		/// <summary>Gets or sets the runtime performance weight.</summary>
		public double RuntimePerformance { get; set; }

		/// <summary>Gets or sets the output size weight.</summary>
		public double OutputSize { get; set; }

		/// <summary>Gets or sets the build time weight.</summary>
		public double BuildTime { get; set; }
	}

	/// <summary>
	///     Recommendation for one protection on one method (or on the module when
	///     <see cref="Method" /> is <c>null</c>).
	/// </summary>
	public sealed class ProtectionAdvice {
		/// <summary>Gets the analyzed method, or <c>null</c> for module-level advice.</summary>
		public MethodAnalysis Method { get; internal set; }

		/// <summary>Gets the protection identifier.</summary>
		public string ProtectionId { get; internal set; }

		/// <summary>Gets the underlying cost estimate.</summary>
		public ProtectionCostEstimate Estimate { get; internal set; }

		/// <summary>
		///     Gets the normalized utility score in the range -1 to 1. Positive values mean
		///     the protection is predicted to be beneficial under the configured weights.
		/// </summary>
		public double UtilityScore { get; internal set; }

		/// <summary>Gets whether the protection is recommended for this target.</summary>
		public bool Recommended { get; internal set; }

		/// <summary>Gets a short human readable recommendation.</summary>
		public string Recommendation { get; internal set; }
	}

	/// <summary>
	///     Advisor output for a protection plan.
	/// </summary>
	public sealed class ProtectionAdviceReport {
		/// <summary>Gets the analyzed module.</summary>
		public ModuleAnalysis Module { get; internal set; }

		/// <summary>Gets the evaluated plan.</summary>
		public ProtectionPlan Plan { get; internal set; }

		/// <summary>Gets the plan cost report used as input.</summary>
		public ProtectionPlanReport PlanReport { get; internal set; }

		/// <summary>Gets the budget evaluation when a budget was supplied.</summary>
		public BudgetEvaluation BudgetEvaluation { get; internal set; }

		/// <summary>Gets the weights used for the utility score.</summary>
		public AnalysisWeights Weights { get; internal set; }

		/// <summary>Gets module-level advice for each protection.</summary>
		public IList<ProtectionAdvice> ModuleAdvice { get; internal set; }

		/// <summary>Gets method-level advice for each method/protection pair.</summary>
		public IList<ProtectionAdvice> MethodAdvice { get; internal set; }

		/// <summary>Gets the average utility score across method/protection advice.</summary>
		public double AverageUtilityScore { get; internal set; }
	}
}
