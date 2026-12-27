using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class TypedRefProtection : Protection {
        public const string _Id = "typedref";
        public const string _FullId = "BahNahNah.TypedRef";

        public override string Name => "TypedRef Constant Transport";
        public override string Description => "Transports selected integer constants through typed references and refanyval.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new TypedRefPhase(this));
        }

        class TypedRefPhase : ProtectionPhase {
            public TypedRefPhase(TypedRefProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "TypedRef constant transport weaving";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                int maxConstants = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxConstants", 512);
                if (maxConstants <= 0)
                    return;

                int rewritten = 0;
                foreach (var method in parameters.Targets.OfType<MethodDef>().OrderBy(m => m.MDToken.Raw)) {
                    if (rewritten >= maxConstants)
                        break;
                    if (!method.HasBody || method.Body.Instructions.Count == 0)
                        continue;
                    RewriteMethod(context, method, ref rewritten, maxConstants);
                    context.CheckCancellation();
                }
            }

            void RewriteMethod(ConfuserContext context, MethodDef method, ref int rewritten, int maxConstants) {
                var module = method.Module;
                var body = method.Body;
                var protectedInstructions = CollectProtectedInstructions(body);
                var local = new Local(module.CorLibTypes.Int32);
                var typeRef = module.CorLibTypes.GetTypeRef("System", "Int32");
                bool addedLocal = false;

                for (int i = 0; i < body.Instructions.Count && rewritten < maxConstants; i++) {
                    var instruction = body.Instructions[i];
                    if (!instruction.IsLdcI4())
                        continue;
                    if (i > 0 && body.Instructions[i - 1].OpCode.OpCodeType == OpCodeType.Prefix)
                        continue;
                    if (protectedInstructions.Contains(instruction))
                        continue;

                    if (!addedLocal) {
                        body.Variables.Add(local);
                        body.InitLocals = true;
                        addedLocal = true;
                    }

                    int value = instruction.GetLdcI4Value();
                    var replacement = new[] {
                        Instruction.Create(OpCodes.Ldloca, local),
                        Instruction.Create(OpCodes.Ldc_I4, value),
                        Instruction.Create(OpCodes.Stind_I4),
                        Instruction.Create(OpCodes.Ldloca, local),
                        Instruction.Create(OpCodes.Mkrefany, typeRef),
                        Instruction.Create(OpCodes.Refanyval, typeRef),
                        Instruction.Create(OpCodes.Ldind_I4)
                    };

                    body.Instructions[i] = replacement[0];
                    body.Instructions.Insert(i + 1, replacement[1]);
                    body.Instructions.Insert(i + 2, replacement[2]);
                    body.Instructions.Insert(i + 3, replacement[3]);
                    body.Instructions.Insert(i + 4, replacement[4]);
                    body.Instructions.Insert(i + 5, replacement[5]);
                    body.Instructions.Insert(i + 6, replacement[6]);
                    i += replacement.Length - 1;
                    rewritten++;
                }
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
