using System.Collections.Generic;

namespace Confuser.Core.Services {
	/// <summary>
	///     Action decided by the preset optimizer for one protection on one method.
	/// </summary>
	public enum ProtectionOptimizationAction {
		/// <summary>Keep the protection as configured.</summary>
		Keep = 0,
		/// <summary>Reduce a tuning parameter such as control-flow intensity.</summary>
		LowerIntensity = 1,
		/// <summary>Exclude the protection on the method.</summary>
		Exclude = 2
	}

	/// <summary>
	///     Optimization policy derived from a Confuser preset.
	/// </summary>
	public sealed class ProtectionOptimizationPolicy {
		/// <summary>Gets the preset this policy was built from.</summary>
		public ProtectionPreset Preset { get; internal set; }

		/// <summary>Gets the utility weights used by the policy.</summary>
		public AnalysisWeights Weights { get; internal set; }

		/// <summary>Gets the minimum utility below which a protection is excluded.</summary>
		public double MinimumUtility { get; internal set; }

		/// <summary>Gets the compatibility risk score at which a protection is excluded.</summary>
		public int CompatibilityRiskLimit { get; internal set; }

		/// <summary>Gets the runtime risk score at which a hot method is relaxed or excluded.</summary>
		public int RuntimeRiskLimit { get; internal set; }

		/// <summary>Gets the control-flow intensity suggested for hot or risky methods.</summary>
		public int RelaxedControlFlowIntensity { get; internal set; }

		/// <summary>Gets whether performance-driven exclusions are allowed.</summary>
		public bool AllowPerformanceExclusions { get; internal set; }

		/// <summary>Gets whether utility-driven exclusions are allowed.</summary>
		public bool AllowUtilityExclusions { get; internal set; }
	}

	/// <summary>
	///     One optimization decision for a method/protection pair.
	/// </summary>
	public sealed class ProtectionOptimizationDecision {
		/// <summary>Gets the analyzed method.</summary>
		public MethodAnalysis Method { get; internal set; }

		/// <summary>Gets the protection identifier.</summary>
		public string ProtectionId { get; internal set; }

		/// <summary>Gets the decided action.</summary>
		public ProtectionOptimizationAction Action { get; internal set; }

		/// <summary>Gets the normalized utility score used for the decision.</summary>
		public double UtilityScore { get; internal set; }

		/// <summary>Gets the explanation of the decision.</summary>
		public string Reason { get; internal set; }

		/// <summary>Gets the parameter name when the action tunes a parameter.</summary>
		public string ParameterName { get; internal set; }

		/// <summary>Gets the current parameter value before tuning.</summary>
		public string CurrentValue { get; internal set; }

		/// <summary>Gets the suggested parameter value.</summary>
		public string SuggestedValue { get; internal set; }
	}

	/// <summary>
	///     Result of optimizing a protection plan for a preset.
	/// </summary>
	public sealed class ProtectionOptimizationReport {
		/// <summary>Gets the analyzed module.</summary>
		public ModuleAnalysis Module { get; internal set; }

		/// <summary>Gets the preset used for optimization.</summary>
		public ProtectionPreset Preset { get; internal set; }

		/// <summary>Gets the optimization policy derived from the preset.</summary>
		public ProtectionOptimizationPolicy Policy { get; internal set; }

		/// <summary>Gets the underlying plan cost report.</summary>
		public ProtectionPlanReport PlanReport { get; internal set; }

		/// <summary>Gets all optimization decisions (including keep decisions).</summary>
		public IList<ProtectionOptimizationDecision> Decisions { get; internal set; }

		/// <summary>Gets the number of method/protection pairs excluded by the optimizer.</summary>
		public int ExcludedCount { get; internal set; }

		/// <summary>Gets the number of method/protection pairs tuned by the optimizer.</summary>
		public int TunedCount { get; internal set; }
	}
}
