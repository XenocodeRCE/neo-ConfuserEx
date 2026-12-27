using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class EHRegionStitchingProtection : Protection {
        public const string _Id = "eh stitch";
        public const string _FullId = "BahNahNah.EHStitch";

        public override string Name => "EH Region Stitching";
        public override string Description => "Adds nested try/filter/fault/finally regions and leave exits to obscure method CFG reconstruction.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new EHRegionPhase(this));
        }

        class EHRegionPhase : ProtectionPhase {
            public EHRegionPhase(EHRegionStitchingProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "Exception-handler region stitching";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                int maxMethods = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxMethods", 512);
                if (maxMethods <= 0)
                    return;

                int processed = 0;
                foreach (var method in parameters.Targets.OfType<MethodDef>().OrderBy(m => m.MDToken.Raw)) {
                    if (processed >= maxMethods)
                        break;
                    if (!CanStitch(method))
                        continue;
                    if (StitchMethod(method))
                        processed++;
                    context.CheckCancellation();
                }
            }

            static bool CanStitch(MethodDef method) {
                if (method == null || method.Module == null || method.DeclaringType == null)
                    return false;
                if (!method.HasBody || method.Body == null || method.Body.Instructions.Count == 0)
                    return false;
                if (!method.IsManaged || method.IsPinvokeImpl || method.IsAbstract)
                    return false;
                if (method.IsConstructor || method.IsSpecialName)
                    return false;
                if (method.DeclaringType.IsGlobalModuleType)
                    return false;

                var body = method.Body;
                foreach (var instruction in body.Instructions) {
                    if (instruction.OpCode.Code == Code.Jmp ||
                        instruction.OpCode.Code == Code.Localloc ||
                        instruction.OpCode.Code == Code.Tailcall)
                        return false;
                    if (instruction.OpCode.OpCodeType == OpCodeType.Prefix &&
                        instruction.OpCode.Code != Code.Constrained)
                        return false;
                }

                var sig = method.MethodSig;
                if (sig == null || sig.RetType == null)
                    return false;
                if (sig.RetType.IsByRef || sig.RetType.IsPointer || sig.RetType is FnPtrSig ||
                    sig.RetType.ElementType == ElementType.TypedByRef)
                    return false;

                if (ContainsRetInForbiddenHandler(body))
                    return false;

                return true;
            }

            static bool ContainsRetInForbiddenHandler(CilBody body) {
                if (body.ExceptionHandlers.Count == 0)
                    return false;
                var order = new Dictionary<Instruction, int>();
                for (int i = 0; i < body.Instructions.Count; i++)
                    order[body.Instructions[i]] = i;

                foreach (var handler in body.ExceptionHandlers) {
                    if (handler.HandlerType != ExceptionHandlerType.Finally &&
                        handler.HandlerType != ExceptionHandlerType.Fault &&
                        handler.HandlerType != ExceptionHandlerType.Filter)
                        continue;
                    int start = IndexOrEnd(order, handler.HandlerType == ExceptionHandlerType.Filter ? handler.FilterStart : handler.HandlerStart);
                    int end = IndexOrEnd(order, handler.HandlerEnd);
                    for (int i = start; i < end && i < body.Instructions.Count; i++) {
                        if (body.Instructions[i].OpCode.Code == Code.Ret)
                            return true;
                    }
                }
                return false;
            }

            static int IndexOrEnd(IDictionary<Instruction, int> order, Instruction instruction) {
                if (instruction == null)
                    return int.MaxValue;
                int index;
                return order.TryGetValue(instruction, out index) ? index : int.MaxValue;
            }

            static bool StitchMethod(MethodDef method) {
                var body = method.Body;
                var module = method.Module;
                var originalInstructions = body.Instructions.ToList();
                if (originalInstructions.Count == 0)
                    return false;

                bool isVoid = MetadataProtectionUtils.IsVoid(method.MethodSig.RetType);
                Local returnLocal = null;
                if (!isVoid) {
                    returnLocal = new Local(method.MethodSig.RetType);
                    body.Variables.Add(returnLocal);
                }
                var opaqueLocal = new Local(module.CorLibTypes.Int32);
                body.Variables.Add(opaqueLocal);
                body.InitLocals = true;

                var outerTryStart = Instruction.Create(OpCodes.Nop);
                body.Instructions.Insert(0, outerTryStart);

                Instruction exitLabel;
                Instruction exitRet = null;
                if (isVoid) {
                    exitRet = Instruction.Create(OpCodes.Ret);
                    exitLabel = exitRet;
                }
                else {
                    exitLabel = Instruction.Create(OpCodes.Ldloc, returnLocal);
                    exitRet = Instruction.Create(OpCodes.Ret);
                }

                var exceptionTypeRef = module.CorLibTypes.GetTypeRef("System", "Exception");
                var filterStart = Instruction.Create(OpCodes.Isinst, exceptionTypeRef);
                var filterNull = Instruction.Create(OpCodes.Ldnull);
                var filterCgt = Instruction.Create(OpCodes.Cgt_Un);
                var filterZero = Instruction.Create(OpCodes.Ldc_I4_0);
                var filterCeq = Instruction.Create(OpCodes.Ceq);
                var filterEnd = Instruction.Create(OpCodes.Endfilter);
                var innerHandlerStart = Instruction.Create(OpCodes.Throw);
                var innerDone = Instruction.Create(OpCodes.Leave, exitLabel);

                var outerHandlerStart = Instruction.Create(OpCodes.Ldloc, opaqueLocal);
                var outerHandlerXor = Instruction.Create(OpCodes.Ldc_I4, 0x5A3C);
                var outerHandlerOp = Instruction.Create(OpCodes.Xor);
                var outerHandlerStore = Instruction.Create(OpCodes.Stloc, opaqueLocal);
                var outerHandlerEnd = Instruction.Create(OpCodes.Endfinally);

                foreach (var ret in originalInstructions.Where(i => i.OpCode.Code == Code.Ret)) {
                    if (isVoid) {
                        ret.OpCode = OpCodes.Leave;
                        ret.Operand = exitLabel;
                    }
                    else {
                        ret.OpCode = OpCodes.Stloc;
                        ret.Operand = returnLocal;
                        body.Instructions.Insert(body.Instructions.IndexOf(ret) + 1, Instruction.Create(OpCodes.Leave, exitLabel));
                    }
                }

                foreach (var handler in body.ExceptionHandlers) {
                    if (handler.TryEnd == null)
                        handler.TryEnd = filterStart;
                    if (handler.HandlerEnd == null)
                        handler.HandlerEnd = filterStart;
                }

                var innerTryStart = originalInstructions[0];
                body.Instructions.Add(filterStart);
                body.Instructions.Add(filterNull);
                body.Instructions.Add(filterCgt);
                body.Instructions.Add(filterZero);
                body.Instructions.Add(filterCeq);
                body.Instructions.Add(filterEnd);
                body.Instructions.Add(innerHandlerStart);
                body.Instructions.Add(innerDone);
                body.Instructions.Add(outerHandlerStart);
                body.Instructions.Add(outerHandlerXor);
                body.Instructions.Add(outerHandlerOp);
                body.Instructions.Add(outerHandlerStore);
                body.Instructions.Add(outerHandlerEnd);
                if (isVoid) {
                    body.Instructions.Add(exitLabel);
                }
                else {
                    body.Instructions.Add(exitLabel);
                    body.Instructions.Add(exitRet);
                }

                var innerEh = new ExceptionHandler(ExceptionHandlerType.Filter) {
                    TryStart = innerTryStart,
                    TryEnd = filterStart,
                    FilterStart = filterStart,
                    HandlerStart = innerHandlerStart,
                    HandlerEnd = innerDone
                };
                var outerType = (method.MDToken.Raw & 1) == 0 ? ExceptionHandlerType.Finally : ExceptionHandlerType.Fault;
                var outerEh = new ExceptionHandler(outerType) {
                    TryStart = outerTryStart,
                    TryEnd = outerHandlerStart,
                    HandlerStart = outerHandlerStart,
                    HandlerEnd = exitLabel
                };
                body.ExceptionHandlers.Add(innerEh);
                body.ExceptionHandlers.Add(outerEh);
                return true;
            }
        }
    }
}
