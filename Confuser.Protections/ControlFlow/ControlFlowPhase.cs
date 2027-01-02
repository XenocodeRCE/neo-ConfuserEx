using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Confuser.Core;
using Confuser.Core.Services;
using Confuser.DynCipher;
using Confuser.Renamer;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;

namespace Confuser.Protections.ControlFlow {
	internal class ControlFlowPhase : ProtectionPhase {
		static readonly JumpMangler Jump = new JumpMangler();
		static readonly SwitchMangler Switch = new SwitchMangler();
		static readonly FlattenMangler Flatten = new FlattenMangler();
		static readonly object SecretFieldKey = new object();
		bool warnedX86;

		public ControlFlowPhase(ControlFlowProtection parent)
			: base(parent) { }

		FieldDef GetOrCreateSecretField(ConfuserContext context, ModuleDef module) {
			FieldDef field = context.Annotations.Get<FieldDef>(module, SecretFieldKey);
			if (field != null)
				return field;

			var name = context.Registry.GetService<INameService>();
			var marker = context.Registry.GetService<IMarkerService>();
			var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(ControlFlowProtection._FullId);
			field = new FieldDefUser(name.RandomName(), new FieldSig(module.CorLibTypes.Int64)) {
				IsStatic = true,
				Access = FieldAttributes.Assembly
			};
			module.GlobalType.Fields.Add(field);
			name.MarkHelper(field, marker, (Protection)Parent);

			MethodDef cctor = module.GlobalType.FindStaticConstructor();
			if (cctor == null) {
				cctor = new MethodDefUser(".cctor", MethodSig.CreateStatic(module.CorLibTypes.Void),
					MethodImplAttributes.IL | MethodImplAttributes.Managed,
					MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig |
					MethodAttributes.SpecialName | MethodAttributes.RTSpecialName) {
					Body = new CilBody()
				};
				module.GlobalType.Methods.Add(cctor);
				marker.Mark(cctor, null);
			}
			if (cctor.Body == null)
				cctor.Body = new CilBody();

			var envType = module.CorLibTypes.GetTypeRef("System", "Environment");
			var getTick = new MemberRefUser(module, "get_TickCount", MethodSig.CreateStatic(module.CorLibTypes.Int32), envType);
			long seed = ((long)random.NextUInt32() << 32) ^ random.NextUInt32();
			var init = new List<Instruction> {
				Instruction.Create(OpCodes.Call, getTick),
				Instruction.Create(OpCodes.Conv_I8),
				Instruction.Create(OpCodes.Ldc_I8, seed),
				Instruction.Create(OpCodes.Xor),
				Instruction.Create(OpCodes.Stsfld, field)
			};
			for (int i = init.Count - 1; i >= 0; i--)
				cctor.Body.Instructions.Insert(0, init[i]);

			context.Annotations.Set(module, SecretFieldKey, field);
			return field;
		}

		public override ProtectionTargets Targets {
			get { return ProtectionTargets.Methods; }
		}

		public override string Name {
			get { return "Control flow mangling"; }
		}

		CFContext ParseParameters(MethodDef method, ConfuserContext context, ProtectionParameters parameters, RandomGenerator random, bool disableOpti) {
			var ret = new CFContext();
			ret.Type = parameters.GetParameter(context, method, "type", CFType.Flatten);
			ret.Predicate = parameters.GetParameter(context, method, "predicate", PredicateType.Normal);
			if (ret.Type == CFType.Flatten)
				ret.SecretField = GetOrCreateSecretField(context, context.CurrentModule);

			int rawIntensity = parameters.GetParameter(context, method, "intensity", 60);
			ret.Intensity = rawIntensity / 100.0;
			ret.Depth = parameters.GetParameter(context, method, "depth", 4);

			ret.JunkCode = parameters.GetParameter(context, method, "junk", false) && !disableOpti;

			ret.Protection = (ControlFlowProtection)Parent;
			ret.Random = random;
			ret.Method = method;
			ret.Context = context;
			ret.DynCipher = context.Registry.GetService<IDynCipherService>();

			if (ret.Predicate == PredicateType.x86) {
				if (!warnedX86) {
					warnedX86 = true;
					context.Logger.WarnFormat(
						"[{0}] Control flow predicate 'x86' is deprecated and will be removed in a future release; use 'normal' or 'expression'.",
						context.CurrentModule.Name);
				}
				if ((context.CurrentModule.Cor20HeaderFlags & ComImageFlags.ILOnly) != 0)
					context.CurrentModuleWriterOptions.Cor20HeaderOptions.Flags &= ~ComImageFlags.ILOnly;
			}

			return ret;
		}

		static bool DisabledOptimization(ModuleDef module) {
			bool disableOpti = false;
			CustomAttribute debugAttr = module.Assembly.CustomAttributes.Find("System.Diagnostics.DebuggableAttribute");
			if (debugAttr != null) {
				if (debugAttr.ConstructorArguments.Count == 1)
					disableOpti |= ((DebuggableAttribute.DebuggingModes)(int)debugAttr.ConstructorArguments[0].Value & DebuggableAttribute.DebuggingModes.DisableOptimizations) != 0;
				else
					disableOpti |= (bool)debugAttr.ConstructorArguments[1].Value;
			}
			debugAttr = module.CustomAttributes.Find("System.Diagnostics.DebuggableAttribute");
			if (debugAttr != null) {
				if (debugAttr.ConstructorArguments.Count == 1)
					disableOpti |= ((DebuggableAttribute.DebuggingModes)(int)debugAttr.ConstructorArguments[0].Value & DebuggableAttribute.DebuggingModes.DisableOptimizations) != 0;
				else
					disableOpti |= (bool)debugAttr.ConstructorArguments[1].Value;
			}
			return disableOpti;
		}

		protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
			warnedX86 = false;
			bool disabledOpti = DisabledOptimization(context.CurrentModule);
			RandomGenerator random = context.Registry.GetService<IRandomService>().GetRandomGenerator(ControlFlowProtection._FullId);

			foreach (MethodDef method in parameters.Targets.OfType<MethodDef>().WithProgress(context.Logger))
				if (method.HasBody && method.Body.Instructions.Count > 0) {
					CFContext cf = ParseParameters(method, context, parameters, random, disabledOpti);
					if (cf.Type == CFType.Flatten && context.CurrentModule.GlobalType.FindStaticConstructor() == method)
						continue;
					ProcessMethod(method.Body, cf);
					context.CheckCancellation();
				}
		}

		static ManglerBase GetMangler(CFType type) {
			if (type == CFType.Jump)
				return Jump;
			if (type == CFType.Flatten)
				return Flatten;
			return Switch;
		}

		void ProcessMethod(CilBody body, CFContext ctx) {
			uint maxStack;
			if (!MaxStackCalculator.GetMaxStack(body.Instructions, body.ExceptionHandlers, out maxStack)) {
				ctx.Context.Logger.Error("Failed to calcuate maxstack.");
				throw new ConfuserException(null);
			}
			body.MaxStack = (ushort)maxStack;
			ScopeBlock root = BlockParser.ParseBody(body);

			GetMangler(ctx.Type).Mangle(body, root, ctx);

			body.Instructions.Clear();
			root.ToBody(body);
			foreach (ExceptionHandler eh in body.ExceptionHandlers) {
				var index = body.Instructions.IndexOf(eh.TryEnd) + 1;
				eh.TryEnd = index < body.Instructions.Count ? body.Instructions[index] : null;
				index = body.Instructions.IndexOf(eh.HandlerEnd) + 1;
				eh.HandlerEnd = index < body.Instructions.Count ? body.Instructions[index] : null;
			}
			body.KeepOldMaxStack = true;
			// Mangling reorders instructions, so the original PDB scopes no longer describe
			// valid ranges and dnlib rejects them when writing debug symbols.
			body.PdbMethod = null;
		}
	}
}