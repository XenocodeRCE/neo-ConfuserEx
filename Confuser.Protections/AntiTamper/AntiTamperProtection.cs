using System;
using System.Linq;
using Confuser.Core;
using Confuser.Protections.AntiTamper;
using dnlib.DotNet;

namespace Confuser.Protections {
	public interface IAntiTamperService {
		void ExcludeMethod(ConfuserContext context, MethodDef method);
	}

	[BeforeProtection("Ki.ControlFlow"), AfterProtection("Ki.Constants")]
	internal class AntiTamperProtection : Protection, IAntiTamperService {
		public const string _Id = "anti tamper";
		public const string _FullId = "Ki.AntiTamper";
		public const string _ServiceId = "Ki.AntiTamper";
		static readonly object HandlerKey = new object();

		public override string Name {
			get { return "Anti Tamper Protection"; }
		}

		public override string Description {
			get { return "This protection ensures the integrity of application."; }
		}

		public override string Id {
			get { return _Id; }
		}

		public override string FullId {
			get { return _FullId; }
		}

		public override ProtectionPreset Preset {
			get { return ProtectionPreset.Maximum; }
		}

		protected override void Initialize(ConfuserContext context) {
			context.Registry.RegisterService(_ServiceId, typeof(IAntiTamperService), this);
		}

		protected override void PopulatePipeline(ProtectionPipeline pipeline) {
			pipeline.InsertPreStage(PipelineStage.OptimizeMethods, new InjectPhase(this));
			pipeline.InsertPreStage(PipelineStage.EndModule, new MDPhase(this));
		}

		public void ExcludeMethod(ConfuserContext context, MethodDef method) {
			ProtectionParameters.GetParameters(context, method).Remove(this);
		}

		class InjectPhase : ProtectionPhase {
			public InjectPhase(AntiTamperProtection parent)
				: base(parent) { }

			public override ProtectionTargets Targets {
				get { return ProtectionTargets.Methods; }
			}

			public override string Name {
				get { return "Anti-tamper helpers injection"; }
			}

			protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
				if (!parameters.Targets.Any())
					return;

				if (!context.CurrentModule.IsILOnly && context.CurrentModule.VTableFixups == null) {
					context.Logger.WarnFormat(
						"[{0}] Mixed-mode module: anti-tamper only covers managed IL; native code is left untouched.",
						context.CurrentModule.Name);
				}
				if (TargetGuard.IsReadyToRun(context.CurrentModule)) {
					context.Logger.WarnFormat(
						"[{0}] ReadyToRun image detected: anti-tamper requires IL-only output; native R2R code is discarded.",
						context.CurrentModule.Name);
				}

				Mode mode = ResolveMode(context, parameters);
				context.Logger.DebugFormat("[{0}] Anti-tamper mode: {1}", context.CurrentModule.Name, mode);
				IModeHandler modeHandler;
				switch (mode) {
					case Mode.Normal:
						modeHandler = new NormalMode();
						break;
					case Mode.JIT:
						modeHandler = new JITMode();
						break;
					default:
						throw new UnreachableException();
				}
				modeHandler.HandleInject((AntiTamperProtection)Parent, context, parameters);
				context.Annotations.Set(context.CurrentModule, HandlerKey, modeHandler);
			}
		}

		class MDPhase : ProtectionPhase {
			public MDPhase(AntiTamperProtection parent)
				: base(parent) { }

			public override ProtectionTargets Targets {
				get { return ProtectionTargets.Methods; }
			}

			public override string Name {
				get { return "Anti-tamper metadata preparation"; }
			}

			protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
				if (!parameters.Targets.Any())
					return;

				var modeHandler = context.Annotations.Get<IModeHandler>(context.CurrentModule, HandlerKey);
				modeHandler.HandleMD((AntiTamperProtection)Parent, context, parameters);
			}
		}

		internal static Mode ResolveMode(ConfuserContext context, ProtectionParameters parameters) {
			string configured = parameters.GetParameter(context, context.CurrentModule, "mode", "auto");
			if (string.IsNullOrEmpty(configured))
				configured = "auto";
			switch (configured.Trim().ToLowerInvariant()) {
				case "auto":
					if (context.CurrentModule.Kind == ModuleKind.Dll && context.CurrentModule.IsClr20) {
						// CLR 2.0 JITs callers (and peeks at callee method headers) before running
						// the module initializer, so section-encrypting modes cannot decrypt methods
						// in time for CLR 2.x libraries. The JIT hook mode works on these targets.
						return Mode.JIT;
					}
					if (TargetFrameworkInfo.FromModule(context.CurrentModule).IsModernDotNet) {
						// CoreCLR (including .NET 5-10) uses the JIT hook mode by default.
						return Mode.JIT;
					}
					return Mode.Normal;
				case "normal":
					return Mode.Normal;
				case "jit":
					return Mode.JIT;
				case "anti":
					context.Logger.WarnFormat(
						"[{0}] Anti-tamper mode 'anti' was removed (it never differed from 'normal'); using 'normal'. " +
						"Use mode=auto or mode=jit for JIT-level integrity.",
						context.CurrentModule.Name);
					return Mode.Normal;
				default:
					throw new ConfuserException(
						new ArgumentException("Invalid anti-tamper mode '" + configured + "'. Expected auto, normal or jit."));
			}
		}

		internal enum Mode {
			Normal,
			JIT
		}
	}
}