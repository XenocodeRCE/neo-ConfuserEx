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
        public override string Description => "Rewrites direct calls into ldftn/ldvirtftn + calli indirect calls.";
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
                bool includeVirtual = MetadataProtectionUtils.GetBoolParameter(context, parameters, "includeVirtual", true);
                bool usePointerLocals = MetadataProtectionUtils.GetBoolParameter(context, parameters, "usePointerLocals", true);

                var signatures = new Dictionary<MethodDef, MethodSig>();
                int rewritten = 0;
                foreach (var method in parameters.Targets.OfType<MethodDef>().OrderBy(m => m.MDToken.Raw)) {
                    if (rewritten >= maxCalls)
                        break;
                    if (!method.HasBody || method.Body.Instructions.Count == 0)
                        continue;

                    var body = method.Body;
                    var protectedInstructions = CollectProtectedInstructions(body);
                    var virtualLocals = new Dictionary<MethodDef, Tuple<Local, Local[]>>();
                    var pointerLocals = new Dictionary<MethodDef, Local>();
                    for (int i = 0; i < body.Instructions.Count && rewritten < maxCalls; i++) {
                        var instruction = body.Instructions[i];
                        bool isCall = instruction.OpCode.Code == Code.Call;
                        bool isCallVirt = instruction.OpCode.Code == Code.Callvirt;
                        if (!isCall && !isCallVirt)
                            continue;
                        if (i > 0 && body.Instructions[i - 1].OpCode.OpCodeType == OpCodeType.Prefix)
                            continue;
                        if (protectedInstructions.Contains(instruction))
                            continue;

                        var target = instruction.Operand as MethodDef;
                        if (isCall && !CanProxyCall(target, method, includeInstance))
                            continue;
                        if (isCallVirt && (!includeVirtual || !CanProxyVirtualCall(target, method)))
                            continue;

                        MethodSig callsite;
                        if (!signatures.TryGetValue(target, out callsite)) {
                            callsite = target.MethodSig.Clone();
                            signatures[target] = callsite;
                        }

                        if (isCall) {
                            if (usePointerLocals) {
                                Local pointerLocal;
                                if (!pointerLocals.TryGetValue(target, out pointerLocal)) {
                                    pointerLocal = new Local(new FnPtrSig(callsite.Clone()));
                                    body.Variables.Add(pointerLocal);
                                    body.InitLocals = true;
                                    pointerLocals[target] = pointerLocal;
                                }
                                var sequence = new[] {
                                    Instruction.Create(OpCodes.Ldftn, target),
                                    Instruction.Create(OpCodes.Stloc, pointerLocal),
                                    Instruction.Create(OpCodes.Ldloc, pointerLocal),
                                    Instruction.Create(OpCodes.Calli, callsite)
                                };
                                body.Instructions[i] = sequence[0];
                                for (int j = 1; j < sequence.Length; j++)
                                    body.Instructions.Insert(i + j, sequence[j]);
                                i += sequence.Length - 1;
                            }
                            else {
                                var calli = Instruction.Create(OpCodes.Calli, callsite);
                                body.Instructions[i] = calli;
                                body.Instructions.Insert(i, Instruction.Create(OpCodes.Ldftn, target));
                                i++;
                            }
                            rewritten++;
                        }
                        else {
                            Tuple<Local, Local[]> locals;
                            if (!virtualLocals.TryGetValue(target, out locals)) {
                                var objLocal = new Local(new ClassSig(target.DeclaringType));
                                var argLocals = new Local[target.MethodSig.Params.Count];
                                for (int p = 0; p < argLocals.Length; p++)
                                    argLocals[p] = new Local(target.MethodSig.Params[p]);
                                body.Variables.Add(objLocal);
                                foreach (var argLocal in argLocals)
                                    body.Variables.Add(argLocal);
                                body.InitLocals = true;
                                locals = Tuple.Create(objLocal, argLocals);
                                virtualLocals[target] = locals;
                            }

                            var sequence = new List<Instruction>();
                            for (int p = locals.Item2.Length - 1; p >= 0; p--)
                                sequence.Add(Instruction.Create(OpCodes.Stloc, locals.Item2[p]));
                            sequence.Add(Instruction.Create(OpCodes.Stloc, locals.Item1));

                            if (usePointerLocals) {
                                Local pointerLocal;
                                if (!pointerLocals.TryGetValue(target, out pointerLocal)) {
                                    pointerLocal = new Local(new FnPtrSig(callsite.Clone()));
                                    body.Variables.Add(pointerLocal);
                                    body.InitLocals = true;
                                    pointerLocals[target] = pointerLocal;
                                }
                                sequence.Add(Instruction.Create(OpCodes.Ldloc, locals.Item1));
                                sequence.Add(Instruction.Create(OpCodes.Ldvirtftn, target));
                                sequence.Add(Instruction.Create(OpCodes.Stloc, pointerLocal));
                                sequence.Add(Instruction.Create(OpCodes.Ldloc, locals.Item1));
                                foreach (var argLocal in locals.Item2)
                                    sequence.Add(Instruction.Create(OpCodes.Ldloc, argLocal));
                                sequence.Add(Instruction.Create(OpCodes.Ldloc, pointerLocal));
                                sequence.Add(Instruction.Create(OpCodes.Calli, callsite));
                            }
                            else {
                                sequence.Add(Instruction.Create(OpCodes.Ldloc, locals.Item1));
                                foreach (var argLocal in locals.Item2)
                                    sequence.Add(Instruction.Create(OpCodes.Ldloc, argLocal));
                                sequence.Add(Instruction.Create(OpCodes.Ldloc, locals.Item1));
                                sequence.Add(Instruction.Create(OpCodes.Ldvirtftn, target));
                                sequence.Add(Instruction.Create(OpCodes.Calli, callsite));
                            }

                            body.Instructions[i] = sequence[0];
                            for (int j = 1; j < sequence.Count; j++)
                                body.Instructions.Insert(i + j, sequence[j]);
                            i += sequence.Count - 1;
                            rewritten++;
                        }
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

            static bool CanProxyVirtualCall(MethodDef target, MethodDef caller) {
                if (target == null || caller == null || target.Module != caller.Module)
                    return false;
                if (target.Module.EntryPoint == target)
                    return false;
                if (!target.IsVirtual || target.IsAbstract || target.IsPinvokeImpl || target.IsConstructor)
                    return false;
                if (target.IsStatic || target.IsSpecialName || target.HasGenericParameters || target.HasOverrides)
                    return false;
                if (target.DeclaringType == null || target.DeclaringType.HasGenericParameters)
                    return false;
                if (target.DeclaringType.IsInterface || target.DeclaringType.IsDelegate ||
                    target.DeclaringType.IsValueType || target.DeclaringType.IsGlobalModuleType)
                    return false;
                if (MetadataProtectionUtils.IsCompilerGenerated(target.DeclaringType))
                    return false;
                if (!target.HasBody || !target.IsManaged)
                    return false;

                var sig = target.MethodSig;
                if (sig == null)
                    return false;
                if ((sig.CallingConvention & CallingConvention.Mask) != CallingConvention.Default)
                    return false;
                if (sig.ParamsAfterSentinel != null && sig.ParamsAfterSentinel.Count > 0)
                    return false;
                if (sig.RetType != null && (sig.RetType.IsByRef || sig.RetType.IsPointer ||
                    sig.RetType is FnPtrSig || sig.RetType.ElementType == ElementType.TypedByRef))
                    return false;
                foreach (var param in sig.Params) {
                    if (param.IsByRef || param.IsPointer || param is FnPtrSig ||
                        param.ElementType == ElementType.TypedByRef)
                        return false;
                }
                return true;
            }
        }
    }
}
