using System;
using System.Collections.Generic;

namespace Confuser.Core.Services {
	/// <summary>
	///     Creates the built-in protection interaction estimators.
	/// </summary>
	internal static class BuiltInInteractionEstimators {
		public static IEnumerable<IProtectionInteractionEstimator> CreateAll() {
			return new IProtectionInteractionEstimator[] {
				new ControlFlowAntiTamperInteraction(),
				new ConstantsReferenceProxyInteraction(),
				new ControlFlowReferenceProxyInteraction(),
				new ControlFlowConstantsInteraction(),
				new ResourcesCompressorInteraction(),
				new RenameResourcesInteraction(),
				new AntiTamperIntegrityInteraction(),
				new TypeScramblerRenameInteraction()
			};
		}
	}

	internal abstract class InteractionEstimatorBase : IProtectionInteractionEstimator {
		protected abstract string FirstProtection { get; }
		protected abstract string SecondProtection { get; }

		public bool AppliesTo(string firstProtectionId, string secondProtectionId) {
			return (EqualsId(firstProtectionId, FirstProtection) && EqualsId(secondProtectionId, SecondProtection))
			       || (EqualsId(firstProtectionId, SecondProtection) && EqualsId(secondProtectionId, FirstProtection));
		}

		public InteractionEstimate Estimate(ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			var estimate = new InteractionEstimate(firstProtectionId, secondProtectionId);
			Populate(estimate, module, plan, firstProtectionId, secondProtectionId, context);
			return estimate;
		}

		protected abstract void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context);

		protected static bool EqualsId(string first, string second) {
			return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
		}

		protected static EstimateRange<double> Range(double min, double max) {
			return new EstimateRange<double>(Math.Min(min, max), Math.Max(min, max));
		}

		protected static void AddReason(InteractionEstimate estimate, string code, string description, int impact, string recommendation = null) {
			estimate.Reasons.Add(new EstimateReason(code, description, impact, recommendation));
		}
	}

	internal sealed class ControlFlowAntiTamperInteraction : InteractionEstimatorBase {
		protected override string FirstProtection { get { return "ctrl flow"; } }
		protected override string SecondProtection { get { return "anti tamper"; } }

		protected override void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			estimate.BuildTimeMultiplier = Range(1.18, 1.35);
			estimate.OutputSizeMultiplier = Range(1.03, 1.08);
			estimate.RuntimeRiskAdjustment = 12;
			estimate.CompatibilityRiskAdjustment = 2;
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "IX1001", "Control-flow expansion increases the IL volume processed and encrypted by anti-tamper.", 12,
				"Apply anti-tamper after control flow and keep control-flow intensity moderate on hot paths.");
			if (module != null && module.Features != null && module.Features.TotalIlBytes > 1048576)
				AddReason(estimate, "IX1002", "Module has a large IL payload: the interaction cost grows with every method.", 5);
		}
	}

	internal sealed class ConstantsReferenceProxyInteraction : InteractionEstimatorBase {
		protected override string FirstProtection { get { return "constants"; } }
		protected override string SecondProtection { get { return "ref proxy"; } }

		protected override void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			estimate.BuildTimeMultiplier = Range(1.05, 1.15);
			estimate.OutputSizeMultiplier = Range(1.02, 1.06);
			estimate.RuntimeRiskAdjustment = 4;
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "IX1101", "Constants protection adds decoder calls that reference proxy can transform into additional proxies.", 6,
				"Evaluate both protections together or exclude hot methods from reference proxy.");
		}
	}

	internal sealed class ControlFlowReferenceProxyInteraction : InteractionEstimatorBase {
		protected override string FirstProtection { get { return "ctrl flow"; } }
		protected override string SecondProtection { get { return "ref proxy"; } }

		protected override void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			estimate.BuildTimeMultiplier = Range(1.10, 1.25);
			estimate.OutputSizeMultiplier = Range(1.03, 1.08);
			estimate.RuntimeRiskAdjustment = 6;
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "IX1201", "Reference proxies lose additional inlining opportunities inside control-flow-mangled methods.", 8,
				"Prefer control flow or reference proxy independently on performance-critical methods.");
		}
	}

	internal sealed class ControlFlowConstantsInteraction : InteractionEstimatorBase {
		protected override string FirstProtection { get { return "ctrl flow"; } }
		protected override string SecondProtection { get { return "constants"; } }

		protected override void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			estimate.BuildTimeMultiplier = Range(1.05, 1.12);
			estimate.OutputSizeMultiplier = Range(1.02, 1.05);
			estimate.RuntimeRiskAdjustment = 3;
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "IX1301", "Constant decoding calls are duplicated and expanded by control-flow mangling.", 5);
		}
	}

	internal sealed class ResourcesCompressorInteraction : InteractionEstimatorBase {
		protected override string FirstProtection { get { return "resources"; } }
		protected override string SecondProtection { get { return "compressor"; } }

		protected override void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			estimate.OutputSizeMultiplier = Range(0.90, 1.0);
			estimate.BuildTimeMultiplier = Range(1.02, 1.08);
			estimate.RuntimeRiskAdjustment = 2;
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "IX1401", "Encrypted resources are incompressible, so compressor savings on protected resources are reduced.", 4,
				"Do not combine resource encryption and compression when output size is the main goal.");
		}
	}

	internal sealed class RenameResourcesInteraction : InteractionEstimatorBase {
		protected override string FirstProtection { get { return "rename"; } }
		protected override string SecondProtection { get { return "resources"; } }

		protected override void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			estimate.BuildTimeMultiplier = Range(1.03, 1.10);
			estimate.Confidence = ConfidenceLevel.Low;
			estimate.CompatibilityRiskAdjustment = module != null && module.Features != null && (module.Features.XamlReferenceCount > 0 || module.Features.UsesWpf) ? 5 : 0;
			AddReason(estimate, "IX1501", "Renaming and resource encryption jointly affect XAML/BAML bindings and resource lookups.", estimate.CompatibilityRiskAdjustment,
				"Run the WPF/XAML analyzer and preserve binding-sensitive names.");
		}
	}

	internal sealed class AntiTamperIntegrityInteraction : InteractionEstimatorBase {
		protected override string FirstProtection { get { return "anti tamper"; } }
		protected override string SecondProtection { get { return "integrity"; } }

		protected override void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			estimate.BuildTimeMultiplier = Range(1.05, 1.15);
			estimate.RuntimeRiskAdjustment = 4;
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "IX1601", "Signed anti-tamper fusion binds the integrity manifest key to the encrypted section and authenticates each method body at JIT time; both modify the final module layout.", 6);
		}
	}

	internal sealed class TypeScramblerRenameInteraction : InteractionEstimatorBase {
		protected override string FirstProtection { get { return "typescramble"; } }
		protected override string SecondProtection { get { return "rename"; } }

		protected override void Populate(InteractionEstimate estimate, ModuleAnalysis module, ProtectionPlan plan, string firstProtectionId, string secondProtectionId, CostModelContext context) {
			estimate.BuildTimeMultiplier = Range(1.02, 1.08);
			estimate.CompatibilityRiskAdjustment = module != null && module.Features != null && module.Features.ReflectionRiskCount > 0 ? 4 : 0;
			estimate.Confidence = ConfidenceLevel.Low;
			AddReason(estimate, "IX1701", "Type scrambling and renaming both rewrite type metadata; reflection-sensitive modules need extra review.", estimate.CompatibilityRiskAdjustment);
		}
	}
}
