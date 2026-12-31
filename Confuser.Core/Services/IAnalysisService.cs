using System.Collections.Generic;
using dnlib.DotNet;

namespace Confuser.Core.Services {
	/// <summary>
	///     Estimates the theoretical cost of a protection.
	///     Implementations should populate every relevant dimension and explain the
	///     estimate with <see cref="ProtectionCostEstimate.Reasons" />.
	/// </summary>
	public interface IProtectionCostEstimator {
		/// <summary>
		///     Gets the protection identifier handled by this estimator (for example <c>ctrl flow</c>).
		/// </summary>
		string ProtectionId { get; }

		/// <summary>
		///     Evaluates whether the protection is applicable to the analyzed target.
		/// </summary>
		ProtectionApplicability EvaluateApplicability(AnalysisContext context);

		/// <summary>
		///     Estimates the cost of the protection on one method.
		/// </summary>
		ProtectionCostEstimate EstimateMethod(MethodAnalysis method, ProtectionParameters parameters, CostModelContext context);

		/// <summary>
		///     Estimates the cost of the protection on an entire module.
		/// </summary>
		ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context);
	}

	/// <summary>
	///     Static analysis service producing method/assembly feature vectors and theoretical
	///     cost estimates for protections. This service never executes the target application;
	///     all values are deterministic estimates and should not be presented as measurements.
	/// </summary>
	public interface IAnalysisService {
		/// <summary>
		///     Analyzes one method.
		/// </summary>
		MethodAnalysis AnalyzeMethod(MethodDef method);

		/// <summary>
		///     Analyzes an entire module and all its methods.
		/// </summary>
		ModuleAnalysis AnalyzeModule(ModuleDef module);

		/// <summary>
		///     Registers (or replaces) a protection cost estimator.
		/// </summary>
		void RegisterEstimator(IProtectionCostEstimator estimator);

		/// <summary>
		///     Returns all registered estimators.
		/// </summary>
		IList<IProtectionCostEstimator> GetEstimators();

		/// <summary>
		///     Evaluates whether a protection is applicable to a module or method.
		/// </summary>
		ProtectionApplicability EvaluateApplicability(string protectionId, AnalysisContext context);

		/// <summary>
		///     Estimates the cost of one protection on one method.
		/// </summary>
		ProtectionCostEstimate EstimateMethod(MethodAnalysis method, string protectionId, ProtectionParameters parameters = null, CostModelContext context = null);

		/// <summary>
		///     Estimates the cost of one protection on an entire module.
		/// </summary>
		ProtectionCostEstimate EstimateModule(ModuleAnalysis module, string protectionId, ProtectionParameters parameters = null, CostModelContext context = null);

		/// <summary>
		///     Analyzes a module and estimates the cost of the specified protections at both
		///     method and module level.
		/// </summary>
		ModuleCostReport EstimateProtections(ModuleDef module, IEnumerable<string> protectionIds, CostModelContext context = null);

		/// <summary>
		///     Registers (or replaces) an interaction estimator between protections.
		/// </summary>
		void RegisterInteractionEstimator(IProtectionInteractionEstimator estimator);

		/// <summary>
		///     Returns all registered interaction estimators.
		/// </summary>
		IList<IProtectionInteractionEstimator> GetInteractionEstimators();

		/// <summary>
		///     Estimates an ordered protection plan, applying individual estimates and protection interactions.
		/// </summary>
		ProtectionPlanReport EstimatePlan(ModuleAnalysis module, ProtectionPlan plan, CostModelContext context = null);

		/// <summary>
		///     Analyzes a module and estimates an ordered protection plan.
		/// </summary>
		ProtectionPlanReport EstimatePlan(ModuleDef module, ProtectionPlan plan, CostModelContext context = null);

		/// <summary>
		///     Estimates an ordered protection plan using per-protection parameters
		///     (for example the parameters resolved by the marker before protection).
		/// </summary>
		ProtectionPlanReport EstimatePlan(ModuleAnalysis module, ProtectionPlan plan, IDictionary<string, ProtectionParameters> protectionParameters, CostModelContext context = null);

		/// <summary>
		///     Evaluates release budgets against a protection plan report.
		/// </summary>
		BudgetEvaluation EvaluateBudgets(ProtectionPlanReport report, AnalysisBudget budget);

		/// <summary>
		///     Produces utility-based protection advice for a plan, optionally checking budgets.
		///     Advice never modifies the plan.
		/// </summary>
		ProtectionAdviceReport Advise(ModuleAnalysis module, ProtectionPlan plan, AnalysisWeights weights = null, AnalysisBudget budget = null, CostModelContext context = null);

		/// <summary>
		///     Analyzes a module and produces utility-based protection advice for a plan.
		/// </summary>
		ProtectionAdviceReport Advise(ModuleDef module, ProtectionPlan plan, AnalysisWeights weights = null, AnalysisBudget budget = null, CostModelContext context = null);

		/// <summary>
		///     Returns the optimization policy associated with a Confuser preset.
		/// </summary>
		ProtectionOptimizationPolicy GetOptimizationPolicy(ProtectionPreset preset);

		/// <summary>
		///     Computes per-method optimization decisions (exclusion or intensity tuning) for a plan
		///     using the policy of the specified preset. The returned report is advisory unless applied
		///     by the caller (the engine applies it before the protection pipeline).
		/// </summary>
		ProtectionOptimizationReport OptimizePlan(ModuleAnalysis module, ProtectionPlan plan, ProtectionPreset preset, IDictionary<string, ProtectionParameters> protectionParameters = null, CostModelContext context = null);
	}
}
