using System;
using System.Collections.Generic;
using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Protections.Constants {
	internal static class HashStringComparisons {
		sealed class Change {
			public Instruction Literal;
			public Instruction Call;
			public MethodDef Helper;
			public string Value;
		}

		public static void Apply(ConfuserContext context, MethodDef method, CEContext moduleCtx) {
			if (moduleCtx.HashMethods == null || !method.HasBody || method.Body.Instructions.Count == 0)
				return;

			MethodTrace trace;
			try {
				trace = context.Registry.GetService<ITraceService>().TraceFresh(method);
			}
			catch {
				return;
			}

			IList<Instruction> instrs = method.Body.Instructions;
			var changes = new List<Change>();
			for (int i = 0; i < instrs.Count; i++) {
				Instruction call = instrs[i];
				if (call.OpCode != OpCodes.Call && call.OpCode != OpCodes.Callvirt)
					continue;

				var target = call.Operand as IMethod;
				if (target == null || !IsStringType(target.DeclaringType))
					continue;

				string name = target.Name;
				bool isEquality = name == "op_Equality";
				bool isInequality = name == "op_Inequality";
				bool isEquals = name == "Equals";
				if (!isEquality && !isInequality && !isEquals)
					continue;

				MethodSig sig = target.MethodSig;
				if (sig == null)
					continue;

				if (isEquality || isInequality) {
					if (sig.HasThis || sig.Params.Count != 2 || !IsString(sig.Params[0]) || !IsString(sig.Params[1]))
						continue;
				}
				else if (sig.HasThis) {
					if (sig.Params.Count != 1 || !IsString(sig.Params[0]))
						continue;
				}
				else {
					if (sig.Params.Count != 2 || !IsString(sig.Params[0]) || !IsString(sig.Params[1]))
						continue;
				}

				int[] args;
				try {
					args = trace.TraceArguments(call);
				}
				catch {
					continue;
				}
				if (args == null)
					continue;

				int callIndex = instrs.IndexOf(call);
				if (sig.HasThis) {
					if (args.Length != 2 || args[1] + 1 != callIndex)
						continue;
					Instruction literal = instrs[args[1]];
					if (literal.OpCode != OpCodes.Ldstr)
						continue;
					MethodDef helper;
					if (!moduleCtx.HashMethods.TryGetValue("EqualsInstanceHash_String", out helper))
						continue;
					changes.Add(new Change { Literal = literal, Call = call, Helper = helper, Value = (string)literal.Operand });
				}
				else {
					if (args.Length != 2)
						continue;
					bool arg0Constant = args[0] + 1 == args[1] && instrs[args[0]].OpCode == OpCodes.Ldstr;
					bool arg1Constant = args[1] + 1 == callIndex && instrs[args[1]].OpCode == OpCodes.Ldstr;
					if (arg0Constant == arg1Constant)
						continue;

					Instruction literal = instrs[arg0Constant ? args[0] : args[1]];
					string helperKey;
					if (isEquality || isEquals)
						helperKey = arg0Constant ? "EqualsHash_Hash" : "EqualsHash_String";
					else
						helperKey = arg0Constant ? "NotEqualsHash_Hash" : "NotEqualsHash_String";

					MethodDef helper;
					if (!moduleCtx.HashMethods.TryGetValue(helperKey, out helper))
						continue;
					changes.Add(new Change { Literal = literal, Call = call, Helper = helper, Value = (string)literal.Operand });
				}
			}

			foreach (Change change in changes) {
				change.Literal.OpCode = OpCodes.Ldc_I8;
				change.Literal.Operand = unchecked((long)StringHash.Compute(change.Value, moduleCtx.HashSeed));
				change.Call.OpCode = OpCodes.Call;
				change.Call.Operand = change.Helper;
			}
		}

		static bool IsStringType(ITypeDefOrRef type) {
			if (type == null || type.DefinitionAssembly == null || !type.DefinitionAssembly.IsCorLib())
				return false;
			return type.Namespace == "System" && type.Name == "String";
		}

		static bool IsString(TypeSig sig) {
			return sig != null && sig.ElementType == ElementType.String;
		}
	}
}
