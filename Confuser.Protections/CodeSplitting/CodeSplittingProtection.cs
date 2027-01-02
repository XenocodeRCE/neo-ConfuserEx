using System;
using Confuser.Core;
using Confuser.Protections.CodeSplitting;
using dnlib.DotNet;

namespace Confuser.Protections {
	public interface ICodeSplittingService {
		void ExcludeMethod(ConfuserContext context, MethodDef method);
	}

	[AfterProtection("Ki.ApiHide", "Ki.AntiDebug", "Ki.AntiDump")]
	[BeforeProtection("Ki.RefProxy", "Ki.ControlFlow")]
	internal class CodeSplittingProtection : Protection {
		public const string _Id = "code splitting";
		public const string _FullId = "Ki.CodeSplitting";
		public const string _ServiceId = "Ki.CodeSplitting";

		public override string Name {
			get { return "Code Splitting Protection"; }
		}

		public override string Description {
			get { return "Splits methods into short helper methods chained through obfuscated proxy calls."; }
		}

		public override string Id {
			get { return _Id; }
		}

		public override string FullId {
			get { return _FullId; }
		}

		public override ProtectionPreset Preset {
			get { return ProtectionPreset.Aggressive; }
		}

		public void ExcludeMethod(ConfuserContext context, MethodDef method) {
			ProtectionParameters.GetParameters(context, method).Remove(this);
		}

		protected override void Initialize(ConfuserContext context) {
			context.Registry.RegisterService(_ServiceId, typeof(ICodeSplittingService), this);
		}

		protected override void PopulatePipeline(ProtectionPipeline pipeline) {
			pipeline.InsertPreStage(PipelineStage.ProcessModule, new CodeSplittingPhase(this));
		}
	}
}
