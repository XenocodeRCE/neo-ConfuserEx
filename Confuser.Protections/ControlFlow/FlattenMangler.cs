using System;
using System.Collections.Generic;
using System.Linq;
using UnreachableException = Confuser.Core.UnreachableException;
using Confuser.Core;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Protections.ControlFlow {
	internal class FlattenMangler : ManglerBase {
		struct Trace {
			public Dictionary<uint, int> RefCount;
			public Dictionary<uint, List<Instruction>> BrRefs;
			public Dictionary<uint, int> BeforeStack;
			public Dictionary<uint, int> AfterStack;

			static void Increment(Dictionary<uint, int> counts, uint key) {
				int value;
				if (!counts.TryGetValue(key, out value))
					value = 0;
				counts[key] = value + 1;
			}

			public Trace(CilBody body, bool hasReturnValue) {
				RefCount = new Dictionary<uint, int>();
				BrRefs = new Dictionary<uint, List<Instruction>>();
				BeforeStack = new Dictionary<uint, int>();
				AfterStack = new Dictionary<uint, int>();

				body.UpdateInstructionOffsets();

				foreach (ExceptionHandler eh in body.ExceptionHandlers) {
					BeforeStack[eh.TryStart.Offset] = 0;
					BeforeStack[eh.HandlerStart.Offset] = (eh.HandlerType != ExceptionHandlerType.Finally ? 1 : 0);
					if (eh.FilterStart != null)
						BeforeStack[eh.FilterStart.Offset] = 1;
				}

				int currentStack = 0;
				for (int i = 0; i < body.Instructions.Count; i++) {
					var instr = body.Instructions[i];
					if (BeforeStack.ContainsKey(instr.Offset))
						currentStack = BeforeStack[instr.Offset];

					BeforeStack[instr.Offset] = currentStack;
					instr.UpdateStack(ref currentStack, hasReturnValue);
					AfterStack[instr.Offset] = currentStack;

					uint offset;
					switch (instr.OpCode.FlowControl) {
						case FlowControl.Branch:
							offset = ((Instruction)instr.Operand).Offset;
							if (!BeforeStack.ContainsKey(offset))
								BeforeStack[offset] = currentStack;
							Increment(RefCount, offset);
							BrRefs.AddListEntry(offset, instr);
							currentStack = 0;
							continue;
						case FlowControl.Call:
							if (instr.OpCode.Code == Code.Jmp)
								currentStack = 0;
							break;
						case FlowControl.Cond_Branch:
							if (instr.OpCode.Code == Code.Switch) {
								foreach (Instruction target in (Instruction[])instr.Operand) {
									if (!BeforeStack.ContainsKey(target.Offset))
										BeforeStack[target.Offset] = currentStack;
									Increment(RefCount, target.Offset);
									BrRefs.AddListEntry(target.Offset, instr);
								}
							}
							else {
								offset = ((Instruction)instr.Operand).Offset;
								if (!BeforeStack.ContainsKey(offset))
									BeforeStack[offset] = currentStack;
								Increment(RefCount, offset);
								BrRefs.AddListEntry(offset, instr);
							}
							break;
						case FlowControl.Meta:
						case FlowControl.Next:
						case FlowControl.Break:
							break;
						case FlowControl.Return:
						case FlowControl.Throw:
							continue;
						default:
							throw new UnreachableException();
					}

					if (i + 1 < body.Instructions.Count) {
						offset = body.Instructions[i + 1].Offset;
						Increment(RefCount, offset);
					}
				}
			}

			public bool IsBranchTarget(uint offset) {
				List<Instruction> src;
				if (BrRefs.TryGetValue(offset, out src))
					return src.Count > 0;
				return false;
			}

			public bool HasMultipleSources(uint offset) {
				int src;
				if (RefCount.TryGetValue(offset, out src))
					return src > 1;
				return false;
			}
		}

		static LinkedList<Instruction[]> SpiltStatements(InstrBlock block, Trace trace, CFContext ctx) {
			var statements = new LinkedList<Instruction[]>();
			var currentStatement = new List<Instruction>();
			var requiredInstr = new HashSet<Instruction>();

			for (int i = 0; i < block.Instructions.Count; i++) {
				Instruction instr = block.Instructions[i];
				currentStatement.Add(instr);

				bool shouldSpilt = i + 1 < block.Instructions.Count && trace.HasMultipleSources(block.Instructions[i + 1].Offset);
				switch (instr.OpCode.FlowControl) {
					case FlowControl.Branch:
					case FlowControl.Cond_Branch:
					case FlowControl.Return:
					case FlowControl.Throw:
						shouldSpilt = true;
						if (trace.AfterStack[instr.Offset] != 0) {
							if (instr.Operand is Instruction)
								requiredInstr.Add((Instruction)instr.Operand);
							else if (instr.Operand is Instruction[]) {
								foreach (var target in (Instruction[])instr.Operand)
									requiredInstr.Add(target);
							}
						}
						break;
				}
				requiredInstr.Remove(instr);
				if ((instr.OpCode.OpCodeType != OpCodeType.Prefix && trace.AfterStack[instr.Offset] == 0 &&
				     requiredInstr.Count == 0) &&
				    (shouldSpilt || ctx.Intensity > ctx.Random.NextDouble())) {
					statements.AddLast(currentStatement.ToArray());
					currentStatement.Clear();
				}
			}

			if (currentStatement.Count > 0)
				statements.AddLast(currentStatement.ToArray());

			return statements;
		}

		static ulong RandomUInt64(CFContext ctx) {
			return ((ulong)ctx.Random.NextUInt32() << 32) | ctx.Random.NextUInt32();
		}

		static void EmitSetState(List<Instruction> instrs, CFContext ctx, Local state, int stateId, ulong xorKey, ulong addKey) {
			ulong pre = unchecked(((ulong)(uint)stateId ^ xorKey) + addKey);
			instrs.Add(Instruction.Create(OpCodes.Ldc_I8, unchecked((long)pre)));
			instrs.Add(Instruction.Create(OpCodes.Ldsfld, ctx.SecretField));
			instrs.Add(Instruction.Create(OpCodes.Xor));
			instrs.Add(Instruction.Create(OpCodes.Stloc, state));
		}

		static void EmitDecodeState(List<Instruction> instrs, CFContext ctx, ulong xorKey, ulong addKey) {
			instrs.Add(Instruction.Create(OpCodes.Ldsfld, ctx.SecretField));
			instrs.Add(Instruction.Create(OpCodes.Xor));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I8, unchecked((long)addKey)));
			instrs.Add(Instruction.Create(OpCodes.Sub));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I8, unchecked((long)xorKey)));
			instrs.Add(Instruction.Create(OpCodes.Xor));
			instrs.Add(Instruction.Create(OpCodes.Conv_I4));
		}

		static void AddTransition(List<Instruction> list, CFContext ctx, Local state, int targetStateId, ulong xorKey, ulong addKey, Instruction decoderStart) {
			EmitSetState(list, ctx, state, targetStateId, xorKey, addKey);
			list.Add(Instruction.Create(OpCodes.Br, decoderStart));
		}

		static void EmitOpaqueBranch(List<Instruction> instrs, CFContext ctx, Instruction target) {
			ulong c = RandomUInt64(ctx);
			instrs.Add(Instruction.Create(OpCodes.Ldsfld, ctx.SecretField));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I8, unchecked((long)c)));
			instrs.Add(Instruction.Create(OpCodes.Xor));
			instrs.Add(Instruction.Create(OpCodes.Dup));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I8, 1L));
			instrs.Add(Instruction.Create(OpCodes.Add));
			instrs.Add(Instruction.Create(OpCodes.Mul));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I8, 1L));
			instrs.Add(Instruction.Create(OpCodes.And));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I8, 0L));
			instrs.Add(Instruction.Create(OpCodes.Ceq));
			instrs.Add(Instruction.Create(OpCodes.Brtrue, target));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I4, ctx.Random.NextInt32()));
			instrs.Add(Instruction.Create(OpCodes.Pop));
		}

		static IEnumerable<InstrBlock> GetFlattenBlocks(BlockBase block) {
			var instrBlock = block as InstrBlock;
			if (instrBlock != null) {
				yield return instrBlock;
				yield break;
			}
			var scope = (ScopeBlock)block;
			// Filter blocks start with the exception object on the stack and end with endfilter;
			// keep them intact while flattening the surrounding try/catch/finally regions.
			if (scope.Type == BlockType.Filter)
				yield break;
			foreach (BlockBase child in scope.Children)
				foreach (InstrBlock nested in GetFlattenBlocks(child))
					yield return nested;
		}

		public override void Mangle(CilBody body, ScopeBlock root, CFContext ctx) {
			Trace trace = new Trace(body, ctx.Method.ReturnType.RemoveModifiers().ElementType != ElementType.Void);
			var stateLocal = new Local(ctx.Method.Module.CorLibTypes.Int64);
			body.Variables.Add(stateLocal);
			body.InitLocals = true;
			body.MaxStack += 4;

			foreach (InstrBlock block in GetFlattenBlocks(root)) {
				if (block.Instructions.Count == 0)
					continue;
				int entryStack;
				if (!trace.BeforeStack.TryGetValue(block.Instructions[0].Offset, out entryStack) || entryStack != 0)
					continue;
				LinkedList<Instruction[]> statementList = SpiltStatements(block, trace, ctx);
				if (statementList.Count < 3)
					continue;

				var statements = statementList.ToList();
				var prefixStatements = new List<Instruction[]>();
				if (ctx.Method.IsInstanceConstructor) {
					while (statements.Count > 0) {
						var firstSt = statements[0];
						prefixStatements.Add(firstSt);
						statements.RemoveAt(0);
						Instruction last = firstSt[firstSt.Length - 1];
						if (last.OpCode == OpCodes.Call && last.Operand is IMethod && ((IMethod)last.Operand).Name == ".ctor")
							break;
					}
				}
				if (statements.Count < 2)
					continue;

				int count = statements.Count;
				var stateIds = Enumerable.Range(0, count).ToArray();
				ctx.Random.Shuffle(stateIds);
				var stateIdByStart = new Dictionary<Instruction, int>();
				for (int i = 0; i < count; i++)
					stateIdByStart[statements[i][0]] = stateIds[i];

				ulong xorKey = RandomUInt64(ctx);
				ulong addKey = RandomUInt64(ctx);
				var decoderStart = new Instruction(OpCodes.Ldloc, stateLocal);
				var decoder = new List<Instruction> { decoderStart };
				EmitDecodeState(decoder, ctx, xorKey, addKey);
				var switchTargets = new Instruction[count];
				var switchInstr = new Instruction(OpCodes.Switch, switchTargets);
				decoder.Add(switchInstr);
				decoder.Add(Instruction.Create(OpCodes.Br, decoderStart));

				var transformed = new List<Instruction[]>();
				for (int i = 0; i < count; i++) {
					Instruction[] orig = statements[i];
					var list = new List<Instruction>(orig);
					bool lastStatement = i == count - 1;
					if (!lastStatement) {
						Instruction last = list[list.Count - 1];
						if (last.IsBr() && last.OpCode.Code != Code.Leave && last.OpCode.Code != Code.Leave_S) {
							Instruction target = last.Operand as Instruction;
							int targetId = 0;
							if (target != null && stateIdByStart.TryGetValue(target, out targetId)) {
								list.RemoveAt(list.Count - 1);
								AddTransition(list, ctx, stateLocal, targetId, xorKey, addKey, decoderStart);
							}
						}
						else if (last.OpCode.Code == Code.Switch) {
							var targets = (Instruction[])last.Operand;
							var switchTransitions = new List<Instruction>();
							for (int t = 0; t < targets.Length; t++) {
								Instruction target = targets[t];
								int targetId = 0;
								if (target != null && stateIdByStart.TryGetValue(target, out targetId)) {
									var targetTransition = new List<Instruction>();
									AddTransition(targetTransition, ctx, stateLocal, targetId, xorKey, addKey, decoderStart);
									targets[t] = targetTransition[0];
									switchTransitions.AddRange(targetTransition);
								}
							}
							int nextId = stateIds[i + 1];
							AddTransition(list, ctx, stateLocal, nextId, xorKey, addKey, decoderStart);
							list.AddRange(switchTransitions);
						}
						else if (last.IsConditionalBranch()) {
							Instruction branchTarget = last.Operand as Instruction;
							int targetId = 0;
							bool hasTarget = branchTarget != null && stateIdByStart.TryGetValue(branchTarget, out targetId);
							int nextId = stateIds[i + 1];
							if (hasTarget) {
								var targetTransition = new List<Instruction>();
								AddTransition(targetTransition, ctx, stateLocal, targetId, xorKey, addKey, decoderStart);
								last.Operand = targetTransition[0];
								AddTransition(list, ctx, stateLocal, nextId, xorKey, addKey, decoderStart);
								list.AddRange(targetTransition);
							}
							else {
								AddTransition(list, ctx, stateLocal, nextId, xorKey, addKey, decoderStart);
							}
						}
						else if (last.OpCode.FlowControl != FlowControl.Branch &&
						         last.OpCode.FlowControl != FlowControl.Cond_Branch &&
						         last.OpCode.FlowControl != FlowControl.Return &&
						         last.OpCode.FlowControl != FlowControl.Throw &&
						         last.OpCode.Code != Code.Jmp) {
							int nextId = stateIds[i + 1];
							AddTransition(list, ctx, stateLocal, nextId, xorKey, addKey, decoderStart);
						}
					}

					var opaque = new List<Instruction>();
					Instruction realStart = list[0];
					EmitOpaqueBranch(opaque, ctx, realStart);
					var finalList = new List<Instruction>();
					finalList.AddRange(opaque);
					finalList.AddRange(list);
					switchTargets[stateIds[i]] = opaque[0];
					transformed.Add(finalList.ToArray());
				}

				block.Instructions.Clear();
				foreach (var st in prefixStatements)
					block.Instructions.AddRange(st);

				var hdr = new List<Instruction>();
				EmitSetState(hdr, ctx, stateLocal, stateIds[0], xorKey, addKey);
				var prefixOpaque = new List<Instruction>();
				EmitOpaqueBranch(prefixOpaque, ctx, hdr[0]);
				block.Instructions.AddRange(prefixOpaque);
				block.Instructions.AddRange(hdr);
				block.Instructions.AddRange(decoder);

				var middle = transformed.Take(count - 1).ToList();
				ctx.Random.Shuffle(middle);
				foreach (var st in middle)
					block.Instructions.AddRange(st);
				block.Instructions.AddRange(transformed[count - 1]);
			}
		}
	}
}
