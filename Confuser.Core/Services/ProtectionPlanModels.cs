using System.Collections.Generic;

namespace Confuser.Core.Services {
	/// <summary>
	///     Ordered set of protections to evaluate together.
	/// </summary>
	public sealed class ProtectionPlan {
		/// <summary>Initializes an empty plan.</summary>
		public ProtectionPlan() {
			ProtectionIds = new List<string>();
		}

		/// <summary>Gets the protection identifiers in pipeline order.</summary>
		public IList<string> ProtectionIds { get; private set; }

		/// <summary>Creates a plan from an ordered list of protection identifiers.</summary>
		public static ProtectionPlan From(params string[] protectionIds) {
			var plan = new ProtectionPlan();
			if (protectionIds != null) {
				foreach (string id in protectionIds) {
					if (!string.IsNullOrEmpty(id))
						plan.ProtectionIds.Add(id);
				}
			}
			return plan;
		}

		/// <summary>Adds a protection identifier at the end of the plan.</summary>
		public void Add(string protectionId) {
			if (!string.IsNullOrEmpty(protectionId))
				ProtectionIds.Add(protectionId);
		}

		/// <summary>Determines whether the plan contains the specified protection.</summary>
		public bool Contains(string protectionId) {
			for (int i = 0; i < ProtectionIds.Count; i++) {
				if (string.Equals(ProtectionIds[i], protectionId, System.StringComparison.OrdinalIgnoreCase))
					return true;
			}
			return false;
		}

		/// <summary>Returns the zero-based order of a protection, or -1 if absent.</summary>
		public int GetOrder(string protectionId) {
			for (int i = 0; i < ProtectionIds.Count; i++) {
				if (string.Equals(ProtectionIds[i], protectionId, System.StringComparison.OrdinalIgnoreCase))
					return i;
			}
			return -1;
		}
	}

	/// <summary>
	///     Estimated interaction between two protections. Interactions are applied on top of
	///     the sum of individual estimates because <c>Cost(A + B) != Cost(A) + Cost(B)</c>.
	/// </summary>
	public sealed class InteractionEstimate {
		/// <summary>Initializes an interaction estimate.</summary>
		public InteractionEstimate(string firstProtectionId, string secondProtectionId) {
			FirstProtectionId = firstProtectionId;
			SecondProtectionId = secondProtectionId;
			BuildTimeMultiplier = new EstimateRange<double>(1, 1);
			OutputSizeMultiplier = new EstimateRange<double>(1, 1);
			Reasons = new List<EstimateReason>();
			Confidence = ConfidenceLevel.Low;
		}

		/// <summary>Gets the first protection of the pair.</summary>
		public string FirstProtectionId { get; private set; }

		/// <summary>Gets the second protection of the pair.</summary>
		public string SecondProtectionId { get; private set; }

		/// <summary>Gets or sets the build-time multiplier range.</summary>
		public EstimateRange<double> BuildTimeMultiplier { get; set; }

		/// <summary>Gets or sets the output-size multiplier range.</summary>
		public EstimateRange<double> OutputSizeMultiplier { get; set; }

		/// <summary>Gets or sets the runtime risk adjustment (points out of 100).</summary>
		public int RuntimeRiskAdjustment { get; set; }

		/// <summary>Gets or sets the compatibility risk adjustment (points out of 100).</summary>
		public int CompatibilityRiskAdjustment { get; set; }

		/// <summary>Gets or sets the diagnostic impact adjustment (points out of 100).</summary>
		public int DiagnosticImpactAdjustment { get; set; }

		/// <summary>Gets the reasons explaining the interaction.</summary>
		public IList<EstimateReason> Reasons { get; private set; }

		/// <summary>Gets or sets the confidence of the interaction estimate.</summary>
		public ConfidenceLevel Confidence { get; set; }
	}

	/// <summary>
	///     Estimates how two protections interact when they are combined in a plan.
	/// </summary>
	public interface IProtectionInteractionEstimator {
		/// <summary>
		///     Determines whether this estimator applies to the specified ordered pair.
		/// </summary>
		bool AppliesTo(string firstProtectionId, string secondProtectionId);

		/// <summary>
		///     Estimates the interaction. Implementations should use the plan order to reflect
		///     the actual pipeline order.
		/// </summary>
		InteractionEstimate Estimate(ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context);
	}

	/// <summary>
	///     Combined analysis of a protection plan at module and method level.
	/// </summary>
	public sealed class ProtectionPlanReport {
		/// <summary>Gets the analyzed module.</summary>
		public ModuleAnalysis Module { get; internal set; }

		/// <summary>Gets the evaluated plan.</summary>
		public ProtectionPlan Plan { get; internal set; }

		/// <summary>Gets the individual module-level estimate for each protection.</summary>
		public IList<ProtectionCostEstimate> IndividualEstimates { get; internal set; }

		/// <summary>Gets the individual method-level estimates for each protection.</summary>
		public IList<MethodProtectionCost> MethodEstimates { get; internal set; }

		/// <summary>Gets the detected interactions between protections.</summary>
		public IList<InteractionEstimate> Interactions { get; internal set; }

		/// <summary>Gets the combined estimate with individual costs and interactions applied.</summary>
		public ProtectionCostEstimate CombinedEstimate { get; internal set; }
	}

	/// <summary>
	///     Release budgets checked against a <see cref="ProtectionPlanReport" />.
	/// </summary>
	public sealed class AnalysisBudget {
		/// <summary>Gets or sets the maximum allowed output growth in percent of the original payload.</summary>
		public double? MaximumOutputGrowthPercent { get; set; }

		/// <summary>Gets or sets the maximum allowed predicted startup overhead in percent.</summary>
		public double? MaximumPredictedStartupCostPercent { get; set; }

		/// <summary>Gets or sets the maximum number of methods considered high risk.</summary>
		public int? MaximumHighRiskMethods { get; set; }

		/// <summary>Gets or sets the minimum estimated rename coverage in percent.</summary>
		public double? MinimumRenameCoveragePercent { get; set; }

		/// <summary>Gets or sets the minimum required confidence.</summary>
		public ConfidenceLevel? MinimumConfidence { get; set; }

		/// <summary>Gets or sets the risk threshold used to classify a method as high risk.</summary>
		public int HighRiskThreshold { get; set; }

		/// <summary>Initializes a new budget.</summary>
		public AnalysisBudget() {
			HighRiskThreshold = 60;
		}
	}

	/// <summary>
	///     One budget violation with its metric and explanation.
	/// </summary>
	public sealed class BudgetViolation {
		/// <summary>Gets or sets the stable violation code.</summary>
		public string Code { get; set; }

		/// <summary>Gets or sets the metric name.</summary>
		public string Metric { get; set; }

		/// <summary>Gets or sets the observed/predicted value.</summary>
		public double Actual { get; set; }

		/// <summary>Gets or sets the configured limit.</summary>
		public double Limit { get; set; }

		/// <summary>Gets or sets the human readable explanation.</summary>
		public string Message { get; set; }

		/// <summary>Gets or sets the suggested action.</summary>
		public string Recommendation { get; set; }
	}

	/// <summary>
	///     Result of evaluating release budgets against a protection plan report.
	/// </summary>
	public sealed class BudgetEvaluation {
		/// <summary>Initializes a budget evaluation.</summary>
		public BudgetEvaluation() {
			Violations = new List<BudgetViolation>();
			Metrics = new Dictionary<string, double>();
		}

		/// <summary>Gets whether every configured budget is respected.</summary>
		public bool Passed { get; internal set; }

		/// <summary>Gets the budget violations.</summary>
		public IList<BudgetViolation> Violations { get; private set; }

		/// <summary>Gets the computed metrics (for example <c>outputGrowthPercent</c>).</summary>
		public IDictionary<string, double> Metrics { get; private set; }
	}
}
