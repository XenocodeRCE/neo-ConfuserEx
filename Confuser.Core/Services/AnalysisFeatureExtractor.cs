using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Core.Services {
	/// <summary>
	///     Extracts deterministic static features from dnlib methods and modules.
	/// </summary>
	internal static class AnalysisFeatureExtractor {
		const string AsyncStateMachineAttribute = "System.Runtime.CompilerServices.AsyncStateMachineAttribute";
		const string IteratorStateMachineAttribute = "System.Runtime.CompilerServices.IteratorStateMachineAttribute";

		public static MethodFeatureVector ExtractMethod(MethodDef method, int incomingCallCount) {
			var features = new MethodFeatureVector {
				Method = MethodIdentity.FromMethod(method),
				IncomingCallCount = incomingCallCount,
				IsGeneric = method.HasGenericParameters || (method.DeclaringType != null && method.DeclaringType.HasGenericParameters),
				GenericParameterCount = method.GenericParameters.Count,
				IsPublic = method.IsPublic,
				IsConstructor = method.IsConstructor,
				IsPInvoke = method.IsPinvokeImpl,
				IsEntryPoint = method.Module != null && method.Module.EntryPoint == method,
				IsModuleInitializer = method.IsStaticConstructor && method.DeclaringType != null && method.DeclaringType.IsGlobalModuleType,
				IsPropertyAccessor = IsPropertyAccessor(method),
				IsAsyncStateMachine = HasAttribute(method, AsyncStateMachineAttribute),
				IsIteratorStateMachine = HasAttribute(method, IteratorStateMachineAttribute)
			};

			CilBody body = method.Body;
			if (body == null) {
				UpdateHotPath(features, method);
				return features;
			}

			features.HasBody = true;
			features.LocalCount = body.Variables.Count;
			features.MaxStack = body.MaxStack;
			features.ExceptionHandlerCount = body.ExceptionHandlers.Count;

			IList<Instruction> instructions = body.Instructions;
			int instructionCount = instructions.Count;
			features.InstructionCount = instructionCount;
			if (instructionCount == 0) {
				UpdateHotPath(features, method);
				return features;
			}

			long ilBytes = 0;
			for (int i = 0; i < instructionCount; i++)
				ilBytes += instructions[i].GetSize();
			features.IlBytes = ilBytes > int.MaxValue ? int.MaxValue : (int)ilBytes;

			var indexByInstruction = new Dictionary<Instruction, int>(instructionCount);
			for (int i = 0; i < instructionCount; i++)
				indexByInstruction[instructions[i]] = i;

			features.MaxExceptionNesting = ComputeMaxExceptionNesting(body, indexByInstruction, instructionCount);
			int branchCount = 0, switchCaseCount = 0, loopCount = 0;
			int callCount = 0, virtualCallCount = 0, reflectionCallCount = 0, allocationSiteCount = 0;
			int stringLiteralCount = 0, constantLiteralCount = 0, staticFieldAccessCount = 0;
			bool containsCalli = false, containsUnsafePatterns = false, recursive = false;

			for (int i = 0; i < instructionCount; i++) {
				Instruction instruction = instructions[i];
				Code code = instruction.OpCode.Code;

				if (code == Code.Ldstr)
					stringLiteralCount++;
				if (IsConstantLoad(code))
					constantLiteralCount++;
				if (code == Code.Ldsfld || code == Code.Stsfld)
					staticFieldAccessCount++;
				if (code == Code.Newobj || code == Code.Newarr || code == Code.Box)
					allocationSiteCount++;
				if (code == Code.Calli) {
					containsCalli = true;
					containsUnsafePatterns = true;
				}
				if (IsUnsafeInstruction(instruction))
					containsUnsafePatterns = true;

				if (code == Code.Call || code == Code.Callvirt || code == Code.Newobj || code == Code.Calli || code == Code.Jmp) {
					callCount++;
					if (code == Code.Callvirt)
						virtualCallCount++;

					IMethod called = instruction.Operand as IMethod;
					if (called != null) {
						if (IsReflectionCall(called))
							reflectionCallCount++;
						if (IsSelfCall(called, method))
							recursive = true;
					}
				}

				if (instruction.OpCode.FlowControl == FlowControl.Cond_Branch && code == Code.Switch) {
					Instruction[] targets = instruction.Operand as Instruction[];
					if (targets != null) {
						switchCaseCount += targets.Length;
						for (int t = 0; t < targets.Length; t++) {
							int targetIndex;
							if (indexByInstruction.TryGetValue(targets[t], out targetIndex) && targetIndex <= i)
								loopCount++;
						}
					}
				}
				else if (instruction.OpCode.FlowControl == FlowControl.Branch || instruction.OpCode.FlowControl == FlowControl.Cond_Branch) {
					branchCount++;
					var target = instruction.Operand as Instruction;
					int targetIndex;
					if (target != null && indexByInstruction.TryGetValue(target, out targetIndex) && targetIndex <= i)
						loopCount++;
				}
			}

			features.BranchCount = branchCount;
			features.SwitchCaseCount = switchCaseCount;
			features.LoopCount = loopCount;
			features.CallCount = callCount;
			features.VirtualCallCount = virtualCallCount;
			features.ReflectionCallCount = reflectionCallCount;
			features.AllocationSiteCount = allocationSiteCount;
			features.StringLiteralCount = stringLiteralCount;
			features.ConstantLiteralCount = constantLiteralCount;
			features.StaticFieldAccessCount = staticFieldAccessCount;
			features.IsRecursive = recursive;
			features.ContainsCalli = containsCalli;
			features.ContainsUnsafePatterns = containsUnsafePatterns;

			ComputeControlFlowMetrics(features, body, indexByInstruction, instructionCount);
			UpdateHotPath(features, method);
			return features;
		}

		public static AssemblyFeatureVector ExtractAssembly(ModuleDef module, IList<MethodAnalysis> methods) {
			var types = module.GetTypes().ToList();
			var assemblyRefs = module.GetAssemblyRefs().ToList();
			var features = new AssemblyFeatureVector {
				ModuleName = module.Name,
				TypeCount = types.Count,
				MethodCount = methods != null ? methods.Count : types.Sum(type => type.Methods.Count),
				Machine = module.Machine.ToString(),
				IsStrongNamed = module.IsStrongNameSigned,
				HasPortablePdb = module.PdbState != null,
				ExternalReferenceCount = assemblyRefs.Count,
				TargetFramework = DetectTargetFramework(module)
			};

			if (methods != null) {
				foreach (MethodAnalysis method in methods) {
					MethodFeatureVector featuresVector = method.Features;
					if (featuresVector == null)
						continue;
					features.TotalIlBytes += featuresVector.IlBytes;
					features.StringLiteralCount += featuresVector.StringLiteralCount;
					if (featuresVector.ReflectionCallCount > 0)
						features.ReflectionRiskCount++;
					if (featuresVector.IsPublic && method.Method.DeclaringType != null && IsTypePublic(method.Method.DeclaringType))
						features.PublicApiCount++;
				}
			}

			foreach (Resource resource in module.Resources) {
				features.ResourceCount++;
				var embedded = resource as EmbeddedResource;
				if (embedded != null)
					features.ResourceBytes += embedded.Length;

				string name = UTF8String.ToSystemStringOrEmpty(resource.Name);
				if (name.EndsWith(".baml", StringComparison.OrdinalIgnoreCase) ||
				    name.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
					features.XamlReferenceCount++;
			}

			foreach (AssemblyRef asmRef in assemblyRefs) {
				string name = UTF8String.ToSystemStringOrEmpty(asmRef.Name);
				if (name == "PresentationFramework" || name == "PresentationCore" || name == "WindowsBase")
					features.UsesWpf = true;
				else if (name == "System.Windows.Forms")
					features.UsesWindowsForms = true;
			}

			try {
				var moduleDefMD = module as ModuleDefMD;
				if (moduleDefMD != null && moduleDefMD.Metadata != null) {
					var nativeHeader = moduleDefMD.Metadata.ImageCor20Header.ManagedNativeHeader;
					features.HasReadyToRun = nativeHeader.Size > 0 || nativeHeader.VirtualAddress != 0;
				}
			}
			catch {
				// Metadata may not be readable for synthetic modules.
			}

			return features;
		}

		static TargetFrameworkInfo DetectTargetFramework(ModuleDef module) {
			try {
				return TargetFrameworkInfo.FromModule(module);
			}
			catch {
				return TargetFrameworkInfo.FromModuleMetadata(module);
			}
		}

		static bool IsTypePublic(TypeDef type) {
			return type.IsPublic || type.IsNestedPublic;
		}

		static bool IsPropertyAccessor(MethodDef method) {
			try {
				return method.IsGetter || method.IsSetter;
			}
			catch {
				return false;
			}
		}

		static bool HasAttribute(MethodDef method, string fullName) {
			try {
				foreach (CustomAttribute attribute in method.CustomAttributes) {
					if (attribute.TypeFullName == fullName)
						return true;
				}
			}
			catch {
				// Attributes can be unreadable on synthetic modules.
			}
			return false;
		}

		static bool IsConstantLoad(Code code) {
			switch (code) {
				case Code.Ldc_I4_M1:
				case Code.Ldc_I4_0:
				case Code.Ldc_I4_1:
				case Code.Ldc_I4_2:
				case Code.Ldc_I4_3:
				case Code.Ldc_I4_4:
				case Code.Ldc_I4_5:
				case Code.Ldc_I4_6:
				case Code.Ldc_I4_7:
				case Code.Ldc_I4_8:
				case Code.Ldc_I4_S:
				case Code.Ldc_I4:
				case Code.Ldc_I8:
				case Code.Ldc_R4:
				case Code.Ldc_R8:
					return true;
				default:
					return false;
			}
		}

		static bool IsUnsafeInstruction(Instruction instruction) {
			Code code = instruction.OpCode.Code;
			if (code == Code.Localloc || code == Code.Cpblk || code == Code.Initblk || code == Code.Conv_U ||
			    code == Code.Unbox || code == Code.Unbox_Any || code == Code.Calli)
				return true;

			string name = instruction.OpCode.Name;
			if (name == null)
				return false;
			return name.StartsWith("ldind.", StringComparison.Ordinal) || name.StartsWith("stind.", StringComparison.Ordinal);
		}

		static bool IsReflectionCall(IMethod method) {
			try {
				string declaringType = method.DeclaringType != null ? method.DeclaringType.FullName : string.Empty;
				if (declaringType.StartsWith("System.Reflection", StringComparison.Ordinal))
					return true;
				if (declaringType == "System.Type" || declaringType == "System.Activator" ||
				    declaringType == "System.Delegate" || declaringType == "System.Reflection.MemberInfo")
					return true;

				string name = method.Name;
				return name == "InvokeMember" || name == "GetMethod" || name == "GetMethods" ||
				       name == "GetField" || name == "GetFields" || name == "GetProperty" ||
				       name == "GetProperties" || name == "CreateInstance" || name == "GetType";
			}
			catch {
				return false;
			}
		}

		static bool IsSelfCall(IMethod called, MethodDef method) {
			if (called == null)
				return false;

			var methodDef = called as MethodDef;
			if (methodDef != null)
				return methodDef == method;

			var methodSpec = called as MethodSpec;
			if (methodSpec != null)
				return IsSelfCall(methodSpec.Method, method);

			var memberRef = called as MemberRef;
			if (memberRef == null || method.DeclaringType == null)
				return false;
			return memberRef.Name == method.Name &&
			       memberRef.DeclaringType != null &&
			       memberRef.DeclaringType.FullName == method.DeclaringType.FullName;
		}

		static int ComputeMaxExceptionNesting(CilBody body, Dictionary<Instruction, int> indexByInstruction, int instructionCount) {
			if (body.ExceptionHandlers.Count == 0)
				return 0;

			var delta = new int[instructionCount + 1];
			foreach (ExceptionHandler handler in body.ExceptionHandlers) {
				AddExceptionRegion(delta, indexByInstruction, instructionCount, handler.TryStart, handler.TryEnd);
				AddExceptionRegion(delta, indexByInstruction, instructionCount, handler.HandlerStart, handler.HandlerEnd);
				if (handler.FilterStart != null)
					AddExceptionRegion(delta, indexByInstruction, instructionCount, handler.FilterStart, handler.HandlerStart);
			}

			int current = 0, max = 0;
			for (int i = 0; i < instructionCount; i++) {
				current += delta[i];
				if (current > max)
					max = current;
			}
			return max;
		}

		static void AddExceptionRegion(int[] delta, Dictionary<Instruction, int> indexByInstruction, int instructionCount, Instruction start, Instruction end) {
			if (start == null)
				return;

			int startIndex;
			if (!indexByInstruction.TryGetValue(start, out startIndex))
				return;

			int endIndex = instructionCount;
			if (end != null && indexByInstruction.TryGetValue(end, out endIndex) == false)
				endIndex = instructionCount;

			if (startIndex < 0)
				startIndex = 0;
			if (endIndex > instructionCount)
				endIndex = instructionCount;
			if (startIndex >= endIndex)
				return;

			delta[startIndex]++;
			delta[endIndex]--;
		}

		static void ComputeControlFlowMetrics(MethodFeatureVector features, CilBody body, Dictionary<Instruction, int> indexByInstruction, int instructionCount) {
			var leaders = new HashSet<int>();
			leaders.Add(0);

			IList<Instruction> instructions = body.Instructions;
			for (int i = 0; i < instructions.Count; i++) {
				Instruction instruction = instructions[i];
				FlowControl flow = instruction.OpCode.FlowControl;

				if (flow == FlowControl.Branch || flow == FlowControl.Cond_Branch) {
					if (instruction.OpCode.Code == Code.Switch) {
						var targets = instruction.Operand as Instruction[];
						if (targets != null) {
							foreach (Instruction target in targets)
								AddLeader(leaders, indexByInstruction, target);
						}
					}
					else {
						AddLeader(leaders, indexByInstruction, instruction.Operand as Instruction);
					}
					if (i + 1 < instructionCount)
						leaders.Add(i + 1);
				}
				else if (flow == FlowControl.Return || flow == FlowControl.Throw) {
					if (i + 1 < instructionCount)
						leaders.Add(i + 1);
				}
			}

			foreach (ExceptionHandler handler in body.ExceptionHandlers) {
				AddLeader(leaders, indexByInstruction, handler.TryStart);
				AddLeader(leaders, indexByInstruction, handler.TryEnd);
				AddLeader(leaders, indexByInstruction, handler.HandlerStart);
				AddLeader(leaders, indexByInstruction, handler.HandlerEnd);
				AddLeader(leaders, indexByInstruction, handler.FilterStart);
			}

			var sortedLeaders = new List<int>(leaders);
			sortedLeaders.Sort();
			int blockCount = 0;
			int edgeCount = 0;

			for (int b = 0; b < sortedLeaders.Count; b++) {
				int blockStart = sortedLeaders[b];
				if (blockStart < 0 || blockStart >= instructionCount)
					continue;

				int blockEnd = b + 1 < sortedLeaders.Count ? sortedLeaders[b + 1] : instructionCount;
				if (blockEnd > instructionCount)
					blockEnd = instructionCount;
				if (blockStart >= blockEnd)
					continue;

				blockCount++;
				int lastIndex = blockEnd - 1;
				Instruction last = instructions[lastIndex];
				FlowControl flow = last.OpCode.FlowControl;

				if (flow == FlowControl.Return || flow == FlowControl.Throw)
					continue;

				if (flow == FlowControl.Branch) {
					if (IndexOf(indexByInstruction, last.Operand as Instruction) >= 0)
						edgeCount++;
				}
				else if (flow == FlowControl.Cond_Branch) {
					if (last.OpCode.Code == Code.Switch) {
						var targets = last.Operand as Instruction[];
						if (targets != null) {
							foreach (Instruction target in targets) {
								if (IndexOf(indexByInstruction, target) >= 0)
									edgeCount++;
							}
						}
					}
					else if (IndexOf(indexByInstruction, last.Operand as Instruction) >= 0) {
						edgeCount++;
					}

					if (lastIndex + 1 < instructionCount)
						edgeCount++;
				}
				else if (lastIndex + 1 < instructionCount) {
					edgeCount++;
				}
			}

			features.BasicBlockCount = blockCount;
			features.CyclomaticComplexity = blockCount > 0 ? Math.Max(1, edgeCount - blockCount + 2) : 0;
		}

		static void AddLeader(HashSet<int> leaders, Dictionary<Instruction, int> indexByInstruction, Instruction instruction) {
			int index = IndexOf(indexByInstruction, instruction);
			if (index >= 0)
				leaders.Add(index);
		}

		static int IndexOf(Dictionary<Instruction, int> indexByInstruction, Instruction instruction) {
			if (instruction == null)
				return -1;
			int index;
			return indexByInstruction.TryGetValue(instruction, out index) ? index : -1;
		}

		static void UpdateHotPath(MethodFeatureVector features, MethodDef method) {
			double score = 0;
			if (features.IsEntryPoint)
				score += 0.8;
			if (features.IsModuleInitializer)
				score += 0.5;
			if (features.IsAsyncStateMachine && method.Name == "MoveNext")
				score += 0.35;
			if (features.IsPropertyAccessor)
				score += 0.1;
			if (features.IsPInvoke)
				score += 0.15;
			if (features.IncomingCallCount >= 8)
				score += 0.45;
			else if (features.IncomingCallCount >= 3)
				score += 0.25;
			else if (features.IncomingCallCount >= 1)
				score += 0.1;
			if (features.HasBody && features.IlBytes > 0 && features.IlBytes < 64)
				score += 0.1;
			if (features.ExceptionHandlerCount > 0 && features.CallCount == 0)
				score -= 0.15;
			if (features.IlBytes > 16384)
				score -= 0.15;

			if (score < 0)
				score = 0;
			if (score > 1)
				score = 1;
			features.HotPathLikelihood = score;
			features.IsLikelyHotPath = score >= 0.5;
		}
	}
}
