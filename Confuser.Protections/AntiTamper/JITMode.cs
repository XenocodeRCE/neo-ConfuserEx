using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnreachableException = Confuser.Core.UnreachableException;
using System.IO;
using System.Linq;
using System.Text;
using Confuser.Core;
using Confuser.Core.Helpers;
using Confuser.Core.Services;
using Confuser.Renamer;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;

namespace Confuser.Protections.AntiTamper {
	internal class JITMode : IModeHandler {
		// Must match AntiTamperJIT.MarkerMagic in Confuser.Runtime.
		const ulong MarkerMagic = 0x4A5449542D525543;

		uint c;
		MethodDef cctor;
		MethodDef cctorRepl;
		ConfuserContext context;
		IKeyDeriver deriver;
		byte[] fieldLayout;

		MethodDef initMethod;
		uint key;
		List<MethodDef> methods;
		uint name1, name2;
		RandomGenerator random;
		uint v;
		uint x;
		uint z;

		public void HandleInject(AntiTamperProtection parent, ConfuserContext context, ProtectionParameters parameters) {
			this.context = context;
			random = context.Registry.GetService<IRandomService>().GetRandomGenerator(parent.FullId);
			z = random.NextUInt32();
			x = random.NextUInt32();
			c = random.NextUInt32();
			v = random.NextUInt32();
			name1 = random.NextUInt32() & 0x7f7f7f7f;
			name2 = random.NextUInt32() & 0x7f7f7f7f;
			key = random.NextUInt32();

			fieldLayout = new byte[7];
			for (int i = 0; i < 7; i++) {
				int index = random.NextInt32(0, 7);
				while (fieldLayout[index] != 0)
					index = random.NextInt32(0, 7);
				fieldLayout[index] = (byte)i;
			}

			switch (parameters.GetParameter(context, context.CurrentModule, "key", Mode.Normal)) {
				case Mode.Normal:
					deriver = new NormalDeriver();
					break;
				case Mode.Dynamic:
					deriver = new DynamicDeriver();
					break;
				default:
					throw new UnreachableException();
			}
			deriver.Init(context, random);

			var rt = context.Registry.GetService<IRuntimeService>();
			TypeDef initType = rt.GetRuntimeType("Confuser.Runtime.AntiTamperJIT");
			IEnumerable<IDnlibDef> defs = InjectHelper.Inject(initType, context.CurrentModule.GlobalType, context.CurrentModule);
			initMethod = defs.OfType<MethodDef>().Single(method => method.Name == "Initialize");

			initMethod.Body.SimplifyMacros(initMethod.Parameters);
			List<Instruction> instrs = initMethod.Body.Instructions.ToList();
			for (int i = 0; i < instrs.Count; i++) {
				Instruction instr = instrs[i];
				if (instr.OpCode == OpCodes.Ldtoken) {
					instr.Operand = context.CurrentModule.GlobalType;
				}
				else if (instr.OpCode == OpCodes.Call) {
					var method = (IMethod)instr.Operand;
					if (method.DeclaringType.Name == "Mutation" &&
					    method.Name == "Crypt") {
						Instruction ldDst = instrs[i - 2];
						Instruction ldSrc = instrs[i - 1];
						Debug.Assert(ldDst.OpCode == OpCodes.Ldloc && ldSrc.OpCode == OpCodes.Ldloc);
						instrs.RemoveAt(i);
						instrs.RemoveAt(i - 1);
						instrs.RemoveAt(i - 2);
						instrs.InsertRange(i - 2, deriver.EmitDerivation(initMethod, context, (Local)ldDst.Operand, (Local)ldSrc.Operand));
					}
				}
			}
			initMethod.Body.Instructions.Clear();
			foreach (Instruction instr in instrs)
				initMethod.Body.Instructions.Add(instr);

			MutationHelper.InjectKeys(initMethod,
			                          new[] { 0, 1, 2, 3, 4 },
			                          new[] { (int)(name1 * name2), (int)z, (int)x, (int)c, (int)v });

			var name = context.Registry.GetService<INameService>();
			var marker = context.Registry.GetService<IMarkerService>();

			cctor = context.CurrentModule.GlobalType.FindStaticConstructor();

			cctorRepl = new MethodDefUser(name.RandomName(), MethodSig.CreateStatic(context.CurrentModule.CorLibTypes.Void));
			cctorRepl.IsStatic = true;
			cctorRepl.Access = MethodAttributes.CompilerControlled;
			cctorRepl.Body = new CilBody();
			cctorRepl.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			context.CurrentModule.GlobalType.Methods.Add(cctorRepl);
			name.MarkHelper(cctorRepl, marker, parent);

			MutationHelper.InjectKeys(defs.OfType<MethodDef>().Single(method => method.Name == "ProcessMethod"),
			                          new[] { 0 }, new[] { (int)key });

			var integrity = Confuser.Protections.Integrity.IntegrityBridge.GetContext(context, context.CurrentModule);
			if (integrity != null) {
				PatchFusionMethod(defs, "GetIntegrityKey", integrity.GetDerivedKeyMethod);
				PatchFusionMethod(defs, "GetMethodDigestCount", integrity.GetMethodDigestCountMethod);
				PatchFusionMethod(defs, "FindMethodDigestIndex", integrity.FindMethodDigestIndexMethod);
				PatchFusionMethod(defs, "CopyMethodDigest", integrity.CopyMethodDigestMethod);
				PatchFusionMethod(defs, "ComputeMethodHash", integrity.ComputeMethodHashMethod);
				PatchFusionMethod(defs, "WarmupIntegrityChecks", integrity.WarmupIntegrityChecksMethod);
			}
			Confuser.Protections.Integrity.IntegrityBridge.RegisterAntiTamper(context, context.CurrentModule, true);

			MethodDef hookCoreClr = defs.OfType<MethodDef>().Single(method => method.Name == "HookCoreClrEntry");
			name.SetCanRename(hookCoreClr, false);
			TargetFrameworkInfo framework = TargetFrameworkInfo.FromModule(context.CurrentModule);
			if (!framework.IsNetFramework)
				InjectUnmanagedCallersOnly(hookCoreClr, context.CurrentModule);

			foreach (IDnlibDef def in defs) {
				if (def.Name == "MethodData") {
					var dataType = (TypeDef)def;
					FieldDef[] fields = dataType.Fields.ToArray();
					var layout = fieldLayout.Clone() as byte[];
					Array.Sort(layout, fields);
					for (byte j = 0; j < 7; j++)
						layout[j] = j;
					Array.Sort(fieldLayout, layout);
					fieldLayout = layout;
					dataType.Fields.Clear();
					foreach (FieldDef f in fields)
						dataType.Fields.Add(f);
				}
				name.MarkHelper(def, marker, parent);
				if (def is MethodDef)
					parent.ExcludeMethod(context, (MethodDef)def);
			}
			// MarkHelper assigns random names to methods; the CoreCLR hook is resolved by name at runtime.
			hookCoreClr.Name = "HookCoreClrEntry";
			parent.ExcludeMethod(context, cctor);
		}

		static void PatchFusionMethod(IEnumerable<IDnlibDef> defs, string name, MethodDef target) {
			if (target == null)
				return;
			var method = defs.OfType<MethodDef>().Single(m => m.Name == name);
			method.Body = new CilBody();
			method.Body.MaxStack = (ushort)(method.Parameters.Count + 1);
			for (int i = 0; i < method.Parameters.Count; i++) {
				switch (i) {
					case 0: method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0)); break;
					case 1: method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1)); break;
					case 2: method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_2)); break;
					default: method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, method.Parameters[i])); break;
				}
			}
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Call, target));
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		}

		public void HandleMD(AntiTamperProtection parent, ConfuserContext context, ProtectionParameters parameters) {
			// move initialization away from module initializer
			cctorRepl.Body = cctor.Body;
			cctor.Body = new CilBody();
			cctor.Body.Instructions.Add(Instruction.Create(OpCodes.Call, initMethod));
			cctor.Body.Instructions.Add(Instruction.Create(OpCodes.Call, cctorRepl));
			cctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

			methods = parameters.Targets.OfType<MethodDef>().Where(method => method.HasBody).ToList();
			context.CurrentModuleWriterListener.OnWriterEvent += OnWriterEvent;
		}

		void OnWriterEvent(object sender, ModuleWriterListenerEventArgs e) {
			var writer = (ModuleWriterBase)sender;
			if (e.WriterEvent == ModuleWriterEvent.MDBeginWriteMethodBodies) {
				context.Logger.Debug("Extracting method bodies...");
				CreateSection(writer);
			}
			else if (e.WriterEvent == ModuleWriterEvent.BeginStrongNameSign) {
				context.Logger.Debug("Encrypting method section...");
				EncryptSection(writer);
			}
		}

		void CreateSection(ModuleWriterBase writer) {
			// move some PE parts to separate section to prevent it from being hashed
			var peSection = new PESection("", 0x60000020);
			bool moved = false;
			uint alignment;
			if (writer.StrongNameSignature != null) {
				alignment = writer.TextSection.Remove(writer.StrongNameSignature).Value;
				peSection.Add(writer.StrongNameSignature, alignment);
				moved = true;
			}
			var managedWriter = writer as ModuleWriter;
			if (managedWriter != null) {
				if (managedWriter.ImportAddressTable != null) {
					alignment = writer.TextSection.Remove(managedWriter.ImportAddressTable).Value;
					peSection.Add(managedWriter.ImportAddressTable, alignment);
					moved = true;
				}
				if (managedWriter.StartupStub != null) {
					alignment = writer.TextSection.Remove(managedWriter.StartupStub).Value;
					peSection.Add(managedWriter.StartupStub, alignment);
					moved = true;
				}
			}
			if (moved)
				writer.AddSection(peSection);

			// create section
			var nameBuffer = new byte[8];
			nameBuffer[0] = (byte)(name1 >> 0);
			nameBuffer[1] = (byte)(name1 >> 8);
			nameBuffer[2] = (byte)(name1 >> 16);
			nameBuffer[3] = (byte)(name1 >> 24);
			nameBuffer[4] = (byte)(name2 >> 0);
			nameBuffer[5] = (byte)(name2 >> 8);
			nameBuffer[6] = (byte)(name2 >> 16);
			nameBuffer[7] = (byte)(name2 >> 24);
			var newSection = new PESection(Encoding.ASCII.GetString(nameBuffer), 0xE0000040);
			writer.Sections.Insert(random.NextInt32(writer.Sections.Count), newSection);

			// random padding at beginning to prevent revealing hash key
			newSection.Add(new ByteArrayChunk(random.NextBytes(0x10)), 0x10);

			// create index
			var targets = methods.Where(method => method.HasBody).ToList();
			var bodyIndex = new JITBodyIndex(targets.Count);
			newSection.Add(bodyIndex, 0x10);

			// save methods
			uint id = 0;
			foreach (MethodDef method in targets.WithProgress(context.Logger)) {
				MDToken token = writer.Metadata.GetToken(method);

				var jitBody = new JITMethodBody();
				var bodyWriter = new JITMethodBodyWriter(writer.Metadata, method.Body, jitBody, random.NextUInt32(), writer.Metadata.KeepOldMaxStack || method.Body.KeepOldMaxStack);
				bodyWriter.Write();
				jitBody.MetadataToken = token.Raw;
				Confuser.Protections.Integrity.IntegrityBridge.RecordMethodDigest(
					context, context.CurrentModule, token.Raw, jitBody.ILCode);
				jitBody.Serialize(id, key, fieldLayout);
				bodyIndex.Add(id, jitBody);

				method.Body = CreateStubBody(method.Body, jitBody, bodyWriter, id);
				var methodTable = writer.Metadata.TablesHeap.MethodTable;
				var methodRow = methodTable[token.Rid];
				methodTable[token.Rid] = new RawMethodRow(methodRow.RVA, (ushort)(methodRow.ImplFlags | (ushort)MethodImplAttributes.NoInlining), methodRow.Flags, methodRow.Name, methodRow.Signature, methodRow.ParamList);
				context.CheckCancellation();
				id++;
			}
			bodyIndex.PopulateSection(newSection);

			// padding to prevent bad size due to shift division
			newSection.Add(new ByteArrayChunk(new byte[4]), 4);
		}

		static CilBody CreateStubBody(CilBody original, JITMethodBody jitBody, JITMethodBodyWriter bodyWriter, uint id) {
			uint codeSize = (uint)jitBody.ILCode.Length;
			var stub = new CilBody {
				InitLocals = original.InitLocals,
				KeepOldMaxStack = true,
				MaxStack = (ushort)jitBody.MaxStack
			};
			foreach (Local variable in original.Variables)
				stub.Variables.Add(new Local(variable.Type));

			// The stub keeps the original exception handler ranges so the runtime does not need to
			// supply them: pad with one-byte NOPs up to the end of the last handler region, then
			// append the marker which encodes the method id.
			var nopped = new List<Instruction>();
			uint padLength = 0;
			foreach (ExceptionHandler eh in original.ExceptionHandlers) {
				padLength = MaxOffset(padLength, bodyWriter.GetInstructionOffset(eh.TryStart, codeSize));
				padLength = MaxOffset(padLength, bodyWriter.GetInstructionOffset(eh.TryEnd, codeSize));
				padLength = MaxOffset(padLength, bodyWriter.GetInstructionOffset(eh.HandlerStart, codeSize));
				padLength = MaxOffset(padLength, bodyWriter.GetInstructionOffset(eh.HandlerEnd, codeSize));
				if (eh.HandlerType == ExceptionHandlerType.Filter)
					padLength = MaxOffset(padLength, bodyWriter.GetInstructionOffset(eh.FilterStart, codeSize));
			}
			for (uint i = 0; i < padLength; i++) {
				Instruction nop = Instruction.Create(OpCodes.Nop);
				nopped.Add(nop);
				stub.Instructions.Add(nop);
			}

			Instruction marker = Instruction.Create(OpCodes.Ldc_I8, (long)MarkerMagic);
			stub.Instructions.Add(marker);
			stub.Instructions.Add(Instruction.Create(OpCodes.Pop));
			stub.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, unchecked((int)id)));
			stub.Instructions.Add(Instruction.Create(OpCodes.Pop));
			stub.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
			stub.Instructions.Add(Instruction.Create(OpCodes.Throw));

			foreach (ExceptionHandler eh in original.ExceptionHandlers) {
				var handler = new ExceptionHandler(eh.HandlerType) {
					TryStart = StubInstructionAt(nopped, marker, bodyWriter.GetInstructionOffset(eh.TryStart, codeSize)),
					TryEnd = StubInstructionAt(nopped, marker, bodyWriter.GetInstructionOffset(eh.TryEnd, codeSize)),
					HandlerStart = StubInstructionAt(nopped, marker, bodyWriter.GetInstructionOffset(eh.HandlerStart, codeSize)),
					HandlerEnd = StubInstructionAt(nopped, marker, bodyWriter.GetInstructionOffset(eh.HandlerEnd, codeSize)),
					CatchType = eh.CatchType
				};
				if (eh.HandlerType == ExceptionHandlerType.Filter)
					handler.FilterStart = StubInstructionAt(nopped, marker, bodyWriter.GetInstructionOffset(eh.FilterStart, codeSize));
				stub.ExceptionHandlers.Add(handler);
			}
			return stub;
		}

		static uint MaxOffset(uint current, uint value) {
			return value > current ? value : current;
		}

		static Instruction StubInstructionAt(List<Instruction> nops, Instruction marker, uint offset) {
			if (offset < nops.Count)
				return nops[(int)offset];
			return marker;
		}

		static void InjectUnmanagedCallersOnly(MethodDef method, ModuleDef module) {
			var corlib = module.CorLibTypes.AssemblyRef;
			var attrType = new TypeRefUser(module, "System.Runtime.InteropServices", "UnmanagedCallersOnlyAttribute", corlib);
			var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void), attrType);
			byte[] blob = BuildUnmanagedCallersOnlyBlob("System.Runtime.CompilerServices.CallConvThiscall, " + corlib.FullName);
			method.CustomAttributes.Add(new CustomAttribute(ctor, blob));
		}

		static byte[] BuildUnmanagedCallersOnlyBlob(string callConvTypeName) {
			byte[] name = Encoding.UTF8.GetBytes(callConvTypeName);
			var blob = new List<byte>();
			blob.AddRange(new byte[] { 0x01, 0x00 }); // prolog
			blob.AddRange(new byte[] { 0x01, 0x00 }); // named argument count
			blob.Add(0x53); // FIELD
			blob.Add(0x1D); // SZARRAY
			blob.Add(0x50); // TYPE (System.Type)
			byte[] fieldName = Encoding.ASCII.GetBytes("CallConvs");
			blob.Add((byte)fieldName.Length);
			blob.AddRange(fieldName);
			blob.AddRange(BitConverter.GetBytes(1)); // array length
			if (name.Length < 0x80)
				blob.Add((byte)name.Length);
			else if (name.Length < 0x4000) {
				blob.Add((byte)(0x80 | (name.Length >> 8)));
				blob.Add((byte)(name.Length & 0xFF));
			}
			else {
				blob.Add((byte)(0xC0 | (name.Length >> 24)));
				blob.Add((byte)((name.Length >> 16) & 0xFF));
				blob.Add((byte)((name.Length >> 8) & 0xFF));
				blob.Add((byte)(name.Length & 0xFF));
			}
			blob.AddRange(name);
			return blob.ToArray();
		}

		void EncryptSection(ModuleWriterBase writer) {
			Stream stream = writer.DestinationStream;
			var reader = new BinaryReader(writer.DestinationStream);
			stream.Position = 0x3C;
			stream.Position = reader.ReadUInt32();

			stream.Position += 6;
			ushort sections = reader.ReadUInt16();
			stream.Position += 0xc;
			ushort optSize = reader.ReadUInt16();
			stream.Position += 2 + optSize;

			uint encLoc = 0, encSize = 0;
			var hashSections = new List<KeyValuePair<uint, uint>>();
			int origSects = -1;
			if (writer is NativeModuleWriter && writer.Module is ModuleDefMD)
				origSects = ((ModuleDefMD)writer.Module).Metadata.PEImage.ImageSectionHeaders.Count;
			for (int i = 0; i < sections; i++) {
				uint nameHash;
				if (origSects > 0) {
					origSects--;
					stream.Write(new byte[8], 0, 8);
					nameHash = 0;
				}
				else
					nameHash = reader.ReadUInt32() * reader.ReadUInt32();
				stream.Position += 8;
				if (nameHash == name1 * name2) {
					encSize = reader.ReadUInt32();
					encLoc = reader.ReadUInt32();
				}
				else if (nameHash != 0) {
					uint sectSize = reader.ReadUInt32();
					uint sectLoc = reader.ReadUInt32();
					hashSections.Add(new KeyValuePair<uint, uint>(sectSize, sectLoc));
				}
				else
					stream.Position += 8;
				stream.Position += 16;
			}

			// Finalize the signed integrity manifest before hashing the sections so the
			// final manifest bytes are covered by the anti-tamper key.
			Confuser.Protections.Integrity.IntegrityBridge.NotifyTransformComplete(context, writer, encLoc, (int)encSize);
			foreach (var section in hashSections)
				Hash(stream, reader, section.Value, section.Key);

			uint[] key = DeriveKey();
			byte[] fusionKey = Confuser.Protections.Integrity.IntegrityBridge.GetFusionKey(context, context.CurrentModule);
			MixFusionKey(key, fusionKey);
			encSize >>= 2;
			stream.Position = encLoc;
			var result = new uint[encSize];
			for (uint i = 0; i < encSize; i++) {
				uint data = reader.ReadUInt32();
				result[i] = data ^ key[i & 0xf];
				key[i & 0xf] = (key[i & 0xf] ^ data) + 0x3dbb2819;
			}
			var byteResult = new byte[encSize << 2];
			Buffer.BlockCopy(result, 0, byteResult, 0, byteResult.Length);
			stream.Position = encLoc;
			stream.Write(byteResult, 0, byteResult.Length);
		}

		static void MixFusionKey(uint[] key, byte[] fusionKey) {
			if (fusionKey == null || fusionKey.Length < 16)
				return;
			uint k0 = (uint)(fusionKey[0] | (fusionKey[1] << 8) | (fusionKey[2] << 16) | (fusionKey[3] << 24));
			uint k1 = (uint)(fusionKey[4] | (fusionKey[5] << 8) | (fusionKey[6] << 16) | (fusionKey[7] << 24));
			uint k2 = (uint)(fusionKey[8] | (fusionKey[9] << 8) | (fusionKey[10] << 16) | (fusionKey[11] << 24));
			uint k3 = (uint)(fusionKey[12] | (fusionKey[13] << 8) | (fusionKey[14] << 16) | (fusionKey[15] << 24));
			for (int i = 0; i < 16; i++) {
				switch (i & 3) {
					case 0: key[i] ^= k0; break;
					case 1: key[i] ^= k1; break;
					case 2: key[i] ^= k2; break;
					default: key[i] ^= k3; break;
				}
			}
		}

		void Hash(Stream stream, BinaryReader reader, uint offset, uint size) {
			long original = stream.Position;
			stream.Position = offset;
			size >>= 2;
			for (uint i = 0; i < size; i++) {
				uint data = reader.ReadUInt32();
				uint tmp = (z ^ data) + x + c * v;
				z = x;
				x = c;
				x = v;
				v = tmp;
			}
			stream.Position = original;
		}

		uint[] DeriveKey() {
			uint[] dst = new uint[0x10], src = new uint[0x10];
			for (int i = 0; i < 0x10; i++) {
				dst[i] = v;
				src[i] = x;
				z = (x >> 5) | (x << 27);
				x = (c >> 3) | (c << 29);
				c = (v >> 7) | (v << 25);
				v = (z >> 11) | (z << 21);
			}
			return deriver.DeriveKey(dst, src);
		}
	}
}
