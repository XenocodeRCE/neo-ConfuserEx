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
                bool useRefanyType = MetadataProtectionUtils.GetBoolParameter(context, parameters, "useRefanyType", true);

                int rewritten = 0;
                foreach (var method in parameters.Targets.OfType<MethodDef>().OrderBy(m => m.MDToken.Raw)) {
                    if (rewritten >= maxConstants)
                        break;
                    if (!method.HasBody || method.Body.Instructions.Count == 0)
                        continue;
                    RewriteMethod(context, method, ref rewritten, maxConstants, useRefanyType);
                    context.CheckCancellation();
                }
            }

            void RewriteMethod(ConfuserContext context, MethodDef method, ref int rewritten, int maxConstants, bool useRefanyType) {
                var module = method.Module;
                var body = method.Body;
                var protectedInstructions = CollectProtectedInstructions(body);
                var local = new Local(module.CorLibTypes.Int32);
                var typeRef = module.CorLibTypes.GetTypeRef("System", "Int32");
                var runtimeTypeHandleRef = module.CorLibTypes.GetTypeRef("System", "RuntimeTypeHandle");
                var handleLocal = new Local(new ValueTypeSig(runtimeTypeHandleRef));
                var hashMethod = new MemberRefUser(
                    module,
                    "GetHashCode",
                    MethodSig.CreateInstance(module.CorLibTypes.Int32),
                    runtimeTypeHandleRef);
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
                        if (useRefanyType)
                            body.Variables.Add(handleLocal);
                        body.InitLocals = true;
                        addedLocal = true;
                    }

                    int value = instruction.GetLdcI4Value();
                    var replacement = new List<Instruction> {
                        Instruction.Create(OpCodes.Ldloca, local),
                        Instruction.Create(OpCodes.Ldc_I4, value),
                        Instruction.Create(OpCodes.Stind_I4)
                    };
                    if (useRefanyType) {
                        replacement.Add(Instruction.Create(OpCodes.Ldloca, local));
                        replacement.Add(Instruction.Create(OpCodes.Mkrefany, typeRef));
                        replacement.Add(Instruction.Create(OpCodes.Refanytype));
                        replacement.Add(Instruction.Create(OpCodes.Stloc, handleLocal));
                    }
                    replacement.Add(Instruction.Create(OpCodes.Ldloca, local));
                    replacement.Add(Instruction.Create(OpCodes.Mkrefany, typeRef));
                    replacement.Add(Instruction.Create(OpCodes.Refanyval, typeRef));
                    replacement.Add(Instruction.Create(OpCodes.Ldind_I4));
                    if (useRefanyType) {
                        replacement.Add(Instruction.Create(OpCodes.Ldloca, handleLocal));
                        replacement.Add(Instruction.Create(OpCodes.Call, hashMethod));
                        replacement.Add(Instruction.Create(OpCodes.Xor));
                        replacement.Add(Instruction.Create(OpCodes.Ldloca, handleLocal));
                        replacement.Add(Instruction.Create(OpCodes.Call, hashMethod));
                        replacement.Add(Instruction.Create(OpCodes.Xor));
                    }

                    body.Instructions[i] = replacement[0];
                    for (int j = 1; j < replacement.Count; j++)
                        body.Instructions.Insert(i + j, replacement[j]);
                    i += replacement.Count - 1;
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
