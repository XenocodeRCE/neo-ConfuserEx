using System;
using System.Collections.Generic;
using Confuser.Core;
using Confuser.Core.Helpers;
using Confuser.Core.Services;
using Confuser.Renamer;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;

namespace Confuser.Protections.ReferenceProxy {
	internal class TokenMode : RPMode {
		const int MethodTokenMix = unchecked((int)0x9E3779B9);
		const int TypeTokenMix = unchecked((int)0x85EBCA6B);

		readonly Dictionary<Tuple<Code, IMethod, bool>, int> slots = new Dictionary<Tuple<Code, IMethod, bool>, int>();
		readonly Dictionary<TypeDef, MethodDef> delegateInvokers = new Dictionary<TypeDef, MethodDef>();
		readonly Dictionary<TypeDef, MethodDef> directInvokers = new Dictionary<TypeDef, MethodDef>();
		readonly List<SlotDesc> descs = new List<SlotDesc>();

		TypeDef holderType;
		FieldDef slotsField;
		MethodDef initializer;
		int moduleKey;
		bool writerRegistered;

		public override void ProcessCall(RPContext ctx, int instrIndex) {
			Instruction invoke = ctx.Body.Instructions[instrIndex];
			IMethod target = (IMethod)invoke.Operand;

			Tuple<Code, IMethod, bool> slotKey = Tuple.Create(invoke.OpCode.Code, target, ctx.TypeErasure);
			int slotIndex;
			if (!slots.TryGetValue(slotKey, out slotIndex)) {
				MethodSig proxySig = CreateProxySignature(ctx, target, invoke.OpCode.Code == Code.Newobj);
				TypeDef delegateType = GetDelegateType(ctx, proxySig);
				bool direct = CanUseDirect(ctx, target, invoke.OpCode.Code);
				MethodDef invoker = GetOrCreateInvoker(ctx, delegateType, direct);

				slotIndex = descs.Count;
				descs.Add(new SlotDesc {
					Target = target,
					DelegateType = delegateType,
					OpCode = invoke.OpCode.Code,
					Direct = direct,
					Invoker = invoker
				});
				slots[slotKey] = slotIndex;
			}

			EmitCallSite(ctx, instrIndex, descs[slotIndex].Invoker, slotIndex);
			MarkTarget(ctx, target);
		}

		void EmitCallSite(RPContext ctx, int instrIndex, MethodDef invoker, int slotIndex) {
			Instruction invoke = ctx.Body.Instructions[instrIndex];
			if (IsExceptionBoundary(ctx.Body, invoke))
				return;

			int key = ctx.Random.NextInt32();
			int encoded = unchecked(slotIndex + key);
			var loadEncoded = Instruction.Create(OpCodes.Ldc_I4, encoded);
			var loadKey = Instruction.Create(OpCodes.Ldc_I4, key);
			var subtract = Instruction.Create(OpCodes.Sub);

			if (ctx.BranchTargets.Contains(invoke))
				RedirectBranches(ctx.Body, invoke, loadEncoded);

			int index = ctx.Body.Instructions.IndexOf(invoke);
			ctx.Body.Instructions.Insert(index, loadEncoded);
			ctx.Body.Instructions.Insert(index + 1, loadKey);
			ctx.Body.Instructions.Insert(index + 2, subtract);
			invoke.OpCode = OpCodes.Call;
			invoke.Operand = invoker;
			ctx.InstructionAdvance = 3;
		}

		static void MarkTarget(RPContext ctx, IMethod target) {
			MethodDef targetDef = target.ResolveMethodDef();
			if (targetDef != null)
				ctx.Context.Annotations.Set(targetDef, ReferenceProxyProtection.Targeted, ReferenceProxyProtection.Targeted);
		}

		static bool IsExceptionBoundary(CilBody body, Instruction instr) {
			foreach (ExceptionHandler eh in body.ExceptionHandlers) {
				if (eh.TryStart == instr || eh.TryEnd == instr || eh.HandlerStart == instr ||
				    eh.HandlerEnd == instr || eh.FilterStart == instr)
					return true;
			}
			return false;
		}

		static void RedirectBranches(CilBody body, Instruction oldTarget, Instruction newTarget) {
			foreach (Instruction instr in body.Instructions) {
				if (ReferenceEquals(instr.Operand, oldTarget)) {
					instr.Operand = newTarget;
					continue;
				}
				var targets = instr.Operand as Instruction[];
				if (targets != null) {
					for (int i = 0; i < targets.Length; i++) {
						if (ReferenceEquals(targets[i], oldTarget))
							targets[i] = newTarget;
					}
				}
			}
		}

		void EnsureSlots(RPContext ctx) {
			if (holderType != null)
				return;

			holderType = new TypeDefUser(string.Empty, ctx.Name.RandomName(), ctx.Module.CorLibTypes.Object.ToTypeDefOrRef());
			holderType.Attributes = TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit;
			ctx.Module.Types.Add(holderType);
			ctx.Name.MarkHelper(holderType, ctx.Marker, ctx.Protection);
			ExcludeFromAll(ctx.Context, holderType);

			slotsField = new FieldDefUser(ctx.Name.RandomName(),
				new FieldSig(new SZArraySig(ctx.Module.CorLibTypes.Object)),
				FieldAttributes.Assembly | FieldAttributes.Static);
			holderType.Fields.Add(slotsField);
			ctx.Name.MarkHelper(slotsField, ctx.Marker, ctx.Protection);
			ExcludeFromAll(ctx.Context, slotsField);
		}

		static void ExcludeFromAll(ConfuserContext context, IDnlibDef def) {
			ProtectionSettings settings = ProtectionParameters.GetParameters(context, def);
			if (settings != null)
				settings.Clear();
		}

		static bool CanUseDirect(RPContext ctx, IMethod target, Code opcode) {
			if (ctx.TypeErasure || opcode == Code.Newobj)
				return false;
			if (target.MethodSig.HasThis && target.DeclaringType.ResolveTypeDefOrThrow().IsValueType)
				return false;
			try {
				MethodDef def = target.ResolveMethodDef() ?? target.ResolveOrThrow();
				if (def == null)
					return false;
				if (opcode == Code.Callvirt && def.IsVirtual)
					return false;
				return true;
			}
			catch {
				return false;
			}
		}

		MethodDef GetOrCreateInvoker(RPContext ctx, TypeDef delegateType, bool direct) {
			Dictionary<TypeDef, MethodDef> cache = direct ? directInvokers : delegateInvokers;
			MethodDef invoker;
			if (cache.TryGetValue(delegateType, out invoker))
				return invoker;

			EnsureSlots(ctx);
			MethodDef invoke = delegateType.FindMethod("Invoke");
			MethodSig invokerSig = invoke.MethodSig.Clone();
			invokerSig.HasThis = false;
			invokerSig.ExplicitThis = false;
			int paramCount = invokerSig.Params.Count;
			invokerSig.Params.Add(ctx.Module.CorLibTypes.Int32);

			invoker = new MethodDefUser(ctx.Name.RandomName(), invokerSig,
				MethodImplAttributes.IL | MethodImplAttributes.Managed,
				MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
			var body = new CilBody();
			if (direct) {
				for (int i = 0; i < paramCount; i++)
					body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, invoker.Parameters[i]));
				body.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, slotsField));
				body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, invoker.Parameters[paramCount]));
				body.Instructions.Add(Instruction.Create(OpCodes.Ldelem_Ref));
				TypeRef intPtr = ctx.Module.CorLibTypes.GetTypeRef("System", "IntPtr");
				body.Instructions.Add(Instruction.Create(OpCodes.Unbox_Any, intPtr));
				MethodSig calliSig = invoke.MethodSig.Clone();
				calliSig.HasThis = false;
				calliSig.ExplicitThis = false;
				body.Instructions.Add(Instruction.Create(OpCodes.Calli, calliSig));
			}
			else {
				body.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, slotsField));
				body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, invoker.Parameters[paramCount]));
				body.Instructions.Add(Instruction.Create(OpCodes.Ldelem_Ref));
				body.Instructions.Add(Instruction.Create(OpCodes.Castclass, delegateType));
				for (int i = 0; i < paramCount; i++)
					body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, invoker.Parameters[i]));
				body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, invoke));
			}
			body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			invoker.Body = body;

			delegateType.Methods.Add(invoker);
			ctx.Name.MarkHelper(invoker, ctx.Marker, ctx.Protection);
			ExcludeFromAll(ctx.Context, invoker);
			cache[delegateType] = invoker;
			return invoker;
		}

		MethodDef InjectInitializer(RPContext ctx) {
			if (initializer != null)
				return initializer;

			var runtimeService = ctx.Context.Registry.GetService<IRuntimeService>();
			TypeDef runtimeType = runtimeService.GetRuntimeType("Confuser.Runtime.RefProxyV2");
			TypeDef injected = InjectHelper.Inject(runtimeType, ctx.Module);
			ctx.Module.Types.Add(injected);

			MethodDef init = injected.FindMethod("Initialize");
			foreach (IDnlibDef def in injected.FindDefinitions()) {
				ctx.Context.Annotations.Set(def, ProtectionAnnotations.InjectedHelper, true);
				ctx.Name.MarkHelper(def, ctx.Marker, ctx.Protection);
				ExcludeFromAll(ctx.Context, def);
			}
			initializer = init;
			return init;
		}

		public override void Finalize(RPContext ctx) {
			if (descs.Count == 0)
				return;

			EnsureSlots(ctx);
			MethodDef init = InjectInitializer(ctx);
			moduleKey = ctx.Random.NextInt32();

			var cctor = new MethodDefUser(".cctor",
				MethodSig.CreateStatic(ctx.Module.CorLibTypes.Void),
				MethodImplAttributes.IL | MethodImplAttributes.Managed,
				MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig |
				MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
			cctor.Body = new CilBody();
			cctor.Body.InitLocals = true;
			holderType.Methods.Add(cctor);
			ctx.Marker.Mark(cctor, ctx.Protection);
			ctx.Name.SetCanRename(cctor, false);
			ExcludeFromAll(ctx.Context, cctor);

			IList<Instruction> instrs = cctor.Body.Instructions;
			instrs.Add(Instruction.Create(OpCodes.Ldc_I4, descs.Count * 3));
			instrs.Add(Instruction.Create(OpCodes.Newarr, ctx.Module.CorLibTypes.Int32.ToTypeDefOrRef()));
			for (int i = 0; i < descs.Count; i++) {
				SlotDesc desc = descs[i];
				int flags = desc.OpCode == Code.Newobj ? 2 : desc.OpCode == Code.Callvirt ? 1 : 0;
				if (desc.Direct)
					flags |= 4;
				AddArrayEntry(instrs, i * 3, unchecked(flags ^ moduleKey));
				desc.MethodTokenInstr = AddArrayEntry(instrs, i * 3 + 1, 0);
				desc.TypeTokenInstr = AddArrayEntry(instrs, i * 3 + 2, 0);
			}
			instrs.Add(Instruction.Create(OpCodes.Ldc_I4, moduleKey));
			instrs.Add(Instruction.Create(OpCodes.Call, init));
			instrs.Add(Instruction.Create(OpCodes.Stsfld, slotsField));
			instrs.Add(Instruction.Create(OpCodes.Ret));

			if (!writerRegistered) {
				ctx.Context.CurrentModuleWriterListener.OnWriterEvent += OnWriterEvent;
				writerRegistered = true;
			}
		}

		static Instruction AddArrayEntry(IList<Instruction> instrs, int index, int value) {
			instrs.Add(Instruction.Create(OpCodes.Dup));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I4, index));
			Instruction valueInstr = Instruction.Create(OpCodes.Ldc_I4, value);
			instrs.Add(valueInstr);
			instrs.Add(Instruction.Create(OpCodes.Stelem_I4));
			return valueInstr;
		}

		void OnWriterEvent(object sender, ModuleWriterListenerEventArgs e) {
			var writer = (ModuleWriterBase)sender;
			if (e.WriterEvent != ModuleWriterEvent.MDMemberDefRidsAllocated)
				return;

			for (int i = 0; i < descs.Count; i++) {
				SlotDesc desc = descs[i];
				uint methodToken = writer.Metadata.GetToken(desc.Target).Raw;
				uint typeToken = writer.Metadata.GetToken(desc.DelegateType).Raw;
				desc.MethodTokenInstr.OpCode = OpCodes.Ldc_I4;
				desc.MethodTokenInstr.Operand = unchecked((int)(methodToken ^ (uint)moduleKey ^ (uint)(i * MethodTokenMix)));
				desc.TypeTokenInstr.OpCode = OpCodes.Ldc_I4;
				desc.TypeTokenInstr.Operand = unchecked((int)(typeToken ^ (uint)moduleKey ^ (uint)(i * TypeTokenMix)));
			}
		}

		sealed class SlotDesc {
			public IMethod Target;
			public TypeDef DelegateType;
			public Code OpCode;
			public bool Direct;
			public MethodDef Invoker;
			public Instruction MethodTokenInstr;
			public Instruction TypeTokenInstr;
		}
	}
}
