using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet;

namespace Confuser.Core.Services {
	/// <summary>
	///     Creates the built-in protection cost estimators.
	/// </summary>
	internal static class BuiltInProtectionCostEstimators {
		public static IEnumerable<IProtectionCostEstimator> CreateAll() {
			return new IProtectionCostEstimator[] {
				new RenameCostEstimator(),
				new ConstantsCostEstimator(),
				new ControlFlowCostEstimator(),
				new ReferenceProxyCostEstimator(),
				new ResourcesCostEstimator(),
				new AntiTamperCostEstimator(),
				new InvalidMetadataCostEstimator(),
				new AntiDebugCostEstimator(),
				new AntiDumpCostEstimator(),
				new IntegrityCostEstimator(),
				new TypeScramblerCostEstimator(),
				new CompressorCostEstimator()
			};
		}
	}

	internal abstract class ProtectionCostEstimatorBase : IProtectionCostEstimator {
		public abstract string ProtectionId { get; }

		public virtual ProtectionApplicability EvaluateApplicability(AnalysisContext context) {
			return ProtectionApplicability.Yes("The estimator supports this target.", ConfidenceLevel.Medium);
		}

		public virtual ProtectionCostEstimate EstimateMethod(MethodAnalysis method, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AddReason(estimate, "GEN0001", "This protection operates at module level.", 0);
			estimate.Confidence = ConfidenceLevel.High;
			return estimate;
		}

		public virtual ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AddReason(estimate, "GEN0001", "This protection operates at method level.", 0);
			estimate.Confidence = ConfidenceLevel.High;
			return estimate;
		}

		protected static EstimateRange<long> Bytes(long min, long max) {
			return new EstimateRange<long>(Math.Min(min, max), Math.Max(min, max));
		}

		protected static EstimateRange<double> Percent(double min, double max) {
			return new EstimateRange<double>(Math.Min(min, max), Math.Max(min, max));
		}

		protected static EstimateRange<TimeSpan> TimeMs(double min, double max) {
			min = Math.Max(0, Math.Min(min, max));
			max = Math.Max(min, max);
			return new EstimateRange<TimeSpan>(TimeSpan.FromMilliseconds(min), TimeSpan.FromMilliseconds(max));
		}

		protected static double Clamp(double value, double min, double max) {
			return value < min ? min : (value > max ? max : value);
		}

		protected static int Clamp(int value, int min, int max) {
			return value < min ? min : (value > max ? max : value);
		}

		protected static RiskScore Risk(int value, ConfidenceLevel confidence, params RiskFactor[] factors) {
			return new RiskScore(value, confidence, factors ?? new RiskFactor[0]);
		}

		protected static void AddReason(ProtectionCostEstimate estimate, string code, string description, int impact, string recommendation = null) {
			estimate.Reasons.Add(new EstimateReason(code, description, impact, recommendation));
		}

		protected static string GetStringParameter(ProtectionParameters parameters, CostModelContext context, IDnlibDef target, string name, string defaultValue) {
			if (parameters == null || context == null || context.ConfuserContext == null || target == null)
				return defaultValue;
			try {
				return parameters.GetParameter(context.ConfuserContext, target, name, defaultValue);
			}
			catch {
				return defaultValue;
			}
		}

		protected static int GetIntParameter(ProtectionParameters parameters, CostModelContext context, IDnlibDef target, string name, int defaultValue) {
			if (parameters == null || context == null || context.ConfuserContext == null || target == null)
				return defaultValue;
			try {
				return parameters.GetParameter(context.ConfuserContext, target, name, defaultValue);
			}
			catch {
				return defaultValue;
			}
		}

		protected static ConfidenceLevel CombineConfidence(ConfidenceLevel current, ConfidenceLevel next) {
			if (current == ConfidenceLevel.Unknown)
				return next;
			if (next == ConfidenceLevel.Unknown)
				return current;
			return current <= next ? current : next;
		}

		/// <summary>
		///     Aggregates method estimates into a module estimate. Size, build time and allocations
		///     are summed; percentages and benefit are weighted averages; risks keep the maximum.
		/// </summary>
		protected ProtectionCostEstimate AggregateMethods(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var result = new ProtectionCostEstimate(ProtectionId);
			if (module == null || module.Methods == null || module.Methods.Count == 0) {
				result.Confidence = ConfidenceLevel.High;
				AddReason(result, "GEN0002", "No methods are available for analysis.", 0);
				return result;
			}

			long outputMin = 0, outputMax = 0, allocationMin = 0, allocationMax = 0;
			TimeSpan buildMin = TimeSpan.Zero, buildMax = TimeSpan.Zero;
			double startupWeighted = 0, steadyWeighted = 0, weightSum = 0, benefitWeighted = 0;
			int compatibilityRisk = 0, runtimeRisk = 0, diagnosticImpact = 0;
			ConfidenceLevel confidence = ConfidenceLevel.Unknown;
			int analyzed = 0;

			foreach (MethodAnalysis method in module.Methods) {
				ProtectionCostEstimate estimate = EstimateMethod(method, parameters, context);
				if (estimate == null)
					continue;

				analyzed++;
				outputMin += Math.Min(estimate.OutputSizeBytes.Min, estimate.OutputSizeBytes.Max);
				outputMax += Math.Max(estimate.OutputSizeBytes.Min, estimate.OutputSizeBytes.Max);
				allocationMin += Math.Min(estimate.AllocationOverheadBytes.Min, estimate.AllocationOverheadBytes.Max);
				allocationMax += Math.Max(estimate.AllocationOverheadBytes.Min, estimate.AllocationOverheadBytes.Max);
				buildMin += estimate.BuildTime.Min;
				buildMax += estimate.BuildTime.Max;

				double weight = Math.Max(1, method.Features != null ? method.Features.IlBytes : 1);
				weightSum += weight;
				startupWeighted += ((estimate.StartupOverheadPercent.Min + estimate.StartupOverheadPercent.Max) / 2.0) * weight;
				steadyWeighted += ((estimate.SteadyStateOverheadPercent.Min + estimate.SteadyStateOverheadPercent.Max) / 2.0) * weight;
				benefitWeighted += estimate.ObfuscationBenefit.Value * weight;
				compatibilityRisk = Math.Max(compatibilityRisk, estimate.CompatibilityRisk.Value);
				runtimeRisk = Math.Max(runtimeRisk, estimate.RuntimeRisk.Value);
				diagnosticImpact = Math.Max(diagnosticImpact, estimate.DiagnosticImpact.Value);
				confidence = CombineConfidence(confidence, estimate.Confidence);
			}

			if (analyzed == 0) {
				result.Confidence = ConfidenceLevel.High;
				AddReason(result, "GEN0002", "No methods are available for analysis.", 0);
				return result;
			}

			result.OutputSizeBytes = Bytes(outputMin, outputMax);
			result.AllocationOverheadBytes = Bytes(allocationMin, allocationMax);
			result.BuildTime = new EstimateRange<TimeSpan>(buildMin <= buildMax ? buildMin : buildMax, buildMin <= buildMax ? buildMax : buildMin);

			double startup = weightSum > 0 ? startupWeighted / weightSum : 0;
			double steady = weightSum > 0 ? steadyWeighted / weightSum : 0;
			result.StartupOverheadPercent = Percent(startup, startup * 1.4);
			result.SteadyStateOverheadPercent = Percent(steady, steady * 1.4);
			result.CompatibilityRisk = Risk(compatibilityRisk, CombineConfidence(confidence, ConfidenceLevel.Low),
				new RiskFactor("AGG0001", "Highest method compatibility risk in the module", compatibilityRisk));
			result.RuntimeRisk = Risk(runtimeRisk, CombineConfidence(confidence, ConfidenceLevel.Low),
				new RiskFactor("AGG0002", "Highest method runtime risk in the module", runtimeRisk));
			result.DiagnosticImpact = Risk(diagnosticImpact, CombineConfidence(confidence, ConfidenceLevel.Low),
				new RiskFactor("AGG0003", "Highest method diagnostic impact in the module", diagnosticImpact));
			result.ObfuscationBenefit = new BenefitScore(weightSum > 0 ? (int)Math.Round(benefitWeighted / weightSum) : 0, confidence);
			result.Confidence = confidence;
			AddReason(result, "AGG1001", "Aggregated from " + analyzed + " method estimates.", 0);
			return result;
		}
	}

	internal sealed class RenameCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "rename"; }
		}

		public override ProtectionCostEstimate EstimateMethod(MethodAnalysis method, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			MethodFeatureVector features = method.Features;
			if (features == null) {
				estimate.Confidence = ConfidenceLevel.Unknown;
				return estimate;
			}

			double buildMin = 0.01, buildMax = 0.05;
			if (features.IsGeneric) {
				buildMin *= 1.5;
				buildMax *= 1.5;
			}
			if (features.IsAsyncStateMachine || features.IsIteratorStateMachine) {
				buildMin *= 1.4;
				buildMax *= 1.4;
			}
			estimate.BuildTime = TimeMs(buildMin, buildMax);

			var factors = new List<RiskFactor>();
			int compatibility = 2;
			if (features.IsPublic) {
				compatibility += 12;
				factors.Add(new RiskFactor("RN1001", "Public method is part of the exposed API", 12, "Use a rename exclusion or a public API rule if callers rely on the name."));
			}
			if (features.IsPInvoke) {
				compatibility += 10;
				factors.Add(new RiskFactor("RN1002", "P/Invoke method name may be consumed by native code", 10, "Preserve the name of native interop methods."));
			}
			if (features.ReflectionCallCount > 0) {
				compatibility += 8;
				factors.Add(new RiskFactor("RN1003", "Method performs reflection-like calls", 8, "Check whether member names are used dynamically."));
			}
			if (features.IsPropertyAccessor) {
				compatibility += 4;
				factors.Add(new RiskFactor("RN1004", "Property accessor may be referenced by name (WPF, serializers)", 4, "Check binding and serialization paths."));
			}
			if (features.IsEntryPoint)
				compatibility += 4;
			estimate.CompatibilityRisk = Risk(compatibility, ConfidenceLevel.Low, factors.ToArray());
			estimate.RuntimeRisk = Risk(0, ConfidenceLevel.High);
			estimate.DiagnosticImpact = Risk(25, ConfidenceLevel.Medium,
				new RiskFactor("RN2001", "Renaming reduces stack trace readability", 25));
			estimate.ObfuscationBenefit = new BenefitScore(features.IsPublic ? 45 : (features.IsPInvoke ? 40 : 78), ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Medium;

			AddReason(estimate, "RN0001", "Symbol renaming has no runtime cost.", 0);
			if (features.IsPublic)
				AddReason(estimate, "RN0002", "Method is public: compatibility risk is higher and benefit is lower.", 10);
			else
				AddReason(estimate, "RN0003", "Method is non-public: good candidate for renaming.", -10);
			return estimate;
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AssemblyFeatureVector features = module.Features;
			int methodCount = module.Methods != null ? module.Methods.Count : 0;
			estimate.OutputSizeBytes = Bytes(0, Math.Max(0, methodCount * 2L));
			estimate.BuildTime = TimeMs(0.05 + methodCount * 0.002, 0.2 + methodCount * 0.01);

			var factors = new List<RiskFactor>();
			int compatibility = 4;
			if (features.PublicApiCount > 0) {
				int weight = Math.Min(25, features.PublicApiCount / 4);
				compatibility += weight;
				factors.Add(new RiskFactor("RN1101", features.PublicApiCount + " public API method(s) are exposed", weight));
			}
			if (features.ReflectionRiskCount > 0) {
				int weight = Math.Min(20, features.ReflectionRiskCount * 2);
				compatibility += weight;
				factors.Add(new RiskFactor("RN1102", features.ReflectionRiskCount + " method(s) use reflection-like calls", weight));
			}
			if (features.XamlReferenceCount > 0 || features.UsesWpf) {
				int weight = Math.Min(25, 10 + features.XamlReferenceCount * 3);
				compatibility += weight;
				factors.Add(new RiskFactor("RN1103", "WPF/XAML references require BAML-aware renaming", weight));
			}
			if (features.IsStrongNamed) {
				compatibility += 4;
				factors.Add(new RiskFactor("RN1104", "Strong-name signing may require resigning", 4));
			}
			estimate.CompatibilityRisk = Risk(compatibility, ConfidenceLevel.Low, factors.ToArray());
			estimate.RuntimeRisk = Risk(0, ConfidenceLevel.High);
			estimate.DiagnosticImpact = Risk(30, ConfidenceLevel.Medium,
				new RiskFactor("RN2101", "Renaming reduces stack trace and symbol readability", 30));
			estimate.ObfuscationBenefit = new BenefitScore(Clamp(75 - features.PublicApiCount / 10, 35, 90), ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Medium;
			AddReason(estimate, "RN0010", "Analyzed " + methodCount + " methods and " + features.TypeCount + " types.", 0);
			return estimate;
		}
	}

	internal sealed class ConstantsCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "constants"; }
		}

		public override ProtectionCostEstimate EstimateMethod(MethodAnalysis method, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			MethodFeatureVector features = method.Features;
			if (features == null) {
				estimate.Confidence = ConfidenceLevel.Unknown;
				return estimate;
			}

			int constants = features.StringLiteralCount + features.ConstantLiteralCount;
			if (constants == 0 || !features.HasBody) {
				estimate.Confidence = ConfidenceLevel.High;
				AddReason(estimate, "CT0001", "Method contains no encodable constants.", 0);
				return estimate;
			}

			long minBytes = features.StringLiteralCount * 4L + features.ConstantLiteralCount * 2L + 24;
			long maxBytes = features.StringLiteralCount * 16L + features.ConstantLiteralCount * 8L + 96;
			estimate.OutputSizeBytes = Bytes(minBytes, maxBytes);

			double buildPerConstant = 0.01;
			estimate.BuildTime = TimeMs(constants * buildPerConstant * 0.5, constants * buildPerConstant * 2.0);
			double hot = 0.5 + features.HotPathLikelihood;
			estimate.SteadyStateOverheadPercent = Percent(constants * 0.01 * hot, constants * 0.07 * hot);
			estimate.StartupOverheadPercent = Percent(0, 0.02);
			long allocMin = features.StringLiteralCount * 32L;
			long allocMax = features.StringLiteralCount * 128L;
			estimate.AllocationOverheadBytes = Bytes(allocMin, allocMax);

			var factors = new List<RiskFactor>();
			int compatibility = 4;
			if (features.ReflectionCallCount > 0) {
				compatibility += 15;
				factors.Add(new RiskFactor("CT1001", "Method performs reflection-like calls; string literals may be member names", 15, "Exclude reflection-sensitive strings or preserve them."));
			}
			if (features.IsPInvoke) {
				compatibility += 5;
				factors.Add(new RiskFactor("CT1002", "P/Invoke method may use literal names in native interop", 5));
			}
			estimate.CompatibilityRisk = Risk(compatibility, ConfidenceLevel.Low, factors.ToArray());
			estimate.RuntimeRisk = Risk(Clamp((int)(5 + features.StringLiteralCount * 2 + hot * 20), 0, 100), ConfidenceLevel.Low,
				new RiskFactor("CT2001", "Decoding literals adds work on each access", Clamp((int)(features.StringLiteralCount * 2), 0, 100)));
			estimate.DiagnosticImpact = Risk(30, ConfidenceLevel.Medium,
				new RiskFactor("CT2101", "Encoded constants reduce the readability of literals", 30));
			int benefit = Clamp(20 + constants * 4 + features.StringLiteralCount * 6, 15, 95);
			estimate.ObfuscationBenefit = new BenefitScore(benefit, ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Medium;

			AddReason(estimate, "CT0010", features.StringLiteralCount + " string literal(s) and " + features.ConstantLiteralCount + " numeric constant(s) detected.", benefit);
			if (features.HotPathLikelihood >= 0.5)
				AddReason(estimate, "CT0011", "Method is likely on a hot path: steady-state decoding overhead may be noticeable.", 10, "Consider excluding this method from constants protection.");
			return estimate;
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			long literals = 0;
			if (module != null && module.Methods != null) {
				foreach (MethodAnalysis method in module.Methods) {
					if (method.Features != null)
						literals += method.Features.StringLiteralCount + method.Features.ConstantLiteralCount;
				}
			}
			if (literals == 0) {
				var empty = new ProtectionCostEstimate(ProtectionId);
				empty.Confidence = ConfidenceLevel.High;
				AddReason(empty, "CT0002", "No methods contain encodable constants.", 0);
				return empty;
			}

			ProtectionCostEstimate estimate = AggregateMethods(module, parameters, context);
			estimate.OutputSizeBytes = Bytes(estimate.OutputSizeBytes.Min + 2048, estimate.OutputSizeBytes.Max + 8192);
			AddReason(estimate, "CT0100", "Includes the injected runtime decoder and encoded constants table.", 0);
			return estimate;
		}
	}

	internal sealed class ControlFlowCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "ctrl flow"; }
		}

		public override ProtectionCostEstimate EstimateMethod(MethodAnalysis method, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			MethodFeatureVector features = method.Features;
			if (features == null || !features.HasBody || features.InstructionCount == 0) {
				estimate.Confidence = ConfidenceLevel.High;
				AddReason(estimate, "CF0001", "Method has no IL body.", 0);
				return estimate;
			}

			int intensity = Clamp(GetIntParameter(parameters, context, method.Method, "intensity", 60), 0, 100);
			int depth = Clamp(GetIntParameter(parameters, context, method.Method, "depth", 4), 0, 16);
			string type = GetStringParameter(parameters, context, method.Method, "type", "Flatten");
			bool jump = string.Equals(type, "Jump", StringComparison.OrdinalIgnoreCase);
			bool flatten = string.Equals(type, "Flatten", StringComparison.OrdinalIgnoreCase);

			double factor = (jump ? 1.15 : flatten ? 1.55 : 1.35) + (intensity / 100.0) * 1.4 + Math.Min(depth, 8) * 0.03;
			if (features.SwitchCaseCount > 0 || features.BasicBlockCount > 16)
				factor += 0.15;
			factor = Clamp(factor, 1.05, 4.5);
			long minBytes = (long)(features.IlBytes * (factor * 0.75 - 1)) + features.BasicBlockCount * 8L;
			long maxBytes = (long)(features.IlBytes * (factor * 1.35 - 1)) + features.BasicBlockCount * 32L;
			estimate.OutputSizeBytes = Bytes(Math.Max(0, minBytes), Math.Max(0, maxBytes));

			double buildFactor = 0.0004 + depth * 0.00008 + intensity * 0.000004;
			estimate.BuildTime = TimeMs(Math.Max(0.01, features.InstructionCount * buildFactor * 0.5),
				Math.Max(0.02, features.InstructionCount * buildFactor * 1.5));

			double hot = 0.5 + features.HotPathLikelihood;
			double runtimeMin = (features.BasicBlockCount * 0.015 + features.BranchCount * 0.02) * hot;
			double runtimeMax = (features.BasicBlockCount * 0.045 + features.BranchCount * 0.06 + features.LoopCount * 0.05) * hot;
			estimate.SteadyStateOverheadPercent = Percent(runtimeMin, runtimeMax);
			estimate.StartupOverheadPercent = Percent(features.IsEntryPoint || features.IsModuleInitializer ? runtimeMin * 0.5 : 0,
				features.IsEntryPoint || features.IsModuleInitializer ? runtimeMax * 0.5 : runtimeMax * 0.1);
			estimate.AllocationOverheadBytes = Bytes(0, 0);

			var compatibilityFactors = new List<RiskFactor>();
			int compatibility = 5;
			if (features.ExceptionHandlerCount > 0) {
				compatibility += 8;
				compatibilityFactors.Add(new RiskFactor("CF1001", features.ExceptionHandlerCount + " exception handler(s) present", 8));
			}
			if (features.MaxExceptionNesting > 1) {
				compatibility += 6;
				compatibilityFactors.Add(new RiskFactor("CF1002", "Nested exception handlers increase mangling sensitivity", 6));
			}
			if (features.IsAsyncStateMachine) {
				compatibility += 4;
				compatibilityFactors.Add(new RiskFactor("CF1003", "Async state machine method", 4));
			}
			if (features.IsIteratorStateMachine) {
				compatibility += 3;
				compatibilityFactors.Add(new RiskFactor("CF1004", "Iterator state machine method", 3));
			}
			estimate.CompatibilityRisk = Risk(compatibility, ConfidenceLevel.Medium, compatibilityFactors.ToArray());

			int runtimeRisk = Clamp((int)(10 + features.BasicBlockCount * 0.5 + features.HotPathLikelihood * 25 + (features.IsAsyncStateMachine ? 20 : 0)), 0, 100);
			var runtimeFactors = new List<RiskFactor>();
			runtimeFactors.Add(new RiskFactor("CF2001", features.BasicBlockCount + " basic blocks and " + features.BranchCount + " branch instruction(s)", Clamp((int)(features.BasicBlockCount * 0.5), 0, 100)));
			if (features.HotPathLikelihood >= 0.5)
				runtimeFactors.Add(new RiskFactor("CF2002", "Likely hot path method", (int)(features.HotPathLikelihood * 25), "Prefer a lower intensity or exclude this method."));
			estimate.RuntimeRisk = Risk(runtimeRisk, ConfidenceLevel.Low, runtimeFactors.ToArray());

			int diagnostic = Clamp(45 + features.BranchCount + features.BasicBlockCount / 2, 45, 90);
			estimate.DiagnosticImpact = Risk(diagnostic, ConfidenceLevel.Medium,
				new RiskFactor("CF2101", "Control-flow mangling makes decompiled output and stack traces harder to read", diagnostic));

			int benefit = Clamp(35 + (int)Math.Min(40, features.IlBytes / 64.0) + features.CyclomaticComplexity / 2, 25, 95);
			estimate.ObfuscationBenefit = new BenefitScore(benefit, ConfidenceLevel.Medium);
			estimate.Confidence = (features.ExceptionHandlerCount > 0 || features.IsAsyncStateMachine) ? ConfidenceLevel.Low : ConfidenceLevel.Medium;

			AddReason(estimate, "CF0010", features.BasicBlockCount + " basic block(s), " + features.BranchCount + " branch instruction(s), type=" + type + ", intensity=" + intensity + ", depth=" + depth + ".", benefit);
			if (features.ExceptionHandlerCount > 0)
				AddReason(estimate, "CF0011", "Exception handlers complicate control-flow flattening.", 10, "Consider using a lighter control-flow configuration.");
			if (features.HotPathLikelihood >= 0.5)
				AddReason(estimate, "CF0012", "Method is likely on a hot path.", 10, "Consider reducing intensity or excluding this method.");
			return estimate;
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			return AggregateMethods(module, parameters, context);
		}
	}

	internal sealed class ReferenceProxyCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "ref proxy"; }
		}

		public override ProtectionCostEstimate EstimateMethod(MethodAnalysis method, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			MethodFeatureVector features = method.Features;
			if (features == null || features.CallCount == 0 || !features.HasBody) {
				estimate.Confidence = ConfidenceLevel.High;
				AddReason(estimate, "RP0001", "Method contains no external call sites.", 0);
				return estimate;
			}

			string mode = GetStringParameter(parameters, context, method.Method, "mode", "Token");
			string encoding = GetStringParameter(parameters, context, method.Method, "encoding", "Normal");
			bool strong = string.Equals(mode, "Strong", StringComparison.OrdinalIgnoreCase);
			bool token = string.Equals(mode, "Token", StringComparison.OrdinalIgnoreCase) ||
			             string.Equals(mode, "V2", StringComparison.OrdinalIgnoreCase);
			bool x86 = !token && string.Equals(encoding, "x86", StringComparison.OrdinalIgnoreCase);

			long minBytes = features.CallCount * (strong ? 32L : token ? 20L : 16L);
			long maxBytes = features.CallCount * (strong ? 128L : token ? 72L : 64L) + (x86 ? 64 : 0);
			if (strong && features.CallCount > 0) {
				minBytes += 64;
				maxBytes += 256;
			}
			else if (token && features.CallCount > 0) {
				minBytes += 32;
				maxBytes += 160;
			}
			estimate.OutputSizeBytes = Bytes(minBytes, maxBytes);
			double perCall = strong ? 0.004 : token ? 0.0025 : 0.002;
			estimate.BuildTime = TimeMs(features.CallCount * perCall * 0.5, features.CallCount * perCall * 2.0);

			double hot = 0.5 + features.HotPathLikelihood;
			double minOverhead = features.CallCount * (token ? 0.025 : 0.02) * hot;
			double maxOverhead = features.CallCount * (token ? 0.22 : 0.2) * hot + features.LoopCount * 0.03;
			estimate.SteadyStateOverheadPercent = Percent(minOverhead, maxOverhead);
			estimate.StartupOverheadPercent = Percent(0, Math.Min(0.5, maxOverhead * 0.05));
			estimate.AllocationOverheadBytes = Bytes(0, strong ? features.CallCount * 24L : 0);

			estimate.CompatibilityRisk = Risk(6, ConfidenceLevel.Low,
				new RiskFactor("RP1001", "Proxy signatures repeat parameter types and can interact with reflection", 6));
			int runtimeRisk = Clamp((int)(8 + features.CallCount * 0.8 + features.HotPathLikelihood * 30 + (strong ? 8 : token ? 4 : 0)), 0, 100);
			var runtimeFactors = new List<RiskFactor>();
			runtimeFactors.Add(new RiskFactor("RP2001", features.CallCount + " call site(s) may lose inlining opportunities", Clamp((int)(features.CallCount * 0.8), 0, 100)));
			if (features.HotPathLikelihood >= 0.5)
				runtimeFactors.Add(new RiskFactor("RP2002", "Likely hot path method", 20, "Consider excluding hot methods from reference proxy."));
			if (features.LoopCount > 0)
				runtimeFactors.Add(new RiskFactor("RP2003", "Proxy calls occur inside a loop", 10));
			estimate.RuntimeRisk = Risk(runtimeRisk, ConfidenceLevel.Low, runtimeFactors.ToArray());
			estimate.DiagnosticImpact = Risk(25 + Math.Min(30, features.CallCount), ConfidenceLevel.Medium,
				new RiskFactor("RP2101", "Reference proxies obscure call sites", 25));
			estimate.ObfuscationBenefit = new BenefitScore(Clamp(25 + features.CallCount * 4 + features.VirtualCallCount * 2, 20, 95), ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Medium;

			AddReason(estimate, "RP0010", features.CallCount + " call site(s) detected (mode=" + mode + ", encoding=" + encoding + ").", 0);
			if (features.HotPathLikelihood >= 0.5)
				AddReason(estimate, "RP0011", "Method is likely on a hot path.", 10, "Exclude hot methods or use a lighter proxy mode.");
			return estimate;
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			return AggregateMethods(module, parameters, context);
		}
	}

	internal sealed class ResourcesCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "resources"; }
		}

		public override ProtectionApplicability EvaluateApplicability(AnalysisContext context) {
			if (context != null && context.Method != null)
				return ProtectionApplicability.No("Resources protection targets modules.", ConfidenceLevel.High);
			return ProtectionApplicability.Yes("Resource protection applies to modules with resources.", ConfidenceLevel.Medium);
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AssemblyFeatureVector features = module.Features;
			if (features.ResourceCount == 0 || features.ResourceBytes == 0) {
				estimate.Confidence = ConfidenceLevel.High;
				AddReason(estimate, "RS0001", "Module contains no embedded resources.", 0);
				return estimate;
			}

			bool hasPrecompressed = false;
			foreach (Resource resource in module.Module.Resources) {
				string name = UTF8String.ToSystemStringOrEmpty(resource.Name).ToLowerInvariant();
				if (name.EndsWith(".png") || name.EndsWith(".jpg") || name.EndsWith(".jpeg") ||
				    name.EndsWith(".gif") || name.EndsWith(".zip") || name.EndsWith(".gz") ||
				    name.EndsWith(".br") || name.EndsWith(".mp3") || name.EndsWith(".mp4") ||
				    name.EndsWith(".woff") || name.EndsWith(".woff2")) {
					hasPrecompressed = true;
					break;
				}
			}

			double ratio = hasPrecompressed ? 0.20 : 0.65;
			long minDelta = -(long)(features.ResourceBytes * (ratio + 0.15));
			long maxDelta = -(long)(features.ResourceBytes * Math.Max(0, ratio - 0.25));
			estimate.OutputSizeBytes = Bytes(minDelta, maxDelta);
			estimate.BuildTime = TimeMs(0.1 + features.ResourceCount * 0.2 + features.ResourceBytes / 1024.0 * 0.02,
				0.5 + features.ResourceCount * 1.0 + features.ResourceBytes / 1024.0 * 0.15);

			double startupMin = Math.Min(2.5, features.ResourceBytes / 1048576.0 * 0.5);
			double startupMax = Math.Min(6.0, features.ResourceBytes / 1048576.0 * 2.0 + 0.2);
			estimate.StartupOverheadPercent = Percent(startupMin, startupMax);
			estimate.SteadyStateOverheadPercent = Percent(0, Math.Min(0.5, startupMax * 0.1));
			estimate.AllocationOverheadBytes = Bytes(features.ResourceBytes / 4, features.ResourceBytes);

			var factors = new List<RiskFactor>();
			int compatibility = 8;
			if (features.XamlReferenceCount > 0 || features.UsesWpf) {
				compatibility += 12;
				factors.Add(new RiskFactor("RS1001", "WPF/XAML resources may rely on resource names and streaming behavior", 12));
			}
			if (hasPrecompressed) {
				compatibility += 2;
				factors.Add(new RiskFactor("RS1002", "Some resources are already compressed", 2, "Compression benefit may be limited."));
			}
			estimate.CompatibilityRisk = Risk(compatibility, ConfidenceLevel.Low, factors.ToArray());
			estimate.RuntimeRisk = Risk(Clamp((int)(5 + features.ResourceBytes / 1048576.0 * 8), 0, 100), ConfidenceLevel.Low,
				new RiskFactor("RS2001", "Resource decompression adds startup work", Clamp((int)(features.ResourceBytes / 1048576.0 * 8), 0, 100)));
			estimate.DiagnosticImpact = Risk(15, ConfidenceLevel.Medium,
				new RiskFactor("RS2101", "Encrypted resources are harder to inspect", 15));
			estimate.ObfuscationBenefit = new BenefitScore(Clamp(50 + features.ResourceCount * 2, 40, 85), ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Low;

			AddReason(estimate, "RS0010", features.ResourceCount + " resource(s), " + features.ResourceBytes + " bytes total.", 0);
			if (hasPrecompressed)
				AddReason(estimate, "RS0011", "Pre-compressed resources detected: size reduction is expected to be limited.", 5, "Exclude already compressed resources.");
			return estimate;
		}
	}

	internal sealed class AntiTamperCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "anti tamper"; }
		}

		static bool IsAutoJit(ModuleDef module, string mode) {
			if (string.Equals(mode, "JIT", StringComparison.OrdinalIgnoreCase))
				return true;
			if (!string.Equals(mode, "Auto", StringComparison.OrdinalIgnoreCase) || module == null)
				return false;
			if (module.Kind == ModuleKind.Dll && module.IsClr20)
				return true;
			try {
				return TargetFrameworkInfo.FromModule(module).IsModernDotNet;
			}
			catch {
				return false;
			}
		}

		public override ProtectionCostEstimate EstimateMethod(MethodAnalysis method, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			MethodFeatureVector features = method.Features;
			if (features == null || !features.HasBody || features.IlBytes == 0) {
				estimate.Confidence = ConfidenceLevel.High;
				AddReason(estimate, "AT0001", "Method has no IL body to encrypt.", 0);
				return estimate;
			}

			string mode = GetStringParameter(parameters, context, method.Method, "mode", "Auto");
			bool jit = IsAutoJit(method.Method != null ? method.Method.Module : null, mode);
			estimate.BuildTime = TimeMs(Math.Max(0.005, features.IlBytes * 0.0004), Math.Max(0.01, features.IlBytes * 0.002));
			estimate.OutputSizeBytes = Bytes(features.IlBytes / 4L, features.IlBytes + 0);
			estimate.StartupOverheadPercent = Percent(0, jit ? 0.05 : 0.2);
			estimate.SteadyStateOverheadPercent = Percent(0, 0.02);
			estimate.AllocationOverheadBytes = Bytes(0, jit ? 32 : 0);

			var factors = new List<RiskFactor>();
			int compatibility = 4;
			if (features.IsPInvoke || features.ContainsUnsafePatterns) {
				compatibility += 8;
				factors.Add(new RiskFactor("AT1001", "Native or unsafe code patterns are sensitive to tampering", 8));
			}
			estimate.CompatibilityRisk = Risk(compatibility, ConfidenceLevel.Low, factors.ToArray());
			estimate.RuntimeRisk = Risk(Clamp((int)(5 + features.HotPathLikelihood * 10), 0, 100), ConfidenceLevel.Low);
			estimate.DiagnosticImpact = Risk(60, ConfidenceLevel.Medium,
				new RiskFactor("AT2101", "Encrypted method bodies complicate debugging", 60));
			estimate.ObfuscationBenefit = new BenefitScore(88, ConfidenceLevel.High);
			estimate.Confidence = ConfidenceLevel.Medium;
			AddReason(estimate, "AT0010", "Method IL is " + features.IlBytes + " bytes; mode=" + mode + ".", 0);
			return estimate;
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AssemblyFeatureVector features = module.Features;
			if (features.MethodCount == 0 || features.TotalIlBytes == 0) {
				estimate.Confidence = ConfidenceLevel.High;
				AddReason(estimate, "AT0002", "Module has no methods with IL.", 0);
				return estimate;
			}

			string mode = "Auto";
			if (context != null && context.ConfuserContext != null && parameters != null && module.Module != null)
				mode = GetStringParameter(parameters, context, module.Module, "mode", mode);
			bool jit = IsAutoJit(module.Module, mode);

			long ilBytes = features.TotalIlBytes;
			estimate.OutputSizeBytes = Bytes(ilBytes / 2, ilBytes + features.MethodCount * 32L);
			estimate.BuildTime = TimeMs(0.5 + ilBytes * 0.002, 2.0 + ilBytes * 0.01 + features.MethodCount * 0.05);
			double startupMin = jit ? 0.05 : 0.2;
			double startupMax = jit ? 0.8 : 1.5;
			estimate.StartupOverheadPercent = Percent(Math.Min(startupMin, Math.Max(0.01, ilBytes / 1048576.0 * 0.05)),
				Math.Min(3.0, startupMax + ilBytes / 1048576.0 * 0.5));
			estimate.SteadyStateOverheadPercent = Percent(0, Math.Min(0.4, 0.05 + ilBytes / 1048576.0 * 0.05));
			estimate.AllocationOverheadBytes = Bytes(0, jit ? features.MethodCount * 32L : 0);

			var compatibilityFactors = new List<RiskFactor>();
			var runtimeFactors = new List<RiskFactor>();
			int compatibility = 6;
			if (module.Module != null && !module.Module.IsILOnly) {
				compatibility += 15;
				compatibilityFactors.Add(new RiskFactor("AT1101", "Mixed-mode module is sensitive to tampering", 15));
			}
			if (features.HasReadyToRun) {
				compatibility += 20;
				compatibilityFactors.Add(new RiskFactor("AT1102", "ReadyToRun image has a managed native header", 20, "Disable ReadyToRun for protected builds."));
				runtimeFactors.Add(new RiskFactor("AT2102", "ReadyToRun native header cannot be protected as IL", 20));
			}
			if (features.IsStrongNamed) {
				compatibility += 5;
				compatibilityFactors.Add(new RiskFactor("AT1103", "Strong-name signature must be regenerated", 5));
			}
			if (features.XamlReferenceCount > 0 || features.UsesWpf) {
				compatibility += 4;
				compatibilityFactors.Add(new RiskFactor("AT1104", "WPF/XAML startup path is affected by startup decryption", 4));
			}
			int pInvokeCount = 0;
			if (module.Methods != null) {
				foreach (MethodAnalysis method in module.Methods) {
					if (method.Features != null && method.Features.IsPInvoke)
						pInvokeCount++;
				}
			}
			if (pInvokeCount > 0) {
				compatibility += 5;
				compatibilityFactors.Add(new RiskFactor("AT1105", pInvokeCount + " P/Invoke method(s) present", 5));
			}
			estimate.CompatibilityRisk = Risk(compatibility, ConfidenceLevel.Low, compatibilityFactors.ToArray());
			int runtimeRisk = Clamp((int)(10 + (features.HasReadyToRun ? 20 : 0) + ilBytes / 1048576.0 * 4), 0, 100);
			runtimeFactors.Add(new RiskFactor("AT2101", "Section decryption and JIT hooking add startup work", Clamp((int)(10 + ilBytes / 1048576.0 * 4), 0, 100)));
			estimate.RuntimeRisk = Risk(runtimeRisk, ConfidenceLevel.Low, runtimeFactors.ToArray());
			estimate.DiagnosticImpact = Risk(80, ConfidenceLevel.Medium,
				new RiskFactor("AT2201", "Anti-tamper significantly complicates debugging, dumps and crash analysis", 80));
			estimate.ObfuscationBenefit = new BenefitScore(92, ConfidenceLevel.High);
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "AT0010", features.MethodCount + " method(s), " + ilBytes + " IL byte(s), mode=" + mode + ".", 0);
			if (features.HasReadyToRun)
				AddReason(estimate, "AT0011", "ReadyToRun image detected.", 20, "Rebuild without ReadyToRun before enabling anti-tamper.");
			return estimate;
		}
	}

	internal sealed class InvalidMetadataCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "invalid metadata"; }
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AssemblyFeatureVector features = module.Features;
			estimate.OutputSizeBytes = Bytes(128, 2048);
			estimate.BuildTime = TimeMs(0.1, 1.0);
			estimate.StartupOverheadPercent = Percent(0, 0.05);
			estimate.SteadyStateOverheadPercent = Percent(0, 0);

			var factors = new List<RiskFactor>();
			int compatibility = 12;
			if (features.ReflectionRiskCount > 0) {
				int weight = Math.Min(25, features.ReflectionRiskCount * 3);
				compatibility += weight;
				factors.Add(new RiskFactor("IM1001", features.ReflectionRiskCount + " method(s) use reflection-like calls", weight, "Exclude modules relying heavily on reflection."));
			}
			if (features.UsesWpf || features.XamlReferenceCount > 0) {
				compatibility += 10;
				factors.Add(new RiskFactor("IM1002", "WPF/XAML tooling may be sensitive to malformed metadata", 10));
			}
			estimate.CompatibilityRisk = Risk(compatibility, ConfidenceLevel.Low, factors.ToArray());
			estimate.RuntimeRisk = Risk(4, ConfidenceLevel.Medium);
			estimate.DiagnosticImpact = Risk(85, ConfidenceLevel.High,
				new RiskFactor("IM2001", "Invalid metadata intentionally breaks decompilers and metadata tools", 85));
			estimate.ObfuscationBenefit = new BenefitScore(55, ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Medium;
			AddReason(estimate, "IM0010", "Metadata table perturbation has negligible runtime cost.", 0);
			return estimate;
		}
	}

	internal sealed class AntiDebugCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "anti debug"; }
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			estimate.OutputSizeBytes = Bytes(512, 4096);
			estimate.BuildTime = TimeMs(0.2, 1.5);
			estimate.StartupOverheadPercent = Percent(0.02, 0.3);
			estimate.SteadyStateOverheadPercent = Percent(0, 0.1);
			estimate.CompatibilityRisk = Risk(8, ConfidenceLevel.Low,
				new RiskFactor("AD1001", "Debugger detection can interact with diagnostics and profiling tools", 8));
			estimate.RuntimeRisk = Risk(8, ConfidenceLevel.Low);
			estimate.DiagnosticImpact = Risk(35, ConfidenceLevel.Medium,
				new RiskFactor("AD2001", "Anti-debug makes debugging protected builds harder", 35));
			estimate.ObfuscationBenefit = new BenefitScore(50, ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Medium;
			AddReason(estimate, "AD0010", "Runtime debugger checks add small startup and steady-state overhead.", 0);
			return estimate;
		}
	}

	internal sealed class AntiDumpCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "anti dump"; }
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			estimate.OutputSizeBytes = Bytes(1024, 5120);
			estimate.BuildTime = TimeMs(0.3, 2.0);
			estimate.StartupOverheadPercent = Percent(0.05, 0.4);
			estimate.SteadyStateOverheadPercent = Percent(0, 0.2);
			estimate.CompatibilityRisk = Risk(12, ConfidenceLevel.Low,
				new RiskFactor("AU1001", "Anti-dump interacts with process memory and native APIs", 12));
			estimate.RuntimeRisk = Risk(12, ConfidenceLevel.Low);
			estimate.DiagnosticImpact = Risk(30, ConfidenceLevel.Medium,
				new RiskFactor("AU2001", "Anti-dump obscures memory diagnostics", 30));
			estimate.ObfuscationBenefit = new BenefitScore(55, ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Medium;
			AddReason(estimate, "AU0010", "Runtime memory protection adds small overhead.", 0);
			return estimate;
		}
	}

	internal sealed class IntegrityCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "integrity"; }
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AssemblyFeatureVector features = module.Features;
			long payload = features.TotalIlBytes + features.ResourceBytes;
			estimate.OutputSizeBytes = Bytes(4096 + features.ResourceCount * 32L + features.MethodCount * 40L, 16384 + features.ResourceCount * 64L + features.MethodCount * 72L);
			estimate.BuildTime = TimeMs(0.8 + payload / 1048576.0 * 8, 3.0 + payload / 1048576.0 * 30);
			estimate.StartupOverheadPercent = Percent(0.2 + Math.Min(2.5, payload / 1048576.0 * 0.5), 0.8 + Math.Min(5.0, payload / 1048576.0 * 1.5));
			estimate.SteadyStateOverheadPercent = Percent(0, 0.1);
			estimate.CompatibilityRisk = Risk(features.IsStrongNamed ? 12 : 8, ConfidenceLevel.Low,
				new RiskFactor("IN1001", "Integrity manifest verification depends on stable resources, load order and file-based PE verification", features.IsStrongNamed ? 12 : 8));
			estimate.RuntimeRisk = Risk(16, ConfidenceLevel.Low,
				new RiskFactor("IN2001", "Signed manifest, resource, per-method IL and PE hashing add startup work", 16));
			estimate.DiagnosticImpact = Risk(25, ConfidenceLevel.Medium,
				new RiskFactor("IN2101", "Integrity failures are reported through a custom runtime path", 25));
			estimate.ObfuscationBenefit = new BenefitScore(78, ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "IN0010", "Signed manifest covers " + features.ResourceCount + " resource(s), " + features.MethodCount + " method body(ies) and the PE image; reactions are configurable.", 0);
			return estimate;
		}
	}

	internal sealed class TypeScramblerCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "typescramble"; }
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AssemblyFeatureVector features = module.Features;
			estimate.OutputSizeBytes = Bytes(features.TypeCount * 8L, features.TypeCount * 48L);
			estimate.BuildTime = TimeMs(0.1 + features.TypeCount * 0.005, 0.5 + features.TypeCount * 0.03);
			estimate.StartupOverheadPercent = Percent(0, 0.05);
			estimate.CompatibilityRisk = Risk(features.ReflectionRiskCount > 0 ? 25 : 10, ConfidenceLevel.Low,
				new RiskFactor("TS1001", features.ReflectionRiskCount > 0 ? "Reflection-sensitive type names may break" : "Type scrambling has limited reflection impact", features.ReflectionRiskCount > 0 ? 25 : 10));
			estimate.RuntimeRisk = Risk(2, ConfidenceLevel.Medium);
			estimate.DiagnosticImpact = Risk(40, ConfidenceLevel.Medium,
				new RiskFactor("TS2001", "Scrambled type metadata reduces readability", 40));
			estimate.ObfuscationBenefit = new BenefitScore(Clamp(45 + features.TypeCount / 10, 35, 80), ConfidenceLevel.Medium);
			estimate.Confidence = ConfidenceLevel.Medium;
			AddReason(estimate, "TS0010", features.TypeCount + " type(s) considered for scrambling.", 0);
			return estimate;
		}
	}

	internal sealed class CompressorCostEstimator : ProtectionCostEstimatorBase {
		public override string ProtectionId {
			get { return "compressor"; }
		}

		public override ProtectionCostEstimate EstimateModule(ModuleAnalysis module, ProtectionParameters parameters, CostModelContext context) {
			var estimate = new ProtectionCostEstimate(ProtectionId);
			AssemblyFeatureVector features = module.Features;
			long payload = features.TotalIlBytes + features.ResourceBytes;
			estimate.OutputSizeBytes = Bytes(-(long)(payload * 0.75), -(long)(payload * 0.20) + 65536);
			estimate.BuildTime = TimeMs(1.0 + payload / 1048576.0 * 10, 5.0 + payload / 1048576.0 * 40);
			estimate.StartupOverheadPercent = Percent(0.5, 4.0 + Math.Min(4.0, payload / 1048576.0));
			estimate.SteadyStateOverheadPercent = Percent(0, 0.5);
			estimate.AllocationOverheadBytes = Bytes(payload / 2, payload);
			estimate.CompatibilityRisk = Risk(18, ConfidenceLevel.Low,
				new RiskFactor("CP1001", "Self-extracting stub and in-memory loading can trigger heuristics", 18));
			estimate.RuntimeRisk = Risk(20, ConfidenceLevel.Low,
				new RiskFactor("CP2001", "Decompression and dynamic loading increase startup cost", 20));
			estimate.DiagnosticImpact = Risk(70, ConfidenceLevel.Medium,
				new RiskFactor("CP2101", "Compressed assemblies are harder to debug and inspect", 70));
			estimate.ObfuscationBenefit = new BenefitScore(35, ConfidenceLevel.Low);
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "CP0010", "Compression benefit depends on the actual compressibility of " + payload + " byte(s).", 0);
			return estimate;
		}
	}
}
