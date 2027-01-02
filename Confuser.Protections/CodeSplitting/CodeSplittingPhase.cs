using System;
using System.Collections.Generic;
using System.Linq;
using Confuser.Core;
using Confuser.Core.Services;
using Confuser.Renamer;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Protections.CodeSplitting {
	internal class CodeSplittingPhase : ProtectionPhase {
		const int MinimumInstructions = 12;
		const int TargetChunkInstructions = 16;
		const int MinimumChunkInstructions = 4;

		ConfuserContext context;
		ModuleDef module;
		INameService nameService;
		IMarkerService markerService;
		RandomGenerator random;

		public CodeSplittingPhase(CodeSplittingProtection parent)
			: base(parent) { }

		public override ProtectionTargets Targets {
			get { return ProtectionTargets.Methods; }
		}

		public override string Name {
			get { return "Code splitting"; }
		}

		protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
			this.context = context;
			module = context.CurrentModule;
			nameService = context.Registry.GetService<INameService>();
			markerService = context.Registry.GetService<IMarkerService>();
			random = context.Registry.GetService<IRandomService>().GetRandomGenerator(CodeSplittingProtection._FullId);

			foreach (MethodDef method in parameters.Targets.OfType<MethodDef>().WithProgress(context.Logger)) {
				if (CanSplit(method))
					SplitMethod(method);
				context.CheckCancellation();
			}
		}

		bool CanSplit(MethodDef method) {
			if (!method.HasBody || method.Body == null)
				return false;
			if (method.IsConstructor || method.IsStaticConstructor)
				return false;
			if (method.DeclaringType == null || method.DeclaringType.IsGlobalModuleType || method.DeclaringType.IsInterface)
				return false;
			if (method.HasGenericParameters || method.DeclaringType.HasGenericParameters)
				return false;
			if (method.HasThis && method.DeclaringType.IsValueType)
				return false;
			if ((method.Attributes & MethodAttributes.Abstract) != 0)
				return false;
			if (method.IsPinvokeImpl || method.HasImplMap)
				return false;
			if ((method.ImplAttributes & (MethodImplAttributes.Unmanaged | MethodImplAttributes.Native |
			                           MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime |
			                           MethodImplAttributes.Synchronized)) != 0)
				return false;
			if (method.MethodSig.ExplicitThis || method.MethodSig.ParamsAfterSentinel != null)
				return false;
			if (HasStateMachineAttribute(method))
				return false;
			if (IsUnsupportedType(method.ReturnType))
				return false;
			foreach (Parameter parameter in method.Parameters) {
				if (IsUnsupportedType(parameter.Type))
					return false;
			}
			foreach (Local variable in method.Body.Variables) {
				if (IsUnsupportedType(variable.Type))
					return false;
			}
			if (method.Body.Instructions.Count < MinimumInstructions)
				return false;
			foreach (Instruction instr in method.Body.Instructions) {
				if (instr.OpCode.Code == Code.Calli || instr.OpCode.Code == Code.Jmp)
					return false;
			}

			SplitAnalysis analysis = Analyze(method);
			if (analysis == null)
				return false;
			return SelectBoundaries(method, analysis).Count >= 2;
		}

		static bool HasStateMachineAttribute(MethodDef method) {
			foreach (CustomAttribute ca in method.CustomAttributes) {
				string fullName = ca.TypeFullName;
				if (fullName == "System.Runtime.CompilerServices.AsyncStateMachineAttribute" ||
				    fullName == "System.Runtime.CompilerServices.IteratorStateMachineAttribute")
					return true;
			}
			return false;
		}

		static bool IsUnsupportedType(TypeSig type) {
			if (type == null || type.IsInvalid || type.IsByRef || type.IsPointer || type.IsGenericParameter ||
			    type is PinnedSig)
				return true;
			string fullName = type.FullName;
			if (fullName == "System.TypedReference" || fullName == "System.ArgIterator" ||
			    fullName == "System.RuntimeArgumentHandle" ||
			    fullName.StartsWith("System.Span`", StringComparison.Ordinal) ||
			    fullName.StartsWith("System.ReadOnlySpan`", StringComparison.Ordinal))
				return true;
			return false;
		}

		sealed class Edge {
			public int From;
			public int To;
			public bool IsBranch;
		}

		sealed class SplitAnalysis {
			public int[] BeforeStack;
			public int[] AfterStack;
			public List<Edge> Edges;
			public Dictionary<Instruction, int> IndexByInstruction;
			public List<int> ExceptionRanges;
			public HashSet<int> ExceptionBoundaries;
		}

		SplitAnalysis Analyze(MethodDef method) {
			CilBody body = method.Body;
			IList<Instruction> instrs = body.Instructions;
			int count = instrs.Count;
			var analysis = new SplitAnalysis {
				BeforeStack = new int[count],
				AfterStack = new int[count],
				Edges = new List<Edge>(),
				IndexByInstruction = new Dictionary<Instruction, int>(),
				ExceptionRanges = new List<int>(),
				ExceptionBoundaries = new HashSet<int>()
			};
			for (int i = 0; i < count; i++) {
				analysis.BeforeStack[i] = -1;
				analysis.AfterStack[i] = -1;
				analysis.IndexByInstruction[instrs[i]] = i;
			}

			var queue = new Queue<int>();
			bool valid = true;
			Action<int, int> seed = (index, stack) => {
				if (index < 0 || index >= count)
					return;
				if (analysis.BeforeStack[index] == -1) {
					analysis.BeforeStack[index] = stack;
					queue.Enqueue(index);
				}
				else if (analysis.BeforeStack[index] != stack) {
					valid = false;
				}
			};
			Action<int, int, bool> addSuccessor = (from, target, isBranch) => {
				int to = target >= 0 && target < count ? target : -1;
				if (to < 0)
					return;
				analysis.Edges.Add(new Edge { From = from, To = to, IsBranch = isBranch });
				int stack = analysis.AfterStack[from];
				if (analysis.BeforeStack[to] == -1) {
					analysis.BeforeStack[to] = stack;
					queue.Enqueue(to);
				}
				else if (analysis.BeforeStack[to] != stack) {
					valid = false;
				}
			};

			seed(0, 0);
			foreach (ExceptionHandler eh in body.ExceptionHandlers) {
				if (eh.TryStart != null) {
					int idx = IndexOf(analysis, eh.TryStart);
					seed(idx, 0);
					analysis.ExceptionBoundaries.Add(idx);
				}
				if (eh.TryEnd != null) {
					int idx = IndexOf(analysis, eh.TryEnd);
					analysis.ExceptionBoundaries.Add(idx);
				}
				if (eh.HandlerStart != null) {
					int idx = IndexOf(analysis, eh.HandlerStart);
					seed(idx, eh.HandlerType == ExceptionHandlerType.Finally ? 0 : 1);
					analysis.ExceptionBoundaries.Add(idx);
				}
				if (eh.HandlerEnd != null) {
					int idx = IndexOf(analysis, eh.HandlerEnd);
					analysis.ExceptionBoundaries.Add(idx);
				}
				int filterStart = -1;
				if (eh.FilterStart != null) {
					filterStart = IndexOf(analysis, eh.FilterStart);
					seed(filterStart, 1);
					analysis.ExceptionBoundaries.Add(filterStart);
				}

				int tryStart = eh.TryStart != null ? IndexOf(analysis, eh.TryStart) : 0;
				int tryEnd = eh.TryEnd != null ? IndexOf(analysis, eh.TryEnd) : count;
				int handlerStart = eh.HandlerStart != null ? IndexOf(analysis, eh.HandlerStart) : count;
				int handlerEnd = eh.HandlerEnd != null ? IndexOf(analysis, eh.HandlerEnd) : count;
				int start = Math.Min(tryStart, handlerStart);
				if (filterStart >= 0)
					start = Math.Min(start, filterStart);
				int end = Math.Max(tryEnd, handlerEnd);
				analysis.ExceptionRanges.Add(start);
				analysis.ExceptionRanges.Add(end);
			}

			bool hasReturnValue = method.ReturnType.ElementType != ElementType.Void;
			while (queue.Count > 0 && valid) {
				int index = queue.Dequeue();
				int stack = analysis.BeforeStack[index];
				int after = stack;
				Instruction instr = instrs[index];
				try {
					instr.UpdateStack(ref after, hasReturnValue);
				}
				catch {
					return null;
				}
				if (after < 0)
					return null;
				if (instr.OpCode.Code == Code.Leave || instr.OpCode.Code == Code.Leave_S)
					after = 0;
				analysis.AfterStack[index] = after;

				switch (instr.OpCode.FlowControl) {
					case FlowControl.Branch:
						if (instr.Operand is Instruction)
							addSuccessor(index, IndexOf(analysis, (Instruction)instr.Operand), true);
						break;
					case FlowControl.Cond_Branch:
						if (instr.OpCode.Code == Code.Switch) {
							var targets = instr.Operand as Instruction[];
							if (targets != null) {
								foreach (Instruction target in targets)
									addSuccessor(index, IndexOf(analysis, target), true);
							}
						}
						else if (instr.Operand is Instruction) {
							addSuccessor(index, IndexOf(analysis, (Instruction)instr.Operand), true);
						}
						if (index + 1 < count)
							addSuccessor(index, index + 1, false);
						break;
					case FlowControl.Next:
					case FlowControl.Call:
					case FlowControl.Meta:
					case FlowControl.Break:
						if (index + 1 < count)
							addSuccessor(index, index + 1, false);
						break;
					case FlowControl.Return:
					case FlowControl.Throw:
						break;
					default:
						return null;
				}
			}
			if (!valid)
				return null;
			return analysis;
		}

		static int IndexOf(SplitAnalysis analysis, Instruction instr) {
			int index;
			return instr != null && analysis.IndexByInstruction.TryGetValue(instr, out index) ? index : -1;
		}

		List<int> SelectBoundaries(MethodDef method, SplitAnalysis analysis) {
			IList<Instruction> instrs = method.Body.Instructions;
			int count = instrs.Count;
			var candidates = new List<int>();
			for (int j = 1; j < count; j++) {
				Instruction prev = instrs[j - 1];
				FlowControl flow = prev.OpCode.FlowControl;
				if (flow != FlowControl.Next && flow != FlowControl.Call && flow != FlowControl.Meta &&
				    flow != FlowControl.Break && flow != FlowControl.Cond_Branch)
					continue;
				if (analysis.BeforeStack[j] != 0 || analysis.AfterStack[j - 1] != 0)
					continue;
				if (analysis.ExceptionBoundaries.Contains(j))
					continue;

				bool insideEh = false;
				for (int r = 0; r < analysis.ExceptionRanges.Count; r += 2) {
					int start = analysis.ExceptionRanges[r];
					int end = analysis.ExceptionRanges[r + 1];
					if (start < j && j < end) {
						insideEh = true;
						break;
					}
				}
				if (insideEh)
					continue;

				bool crossesEdge = false;
				foreach (Edge edge in analysis.Edges) {
					if (!edge.IsBranch)
						continue;
					if ((edge.From < j && edge.To >= j) || (edge.From >= j && edge.To < j)) {
						crossesEdge = true;
						break;
					}
				}
				if (crossesEdge)
					continue;
				candidates.Add(j);
			}

			var boundaries = new List<int> { 0 };
			int last = 0;
			while (count - last > TargetChunkInstructions) {
				int target = last + TargetChunkInstructions;
				int best = -1;
				int bestDistance = int.MaxValue;
				foreach (int candidate in candidates) {
					if (candidate <= last)
						continue;
					if (candidate - last < MinimumChunkInstructions || count - candidate < MinimumChunkInstructions)
						continue;
					int distance = Math.Abs(candidate - target);
					if (distance < bestDistance) {
						bestDistance = distance;
						best = candidate;
					}
				}
				if (best < 0)
					break;
				boundaries.Add(best);
				last = best;
				if (count - last <= TargetChunkInstructions)
					break;
			}
			if (boundaries.Count == 1 && count >= MinimumInstructions * 2) {
				int best = -1;
				int bestDistance = int.MaxValue;
				int target = count / 2;
				foreach (int candidate in candidates) {
					if (candidate < MinimumChunkInstructions || count - candidate < MinimumChunkInstructions)
						continue;
					int distance = Math.Abs(candidate - target);
					if (distance < bestDistance) {
						bestDistance = distance;
						best = candidate;
					}
				}
				if (best >= 0)
					boundaries.Add(best);
			}
			if (boundaries.Count < 2)
				return boundaries;
			boundaries.Add(count);
			return boundaries;
		}

		enum DummyKind {
			Int32,
			Int64,
			Boolean,
			Double,
			String,
			Object
		}

		sealed class ChunkInfo {
			public int Start;
			public int End;
			public MethodDef Chunk;
			public MethodDef Proxy;
			public List<DummyKind> ChunkDummies;
			public List<DummyKind> ProxyDummies;
		}

		void SplitMethod(MethodDef method) {
			SplitAnalysis analysis = Analyze(method);
			if (analysis == null)
				return;
			List<int> boundaries = SelectBoundaries(method, analysis);
			if (boundaries.Count < 2)
				return;

			CilBody originalBody = method.Body;
			IList<Instruction> originalInstrs = originalBody.Instructions;
			var localIndexMap = new Dictionary<Local, int>();
			for (int i = 0; i < originalBody.Variables.Count; i++)
				localIndexMap[originalBody.Variables[i]] = i;

			var stateType = new TypeDefUser(string.Empty, nameService.RandomName(), module.CorLibTypes.Object.ToTypeDefOrRef());
			stateType.Attributes = TypeAttributes.NestedAssembly | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit;
			method.DeclaringType.NestedTypes.Add(stateType);
			MarkGenerated(stateType);

			var objectCtor = new MemberRefUser(module, ".ctor",
				MethodSig.CreateInstance(module.CorLibTypes.Void),
				module.CorLibTypes.GetTypeRef("System", "Object"));
			var stateCtor = new MethodDefUser(".ctor",
				MethodSig.CreateInstance(module.CorLibTypes.Void),
				MethodImplAttributes.IL | MethodImplAttributes.Managed,
				MethodAttributes.Assembly | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
			var ctorBody = new CilBody();
			ctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
			ctorBody.Instructions.Add(Instruction.Create(OpCodes.Call, objectCtor));
			ctorBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
			stateCtor.Body = ctorBody;
			stateType.Methods.Add(stateCtor);
			MarkGenerated(stateCtor);

			var argFields = new List<FieldDef>();
			foreach (Parameter parameter in method.Parameters)
				argFields.Add(CreateStateField(stateType, parameter.Type));
			var localFields = new List<FieldDef>();
			foreach (Local local in originalBody.Variables)
				localFields.Add(CreateStateField(stateType, local.Type));
			FieldDef resultField = null;
			if (method.ReturnType.ElementType != ElementType.Void)
				resultField = CreateStateField(stateType, method.ReturnType);

			var chunks = new List<ChunkInfo>();
			int chunkCount = boundaries.Count - 1;
			for (int i = 0; i < chunkCount; i++) {
				chunks.Add(new ChunkInfo {
					Start = boundaries[i],
					End = boundaries[i + 1],
					ChunkDummies = CreateDummyParams(),
					ProxyDummies = CreateDummyParams()
				});
			}
			foreach (ChunkInfo chunk in chunks) {
				chunk.Chunk = CreateHelperMethod(stateType, chunk.ChunkDummies);
				chunk.Proxy = CreateHelperMethod(stateType, chunk.ProxyDummies);
			}

			for (int i = 0; i < chunkCount; i++) {
				ChunkInfo chunk = chunks[i];
				var chunkInstrs = new List<Instruction>();
				for (int k = chunk.Start; k < chunk.End; k++)
					chunkInstrs.Add(originalInstrs[k]);
				BuildChunkBody(method, chunk, chunkInstrs, stateType, argFields, localFields, resultField,
					localIndexMap, chunks, i, originalBody.ExceptionHandlers, analysis);
			}

			foreach (int i in Enumerable.Range(0, chunkCount)) {
				ChunkInfo chunk = chunks[i];
				var proxyBody = new CilBody();
				for (int d = 0; d < chunk.ProxyDummies.Count; d++) {
					proxyBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg, chunk.Proxy.Parameters[d + 1]));
					proxyBody.Instructions.Add(Instruction.Create(OpCodes.Pop));
				}
				proxyBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg, chunk.Proxy.Parameters[0]));
				EmitDummyArgs(proxyBody.Instructions, chunk.ChunkDummies);
				proxyBody.Instructions.Add(Instruction.Create(OpCodes.Call, chunk.Chunk));
				proxyBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
				chunk.Proxy.Body = proxyBody;
			}

			var newBody = new CilBody();
			newBody.InitLocals = true;
			var stateLocal = new Local(stateType.ToTypeSig());
			newBody.Variables.Add(stateLocal);
			newBody.Instructions.Add(Instruction.Create(OpCodes.Newobj, stateCtor));
			newBody.Instructions.Add(Instruction.Create(OpCodes.Stloc, stateLocal));
			for (int i = 0; i < method.Parameters.Count; i++) {
				newBody.Instructions.Add(Instruction.Create(OpCodes.Ldloc, stateLocal));
				newBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg, method.Parameters[i]));
				newBody.Instructions.Add(Instruction.Create(OpCodes.Stfld, argFields[i]));
			}
			newBody.Instructions.Add(Instruction.Create(OpCodes.Ldloc, stateLocal));
			EmitDummyArgs(newBody.Instructions, chunks[0].ProxyDummies);
			newBody.Instructions.Add(Instruction.Create(OpCodes.Call, chunks[0].Proxy));
			if (resultField != null) {
				newBody.Instructions.Add(Instruction.Create(OpCodes.Ldloc, stateLocal));
				newBody.Instructions.Add(Instruction.Create(OpCodes.Ldfld, resultField));
			}
			newBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
			method.Body = newBody;
		}

		FieldDef CreateStateField(TypeDef stateType, TypeSig type) {
			var field = new FieldDefUser(nameService.RandomName(), new FieldSig(type), FieldAttributes.Assembly);
			stateType.Fields.Add(field);
			MarkGenerated(field);
			return field;
		}

		MethodDef CreateHelperMethod(TypeDef stateType, List<DummyKind> dummies) {
			var typeSigs = new List<TypeSig> { stateType.ToTypeSig() };
			foreach (DummyKind dummy in dummies)
				typeSigs.Add(GetDummyType(dummy));
			var method = new MethodDefUser(nameService.RandomName(),
				MethodSig.CreateStatic(module.CorLibTypes.Void, typeSigs.ToArray()),
				MethodImplAttributes.IL | MethodImplAttributes.Managed,
				MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
			stateType.Methods.Add(method);
			MarkGenerated(method);
			return method;
		}

		List<DummyKind> CreateDummyParams() {
			var dummies = new List<DummyKind>();
			int count = 1 + random.NextInt32(3);
			for (int i = 0; i < count; i++)
				dummies.Add((DummyKind)random.NextInt32(6));
			return dummies;
		}

		TypeSig GetDummyType(DummyKind kind) {
			switch (kind) {
				case DummyKind.Int32:
					return module.CorLibTypes.Int32;
				case DummyKind.Int64:
					return module.CorLibTypes.Int64;
				case DummyKind.Boolean:
					return module.CorLibTypes.Boolean;
				case DummyKind.Double:
					return module.CorLibTypes.Double;
				case DummyKind.String:
					return module.CorLibTypes.String;
				default:
					return module.CorLibTypes.Object;
			}
		}

		void EmitDummyArgs(IList<Instruction> instrs, List<DummyKind> dummies) {
			foreach (DummyKind dummy in dummies) {
				switch (dummy) {
					case DummyKind.Int32:
						instrs.Add(Instruction.Create(OpCodes.Ldc_I4, random.NextInt32()));
						break;
					case DummyKind.Int64:
						long value = ((long)random.NextUInt32() << 32) | random.NextUInt32();
						instrs.Add(Instruction.Create(OpCodes.Ldc_I8, value));
						break;
					case DummyKind.Boolean:
						instrs.Add(Instruction.Create(OpCodes.Ldc_I4, random.NextBoolean() ? 1 : 0));
						break;
					case DummyKind.Double:
						instrs.Add(Instruction.Create(OpCodes.Ldc_R8, random.NextDouble()));
						break;
					default:
						instrs.Add(Instruction.Create(OpCodes.Ldnull));
						break;
				}
			}
		}

		void BuildChunkBody(MethodDef originalMethod, ChunkInfo chunk, List<Instruction> chunkInstrs,
			TypeDef stateType, List<FieldDef> argFields, List<FieldDef> localFields, FieldDef resultField,
			Dictionary<Local, int> localIndexMap, List<ChunkInfo> chunks, int chunkIndex,
			IList<ExceptionHandler> originalExceptionHandlers, SplitAnalysis analysis) {
			MethodDef chunkMethod = chunk.Chunk;
			Parameter stateParam = chunkMethod.Parameters[0];
			var body = new CilBody();
			body.InitLocals = true;
			var tempByType = new Dictionary<string, Local>();
			for (int d = 0; d < chunk.ChunkDummies.Count; d++) {
				body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, chunkMethod.Parameters[d + 1]));
				body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			}

			var newInstrs = new List<Instruction>();
			foreach (Instruction instr in chunkInstrs) {
				RewriteInstruction(originalMethod, instr, newInstrs, body, stateParam, argFields, localFields,
					resultField, localIndexMap, tempByType);
			}

			if (chunkIndex < chunks.Count - 1) {
				newInstrs.Add(Instruction.Create(OpCodes.Ldarg, stateParam));
				EmitDummyArgs(newInstrs, chunks[chunkIndex + 1].ProxyDummies);
				newInstrs.Add(Instruction.Create(OpCodes.Call, chunks[chunkIndex + 1].Proxy));
				newInstrs.Add(Instruction.Create(OpCodes.Ret));
			}

			foreach (Instruction instr in newInstrs)
				body.Instructions.Add(instr);

			CloneExceptionHandlers(originalMethod, chunk, body, originalExceptionHandlers, analysis);
			chunkMethod.Body = body;
		}

		void RewriteInstruction(MethodDef originalMethod, Instruction instr, List<Instruction> output, CilBody body,
			Parameter stateParam, List<FieldDef> argFields, List<FieldDef> localFields, FieldDef resultField,
			Dictionary<Local, int> localIndexMap, Dictionary<string, Local> tempByType) {
			Code code = instr.OpCode.Code;
			bool isArgLoad = false, isArgAddress = false, isArgStore = false;
			bool isLocalLoad = false, isLocalAddress = false, isLocalStore = false;
			int argIndex = -1;
			int localIndex = -1;

			switch (code) {
				case Code.Ldarg_0: argIndex = 0; isArgLoad = true; break;
				case Code.Ldarg_1: argIndex = 1; isArgLoad = true; break;
				case Code.Ldarg_2: argIndex = 2; isArgLoad = true; break;
				case Code.Ldarg_3: argIndex = 3; isArgLoad = true; break;
				case Code.Ldarg_S:
				case Code.Ldarg:
					argIndex = GetParameterIndex(instr.Operand);
					isArgLoad = true;
					break;
				case Code.Ldarga_S:
				case Code.Ldarga:
					argIndex = GetParameterIndex(instr.Operand);
					isArgAddress = true;
					break;
				case Code.Starg_S:
				case Code.Starg:
					argIndex = GetParameterIndex(instr.Operand);
					isArgStore = true;
					break;
				case Code.Ldloc_0: localIndex = 0; isLocalLoad = true; break;
				case Code.Ldloc_1: localIndex = 1; isLocalLoad = true; break;
				case Code.Ldloc_2: localIndex = 2; isLocalLoad = true; break;
				case Code.Ldloc_3: localIndex = 3; isLocalLoad = true; break;
				case Code.Ldloc_S:
				case Code.Ldloc:
					localIndex = GetLocalIndex(instr.Operand, localIndexMap);
					isLocalLoad = true;
					break;
				case Code.Ldloca_S:
				case Code.Ldloca:
					localIndex = GetLocalIndex(instr.Operand, localIndexMap);
					isLocalAddress = true;
					break;
				case Code.Stloc_0: localIndex = 0; isLocalStore = true; break;
				case Code.Stloc_1: localIndex = 1; isLocalStore = true; break;
				case Code.Stloc_2: localIndex = 2; isLocalStore = true; break;
				case Code.Stloc_3: localIndex = 3; isLocalStore = true; break;
				case Code.Stloc_S:
				case Code.Stloc:
					localIndex = GetLocalIndex(instr.Operand, localIndexMap);
					isLocalStore = true;
					break;
			}

			if (isArgLoad || isLocalLoad) {
				FieldDef field = isArgLoad ? argFields[argIndex] : localFields[localIndex];
				instr.OpCode = OpCodes.Ldarg;
				instr.Operand = stateParam;
				output.Add(instr);
				output.Add(Instruction.Create(OpCodes.Ldfld, field));
				return;
			}
			if (isArgAddress || isLocalAddress) {
				FieldDef field = isArgAddress ? argFields[argIndex] : localFields[localIndex];
				instr.OpCode = OpCodes.Ldarg;
				instr.Operand = stateParam;
				output.Add(instr);
				output.Add(Instruction.Create(OpCodes.Ldflda, field));
				return;
			}
			if (isArgStore || isLocalStore) {
				FieldDef field = isArgStore ? argFields[argIndex] : localFields[localIndex];
				Local temp = GetTempLocal(body, tempByType, field.FieldSig.Type);
				instr.OpCode = OpCodes.Stloc;
				instr.Operand = temp;
				output.Add(instr);
				output.Add(Instruction.Create(OpCodes.Ldarg, stateParam));
				output.Add(Instruction.Create(OpCodes.Ldloc, temp));
				output.Add(Instruction.Create(OpCodes.Stfld, field));
				return;
			}
			if (code == Code.Ret && resultField != null) {
				Local temp = GetTempLocal(body, tempByType, resultField.FieldSig.Type);
				instr.OpCode = OpCodes.Stloc;
				instr.Operand = temp;
				output.Add(instr);
				output.Add(Instruction.Create(OpCodes.Ldarg, stateParam));
				output.Add(Instruction.Create(OpCodes.Ldloc, temp));
				output.Add(Instruction.Create(OpCodes.Stfld, resultField));
				output.Add(Instruction.Create(OpCodes.Ret));
				return;
			}
			output.Add(instr);
		}

		static int GetParameterIndex(object operand) {
			var parameter = operand as Parameter;
			if (parameter != null)
				return parameter.Index;
			if (operand is int)
				return (int)operand;
			if (operand is ushort)
				return (int)(ushort)operand;
			if (operand is short)
				return (int)(short)operand;
			if (operand is byte)
				return (int)(byte)operand;
			return -1;
		}

		static int GetLocalIndex(object operand, Dictionary<Local, int> localIndexMap) {
			var local = operand as Local;
			if (local != null) {
				int index;
				return localIndexMap.TryGetValue(local, out index) ? index : -1;
			}
			if (operand is int)
				return (int)operand;
			if (operand is ushort)
				return (int)(ushort)operand;
			if (operand is short)
				return (int)(short)operand;
			if (operand is byte)
				return (int)(byte)operand;
			return -1;
		}

		static Local GetTempLocal(CilBody body, Dictionary<string, Local> tempByType, TypeSig type) {
			string key = type.FullName;
			Local local;
			if (!tempByType.TryGetValue(key, out local)) {
				local = new Local(type);
				body.Variables.Add(local);
				tempByType[key] = local;
			}
			return local;
		}

		void CloneExceptionHandlers(MethodDef originalMethod, ChunkInfo chunk, CilBody body,
			IList<ExceptionHandler> originalHandlers, SplitAnalysis analysis) {
			foreach (ExceptionHandler eh in originalHandlers) {
				int tryStart = eh.TryStart != null ? IndexOf(analysis, eh.TryStart) : -1;
				int tryEnd = eh.TryEnd != null ? IndexOf(analysis, eh.TryEnd) : originalMethod.Body.Instructions.Count;
				int handlerStart = eh.HandlerStart != null ? IndexOf(analysis, eh.HandlerStart) : -1;
				int handlerEnd = eh.HandlerEnd != null ? IndexOf(analysis, eh.HandlerEnd) : originalMethod.Body.Instructions.Count;
				int filterStart = eh.FilterStart != null ? IndexOf(analysis, eh.FilterStart) : -1;
				int regionStart = Math.Min(tryStart >= 0 ? tryStart : int.MaxValue,
					handlerStart >= 0 ? handlerStart : int.MaxValue);
				if (filterStart >= 0)
					regionStart = Math.Min(regionStart, filterStart);
				int regionEnd = Math.Max(tryEnd, handlerEnd);
				if (regionStart < chunk.Start || regionEnd > chunk.End)
					continue;

				var clone = new ExceptionHandler(eh.HandlerType);
				clone.CatchType = eh.CatchType;
				clone.TryStart = eh.TryStart;
				clone.TryEnd = MapEnd(eh.TryEnd, analysis, chunk.End);
				clone.HandlerStart = eh.HandlerStart;
				clone.HandlerEnd = MapEnd(eh.HandlerEnd, analysis, chunk.End);
				clone.FilterStart = eh.FilterStart;
				body.ExceptionHandlers.Add(clone);
			}
		}

		static Instruction MapEnd(Instruction end, SplitAnalysis analysis, int chunkEnd) {
			if (end == null)
				return null;
			int index = IndexOf(analysis, end);
			return index >= chunkEnd ? null : end;
		}

		void MarkGenerated(IDnlibDef def) {
			context.Annotations.Set(def, ProtectionAnnotations.InjectedHelper, true);
			markerService.Mark(def, (Protection)Parent);
			nameService.SetCanRename(def, false);
			ProtectionSettings settings = ProtectionParameters.GetParameters(context, def);
			if (settings != null)
				settings.Clear();
		}
	}
}
