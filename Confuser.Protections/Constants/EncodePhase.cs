using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnreachableException = Confuser.Core.UnreachableException;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Confuser.Core;
using Confuser.Core.Helpers;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Protections.Constants {
	internal class EncodePhase : ProtectionPhase {
		const int ChunkShift = 26;
		const int MaxChunkOffset = 0x3FFFFFF;

		struct EncodedLocation {
			public int Chunk;
			public int Offset;
		}

		public EncodePhase(ConstantProtection parent)
			: base(parent) { }

		public override ProtectionTargets Targets {
			get { return ProtectionTargets.Methods; }
		}

		public override string Name {
			get { return "Constants encoding"; }
		}

		protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
			var moduleCtx = context.Annotations.Get<CEContext>(context.CurrentModule, ConstantProtection.ContextKey);
			if (!parameters.Targets.Any() || moduleCtx == null)
				return;

			var ldc = new Dictionary<object, List<Tuple<MethodDef, Instruction>>>();
			var ldInit = new Dictionary<byte[], List<Tuple<MethodDef, Instruction>>>(new ByteArrayComparer());

			// Extract constants
			ExtractConstants(context, parameters, moduleCtx, ldc, ldInit);

			// Encode constants
			moduleCtx.ReferenceRepl = new Dictionary<MethodDef, List<Tuple<Instruction, uint, IMethod>>>();
			moduleCtx.EncodedBuffer = new List<uint>();
			if (moduleCtx.InlineStrings == null)
				moduleCtx.InlineStrings = new List<Tuple<MethodDef, Instruction>>();
			if (moduleCtx.InlineNumbers == null)
				moduleCtx.InlineNumbers = new List<Tuple<MethodDef, Instruction>>();
			if (moduleCtx.PreservedInstructions == null)
				moduleCtx.PreservedInstructions = new HashSet<Instruction>();
			if (moduleCtx.Lazy && moduleCtx.Chunks == null) {
				moduleCtx.Chunks = new List<List<uint>>();
				for (int i = 0; i < moduleCtx.ChunkCount; i++)
					moduleCtx.Chunks.Add(new List<uint>());
			}
			foreach (var entry in ldInit.WithProgress(context.Logger)) // Ensure the array length haven't been encoded yet
			{
				EncodeInitializer(moduleCtx, entry.Key, entry.Value);
				context.CheckCancellation();
			}
			foreach (var entry in ldc.WithProgress(context.Logger)) {
				if (entry.Key is string) {
					EncodeString(moduleCtx, (string)entry.Key, entry.Value);
				}
				else if (entry.Key is int) {
					EncodeConstant32(moduleCtx, (uint)(int)entry.Key, context.CurrentModule.CorLibTypes.Int32, entry.Value);
				}
				else if (entry.Key is long) {
					EncodeConstant64(moduleCtx, (uint)((long)entry.Key >> 32), (uint)(long)entry.Key, context.CurrentModule.CorLibTypes.Int64, entry.Value);
				}
				else if (entry.Key is float) {
					var t = new RTransform();
					t.R4 = (float)entry.Key;
					EncodeConstant32(moduleCtx, t.Lo, context.CurrentModule.CorLibTypes.Single, entry.Value);
				}
				else if (entry.Key is double) {
					var t = new RTransform();
					t.R8 = (double)entry.Key;
					EncodeConstant64(moduleCtx, t.Hi, t.Lo, context.CurrentModule.CorLibTypes.Double, entry.Value);
				}
				else
					throw new UnreachableException();
				context.CheckCancellation();
			}
			ReferenceReplacer.ReplaceReference(moduleCtx, parameters);
			ApplyInlineConstants(context, moduleCtx);

			if (moduleCtx.Lazy)
				EncodeLazyBlob(context, moduleCtx);
			else
				EncodeLegacyBlob(context, moduleCtx);
		}

		void EncodeLegacyBlob(ConfuserContext context, CEContext moduleCtx) {
			// compress
			var encodedBuff = new byte[moduleCtx.EncodedBuffer.Count * 4];
			int buffIndex = 0;
			foreach (uint dat in moduleCtx.EncodedBuffer) {
				encodedBuff[buffIndex++] = (byte)((dat >> 0) & 0xff);
				encodedBuff[buffIndex++] = (byte)((dat >> 8) & 0xff);
				encodedBuff[buffIndex++] = (byte)((dat >> 16) & 0xff);
				encodedBuff[buffIndex++] = (byte)((dat >> 24) & 0xff);
			}
			Debug.Assert(buffIndex == encodedBuff.Length);
			encodedBuff = context.Registry.GetService<ICompressionService>().Compress(encodedBuff);
			context.CheckCancellation();

			uint compressedLen = (uint)(encodedBuff.Length + 3) / 4;
			compressedLen = (compressedLen + 0xfu) & ~0xfu;
			var compressedBuff = new uint[compressedLen];
			Buffer.BlockCopy(encodedBuff, 0, compressedBuff, 0, encodedBuff.Length);
			Debug.Assert(compressedLen % 0x10 == 0);

			// encrypt
			uint keySeed = moduleCtx.Random.NextUInt32();
			var key = new uint[0x10];
			uint state = keySeed;
			for (int i = 0; i < 0x10; i++) {
				state ^= state >> 12;
				state ^= state << 25;
				state ^= state >> 27;
				key[i] = state;
			}

			var encryptedBuffer = new byte[compressedBuff.Length * 4];
			buffIndex = 0;
			while (buffIndex < compressedBuff.Length) {
				uint[] enc = moduleCtx.ModeHandler.Encrypt(compressedBuff, buffIndex, key);
				for (int j = 0; j < 0x10; j++)
					key[j] ^= compressedBuff[buffIndex + j];
				Buffer.BlockCopy(enc, 0, encryptedBuffer, buffIndex * 4, 0x40);
				buffIndex += 0x10;
			}
			Debug.Assert(buffIndex == compressedBuff.Length);

			moduleCtx.DataField.InitialValue = encryptedBuffer;
			moduleCtx.DataField.HasFieldRVA = true;
			moduleCtx.DataType.ClassLayout = new ClassLayoutUser(0, (uint)encryptedBuffer.Length);
			MutationHelper.InjectKeys(moduleCtx.InitMethod,
			                          new[] { 0, 1 },
			                          new[] { encryptedBuffer.Length / 4, (int)keySeed });
			MutationHelper.ReplacePlaceholder(moduleCtx.InitMethod, arg => {
				var repl = new List<Instruction>();
				repl.AddRange(arg);
				repl.Add(Instruction.Create(OpCodes.Dup));
				repl.Add(Instruction.Create(OpCodes.Ldtoken, moduleCtx.DataField));
				repl.Add(Instruction.Create(OpCodes.Call, moduleCtx.Module.GetInitializeArrayMethod()));
				return repl.ToArray();
			});
		}

		void EncodeLazyBlob(ConfuserContext context, CEContext moduleCtx) {
			var compression = context.Registry.GetService<ICompressionService>();
			var blob = new List<uint>();
			foreach (List<uint> chunk in moduleCtx.Chunks) {
				byte[] encodedBuff = new byte[chunk.Count * 4];
				int buffIndex = 0;
				foreach (uint dat in chunk) {
					encodedBuff[buffIndex++] = (byte)((dat >> 0) & 0xff);
					encodedBuff[buffIndex++] = (byte)((dat >> 8) & 0xff);
					encodedBuff[buffIndex++] = (byte)((dat >> 16) & 0xff);
					encodedBuff[buffIndex++] = (byte)((dat >> 24) & 0xff);
				}

				byte[] compressedBuff = chunk.Count == 0 ? new byte[0] : compression.Compress(encodedBuff);
				uint compressedBytes = (uint)compressedBuff.Length;
				if (compressedBuff.Length == 0) {
					blob.Add(0);
					blob.Add(0);
					blob.Add(0);
					continue;
				}

				uint wordCount = (uint)(compressedBuff.Length + 3) / 4;
				wordCount = (wordCount + 0xfu) & ~0xfu;
				var words = new uint[wordCount];
				Buffer.BlockCopy(compressedBuff, 0, words, 0, compressedBuff.Length);

				uint keySeed = moduleCtx.Random.NextUInt32();
				var key = new uint[0x10];
				uint state = keySeed;
				for (int i = 0; i < 0x10; i++) {
					state ^= state >> 12;
					state ^= state << 25;
					state ^= state >> 27;
					key[i] = state;
				}

				var encryptedWords = new uint[wordCount];
				int offset = 0;
				while (offset < words.Length) {
					uint[] enc = moduleCtx.ModeHandler.Encrypt(words, offset, key);
					for (int j = 0; j < 0x10; j++)
						key[j] ^= words[offset + j];
					Array.Copy(enc, 0, encryptedWords, offset, 0x10);
					offset += 0x10;
				}

				blob.Add(compressedBytes);
				blob.Add(keySeed);
				blob.Add(wordCount);
				blob.AddRange(encryptedWords);
				context.CheckCancellation();
			}

			byte[] data = new byte[blob.Count * 4];
			int dataIndex = 0;
			foreach (uint dat in blob) {
				data[dataIndex++] = (byte)((dat >> 0) & 0xff);
				data[dataIndex++] = (byte)((dat >> 8) & 0xff);
				data[dataIndex++] = (byte)((dat >> 16) & 0xff);
				data[dataIndex++] = (byte)((dat >> 24) & 0xff);
			}
			moduleCtx.DataField.InitialValue = data;
			moduleCtx.DataField.HasFieldRVA = true;
			moduleCtx.DataType.ClassLayout = new ClassLayoutUser(0, (uint)data.Length);
			MutationHelper.InjectKeys(moduleCtx.InitMethod,
			                          new[] { 0, 1 },
			                          new[] { blob.Count, moduleCtx.ChunkCount });
			MutationHelper.ReplacePlaceholder(moduleCtx.InitMethod, arg => {
				var repl = new List<Instruction>();
				repl.AddRange(arg);
				repl.Add(Instruction.Create(OpCodes.Dup));
				repl.Add(Instruction.Create(OpCodes.Ldtoken, moduleCtx.DataField));
				repl.Add(Instruction.Create(OpCodes.Call, moduleCtx.Module.GetInitializeArrayMethod()));
				return repl.ToArray();
			});
		}

		uint MakeId(CEContext moduleCtx, EncodedLocation loc, byte typeID) {
			uint id = (uint)loc.Offset | ((uint)typeID << 30);
			if (moduleCtx.Lazy)
				id |= (uint)loc.Chunk << ChunkShift;
			return id;
		}

		EncodedLocation AddWords(CEContext moduleCtx, IList<uint> words) {
			if (!moduleCtx.Lazy) {
				int start = moduleCtx.EncodedBuffer.Count;
				moduleCtx.EncodedBuffer.AddRange(words);
				return new EncodedLocation { Chunk = 0, Offset = start };
			}
			for (int attempt = 0; attempt < moduleCtx.Chunks.Count; attempt++) {
				int chunk = moduleCtx.NextChunk;
				moduleCtx.NextChunk = (moduleCtx.NextChunk + 1) % moduleCtx.Chunks.Count;
				List<uint> target = moduleCtx.Chunks[chunk];
				if (target.Count + words.Count > MaxChunkOffset)
					continue;
				int offset = target.Count;
				target.AddRange(words);
				return new EncodedLocation { Chunk = chunk, Offset = offset };
			}
			throw new ConfuserException(new InvalidOperationException("Lazy constants chunk layout is full."));
		}

		EncodedLocation AddBytes(CEContext moduleCtx, byte[] buff) {
			var words = new List<uint>();
			words.Add((uint)buff.Length);

			// byte[] -> uint[]
			int integral = buff.Length / 4, remainder = buff.Length % 4;
			for (int i = 0; i < integral; i++) {
				var data = (uint)(buff[i * 4] | (buff[i * 4 + 1] << 8) | (buff[i * 4 + 2] << 16) | (buff[i * 4 + 3] << 24));
				words.Add(data);
			}
			if (remainder > 0) {
				int baseIndex = integral * 4;
				uint r = 0;
				for (int i = 0; i < remainder; i++)
					r |= (uint)(buff[baseIndex + i] << (i * 8));
				words.Add(r);
			}
			return AddWords(moduleCtx, words);
		}

		void EncodeString(CEContext moduleCtx, string value, List<Tuple<MethodDef, Instruction>> references) {
			EncodedLocation loc = AddBytes(moduleCtx, Encoding.UTF8.GetBytes(value));

			UpdateReference(moduleCtx, moduleCtx.Module.CorLibTypes.String, references, loc, desc => desc.StringID);
		}

		void EncodeConstant32(CEContext moduleCtx, uint value, TypeSig valueType, List<Tuple<MethodDef, Instruction>> references) {
			EncodedLocation loc;
			if (!moduleCtx.Lazy) {
				int buffIndex = moduleCtx.EncodedBuffer.IndexOf(value);
				if (buffIndex == -1) {
					buffIndex = moduleCtx.EncodedBuffer.Count;
					moduleCtx.EncodedBuffer.Add(value);
				}
				loc = new EncodedLocation { Chunk = 0, Offset = buffIndex };
			}
			else {
				loc = AddWords(moduleCtx, new[] { value });
			}

			UpdateReference(moduleCtx, valueType, references, loc, desc => desc.NumberID);
		}

		void EncodeConstant64(CEContext moduleCtx, uint hi, uint lo, TypeSig valueType, List<Tuple<MethodDef, Instruction>> references) {
			EncodedLocation loc;
			if (!moduleCtx.Lazy) {
				int buffIndex = -1;
				do {
					buffIndex = moduleCtx.EncodedBuffer.IndexOf(lo, buffIndex + 1);
					if (buffIndex + 1 < moduleCtx.EncodedBuffer.Count && moduleCtx.EncodedBuffer[buffIndex + 1] == hi)
						break;
				} while (buffIndex >= 0);

				if (buffIndex == -1) {
					buffIndex = moduleCtx.EncodedBuffer.Count;
					moduleCtx.EncodedBuffer.Add(lo);
					moduleCtx.EncodedBuffer.Add(hi);
				}
				loc = new EncodedLocation { Chunk = 0, Offset = buffIndex };
			}
			else {
				loc = AddWords(moduleCtx, new[] { lo, hi });
			}

			UpdateReference(moduleCtx, valueType, references, loc, desc => desc.NumberID);
		}

		void EncodeInitializer(CEContext moduleCtx, byte[] init, List<Tuple<MethodDef, Instruction>> references) {
			EncodedLocation? loc = null;

			foreach (var instr in references) {
				IList<Instruction> instrs = instr.Item1.Body.Instructions;
				int i = instrs.IndexOf(instr.Item2);

				if (loc == null)
					loc = AddBytes(moduleCtx, init);

				Tuple<MethodDef, DecoderDesc> decoder = moduleCtx.Decoders[moduleCtx.Random.NextInt32(moduleCtx.Decoders.Count)];
				uint id = MakeId(moduleCtx, loc.Value, decoder.Item2.InitializerID);
				id = moduleCtx.ModeHandler.Encode(decoder.Item2.Data, moduleCtx, id);

				instrs[i - 4].Operand = (int)id;
				instrs[i - 3].OpCode = OpCodes.Call;
				var arrType = new SZArraySig(((ITypeDefOrRef)instrs[i - 3].Operand).ToTypeSig());
				instrs[i - 3].Operand = new MethodSpecUser(decoder.Item1, new GenericInstMethodSig(arrType));
				instrs.RemoveAt(i - 2);
				instrs.RemoveAt(i - 2);
				instrs.RemoveAt(i - 2);
			}
		}

		void UpdateReference(CEContext moduleCtx, TypeSig valueType, List<Tuple<MethodDef, Instruction>> references, EncodedLocation loc, Func<DecoderDesc, byte> typeID) {
			foreach (var instr in references) {
				Tuple<MethodDef, DecoderDesc> decoder = moduleCtx.Decoders[moduleCtx.Random.NextInt32(moduleCtx.Decoders.Count)];
				uint id = MakeId(moduleCtx, loc, typeID(decoder.Item2));
				id = moduleCtx.ModeHandler.Encode(decoder.Item2.Data, moduleCtx, id);

				var targetDecoder = new MethodSpecUser(decoder.Item1, new GenericInstMethodSig(valueType));
				moduleCtx.ReferenceRepl.AddListEntry(instr.Item1, Tuple.Create(instr.Item2, id, (IMethod)targetDecoder));
			}
		}

		void ApplyInlineConstants(ConfuserContext context, CEContext moduleCtx) {
			if (moduleCtx.InlineStrings != null) {
				foreach (var entry in moduleCtx.InlineStrings) {
					MethodDef method = entry.Item1;
					Instruction instr = entry.Item2;
					if (instr.OpCode != OpCodes.Ldstr)
						continue;
					InlineString(context, moduleCtx, method, instr, (string)instr.Operand);
					context.CheckCancellation();
				}
			}
			if (moduleCtx.InlineNumbers != null) {
				foreach (var entry in moduleCtx.InlineNumbers) {
					MethodDef method = entry.Item1;
					Instruction instr = entry.Item2;
					if (moduleCtx.PreservedInstructions != null && moduleCtx.PreservedInstructions.Contains(instr))
						continue;
					if (instr.OpCode == OpCodes.Ldc_I4)
						InlineInt32(moduleCtx, method, instr, (int)instr.Operand);
					else if (instr.OpCode == OpCodes.Ldc_I8)
						InlineInt64(moduleCtx, method, instr, (long)instr.Operand);
					context.CheckCancellation();
				}
			}
		}

		void InlineString(ConfuserContext context, CEContext moduleCtx, MethodDef method, Instruction instr, string value) {
			byte[] bytes = Encoding.UTF8.GetBytes(value);
			uint seed = moduleCtx.Random.NextUInt32();
			if (seed == 0)
				seed = 1;
			int wordCount = (bytes.Length + 3) / 4;
			var words = new uint[wordCount];
			uint state = seed;
			for (int i = 0; i < wordCount; i++) {
				uint raw = 0;
				int baseIndex = i * 4;
				for (int j = 0; j < 4 && baseIndex + j < bytes.Length; j++)
					raw |= (uint)bytes[baseIndex + j] << (j * 8);
				state ^= state << 13;
				state ^= state >> 17;
				state ^= state << 5;
				words[i] = raw ^ state;
			}

			instr.OpCode = OpCodes.Ldc_I4;
			instr.Operand = wordCount;
			var insert = new List<Instruction>();
			insert.Add(Instruction.Create(OpCodes.Newarr, moduleCtx.Module.CorLibTypes.GetTypeRef("System", "UInt32")));
			for (int i = 0; i < words.Length; i++) {
				insert.Add(Instruction.Create(OpCodes.Dup));
				insert.Add(Instruction.Create(OpCodes.Ldc_I4, i));
				insert.Add(Instruction.Create(OpCodes.Ldc_I4, unchecked((int)words[i])));
				insert.Add(Instruction.Create(OpCodes.Stelem_I4));
			}
			insert.Add(Instruction.Create(OpCodes.Ldc_I4, bytes.Length));
			insert.Add(Instruction.Create(OpCodes.Ldc_I4, unchecked((int)seed)));
			insert.Add(Instruction.Create(OpCodes.Call, moduleCtx.InlineDecoderMethod));
			InsertAfter(method.Body.Instructions, instr, insert);
		}

		void InlineInt32(CEContext moduleCtx, MethodDef method, Instruction instr, int value) {
			uint mask = moduleCtx.Random.NextUInt32();
			instr.OpCode = OpCodes.Ldc_I4;
			instr.Operand = unchecked((int)((uint)value ^ mask));
			InsertAfter(method.Body.Instructions, instr, new List<Instruction> {
				Instruction.Create(OpCodes.Ldc_I4, unchecked((int)mask)),
				Instruction.Create(OpCodes.Xor)
			});
		}

		void InlineInt64(CEContext moduleCtx, MethodDef method, Instruction instr, long value) {
			ulong mask = ((ulong)moduleCtx.Random.NextUInt32() << 32) | moduleCtx.Random.NextUInt32();
			instr.OpCode = OpCodes.Ldc_I8;
			instr.Operand = unchecked((long)((ulong)value ^ mask));
			InsertAfter(method.Body.Instructions, instr, new List<Instruction> {
				Instruction.Create(OpCodes.Ldc_I8, unchecked((long)mask)),
				Instruction.Create(OpCodes.Xor)
			});
		}

		static void InsertAfter(IList<Instruction> instructions, Instruction anchor, IList<Instruction> seq) {
			int index = instructions.IndexOf(anchor);
			for (int i = 0; i < seq.Count; i++)
				instructions.Insert(index + 1 + i, seq[i]);
		}

		void RemoveDataFieldRefs(ConfuserContext context, HashSet<FieldDef> dataFields, HashSet<Instruction> fieldRefs) {
			foreach (var type in context.CurrentModule.GetTypes())
				foreach (var method in type.Methods.Where(m => m.HasBody)) {
					foreach (var instr in method.Body.Instructions)
						if (instr.Operand is FieldDef && !fieldRefs.Contains(instr))
							dataFields.Remove((FieldDef)instr.Operand);
				}

			foreach (var fieldToRemove in dataFields) {
				fieldToRemove.DeclaringType.Fields.Remove(fieldToRemove);
			}
		}

		void ExtractConstants(
			ConfuserContext context, ProtectionParameters parameters, CEContext moduleCtx,
			Dictionary<object, List<Tuple<MethodDef, Instruction>>> ldc,
			Dictionary<byte[], List<Tuple<MethodDef, Instruction>>> ldInit) {
			var dataFields = new HashSet<FieldDef>();
			var fieldRefs = new HashSet<Instruction>();
			foreach (MethodDef method in parameters.Targets.OfType<MethodDef>().WithProgress(context.Logger)) {
				if (!method.HasBody)
					continue;

				moduleCtx.Elements = 0;
				string elements = parameters.GetParameter(context, method, "elements", "SI");
				if (string.Equals(elements, "all", StringComparison.OrdinalIgnoreCase)) {
					moduleCtx.Elements = EncodeElements.Strings | EncodeElements.Numbers | EncodeElements.Primitive | EncodeElements.Initializers;
				}
				else {
					foreach (char elem in elements)
						switch (elem) {
							case 'S':
							case 's':
								moduleCtx.Elements |= EncodeElements.Strings;
								break;
							case 'N':
							case 'n':
								moduleCtx.Elements |= EncodeElements.Numbers;
								break;
							case 'P':
							case 'p':
								moduleCtx.Elements |= EncodeElements.Primitive;
								break;
							case 'I':
							case 'i':
								moduleCtx.Elements |= EncodeElements.Initializers;
								break;
						}
				}

				if (moduleCtx.Elements == 0)
					continue;

				if (moduleCtx.HashEquals && (moduleCtx.Elements & EncodeElements.Strings) != 0)
					HashStringComparisons.Apply(context, method, moduleCtx);

				foreach (Instruction instr in method.Body.Instructions) {
					bool eligible = false;
					if (instr.OpCode == OpCodes.Ldstr && (moduleCtx.Elements & EncodeElements.Strings) != 0) {
						var operand = (string)instr.Operand;
						if (string.IsNullOrEmpty(operand) && (moduleCtx.Elements & EncodeElements.Primitive) == 0)
							continue;
						eligible = true;
					}
					else if (instr.OpCode == OpCodes.Call && (moduleCtx.Elements & EncodeElements.Initializers) != 0) {
						var operand = (IMethod)instr.Operand;
						if (operand.DeclaringType.DefinitionAssembly.IsCorLib() &&
						    operand.DeclaringType.Namespace == "System.Runtime.CompilerServices" &&
						    operand.DeclaringType.Name == "RuntimeHelpers" &&
						    operand.Name == "InitializeArray") {
							IList<Instruction> instrs = method.Body.Instructions;
							int i = instrs.IndexOf(instr);
							if (instrs[i - 1].OpCode != OpCodes.Ldtoken) continue;
							if (instrs[i - 2].OpCode != OpCodes.Dup) continue;
							if (instrs[i - 3].OpCode != OpCodes.Newarr) continue;
							if (instrs[i - 4].OpCode != OpCodes.Ldc_I4) continue;

							var dataField = instrs[i - 1].Operand as FieldDef;
							if (dataField == null)
								continue;
							if (!dataField.HasFieldRVA || dataField.InitialValue == null)
								continue;

							// Prevent array length from being encoded
							var arrLen = (int)instrs[i - 4].Operand;
							moduleCtx.PreservedInstructions.Add(instrs[i - 4]);
							if (ldc.ContainsKey(arrLen)) {
								List<Tuple<MethodDef, Instruction>> list = ldc[arrLen];
								list.RemoveWhere(entry => entry.Item2 == instrs[i - 4]);
								if (list.Count == 0)
									ldc.Remove(arrLen);
							}

							dataFields.Add(dataField);
							fieldRefs.Add(instrs[i - 1]);

							var value = new byte[dataField.InitialValue.Length + 4];
							value[0] = (byte)(arrLen >> 0);
							value[1] = (byte)(arrLen >> 8);
							value[2] = (byte)(arrLen >> 16);
							value[3] = (byte)(arrLen >> 24);
							Buffer.BlockCopy(dataField.InitialValue, 0, value, 4, dataField.InitialValue.Length);
							ldInit.AddListEntry(value, Tuple.Create(method, instr));
						}
					}
					else if ((moduleCtx.Elements & EncodeElements.Numbers) != 0) {
						if (instr.OpCode == OpCodes.Ldc_I4) {
							var operand = (int)instr.Operand;
							if ((operand >= -1 && operand <= 8) && (moduleCtx.Elements & EncodeElements.Primitive) == 0)
								continue;
							eligible = true;
						}
						else if (instr.OpCode == OpCodes.Ldc_I8) {
							var operand = (long)instr.Operand;
							if ((operand >= -1 && operand <= 1) && (moduleCtx.Elements & EncodeElements.Primitive) == 0)
								continue;
							eligible = true;
						}
						else if (instr.OpCode == OpCodes.Ldc_R4) {
							var operand = (float)instr.Operand;
							if ((operand == -1 || operand == 0 || operand == 1) && (moduleCtx.Elements & EncodeElements.Primitive) == 0)
								continue;
							eligible = true;
						}
						else if (instr.OpCode == OpCodes.Ldc_R8) {
							var operand = (double)instr.Operand;
							if ((operand == -1 || operand == 0 || operand == 1) && (moduleCtx.Elements & EncodeElements.Primitive) == 0)
								continue;
							eligible = true;
						}
					}

					if (eligible) {
						if (moduleCtx.Mode == Mode.Inline &&
						    (instr.OpCode == OpCodes.Ldstr || instr.OpCode == OpCodes.Ldc_I4 || instr.OpCode == OpCodes.Ldc_I8)) {
							if (instr.OpCode == OpCodes.Ldstr)
								moduleCtx.InlineStrings.Add(Tuple.Create(method, instr));
							else
								moduleCtx.InlineNumbers.Add(Tuple.Create(method, instr));
						}
						else {
							ldc.AddListEntry(instr.Operand, Tuple.Create(method, instr));
						}
					}
				}

				context.CheckCancellation();
			}
			RemoveDataFieldRefs(context, dataFields, fieldRefs);
		}

		class ByteArrayComparer : IEqualityComparer<byte[]> {
			public bool Equals(byte[] x, byte[] y) {
				return x.SequenceEqual(y);
			}

			public int GetHashCode(byte[] obj) {
				int ret = 31;
				foreach (byte v in obj)
					ret = ret * 17 + v;
				return ret;
			}
		}

		[StructLayout(LayoutKind.Explicit)]
		struct RTransform {
			[FieldOffset(0)] public float R4;
			[FieldOffset(0)] public double R8;

			[FieldOffset(4)] public readonly uint Hi;
			[FieldOffset(0)] public readonly uint Lo;
		}
	}
}
