using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;

namespace Confuser.Protections.AntiTamper {
	internal struct JITEHClause {
		public uint ClassTokenOrFilterOffset;
		public uint Flags;
		public uint HandlerLength;
		public uint HandlerOffset;
		public uint TryLength;
		public uint TryOffset;
	}

	internal class JITMethodBody : IChunk {
		public byte[] Body;
		public JITEHClause[] EHs;
		public byte[] ILCode;
		public byte[] LocalVars;
		public uint MaxStack;
		public uint MetadataToken;
		public uint MulSeed;

		public uint Offset;
		public uint Options;

		public FileOffset FileOffset { get; set; }

		public RVA RVA { get; set; }

		public void SetOffset(FileOffset offset, RVA rva) {
			this.FileOffset = offset;
			this.RVA = rva;
		}

		public uint GetFileLength() {
			return (uint)Body.Length + 4;
		}

		public uint GetVirtualSize() {
			return GetFileLength();
		}

		public uint CalculateAlignment() {
			return 0;
		}

		public void WriteTo(DataWriter writer) {
			writer.WriteUInt32((uint)(Body.Length >> 2));
			writer.WriteBytes(Body);
		}

		public void Serialize(uint id, uint key, byte[] fieldLayout) {
			using (var ms = new MemoryStream()) {
				var writer = new BinaryWriter(ms);
				foreach (byte i in fieldLayout)
					switch (i) {
						case 0:
							writer.Write((uint)ILCode.Length);
							break;
						case 1:
							writer.Write(MaxStack);
							break;
						case 2:
							writer.Write((uint)EHs.Length);
							break;
						case 3:
							writer.Write((uint)LocalVars.Length);
							break;
						case 4:
							writer.Write(Options);
							break;
						case 5:
							writer.Write(MulSeed);
							break;
						case 6:
							writer.Write(MetadataToken);
							break;
					}

				writer.Write(ILCode);
				writer.Write(new byte[4 - ((int)ms.Length & 3)]); // pad to 4 bytes
				Body = ms.ToArray();
			}
			Debug.Assert(Body.Length % 4 == 0);

			uint state = (id + 1) * key;
			uint counter = state;
			for (uint i = 0; i < Body.Length; i += 4) {
				uint data = Body[i] | (uint)(Body[i + 1] << 8) | (uint)(Body[i + 2] << 16) | (uint)(Body[i + 3] << 24);
				Body[i + 0] ^= (byte)(state >> 0);
				Body[i + 1] ^= (byte)(state >> 8);
				Body[i + 2] ^= (byte)(state >> 16);
				Body[i + 3] ^= (byte)(state >> 24);
				state += data ^ counter;
				counter ^= (state >> 5) | (state << 27);
			}
		}
	}

	internal class JITMethodBodyWriter : MethodBodyWriterBase {
		readonly CilBody body;
		readonly JITMethodBody jitBody;
		readonly bool keepMaxStack;
		readonly Metadata metadata;

		public JITMethodBodyWriter(Metadata md, CilBody body, JITMethodBody jitBody, uint mulSeed, bool keepMaxStack) :
			base(body.Instructions, body.ExceptionHandlers) {
			metadata = md;
			this.body = body;
			this.jitBody = jitBody;
			this.keepMaxStack = keepMaxStack;
			this.jitBody.MulSeed = mulSeed;
		}

		public void Write() {
			uint codeSize = InitializeInstructionOffsets();
			jitBody.MaxStack = keepMaxStack ? body.MaxStack : GetMaxStack();

			jitBody.Options = 0;
			if (body.InitLocals)
				jitBody.Options |= 0x10;

			if (body.Variables.Count > 0) {
				var local = new LocalSig(body.Variables.Select(var => var.Type).ToList());
				jitBody.LocalVars = SignatureWriter.Write(metadata, local);
			}
			else
				jitBody.LocalVars = new byte[0];

			var code = new byte[codeSize];
			var codeWriter = new ArrayWriter(code);
			uint _codeSize = WriteInstructions(ref codeWriter);
			Debug.Assert(codeSize == _codeSize);
			jitBody.ILCode = code;
			jitBody.EHs = new JITEHClause[exceptionHandlers.Count];
		}

		public uint GetInstructionOffset(Instruction instr, uint codeSize) {
			if (instr == null)
				return codeSize;
			return GetOffset(instr);
		}

		protected override void WriteInlineField(ref ArrayWriter writer, Instruction instr) {
			writer.WriteUInt32(metadata.GetToken(instr.Operand).Raw);
		}

		protected override void WriteInlineMethod(ref ArrayWriter writer, Instruction instr) {
			writer.WriteUInt32(metadata.GetToken(instr.Operand).Raw);
		}

		protected override void WriteInlineSig(ref ArrayWriter writer, Instruction instr) {
			writer.WriteUInt32(metadata.GetToken(instr.Operand).Raw);
		}

		protected override void WriteInlineString(ref ArrayWriter writer, Instruction instr) {
			writer.WriteUInt32(metadata.GetToken(instr.Operand).Raw);
		}

		protected override void WriteInlineTok(ref ArrayWriter writer, Instruction instr) {
			writer.WriteUInt32(metadata.GetToken(instr.Operand).Raw);
		}

		protected override void WriteInlineType(ref ArrayWriter writer, Instruction instr) {
			writer.WriteUInt32(metadata.GetToken(instr.Operand).Raw);
		}
	}

	internal class JITBodyIndex : IChunk {
		readonly Dictionary<uint, JITMethodBody> bodies;

		public JITBodyIndex(int count) {
			bodies = new Dictionary<uint, JITMethodBody>(count);
			for (int i = 0; i < count; i++)
				bodies[(uint)i] = null;
		}

		public FileOffset FileOffset { get; set; }

		public RVA RVA { get; set; }

		public void SetOffset(FileOffset offset, RVA rva) {
			this.FileOffset = offset;
			this.RVA = rva;
		}

		public uint GetFileLength() {
			return (uint)bodies.Count * 8 + 4;
		}

		public uint GetVirtualSize() {
			return GetFileLength();
		}

		public uint CalculateAlignment() {
			return 0;
		}

		public void WriteTo(DataWriter writer) {
			uint length = GetFileLength() - 4; // minus length field
			writer.WriteUInt32((uint)bodies.Count);
			foreach (var entry in bodies.OrderBy(entry => entry.Key)) {
				writer.WriteUInt32(entry.Key);
				Debug.Assert(entry.Value != null);
				Debug.Assert((length + entry.Value.Offset) % 4 == 0);
				writer.WriteUInt32((length + entry.Value.Offset) >> 2);
			}
		}

		public void Add(uint id, JITMethodBody body) {
			Debug.Assert(bodies.ContainsKey(id));
			bodies[id] = body;
		}

		public void PopulateSection(PESection section) {
			uint offset = 0;
			foreach (var entry in bodies.OrderBy(entry => entry.Key)) {
				Debug.Assert(entry.Value != null);
				section.Add(entry.Value, 4);
				entry.Value.Offset = offset;

				Debug.Assert(entry.Value.GetFileLength() % 4 == 0);
				offset += entry.Value.GetFileLength();
			}
		}
	}
}
