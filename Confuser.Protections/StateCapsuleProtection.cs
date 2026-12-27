using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class StateCapsuleProtection : Protection {
        public const string _Id = "state capsule";
        public const string _FullId = "BahNahNah.StateCapsule";

        public override string Name => "State Capsule Transport";
        public override string Description => "Transports selected integer constants through stack-local capsules using initblk, stobj, cpblk, ldobj and sizeof.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new StateCapsulePhase(this));
        }

        class StateCapsulePhase : ProtectionPhase {
            public StateCapsulePhase(StateCapsuleProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "State capsule transport weaving";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                int maxConstants = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxConstants", 512);
                if (maxConstants <= 0)
                    return;
                bool useTruncation = MetadataProtectionUtils.GetBoolParameter(context, parameters, "useTruncation", true);

                int rewritten = 0;
                foreach (var method in parameters.Targets.OfType<MethodDef>().OrderBy(m => m.MDToken.Raw)) {
                    if (rewritten >= maxConstants)
                        break;
                    if (!method.HasBody || method.Body == null || method.Body.Instructions.Count == 0)
                        continue;
                    RewriteMethod(method, ref rewritten, maxConstants, useTruncation);
                    context.CheckCancellation();
                }
            }

            static void RewriteMethod(MethodDef method, ref int rewritten, int maxConstants, bool useTruncation) {
                var module = method.Module;
                var body = method.Body;
                var protectedInstructions = CollectProtectedInstructions(body);
                var typeRef = module.CorLibTypes.GetTypeRef("System", "Int32");
                Local capsuleLocal = null;
                Local copyLocal = null;

                for (int i = 0; i < body.Instructions.Count && rewritten < maxConstants; i++) {
                    var instruction = body.Instructions[i];
                    if (!instruction.IsLdcI4())
                        continue;
                    if (i > 0 && body.Instructions[i - 1].OpCode.OpCodeType == OpCodeType.Prefix)
                        continue;
                    if (protectedInstructions.Contains(instruction))
                        continue;
                    if (instruction.OpCode.OpCodeType == OpCodeType.Prefix)
                        continue;

                    if (capsuleLocal == null) {
                        capsuleLocal = new Local(module.CorLibTypes.Int32);
                        copyLocal = new Local(module.CorLibTypes.Int32);
                        body.Variables.Add(capsuleLocal);
                        body.Variables.Add(copyLocal);
                        body.InitLocals = true;
                    }

                    int value = instruction.GetLdcI4Value();
                    var sequence = BuildSequence(typeRef, capsuleLocal, copyLocal, value, useTruncation);
                    body.Instructions[i] = sequence[0];
                    for (int j = 1; j < sequence.Length; j++)
                        body.Instructions.Insert(i + j, sequence[j]);
                    i += sequence.Length - 1;
                    rewritten++;
                }
            }

            static Instruction[] BuildSequence(ITypeDefOrRef typeRef, Local capsuleLocal, Local copyLocal, int value, bool useTruncation) {
                var sequence = new List<Instruction> {
                    Instruction.Create(OpCodes.Ldloca, capsuleLocal),
                    Instruction.Create(OpCodes.Ldc_I4_0),
                    Instruction.Create(OpCodes.Sizeof, typeRef),
                    Instruction.Create(OpCodes.Initblk),
                    Instruction.Create(OpCodes.Ldloca, capsuleLocal)
                };

                if (useTruncation) {
                    uint raw = unchecked((uint)value);
                    int low = (int)(raw & 0xFFFF);
                    int high = (int)((raw >> 16) & 0xFFFF);
                    sequence.Add(Instruction.Create(OpCodes.Ldc_I4, low));
                    sequence.Add(Instruction.Create(OpCodes.Conv_U2));
                    sequence.Add(Instruction.Create(OpCodes.Ldc_I4, high));
                    sequence.Add(Instruction.Create(OpCodes.Conv_U2));
                    sequence.Add(Instruction.Create(OpCodes.Ldc_I4, 16));
                    sequence.Add(Instruction.Create(OpCodes.Shl));
                    sequence.Add(Instruction.Create(OpCodes.Or));
                }
                else {
                    sequence.Add(Instruction.Create(OpCodes.Ldc_I4, value));
                }

                sequence.Add(Instruction.Create(OpCodes.Stobj, typeRef));
                sequence.Add(Instruction.Create(OpCodes.Ldloca, copyLocal));
                sequence.Add(Instruction.Create(OpCodes.Ldloca, capsuleLocal));
                sequence.Add(Instruction.Create(OpCodes.Sizeof, typeRef));
                sequence.Add(Instruction.Create(OpCodes.Cpblk));
                sequence.Add(Instruction.Create(OpCodes.Ldloca, copyLocal));
                sequence.Add(Instruction.Create(OpCodes.Ldobj, typeRef));
                return sequence.ToArray();
            }

            static HashSet<Instruction> CollectProtectedInstructions(CilBody body) {
                var result = new HashSet<Instruction>();
                foreach (var instruction in body.Instructions) {
                    var target = instruction.Operand as Instruction;
                    if (target != null)
                        result.Add(target);
                    var targets = instruction.Operand as Instruction[];
                    if (targets != null) {
                        foreach (var branch in targets)
                            result.Add(branch);
                    }
                }
                foreach (var handler in body.ExceptionHandlers) {
                    if (handler.TryStart != null) result.Add(handler.TryStart);
                    if (handler.TryEnd != null) result.Add(handler.TryEnd);
                    if (handler.HandlerStart != null) result.Add(handler.HandlerStart);
                    if (handler.HandlerEnd != null) result.Add(handler.HandlerEnd);
                    if (handler.FilterStart != null) result.Add(handler.FilterStart);
                }
                return result;
            }
        }
    }
}
