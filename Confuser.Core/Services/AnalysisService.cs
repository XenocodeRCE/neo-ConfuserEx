using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Core.Services {
	/// <summary>
	///     Default implementation of <see cref="IAnalysisService" />.
	///     All feature extraction is static and deterministic: no target code is executed.
	///     Cost values are theoretical estimates and must not be treated as measurements.
	/// </summary>
	public sealed class AnalysisService : IAnalysisService {
		readonly ConfuserContext context;
		readonly Dictionary<string, IProtectionCostEstimator> estimators =
			new Dictionary<string, IProtectionCostEstimator>(StringComparer.OrdinalIgnoreCase);
		readonly List<IProtectionInteractionEstimator> interactionEstimators = new List<IProtectionInteractionEstimator>();

		/// <summary>
		///     Initializes a standalone analysis service.
		/// </summary>
		public AnalysisService() : this(null) { }

		/// <summary>
		///     Initializes an analysis service bound to a protection context.
		/// </summary>
		/// <param name="context">The active protection context, or <c>null</c> for standalone analysis.</param>
		public AnalysisService(ConfuserContext context) {
			this.context = context;
			foreach (IProtectionCostEstimator estimator in BuiltInProtectionCostEstimators.CreateAll())
				estimators[estimator.ProtectionId] = estimator;
			foreach (IProtectionInteractionEstimator estimator in BuiltInInteractionEstimators.CreateAll())
				interactionEstimators.Add(estimator);
		}

		/// <inheritdoc />
		public MethodAnalysis AnalyzeMethod(MethodDef method) {
			if (method == null)
				throw new ArgumentNullException("method");

			int incomingCallCount = CountIncomingCalls(method.Module, method);
			return new MethodAnalysis {
				Method = method,
				Features = AnalysisFeatureExtractor.ExtractMethod(method, incomingCallCount)
			};
		}

		/// <inheritdoc />
		public ModuleAnalysis AnalyzeModule(ModuleDef module) {
			if (module == null)
				throw new ArgumentNullException("module");

			var methods = new List<MethodDef>();
			foreach (TypeDef type in module.GetTypes()) {
				foreach (MethodDef method in type.Methods)
					methods.Add(method);
			}

			Dictionary<MethodDef, int> incomingCallCounts = BuildIncomingCallCounts(module, methods);
			var analyses = new List<MethodAnalysis>(methods.Count);
			foreach (MethodDef method in methods) {
				int incoming;
				incomingCallCounts.TryGetValue(method, out incoming);
				analyses.Add(new MethodAnalysis {
					Method = method,
					Features = AnalysisFeatureExtractor.ExtractMethod(method, incoming)
				});
			}

			return new ModuleAnalysis {
				Module = module,
				Features = AnalysisFeatureExtractor.ExtractAssembly(module, analyses),
				Methods = analyses
			};
		}

		/// <inheritdoc />
		public void RegisterEstimator(IProtectionCostEstimator estimator) {
			if (estimator == null)
				throw new ArgumentNullException("estimator");
			if (string.IsNullOrEmpty(estimator.ProtectionId))
				throw new ArgumentException("The estimator must expose a protection identifier.", "estimator");
			estimators[estimator.ProtectionId] = estimator;
		}

		/// <inheritdoc />
		public IList<IProtectionCostEstimator> GetEstimators() {
			return new List<IProtectionCostEstimator>(estimators.Values);
		}

		/// <inheritdoc />
		public void RegisterInteractionEstimator(IProtectionInteractionEstimator estimator) {
			if (estimator == null)
				throw new ArgumentNullException("estimator");
			interactionEstimators.Add(estimator);
		}

		/// <inheritdoc />
		public IList<IProtectionInteractionEstimator> GetInteractionEstimators() {
			return new List<IProtectionInteractionEstimator>(interactionEstimators);
		}

		/// <inheritdoc />
		public ProtectionApplicability EvaluateApplicability(string protectionId, AnalysisContext context) {
			if (protectionId == null)
				throw new ArgumentNullException("protectionId");

			IProtectionCostEstimator estimator;
			if (!estimators.TryGetValue(protectionId, out estimator))
				return ProtectionApplicability.No("No cost estimator is registered for protection '" + protectionId + "'.", ConfidenceLevel.Unknown);

			if (context == null)
				context = new AnalysisContext();
			if (context.CostModel == null)
				context.CostModel = CreateContext(null);
			else if (context.CostModel.ConfuserContext == null && this.context != null)
				context.CostModel.ConfuserContext = this.context;
			if (context.CostModel.TargetFramework == null && context.Module != null && context.Module.Features != null)
				context.CostModel.TargetFramework = context.Module.Features.TargetFramework;

			try {
				return estimator.EvaluateApplicability(context) ?? ProtectionApplicability.Yes("No applicability restriction reported.");
			}
			catch (Exception ex) {
				return ProtectionApplicability.No("Applicability evaluation failed: " + ex.Message, ConfidenceLevel.Unknown);
			}
		}

		/// <inheritdoc />
		public ProtectionCostEstimate EstimateMethod(MethodAnalysis method, string protectionId, ProtectionParameters parameters = null, CostModelContext context = null) {
			if (method == null)
				throw new ArgumentNullException("method");
			if (protectionId == null)
				throw new ArgumentNullException("protectionId");

			IProtectionCostEstimator estimator;
			if (!estimators.TryGetValue(protectionId, out estimator))
				return UnsupportedEstimate(protectionId);

			CostModelContext model = context ?? CreateContext(method.Method != null ? method.Method.Module : null);
			if (model.ConfuserContext == null && this.context != null)
				model.ConfuserContext = this.context;

			try {
				return estimator.EstimateMethod(method, parameters ?? ProtectionParameters.Empty, model) ?? UnsupportedEstimate(protectionId);
			}
			catch (Exception ex) {
				return FailedEstimate(protectionId, ex);
			}
		}

		/// <inheritdoc />
		public ProtectionCostEstimate EstimateModule(ModuleAnalysis module, string protectionId, ProtectionParameters parameters = null, CostModelContext context = null) {
			if (module == null)
				throw new ArgumentNullException("module");
			if (protectionId == null)
				throw new ArgumentNullException("protectionId");

			IProtectionCostEstimator estimator;
			if (!estimators.TryGetValue(protectionId, out estimator))
				return UnsupportedEstimate(protectionId);

			CostModelContext model = context ?? CreateContext(module.Module);
			if (model.ConfuserContext == null && this.context != null)
				model.ConfuserContext = this.context;
			if (model.TargetFramework == null && module.Features != null)
				model.TargetFramework = module.Features.TargetFramework;

			try {
				return estimator.EstimateModule(module, parameters ?? ProtectionParameters.Empty, model) ?? UnsupportedEstimate(protectionId);
			}
			catch (Exception ex) {
				return FailedEstimate(protectionId, ex);
			}
		}

		/// <inheritdoc />
		public ModuleCostReport EstimateProtections(ModuleDef module, IEnumerable<string> protectionIds, CostModelContext context = null) {
			if (module == null)
				throw new ArgumentNullException("module");
			if (protectionIds == null)
				throw new ArgumentNullException("protectionIds");

			ModuleAnalysis analysis = AnalyzeModule(module);
			var ids = new List<string>(protectionIds);
			var protectionEstimates = new List<ProtectionCostEstimate>(ids.Count);
			var methodEstimates = new List<MethodProtectionCost>();
			CostModelContext model = context ?? CreateContext(module);
			if (model.TargetFramework == null && analysis.Features != null)
				model.TargetFramework = analysis.Features.TargetFramework;

			foreach (string protectionId in ids) {
				protectionEstimates.Add(EstimateModule(analysis, protectionId, null, model));
				foreach (MethodAnalysis method in analysis.Methods) {
					methodEstimates.Add(new MethodProtectionCost {
						Method = method,
						ProtectionId = protectionId,
						Estimate = EstimateMethod(method, protectionId, null, model)
					});
				}
			}

			return new ModuleCostReport {
				Module = analysis,
				ProtectionEstimates = protectionEstimates,
				MethodEstimates = methodEstimates
			};
		}

		/// <inheritdoc />
		public ProtectionPlanReport EstimatePlan(ModuleDef module, ProtectionPlan plan, CostModelContext context = null) {
			if (module == null)
				throw new ArgumentNullException("module");
			return EstimatePlan(AnalyzeModule(module), plan, context);
		}

		/// <inheritdoc />
		public ProtectionPlanReport EstimatePlan(ModuleAnalysis module, ProtectionPlan plan, CostModelContext context = null) {
			return EstimatePlan(module, plan, null, context);
		}

		/// <inheritdoc />
		public ProtectionPlanReport EstimatePlan(ModuleAnalysis module, ProtectionPlan plan, IDictionary<string, ProtectionParameters> protectionParameters, CostModelContext context = null) {
			if (module == null)
				throw new ArgumentNullException("module");
			if (plan == null)
				throw new ArgumentNullException("plan");

			CostModelContext model = context ?? CreateContext(module.Module);
			if (model.TargetFramework == null && module.Features != null)
				model.TargetFramework = module.Features.TargetFramework;

			var protectionEstimates = new List<ProtectionCostEstimate>();
			var methodEstimates = new List<MethodProtectionCost>();
			foreach (string protectionId in plan.ProtectionIds) {
				ProtectionParameters parameters = null;
				if (protectionParameters != null)
					protectionParameters.TryGetValue(protectionId, out parameters);
				protectionEstimates.Add(EstimateModule(module, protectionId, parameters, model));
				foreach (MethodAnalysis method in module.Methods) {
					methodEstimates.Add(new MethodProtectionCost {
						Method = method,
						ProtectionId = protectionId,
						Estimate = EstimateMethod(method, protectionId, parameters, model)
					});
				}
			}

			var interactions = new List<InteractionEstimate>();
			for (int i = 0; i < plan.ProtectionIds.Count; i++) {
				for (int j = i + 1; j < plan.ProtectionIds.Count; j++) {
					string first = plan.ProtectionIds[i];
					string second = plan.ProtectionIds[j];
					foreach (IProtectionInteractionEstimator estimator in interactionEstimators) {
						try {
							if (!estimator.AppliesTo(first, second))
								continue;
							InteractionEstimate interaction = estimator.Estimate(module, plan, first, second, model);
							if (interaction != null)
								interactions.Add(interaction);
						}
						catch {
							// An interaction estimator must never break the analysis.
						}
					}
				}
			}

			return new ProtectionPlanReport {
				Module = module,
				Plan = plan,
				IndividualEstimates = protectionEstimates,
				MethodEstimates = methodEstimates,
				Interactions = interactions,
				CombinedEstimate = CombineEstimates(plan, protectionEstimates, interactions)
			};
		}

		/// <inheritdoc />
		public BudgetEvaluation EvaluateBudgets(ProtectionPlanReport report, AnalysisBudget budget) {
			if (report == null)
				throw new ArgumentNullException("report");
			if (budget == null)
				budget = new AnalysisBudget();

			var evaluation = new BudgetEvaluation();
			ProtectionCostEstimate combined = report.CombinedEstimate ?? new ProtectionCostEstimate("plan");
			AssemblyFeatureVector features = report.Module != null ? report.Module.Features : null;

			long baselineBytes = 1;
			if (features != null)
				baselineBytes = Math.Max(1, features.TotalIlBytes + features.ResourceBytes);

			double outputGrowthPercent = combined.OutputSizeBytes.Max / (double)baselineBytes * 100.0;
			evaluation.Metrics["outputGrowthPercent"] = outputGrowthPercent;
			if (budget.MaximumOutputGrowthPercent.HasValue && outputGrowthPercent > budget.MaximumOutputGrowthPercent.Value) {
				evaluation.Violations.Add(new BudgetViolation {
					Code = "CFXB1001",
					Metric = "outputGrowthPercent",
					Actual = outputGrowthPercent,
					Limit = budget.MaximumOutputGrowthPercent.Value,
					Message = "Predicted output growth is " + outputGrowthPercent.ToString("0.0") + "%, above the configured maximum of " + budget.MaximumOutputGrowthPercent.Value.ToString("0.0") + "%.",
					Recommendation = "Lower control-flow intensity, disable compression or exclude large resources."
				});
			}

			double startupPercent = combined.StartupOverheadPercent.Max;
			evaluation.Metrics["startupOverheadPercent"] = startupPercent;
			if (budget.MaximumPredictedStartupCostPercent.HasValue && startupPercent > budget.MaximumPredictedStartupCostPercent.Value) {
				evaluation.Violations.Add(new BudgetViolation {
					Code = "CFXB1002",
					Metric = "startupOverheadPercent",
					Actual = startupPercent,
					Limit = budget.MaximumPredictedStartupCostPercent.Value,
					Message = "Predicted startup overhead is " + startupPercent.ToString("0.0") + "%, above the configured maximum of " + budget.MaximumPredictedStartupCostPercent.Value.ToString("0.0") + "%.",
					Recommendation = "Reduce startup-path protections (control flow, resources, anti-tamper)."
				});
			}

			var methodRisks = new Dictionary<MethodAnalysis, int>();
			foreach (MethodProtectionCost methodCost in report.MethodEstimates) {
				if (methodCost.Method == null || methodCost.Estimate == null)
					continue;
				int risk = Math.Max(methodCost.Estimate.CompatibilityRisk.Value, methodCost.Estimate.RuntimeRisk.Value);
				int current;
				if (!methodRisks.TryGetValue(methodCost.Method, out current) || risk > current)
					methodRisks[methodCost.Method] = risk;
			}

			int highRiskMethods = 0;
			foreach (KeyValuePair<MethodAnalysis, int> pair in methodRisks) {
				if (pair.Value >= budget.HighRiskThreshold)
					highRiskMethods++;
			}
			evaluation.Metrics["highRiskMethods"] = highRiskMethods;
			if (budget.MaximumHighRiskMethods.HasValue && highRiskMethods > budget.MaximumHighRiskMethods.Value) {
				evaluation.Violations.Add(new BudgetViolation {
					Code = "CFXB1003",
					Metric = "highRiskMethods",
					Actual = highRiskMethods,
					Limit = budget.MaximumHighRiskMethods.Value,
					Message = "Predicted high-risk method count is " + highRiskMethods + ", above the configured maximum of " + budget.MaximumHighRiskMethods.Value + ".",
					Recommendation = "Exclude high-risk methods or lower the intensity of expensive protections."
				});
			}

			int totalMethods = report.Module != null && report.Module.Methods != null ? report.Module.Methods.Count : 0;
			int renameableMethods = 0;
			bool renameEnabled = report.Plan != null && report.Plan.Contains("rename");
			if (renameEnabled && report.Module != null && report.Module.Methods != null) {
				foreach (MethodAnalysis method in report.Module.Methods) {
					if (method.Features != null && !method.Features.IsPublic)
						renameableMethods++;
				}
			}
			double renameCoverage = totalMethods > 0 ? renameableMethods * 100.0 / totalMethods : 0;
			evaluation.Metrics["renameCoveragePercent"] = renameCoverage;
			if (budget.MinimumRenameCoveragePercent.HasValue && renameCoverage < budget.MinimumRenameCoveragePercent.Value) {
				evaluation.Violations.Add(new BudgetViolation {
					Code = "CFXB1004",
					Metric = "renameCoveragePercent",
					Actual = renameCoverage,
					Limit = budget.MinimumRenameCoveragePercent.Value,
					Message = "Estimated rename coverage is " + renameCoverage.ToString("0.0") + "%, below the configured minimum of " + budget.MinimumRenameCoveragePercent.Value.ToString("0.0") + "%.",
					Recommendation = "Enable rename or add rename rules for internal members."
				});
			}

			evaluation.Metrics["confidence"] = (double)combined.Confidence;
			if (budget.MinimumConfidence.HasValue && combined.Confidence < budget.MinimumConfidence.Value) {
				evaluation.Violations.Add(new BudgetViolation {
					Code = "CFXB1005",
					Metric = "confidence",
					Actual = (double)combined.Confidence,
					Limit = (double)budget.MinimumConfidence.Value,
					Message = "Estimated confidence is " + combined.Confidence + ", below the required minimum " + budget.MinimumConfidence.Value + ".",
					Recommendation = "Use more conservative estimates or provide additional analysis facts."
				});
			}

			evaluation.Passed = evaluation.Violations.Count == 0;
			return evaluation;
		}

		/// <inheritdoc />
		public ProtectionAdviceReport Advise(ModuleDef module, ProtectionPlan plan, AnalysisWeights weights = null, AnalysisBudget budget = null, CostModelContext context = null) {
			if (module == null)
				throw new ArgumentNullException("module");
			return Advise(AnalyzeModule(module), plan, weights, budget, context);
		}

		/// <inheritdoc />
		public ProtectionAdviceReport Advise(ModuleAnalysis module, ProtectionPlan plan, AnalysisWeights weights = null, AnalysisBudget budget = null, CostModelContext context = null) {
			if (module == null)
				throw new ArgumentNullException("module");
			if (plan == null)
				throw new ArgumentNullException("plan");

			weights = weights ?? new AnalysisWeights();
			ProtectionPlanReport planReport = EstimatePlan(module, plan, context);
			BudgetEvaluation budgetEvaluation = budget != null ? EvaluateBudgets(planReport, budget) : null;

			long moduleBaseline = 1;
			if (module.Features != null)
				moduleBaseline = Math.Max(1, module.Features.TotalIlBytes + module.Features.ResourceBytes);

			var moduleAdvice = new List<ProtectionAdvice>();
			foreach (ProtectionCostEstimate estimate in planReport.IndividualEstimates) {
				double utility = ComputeUtility(estimate, null, weights, moduleBaseline);
				bool recommended = utility >= 0.15;
				moduleAdvice.Add(new ProtectionAdvice {
					Method = null,
					ProtectionId = estimate.ProtectionId,
					Estimate = estimate,
					UtilityScore = utility,
					Recommended = recommended,
					Recommendation = BuildRecommendation(recommended, estimate, null)
				});
			}

			var methodAdvice = new List<ProtectionAdvice>();
			double utilitySum = 0;
			foreach (MethodProtectionCost methodCost in planReport.MethodEstimates) {
				if (methodCost.Method == null || methodCost.Estimate == null)
					continue;
				long methodBaseline = methodCost.Method.Features != null ? Math.Max(1, methodCost.Method.Features.IlBytes) : 1;
				double utility = ComputeUtility(methodCost.Estimate, methodCost.Method.Features, weights, methodBaseline);
				bool recommended = utility >= 0.15;
				methodAdvice.Add(new ProtectionAdvice {
					Method = methodCost.Method,
					ProtectionId = methodCost.ProtectionId,
					Estimate = methodCost.Estimate,
					UtilityScore = utility,
					Recommended = recommended,
					Recommendation = BuildRecommendation(recommended, methodCost.Estimate, methodCost.Method.Features)
				});
				utilitySum += utility;
			}

			return new ProtectionAdviceReport {
				Module = module,
				Plan = plan,
				PlanReport = planReport,
				BudgetEvaluation = budgetEvaluation,
				Weights = weights,
				ModuleAdvice = moduleAdvice,
				MethodAdvice = methodAdvice,
				AverageUtilityScore = methodAdvice.Count > 0 ? utilitySum / methodAdvice.Count : 0
			};
		}

		/// <inheritdoc />
		public ProtectionOptimizationPolicy GetOptimizationPolicy(ProtectionPreset preset) {
			switch (preset) {
				case ProtectionPreset.Minimum:
					return new ProtectionOptimizationPolicy {
						Preset = preset,
						Weights = new AnalysisWeights { Protection = 0.25, Compatibility = 0.40, RuntimePerformance = 0.25, OutputSize = 0.05, BuildTime = 0.05 },
						MinimumUtility = 0.05,
						CompatibilityRiskLimit = 30,
						RuntimeRiskLimit = 35,
						RelaxedControlFlowIntensity = 20,
						AllowPerformanceExclusions = true,
						AllowUtilityExclusions = true
					};
				case ProtectionPreset.Aggressive:
					return new ProtectionOptimizationPolicy {
						Preset = preset,
						Weights = new AnalysisWeights { Protection = 0.55, Compatibility = 0.20, RuntimePerformance = 0.15, OutputSize = 0.05, BuildTime = 0.05 },
						MinimumUtility = -0.10,
						CompatibilityRiskLimit = 60,
						RuntimeRiskLimit = 70,
						RelaxedControlFlowIntensity = 55,
						AllowPerformanceExclusions = true,
						AllowUtilityExclusions = true
					};
				case ProtectionPreset.Maximum:
					return new ProtectionOptimizationPolicy {
						Preset = preset,
						Weights = new AnalysisWeights { Protection = 0.65, Compatibility = 0.15, RuntimePerformance = 0.10, OutputSize = 0.03, BuildTime = 0.07 },
						MinimumUtility = -1,
						CompatibilityRiskLimit = 75,
						RuntimeRiskLimit = 90,
						RelaxedControlFlowIntensity = 100,
						AllowPerformanceExclusions = false,
						AllowUtilityExclusions = false
					};
				default:
					return new ProtectionOptimizationPolicy {
						Preset = ProtectionPreset.Normal,
						Weights = new AnalysisWeights(),
						MinimumUtility = 0.0,
						CompatibilityRiskLimit = 45,
						RuntimeRiskLimit = 55,
						RelaxedControlFlowIntensity = 40,
						AllowPerformanceExclusions = true,
						AllowUtilityExclusions = true
					};
			}
		}

		/// <inheritdoc />
		public ProtectionOptimizationReport OptimizePlan(ModuleAnalysis module, ProtectionPlan plan, ProtectionPreset preset, IDictionary<string, ProtectionParameters> protectionParameters = null, CostModelContext context = null) {
			if (module == null)
				throw new ArgumentNullException("module");
			if (plan == null)
				throw new ArgumentNullException("plan");

			ProtectionOptimizationPolicy policy = GetOptimizationPolicy(preset);
			CostModelContext model = context ?? CreateContext(module.Module);
			if (model.Weights != null)
				policy.Weights = model.Weights;
			if (model.ConfuserContext == null && this.context != null)
				model.ConfuserContext = this.context;
			if (model.TargetFramework == null && module.Features != null)
				model.TargetFramework = module.Features.TargetFramework;

			ProtectionPlanReport planReport = EstimatePlan(module, plan, protectionParameters, model);
			var decisions = new List<ProtectionOptimizationDecision>();
			int excludedCount = 0, tunedCount = 0;

			foreach (MethodProtectionCost methodCost in planReport.MethodEstimates) {
				if (methodCost.Method == null || methodCost.Estimate == null || methodCost.Method.Features == null)
					continue;
				if (!IsOptimizableProtection(methodCost.ProtectionId) || !methodCost.Method.Features.HasBody)
					continue;
				if (IsModuleOnlyEstimate(methodCost.Estimate))
					continue;

				ProtectionCostEstimate estimate = methodCost.Estimate;
				MethodFeatureVector features = methodCost.Method.Features;
				double utility = ComputeUtility(estimate, features, policy.Weights, Math.Max(1, features.IlBytes));
				if (IsUserExplicit(model.ConfuserContext, methodCost.Method.Method)) {
					decisions.Add(new ProtectionOptimizationDecision {
						Method = methodCost.Method,
						ProtectionId = methodCost.ProtectionId,
						UtilityScore = utility,
						Action = ProtectionOptimizationAction.Keep,
						Reason = "Method is explicitly marked by the user; optimizer keeps the configured settings."
					});
					continue;
				}

				var decision = new ProtectionOptimizationDecision {
					Method = methodCost.Method,
					ProtectionId = methodCost.ProtectionId,
					UtilityScore = utility,
					Action = ProtectionOptimizationAction.Keep,
					Reason = "Protected configuration kept by the preset policy."
				};

				int compatibility = estimate.CompatibilityRisk.Value;
				int runtime = estimate.RuntimeRisk.Value;
				bool hot = features.IsLikelyHotPath || features.HotPathLikelihood >= 0.5;

				if (compatibility >= policy.CompatibilityRiskLimit) {
					decision.Action = ProtectionOptimizationAction.Exclude;
					decision.Reason = "Compatibility risk " + compatibility + "/100 reached the " + policy.Preset + " limit (" + policy.CompatibilityRiskLimit + ").";
				}
				else if (policy.AllowUtilityExclusions && utility < policy.MinimumUtility) {
					decision.Action = ProtectionOptimizationAction.Exclude;
					decision.Reason = "Utility " + utility.ToString("0.00", CultureInfo.InvariantCulture) + " is below the " + policy.Preset + " threshold (" + policy.MinimumUtility.ToString("0.00", CultureInfo.InvariantCulture) + ").";
				}
				else if (string.Equals(methodCost.ProtectionId, "ctrl flow", StringComparison.OrdinalIgnoreCase)) {
					ProtectionParameters protectionParametersForId = null;
					if (protectionParameters != null)
						protectionParameters.TryGetValue(methodCost.ProtectionId, out protectionParametersForId);
					int currentIntensity = ParseInt(GetStringParameter(protectionParametersForId, model, methodCost.Method.Method, "intensity", "60"), 60);
					bool riskyShape = features.IsAsyncStateMachine || features.IsIteratorStateMachine ||
					                  features.ExceptionHandlerCount > 0 || features.IlBytes > 16384;
					bool hotRisk = hot && runtime >= policy.RuntimeRiskLimit;
					if ((hotRisk || riskyShape) && currentIntensity > policy.RelaxedControlFlowIntensity) {
						decision.Action = ProtectionOptimizationAction.LowerIntensity;
						decision.ParameterName = "intensity";
						decision.CurrentValue = currentIntensity.ToString(CultureInfo.InvariantCulture);
						decision.SuggestedValue = policy.RelaxedControlFlowIntensity.ToString(CultureInfo.InvariantCulture);
						decision.Reason = hotRisk
							? "Likely hot path with runtime risk " + runtime + "/100: lowering control-flow intensity."
							: "Async/iterator/exception-heavy/large method: lowering control-flow intensity.";
					}
					else if (hotRisk && policy.AllowPerformanceExclusions) {
						decision.Action = ProtectionOptimizationAction.Exclude;
						decision.Reason = "Likely hot path with runtime risk " + runtime + "/100: control-flow intensity is already low.";
					}
				}
				else if (hot && runtime >= policy.RuntimeRiskLimit && policy.AllowPerformanceExclusions) {
					decision.Action = ProtectionOptimizationAction.Exclude;
					decision.Reason = "Likely hot path with runtime risk " + runtime + "/100 reached the " + policy.Preset + " limit (" + policy.RuntimeRiskLimit + ").";
				}

				if (decision.Action == ProtectionOptimizationAction.Exclude)
					excludedCount++;
				else if (decision.Action == ProtectionOptimizationAction.LowerIntensity)
					tunedCount++;
				decisions.Add(decision);
			}

			return new ProtectionOptimizationReport {
				Module = module,
				Preset = policy.Preset,
				Policy = policy,
				PlanReport = planReport,
				Decisions = decisions,
				ExcludedCount = excludedCount,
				TunedCount = tunedCount
			};
		}

		static readonly HashSet<string> OptimizableProtections = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
			"ctrl flow", "constants", "ref proxy", "anti tamper"
		};

		static bool IsOptimizableProtection(string protectionId) {
			return protectionId != null && OptimizableProtections.Contains(protectionId);
		}

		static bool IsUserExplicit(ConfuserContext context, MethodDef method) {
			if (context == null || method == null)
				return false;
			if (ProtectionAnnotations.IsUserExplicit(context, method))
				return true;

			TypeDef declaringType = method.DeclaringType;
			while (declaringType != null) {
				if (ProtectionAnnotations.IsUserExplicit(context, declaringType))
					return true;
				declaringType = declaringType.DeclaringType;
			}
			return false;
		}

		static bool IsModuleOnlyEstimate(ProtectionCostEstimate estimate) {
			if (estimate == null || estimate.Reasons == null)
				return false;
			for (int i = 0; i < estimate.Reasons.Count; i++) {
				if (estimate.Reasons[i] != null && estimate.Reasons[i].Code == "GEN0001")
					return true;
			}
			return false;
		}

		static string GetStringParameter(ProtectionParameters parameters, CostModelContext context, IDnlibDef target, string name, string defaultValue) {
			if (parameters == null || context == null || context.ConfuserContext == null || target == null)
				return defaultValue;
			try {
				return parameters.GetParameter(context.ConfuserContext, target, name, defaultValue);
			}
			catch {
				return defaultValue;
			}
		}

		static int ParseInt(string value, int defaultValue) {
			int result;
			return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) ? result : defaultValue;
		}

		static double ComputeUtility(ProtectionCostEstimate estimate, MethodFeatureVector methodFeatures, AnalysisWeights weights, long baselineBytes) {
			double benefit = estimate.ObfuscationBenefit.Value / 100.0;
			double compatibility = estimate.CompatibilityRisk.Value / 100.0;
			double runtime = estimate.RuntimeRisk.Value / 100.0;
			double hotFactor = methodFeatures != null ? 0.5 + methodFeatures.HotPathLikelihood : 1.0;
			double outputCost = baselineBytes > 0 ? Clamp01(Math.Max(0, estimate.OutputSizeBytes.Max) / (double)baselineBytes) : 0;
			double buildCost = Clamp01(estimate.BuildTime.Max.TotalMilliseconds / 100.0);

			double utility = benefit * weights.Protection
			                 - compatibility * weights.Compatibility
			                 - runtime * hotFactor * weights.RuntimePerformance
			                 - outputCost * weights.OutputSize
			                 - buildCost * weights.BuildTime;
			return ClampDouble(utility, -1, 1);
		}

		static string BuildRecommendation(bool recommended, ProtectionCostEstimate estimate, MethodFeatureVector methodFeatures) {
			if (!recommended) {
				if (estimate.CompatibilityRisk.Value >= 50)
					return "Preserve or exclude this protection on this target (compatibility risk).";
				if (methodFeatures != null && methodFeatures.IsLikelyHotPath && estimate.RuntimeRisk.Value >= 25)
					return "Exclude or lower intensity on this hot method.";
				return "Skip this protection on this target.";
			}
			if (methodFeatures != null && methodFeatures.IsLikelyHotPath && estimate.RuntimeRisk.Value >= 30)
				return "Apply with reduced intensity on this hot method.";
			return "Apply this protection.";
		}

		static double Clamp01(double value) {
			return value < 0 ? 0 : (value > 1 ? 1 : value);
		}

		static double ClampDouble(double value, double min, double max) {
			return value < min ? min : (value > max ? max : value);
		}

		ProtectionCostEstimate CombineEstimates(ProtectionPlan plan, IList<ProtectionCostEstimate> estimates, IList<InteractionEstimate> interactions) {
			var combined = new ProtectionCostEstimate("plan");
			if (estimates.Count == 0) {
				combined.Confidence = ConfidenceLevel.High;
				combined.Reasons.Add(new EstimateReason("PL0001", "The plan contains no protections.", 0));
				return combined;
			}

			long outputMin = 0, outputMax = 0, allocationMin = 0, allocationMax = 0;
			TimeSpan buildMin = TimeSpan.Zero, buildMax = TimeSpan.Zero;
			double startupMin = 0, startupMax = 0, steadyMin = 0, steadyMax = 0, benefitProduct = 1;
			int compatibility = 0, runtime = 0, diagnostic = 0;
			ConfidenceLevel confidence = ConfidenceLevel.Unknown;

			foreach (ProtectionCostEstimate estimate in estimates) {
				outputMin += Math.Min(estimate.OutputSizeBytes.Min, estimate.OutputSizeBytes.Max);
				outputMax += Math.Max(estimate.OutputSizeBytes.Min, estimate.OutputSizeBytes.Max);
				allocationMin += Math.Min(estimate.AllocationOverheadBytes.Min, estimate.AllocationOverheadBytes.Max);
				allocationMax += Math.Max(estimate.AllocationOverheadBytes.Min, estimate.AllocationOverheadBytes.Max);
				buildMin += estimate.BuildTime.Min;
				buildMax += estimate.BuildTime.Max;
				startupMin += estimate.StartupOverheadPercent.Min;
				startupMax += estimate.StartupOverheadPercent.Max;
				steadyMin += estimate.SteadyStateOverheadPercent.Min;
				steadyMax += estimate.SteadyStateOverheadPercent.Max;
				compatibility = Math.Max(compatibility, estimate.CompatibilityRisk.Value);
				runtime = Math.Max(runtime, estimate.RuntimeRisk.Value);
				diagnostic = Math.Max(diagnostic, estimate.DiagnosticImpact.Value);
				benefitProduct *= 1.0 - estimate.ObfuscationBenefit.Value / 100.0;
				confidence = CombineConfidence(confidence, estimate.Confidence);
			}

			double buildMultiplierMin = 1, buildMultiplierMax = 1, outputMultiplierMin = 1, outputMultiplierMax = 1;
			int runtimeAdjustment = 0, compatibilityAdjustment = 0, diagnosticAdjustment = 0;
			foreach (InteractionEstimate interaction in interactions) {
				double buildIxMin = Math.Min(interaction.BuildTimeMultiplier.Min, interaction.BuildTimeMultiplier.Max);
				double buildIxMax = Math.Max(interaction.BuildTimeMultiplier.Min, interaction.BuildTimeMultiplier.Max);
				double outputIxMin = Math.Min(interaction.OutputSizeMultiplier.Min, interaction.OutputSizeMultiplier.Max);
				double outputIxMax = Math.Max(interaction.OutputSizeMultiplier.Min, interaction.OutputSizeMultiplier.Max);
				buildMultiplierMin *= buildIxMin;
				buildMultiplierMax *= buildIxMax;
				outputMultiplierMin *= outputIxMin;
				outputMultiplierMax *= outputIxMax;
				runtimeAdjustment += interaction.RuntimeRiskAdjustment;
				compatibilityAdjustment += interaction.CompatibilityRiskAdjustment;
				diagnosticAdjustment += interaction.DiagnosticImpactAdjustment;
				confidence = CombineConfidence(confidence, interaction.Confidence);
				foreach (EstimateReason reason in interaction.Reasons)
					combined.Reasons.Add(reason);
			}

			buildMin = TimeSpan.FromTicks((long)(buildMin.Ticks * buildMultiplierMin));
			buildMax = TimeSpan.FromTicks((long)(buildMax.Ticks * buildMultiplierMax));
			if (buildMin > buildMax) {
				TimeSpan swap = buildMin;
				buildMin = buildMax;
				buildMax = swap;
			}

			outputMin = (long)(outputMin * outputMultiplierMin);
			outputMax = (long)(outputMax * outputMultiplierMax);
			if (outputMin > outputMax) {
				long swap = outputMin;
				outputMin = outputMax;
				outputMax = swap;
			}

			combined.OutputSizeBytes = new EstimateRange<long>(outputMin, outputMax);
			combined.AllocationOverheadBytes = new EstimateRange<long>(allocationMin, allocationMax);
			combined.BuildTime = new EstimateRange<TimeSpan>(buildMin, buildMax);
			combined.StartupOverheadPercent = new EstimateRange<double>(Math.Min(startupMin, startupMax), Math.Max(startupMin, startupMax));
			combined.SteadyStateOverheadPercent = new EstimateRange<double>(Math.Min(steadyMin, steadyMax), Math.Max(steadyMin, steadyMax));

			combined.CompatibilityRisk = new RiskScore(ClampScore(compatibility + compatibilityAdjustment), confidence,
				new[] { new RiskFactor("PL1001", "Combined compatibility risk includes interaction adjustments", compatibilityAdjustment) });
			combined.RuntimeRisk = new RiskScore(ClampScore(runtime + runtimeAdjustment), confidence,
				new[] { new RiskFactor("PL2001", "Combined runtime risk includes interaction adjustments", runtimeAdjustment) });
			combined.DiagnosticImpact = new RiskScore(ClampScore(diagnostic + diagnosticAdjustment), confidence,
				new[] { new RiskFactor("PL3001", "Combined diagnostic impact includes interaction adjustments", diagnosticAdjustment) });
			combined.ObfuscationBenefit = new BenefitScore((int)Math.Round((1.0 - benefitProduct) * 100.0), confidence);
			combined.Confidence = confidence;
			combined.Reasons.Add(new EstimateReason("PL0002",
				"Combined " + estimates.Count + " protection estimate(s) and " + interactions.Count + " interaction(s).", 0));
			if (plan != null && plan.ProtectionIds.Count > 0)
				combined.Reasons.Add(new EstimateReason("PL0003", "Plan: " + string.Join(", ", plan.ProtectionIds.ToArray()), 0));
			return combined;
		}

		static int ClampScore(int value) {
			return value < 0 ? 0 : (value > 100 ? 100 : value);
		}

		static ConfidenceLevel CombineConfidence(ConfidenceLevel current, ConfidenceLevel next) {
			if (current == ConfidenceLevel.Unknown)
				return next;
			if (next == ConfidenceLevel.Unknown)
				return current;
			return current <= next ? current : next;
		}

		CostModelContext CreateContext(ModuleDef module) {
			var model = new CostModelContext {
				ConfuserContext = context,
				IsRelease = true
			};
			if (module != null) {
				try {
					model.TargetFramework = TargetFrameworkInfo.FromModule(module);
				}
				catch {
					model.TargetFramework = TargetFrameworkInfo.FromModuleMetadata(module);
				}
			}
			return model;
		}

		static ProtectionCostEstimate UnsupportedEstimate(string protectionId) {
			var estimate = new ProtectionCostEstimate(protectionId);
			estimate.Confidence = ConfidenceLevel.Unknown;
			estimate.Reasons.Add(new EstimateReason("GEN0000", "No cost estimator is registered for protection '" + protectionId + "'.", 0));
			return estimate;
		}

		static ProtectionCostEstimate FailedEstimate(string protectionId, Exception ex) {
			var estimate = new ProtectionCostEstimate(protectionId);
			estimate.Confidence = ConfidenceLevel.Unknown;
			estimate.Reasons.Add(new EstimateReason("GEN0009", "Cost estimation failed: " + ex.Message, 0));
			return estimate;
		}

		static Dictionary<MethodDef, int> BuildIncomingCallCounts(ModuleDef module, IList<MethodDef> methods) {
			var counts = new Dictionary<MethodDef, int>();
			foreach (MethodDef method in methods) {
				if (!method.HasBody || method.Body == null)
					continue;

				foreach (Instruction instruction in method.Body.Instructions) {
					MethodDef called = ResolveLocalMethod(instruction.Operand, module);
					if (called == null)
						continue;

					int count;
					counts.TryGetValue(called, out count);
					counts[called] = count + 1;
				}
			}
			return counts;
		}

		static int CountIncomingCalls(ModuleDef module, MethodDef target) {
			if (module == null || target == null)
				return 0;

			int count = 0;
			foreach (TypeDef type in module.GetTypes()) {
				foreach (MethodDef method in type.Methods) {
					if (!method.HasBody || method.Body == null)
						continue;
					foreach (Instruction instruction in method.Body.Instructions) {
						if (ResolveLocalMethod(instruction.Operand, module) == target)
							count++;
					}
				}
			}
			return count;
		}

		static MethodDef ResolveLocalMethod(object operand, ModuleDef module) {
			var method = operand as IMethod;
			if (method == null)
				return null;

			var methodSpec = method as MethodSpec;
			if (methodSpec != null)
				method = methodSpec.Method;

			var methodDef = method as MethodDef;
			if (methodDef != null && methodDef.Module == module)
				return methodDef;

			return null;
		}
	}
}
