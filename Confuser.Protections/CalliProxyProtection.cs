using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class CalliProxyProtection : Protection {
        public const string _Id = "calli proxy";
        public const string _FullId = "BahNahNah.CalliProxy";

        public override string Name => "Calli Indirect Call Proxy";
        public override string Description => "Rewrites direct calls into ldftn + calli indirect calls.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new CalliProxyPhase(this));
        }

        class CalliProxyPhase : ProtectionPhase {
            public CalliProxyPhase(CalliProxyProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "Calli indirect call weaving";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                int maxCalls = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxCalls", 512);
                if (maxCalls <= 0)
                    return;
                bool includeInstance = MetadataProtectionUtils.GetBoolParameter(context, parameters, "includeInstance", true);

                var signatures = new Dictionary<MethodDef, MethodSig>();
                int rewritten = 0;
                foreach (var method in parameters.Targets.OfType<MethodDef>().OrderBy(m => m.MDToken.Raw)) {
                    if (rewritten >= maxCalls)
                        break;
                    if (!method.HasBody || method.Body.Instructions.Count == 0)
                        continue;

                    var body = method.Body;
                    var protectedInstructions = CollectProtectedInstructions(body);
                    for (int i = 0; i < body.Instructions.Count && rewritten < maxCalls; i++) {
                        var instruction = body.Instructions[i];
                        if (instruction.OpCode.Code != Code.Call)
                            continue;
                        if (i > 0 && body.Instructions[i - 1].OpCode.OpCodeType == OpCodeType.Prefix)
                            continue;
                        if (protectedInstructions.Contains(instruction))
                            continue;

                        var target = instruction.Operand as MethodDef;
                        if (!CanProxyCall(target, method, includeInstance))
                            continue;

                        MethodSig callsite;
                        if (!signatures.TryGetValue(target, out callsite)) {
                            callsite = target.MethodSig.Clone();
                            signatures[target] = callsite;
                        }

                        var calli = Instruction.Create(OpCodes.Calli, callsite);
                        body.Instructions[i] = calli;
                        body.Instructions.Insert(i, Instruction.Create(OpCodes.Ldftn, target));
                        i++;
                        rewritten++;
                    }
                    context.CheckCancellation();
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

            static bool CanProxyCall(MethodDef target, MethodDef caller, bool includeInstance) {
                if (target == null || caller == null || target.Module != caller.Module)
                    return false;
                if (target.Module.EntryPoint == target)
                    return false;
                if (target.IsVirtual || target.IsAbstract || target.IsPinvokeImpl || target.IsConstructor)
                    return false;
                if (target.IsSpecialName || target.HasGenericParameters || target.HasOverrides)
                    return false;
                if (target.DeclaringType == null || target.DeclaringType.HasGenericParameters)
                    return false;
                if (target.DeclaringType.IsInterface || target.DeclaringType.IsDelegate ||
                    target.DeclaringType.IsValueType || target.DeclaringType.IsGlobalModuleType)
                    return false;
                if (!target.HasBody || !target.IsManaged)
                    return false;
                if (!includeInstance && !target.IsStatic)
                    return false;

                var sig = target.MethodSig;
                if (sig == null)
                    return false;
                if ((sig.CallingConvention & CallingConvention.Mask) != CallingConvention.Default)
                    return false;
                if (sig.ParamsAfterSentinel != null && sig.ParamsAfterSentinel.Count > 0)
                    return false;
                if (sig.RetType != null && (sig.RetType.IsPointer || sig.RetType is FnPtrSig))
                    return false;
                foreach (var param in sig.Params) {
                    if (param.IsPointer || param is FnPtrSig)
                        return false;
                }
                return true;
            }
        }
    }
}
