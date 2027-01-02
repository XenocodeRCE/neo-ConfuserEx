using System;
using Confuser.Core;
using Confuser.Protections.ApiHide;
using dnlib.DotNet;

namespace Confuser.Protections {
	public interface IApiHideService {
		void ExcludeMethod(ConfuserContext context, MethodDef method);
	}

	[AfterProtection("Ki.AntiDebug", "Ki.AntiDump")]
	[BeforeProtection("Ki.RefProxy", "Ki.ControlFlow")]
	internal class ApiHideProtection : Protection {
		public const string _Id = "api hide";
		public const string _FullId = "Ki.ApiHide";
		public const string _ServiceId = "Ki.ApiHide";

		public override string Name {
			get { return "Dynamic P/Invoke Proxy"; }
		}

		public override string Description {
			get { return "Replaces visible P/Invoke imports with dynamically resolved proxies using encrypted API names."; }
		}

		public override string Id {
			get { return _Id; }
		}

		public override string FullId {
			get { return _FullId; }
		}

		public override ProtectionPreset Preset {
			get { return ProtectionPreset.Normal; }
		}

		public void ExcludeMethod(ConfuserContext context, MethodDef method) {
			ProtectionParameters.GetParameters(context, method).Remove(this);
		}

		protected override void Initialize(ConfuserContext context) {
			context.Registry.RegisterService(_ServiceId, typeof(IApiHideService), this);
		}

		protected override void PopulatePipeline(ProtectionPipeline pipeline) {
			pipeline.InsertPreStage(PipelineStage.ProcessModule, new ApiHidePhase(this));
		}
	}
}
