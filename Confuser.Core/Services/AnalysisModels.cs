using System;
using System.Collections.Generic;
using dnlib.DotNet;

namespace Confuser.Core.Services {
	/// <summary>
	///     Reliability of an estimate produced by the analysis service.
	/// </summary>
	public enum ConfidenceLevel {
		/// <summary>The confidence could not be determined.</summary>
		Unknown = 0,
		/// <summary>The estimate is a rough heuristic.</summary>
		Low = 1,
		/// <summary>The estimate is based on structural features with reasonable coverage.</summary>
		Medium = 2,
		/// <summary>The estimate is supported by direct structural facts.</summary>
		High = 3
	}

	/// <summary>
	///     A range of values for one cost dimension.
	/// </summary>
	/// <typeparam name="T">The value type.</typeparam>
	public struct EstimateRange<T> {
		/// <summary>
		///     Initializes a new range.
		/// </summary>
		/// <param name="min">Lower bound.</param>
		/// <param name="max">Upper bound.</param>
		public EstimateRange(T min, T max) {
			Min = min;
			Max = max;
		}

		/// <summary>Gets the lower bound of the estimate.</summary>
		public T Min { get; private set; }

		/// <summary>Gets the upper bound of the estimate.</summary>
		public T Max { get; private set; }
	}

	/// <summary>
	///     One factor contributing to a risk score.
	/// </summary>
	public sealed class RiskFactor {
		/// <summary>Initializes a new risk factor.</summary>
		public RiskFactor() { }

		/// <summary>Initializes a new risk factor.</summary>
		public RiskFactor(string code, string description, int weight, string recommendation = null) {
			Code = code;
			Description = description;
			Weight = weight;
			Recommendation = recommendation;
		}

		/// <summary>Gets or sets the stable factor code.</summary>
		public string Code { get; set; }

		/// <summary>Gets or sets the human readable description.</summary>
		public string Description { get; set; }

		/// <summary>Gets or sets the signed weight of the factor.</summary>
		public int Weight { get; set; }

		/// <summary>Gets or sets the suggested mitigation, if any.</summary>
		public string Recommendation { get; set; }
	}

	/// <summary>
	///     A risk score together with its contributing factors.
	/// </summary>
	public sealed class RiskScore {
		/// <summary>Initializes an empty risk score.</summary>
		public static readonly RiskScore Empty = new RiskScore(0, ConfidenceLevel.Unknown, new RiskFactor[0]);

		/// <summary>Initializes a new risk score.</summary>
		public RiskScore(int value, ConfidenceLevel confidence, IEnumerable<RiskFactor> factors) {
			Value = Clamp(value);
			Confidence = confidence;
			Factors = new List<RiskFactor>(factors ?? new RiskFactor[0]);
		}

		/// <summary>Gets the risk value between 0 and 100.</summary>
		public int Value { get; private set; }

		/// <summary>Gets the confidence of the score.</summary>
		public ConfidenceLevel Confidence { get; private set; }

		/// <summary>Gets the factors explaining the score.</summary>
		public IList<RiskFactor> Factors { get; private set; }

		static int Clamp(int value) {
			return value < 0 ? 0 : (value > 100 ? 100 : value);
		}
	}

	/// <summary>
	///     Estimated obfuscation benefit between 0 and 100.
	/// </summary>
	public sealed class BenefitScore {
		/// <summary>Initializes an empty benefit score.</summary>
		public static readonly BenefitScore Empty = new BenefitScore(0, ConfidenceLevel.Unknown);

		/// <summary>Initializes a new benefit score.</summary>
		public BenefitScore(int value, ConfidenceLevel confidence) {
			Value = value < 0 ? 0 : (value > 100 ? 100 : value);
			Confidence = confidence;
		}

		/// <summary>Gets the benefit value between 0 and 100.</summary>
		public int Value { get; private set; }

		/// <summary>Gets the confidence of the score.</summary>
		public ConfidenceLevel Confidence { get; private set; }
	}

	/// <summary>
	///     Explains one positive or negative contribution to an estimate.
	/// </summary>
	public sealed class EstimateReason {
		/// <summary>Initializes a new reason.</summary>
		public EstimateReason() { }

		/// <summary>Initializes a new reason.</summary>
		public EstimateReason(string code, string description, int impact, string recommendation = null) {
			Code = code;
			Description = description;
			Impact = impact;
			Recommendation = recommendation;
		}

		/// <summary>Gets or sets the stable reason code.</summary>
		public string Code { get; set; }

		/// <summary>Gets or sets the human readable explanation.</summary>
		public string Description { get; set; }

		/// <summary>Gets or sets the signed impact of the reason.</summary>
		public int Impact { get; set; }

		/// <summary>Gets or sets the suggested action, if any.</summary>
		public string Recommendation { get; set; }
	}

	/// <summary>
	///     Stable identity of an analyzed method.
	/// </summary>
	public sealed class MethodIdentity {
		/// <summary>Gets or sets the module name.</summary>
		public string ModuleName { get; set; }

		/// <summary>Gets or sets the declaring type full name.</summary>
		public string TypeFullName { get; set; }

		/// <summary>Gets or sets the method name.</summary>
		public string MethodName { get; set; }

		/// <summary>Gets or sets the full method name (<c>Type::Method</c>).</summary>
		public string FullName { get; set; }

		/// <summary>Gets or sets the metadata token of the method.</summary>
		public uint MetadataToken { get; set; }

		/// <summary>
		///     Creates an identity for the specified method.
		/// </summary>
		public static MethodIdentity FromMethod(MethodDef method) {
			if (method == null)
				return null;

			string typeName = method.DeclaringType != null ? method.DeclaringType.FullName : string.Empty;
			string methodName = UTF8String.ToSystemStringOrEmpty(method.Name);
			string moduleName = method.Module != null ? UTF8String.ToSystemStringOrEmpty(method.Module.Name) : string.Empty;
			return new MethodIdentity {
				ModuleName = moduleName,
				TypeFullName = typeName,
				MethodName = methodName,
				FullName = typeName + "::" + methodName,
				MetadataToken = method.MDToken.Raw
			};
		}
	}

	/// <summary>
	///     Structural and sensitivity features extracted from a method.
	/// </summary>
	public sealed class MethodFeatureVector {
		/// <summary>Gets or sets the method identity.</summary>
		public MethodIdentity Method { get; internal set; }

		/// <summary>Gets whether the method has an IL body.</summary>
		public bool HasBody { get; internal set; }

		/// <summary>Gets the size of the IL code in bytes.</summary>
		public int IlBytes { get; internal set; }

		/// <summary>Gets the number of IL instructions.</summary>
		public int InstructionCount { get; internal set; }

		/// <summary>Gets the number of basic blocks.</summary>
		public int BasicBlockCount { get; internal set; }

		/// <summary>Gets the cyclomatic complexity of the control flow graph.</summary>
		public int CyclomaticComplexity { get; internal set; }

		/// <summary>Gets the number of branch instructions (excluding switch tables).</summary>
		public int BranchCount { get; internal set; }

		/// <summary>Gets the total number of switch cases.</summary>
		public int SwitchCaseCount { get; internal set; }

		/// <summary>Gets the estimated number of loops (back edges).</summary>
		public int LoopCount { get; internal set; }

		/// <summary>Gets the number of exception handlers.</summary>
		public int ExceptionHandlerCount { get; internal set; }

		/// <summary>Gets the maximum exception handler nesting depth.</summary>
		public int MaxExceptionNesting { get; internal set; }

		/// <summary>Gets the number of call sites.</summary>
		public int CallCount { get; internal set; }

		/// <summary>Gets the number of virtual call sites.</summary>
		public int VirtualCallCount { get; internal set; }

		/// <summary>Gets the number of reflection-like call sites.</summary>
		public int ReflectionCallCount { get; internal set; }

		/// <summary>Gets the number of allocation sites.</summary>
		public int AllocationSiteCount { get; internal set; }

		/// <summary>Gets the number of string literals.</summary>
		public int StringLiteralCount { get; internal set; }

		/// <summary>Gets the number of numeric constant loads.</summary>
		public int ConstantLiteralCount { get; internal set; }

		/// <summary>Gets the number of static field accesses.</summary>
		public int StaticFieldAccessCount { get; internal set; }

		/// <summary>Gets the number of generic parameters declared by the method.</summary>
		public int GenericParameterCount { get; internal set; }

		/// <summary>Gets the number of local variables.</summary>
		public int LocalCount { get; internal set; }

		/// <summary>Gets the maximum evaluation stack depth.</summary>
		public int MaxStack { get; internal set; }

		/// <summary>Gets the number of callers inside the module when a call graph was built.</summary>
		public int IncomingCallCount { get; internal set; }

		/// <summary>Gets the estimated likelihood that the method is on a hot path (0 to 1).</summary>
		public double HotPathLikelihood { get; internal set; }

		/// <summary>Gets whether the method is a compiler generated async state machine.</summary>
		public bool IsAsyncStateMachine { get; internal set; }

		/// <summary>Gets whether the method is a compiler generated iterator state machine.</summary>
		public bool IsIteratorStateMachine { get; internal set; }

		/// <summary>Gets whether the method or its declaring type is generic.</summary>
		public bool IsGeneric { get; internal set; }

		/// <summary>Gets whether the method calls itself.</summary>
		public bool IsRecursive { get; internal set; }

		/// <summary>Gets whether the method is a P/Invoke.</summary>
		public bool IsPInvoke { get; internal set; }

		/// <summary>Gets whether the method contains a <c>calli</c> instruction.</summary>
		public bool ContainsCalli { get; internal set; }

		/// <summary>Gets whether the method contains pointer or unsafe il patterns.</summary>
		public bool ContainsUnsafePatterns { get; internal set; }

		/// <summary>Gets whether the method is likely to be performance critical.</summary>
		public bool IsLikelyHotPath { get; internal set; }

		/// <summary>Gets whether the method is public.</summary>
		public bool IsPublic { get; internal set; }

		/// <summary>Gets whether the method is an entry point.</summary>
		public bool IsEntryPoint { get; internal set; }

		/// <summary>Gets whether the method is a constructor.</summary>
		public bool IsConstructor { get; internal set; }

		/// <summary>Gets whether the method is the module initializer.</summary>
		public bool IsModuleInitializer { get; internal set; }

		/// <summary>Gets whether the method is a property getter or setter.</summary>
		public bool IsPropertyAccessor { get; internal set; }
	}

	/// <summary>
	///     Features extracted from an assembly (module).
	/// </summary>
	public sealed class AssemblyFeatureVector {
		/// <summary>Gets or sets the module name.</summary>
		public string ModuleName { get; internal set; }

		/// <summary>Gets or sets the number of types.</summary>
		public int TypeCount { get; internal set; }

		/// <summary>Gets or sets the number of methods.</summary>
		public int MethodCount { get; internal set; }

		/// <summary>Gets or sets the total IL size in bytes.</summary>
		public long TotalIlBytes { get; internal set; }

		/// <summary>Gets or sets the total number of string literals.</summary>
		public long StringLiteralCount { get; internal set; }

		/// <summary>Gets or sets the number of embedded resources.</summary>
		public int ResourceCount { get; internal set; }

		/// <summary>Gets or sets the total embedded resource size in bytes.</summary>
		public long ResourceBytes { get; internal set; }

		/// <summary>Gets or sets the number of public API methods.</summary>
		public int PublicApiCount { get; internal set; }

		/// <summary>Gets or sets the number of methods with reflection-like calls.</summary>
		public int ReflectionRiskCount { get; internal set; }

		/// <summary>Gets or sets the number of XAML/BAML resources.</summary>
		public int XamlReferenceCount { get; internal set; }

		/// <summary>Gets or sets the number of assembly references.</summary>
		public int ExternalReferenceCount { get; internal set; }

		/// <summary>Gets or sets whether the module is strong-name signed.</summary>
		public bool IsStrongNamed { get; internal set; }

		/// <summary>Gets or sets whether the module has a managed native header (ReadyToRun).</summary>
		public bool HasReadyToRun { get; internal set; }

		/// <summary>Gets or sets whether symbols are loaded for the module.</summary>
		public bool HasPortablePdb { get; internal set; }

		/// <summary>Gets or sets whether the module references WPF assemblies.</summary>
		public bool UsesWpf { get; internal set; }

		/// <summary>Gets or sets whether the module references Windows Forms assemblies.</summary>
		public bool UsesWindowsForms { get; internal set; }

		/// <summary>Gets or sets the PE machine of the module.</summary>
		public string Machine { get; internal set; }

		/// <summary>Gets or sets the detected target framework.</summary>
		public TargetFrameworkInfo TargetFramework { get; internal set; }
	}

	/// <summary>
	///     Analysis result for one method.
	/// </summary>
	public sealed class MethodAnalysis {
		/// <summary>Gets the analyzed method.</summary>
		public MethodDef Method { get; internal set; }

		/// <summary>Gets the method identity.</summary>
		public MethodIdentity Identity {
			get { return Features != null ? Features.Method : null; }
		}

		/// <summary>Gets the extracted features.</summary>
		public MethodFeatureVector Features { get; internal set; }
	}

	/// <summary>
	///     Analysis result for one module.
	/// </summary>
	public sealed class ModuleAnalysis {
		/// <summary>Gets the analyzed module.</summary>
		public ModuleDef Module { get; internal set; }

		/// <summary>Gets the assembly level features.</summary>
		public AssemblyFeatureVector Features { get; internal set; }

		/// <summary>Gets the method analyses in metadata order.</summary>
		public IList<MethodAnalysis> Methods { get; internal set; }
	}

	/// <summary>
	///     Context passed to protection cost estimators.
	/// </summary>
	public sealed class CostModelContext {
		/// <summary>Gets or sets the active protection context when available.</summary>
		public ConfuserContext ConfuserContext { get; set; }

		/// <summary>Gets or sets the target framework of the analyzed module.</summary>
		public TargetFrameworkInfo TargetFramework { get; set; }

		/// <summary>Gets or sets whether the output is a release build.</summary>
		public bool IsRelease { get; set; }

		/// <summary>Gets or sets optional custom utility weights overriding the preset defaults.</summary>
		public AnalysisWeights Weights { get; set; }

		/// <summary>Initializes a new context.</summary>
		public CostModelContext() {
			IsRelease = true;
		}
	}

	/// <summary>
	///     Context passed to protection applicability evaluation.
	/// </summary>
	public sealed class AnalysisContext {
		/// <summary>Gets or sets the module analysis.</summary>
		public ModuleAnalysis Module { get; set; }

		/// <summary>Gets or sets the method analysis when evaluating a method.</summary>
		public MethodAnalysis Method { get; set; }

		/// <summary>Gets or sets the protection parameters.</summary>
		public ProtectionParameters Parameters { get; set; }

		/// <summary>Gets or sets the cost model context.</summary>
		public CostModelContext CostModel { get; set; }
	}

	/// <summary>
	///     Applicability result of a protection on a target.
	/// </summary>
	public sealed class ProtectionApplicability {
		/// <summary>Gets whether the protection can be applied.</summary>
		public bool IsApplicable { get; private set; }

		/// <summary>Gets the reason of the decision.</summary>
		public string Reason { get; private set; }

		/// <summary>Gets the confidence of the decision.</summary>
		public ConfidenceLevel Confidence { get; private set; }

		/// <summary>Creates an applicable result.</summary>
		public static ProtectionApplicability Yes(string reason, ConfidenceLevel confidence = ConfidenceLevel.Medium) {
			return new ProtectionApplicability { IsApplicable = true, Reason = reason, Confidence = confidence };
		}

		/// <summary>Creates a non-applicable result.</summary>
		public static ProtectionApplicability No(string reason, ConfidenceLevel confidence = ConfidenceLevel.High) {
			return new ProtectionApplicability { IsApplicable = false, Reason = reason, Confidence = confidence };
		}
	}

	/// <summary>
	///     Multi-dimensional theoretical cost estimate for a protection.
	/// </summary>
	public sealed class ProtectionCostEstimate {
		/// <summary>Initializes a zero estimate for the specified protection.</summary>
		public ProtectionCostEstimate(string protectionId) {
			ProtectionId = protectionId;
			OutputSizeBytes = new EstimateRange<long>(0, 0);
			BuildTime = new EstimateRange<TimeSpan>(TimeSpan.Zero, TimeSpan.Zero);
			StartupOverheadPercent = new EstimateRange<double>(0, 0);
			SteadyStateOverheadPercent = new EstimateRange<double>(0, 0);
			AllocationOverheadBytes = new EstimateRange<long>(0, 0);
			CompatibilityRisk = RiskScore.Empty;
			RuntimeRisk = RiskScore.Empty;
			DiagnosticImpact = RiskScore.Empty;
			ObfuscationBenefit = BenefitScore.Empty;
			Confidence = ConfidenceLevel.Unknown;
			Reasons = new List<EstimateReason>();
		}

		/// <summary>Gets or sets the protection identifier.</summary>
		public string ProtectionId { get; set; }

		/// <summary>Gets or sets the estimated output size delta in bytes.</summary>
		public EstimateRange<long> OutputSizeBytes { get; set; }

		/// <summary>Gets or sets the estimated protection build time.</summary>
		public EstimateRange<TimeSpan> BuildTime { get; set; }

		/// <summary>Gets or sets the estimated startup overhead in percent.</summary>
		public EstimateRange<double> StartupOverheadPercent { get; set; }

		/// <summary>Gets or sets the estimated steady-state overhead in percent.</summary>
		public EstimateRange<double> SteadyStateOverheadPercent { get; set; }

		/// <summary>Gets or sets the estimated allocation overhead in bytes.</summary>
		public EstimateRange<long> AllocationOverheadBytes { get; set; }

		/// <summary>Gets or sets the compatibility risk.</summary>
		public RiskScore CompatibilityRisk { get; set; }

		/// <summary>Gets or sets the runtime risk.</summary>
		public RiskScore RuntimeRisk { get; set; }

		/// <summary>Gets or sets the diagnostic/debugging impact.</summary>
		public RiskScore DiagnosticImpact { get; set; }

		/// <summary>Gets or sets the estimated obfuscation benefit.</summary>
		public BenefitScore ObfuscationBenefit { get; set; }

		/// <summary>Gets or sets the confidence of the estimate.</summary>
		public ConfidenceLevel Confidence { get; set; }

		/// <summary>Gets the reasons explaining the estimate.</summary>
		public IList<EstimateReason> Reasons { get; private set; }
	}

	/// <summary>
	///     Estimated cost of one protection on one method.
	/// </summary>
	public sealed class MethodProtectionCost {
		/// <summary>Gets the method analysis.</summary>
		public MethodAnalysis Method { get; internal set; }

		/// <summary>Gets the protection identifier.</summary>
		public string ProtectionId { get; internal set; }

		/// <summary>Gets the cost estimate.</summary>
		public ProtectionCostEstimate Estimate { get; internal set; }
	}

	/// <summary>
	///     Report containing module-level and method-level estimates for a set of protections.
	/// </summary>
	public sealed class ModuleCostReport {
		/// <summary>Gets the analyzed module.</summary>
		public ModuleAnalysis Module { get; internal set; }

		/// <summary>Gets the module-level estimate for each protection.</summary>
		public IList<ProtectionCostEstimate> ProtectionEstimates { get; internal set; }

		/// <summary>Gets the method-level estimates.</summary>
		public IList<MethodProtectionCost> MethodEstimates { get; internal set; }
	}
}
