using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class MethodImplProtection : Protection {
        public const string _Id = "methodimpl";
        public const string _FullId = "BahNahNah.MethodImpl";

        public override string Name => "MethodImpl Dispatch Weaving";
        public override string Description => "Routes selected internal instance calls through generated generic interfaces and MethodImpl slots.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new MethodImplPhase(this));
        }

        class MethodImplPhase : ProtectionPhase {
            public MethodImplPhase(MethodImplProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "MethodImpl dispatch weaving";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxTargets = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxTargets", 64);
                if (maxTargets <= 0)
                    return;

                ModuleDef module = context.CurrentModule;
                if (module == null)
                    return;

                var targets = parameters.Targets.OfType<MethodDef>()
                    .Where(CanWeave)
                    .OrderBy(m => m.MDToken.Raw)
                    .Take(maxTargets)
                    .ToList();
                if (targets.Count == 0)
                    return;

                var dispatchRefs = new Dictionary<MethodDef, MemberRef>();
                foreach (var target in targets) {
                    var memberRef = CreateInterfaceForTarget(module, target, random, marker);
                    if (memberRef != null)
                        dispatchRefs[target] = memberRef;
                }

                if (dispatchRefs.Count == 0)
                    return;

                RewriteCallSites(module, dispatchRefs);

                foreach (var target in dispatchRefs.Keys) {
                    CreateBodyMethod(module, target, dispatchRefs[target], random, marker);
                }
            }

            static bool CanWeave(MethodDef method) {
                if (method == null || method.Module == null || method.DeclaringType == null)
                    return false;
                if (method.IsStatic || method.IsConstructor || method.IsSpecialName)
                    return false;
                if (method.IsAbstract || method.IsVirtual || method.HasOverrides)
                    return false;
                if (!method.HasBody || !method.IsManaged || method.IsPinvokeImpl)
                    return false;
                if (method.HasGenericParameters || method.DeclaringType.HasGenericParameters)
                    return false;

                var type = method.DeclaringType;
                if (type.IsNested || type.IsInterface || type.IsDelegate || type.IsEnum || type.IsValueType ||
                    type.IsGlobalModuleType)
                    return false;
                if (MetadataProtectionUtils.IsVisibleOutsideAssembly(type))
                    return false;
                if (type.HasAttribute("System.Reflection.ObfuscationAttribute") ||
                    MetadataProtectionUtils.IsCompilerGenerated(type))
                    return false;
                if (method.Name.String.StartsWith("<", StringComparison.Ordinal))
                    return false;

                var sig = method.MethodSig;
                if (sig == null)
                    return false;
                if ((sig.CallingConvention & CallingConvention.Mask) != CallingConvention.Default)
                    return false;
                if (sig.RetType.IsByRef || sig.RetType.IsPointer || sig.RetType is FnPtrSig)
                    return false;
                foreach (var param in sig.Params) {
                    if (param.IsByRef || param.IsPointer || param is FnPtrSig)
                        return false;
                }
                return true;
            }

            MemberRef CreateInterfaceForTarget(ModuleDef module, MethodDef target, RandomGenerator random, IMarkerService marker) {
                var iface = new TypeDefUser(MetadataProtectionUtils.UniqueTypeName(module, random), (ITypeDefOrRef)null);
                iface.Attributes = TypeAttributes.Interface | TypeAttributes.Abstract |
                    TypeAttributes.NotPublic | TypeAttributes.AutoLayout | TypeAttributes.AnsiClass |
                    TypeAttributes.BeforeFieldInit;
                iface.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NoSpecialConstraint, "T"));
                module.Types.Add(iface);
                marker.Mark(iface, Parent);

                string interfaceMethodName = MetadataProtectionUtils.RandomName(random, 3, 6);
                var interfaceMethod = new MethodDefUser(
                    interfaceMethodName,
                    target.MethodSig.Clone(),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.Virtual |
                    MethodAttributes.Abstract | MethodAttributes.HideBySig);
                iface.Methods.Add(interfaceMethod);
                marker.Mark(interfaceMethod, Parent);

                var interfaceSpec = new TypeSpecUser(
                    new GenericInstSig(new ClassSig(iface), module.CorLibTypes.Object));
                var memberRef = new MemberRefUser(
                    module,
                    interfaceMethod.Name,
                    interfaceMethod.MethodSig.Clone(),
                    interfaceSpec);
                target.DeclaringType.Interfaces.Add(new InterfaceImplUser(interfaceSpec));
                return memberRef;
            }

            void RewriteCallSites(ModuleDef module, IDictionary<MethodDef, MemberRef> dispatchRefs) {
                foreach (var type in module.GetTypes()) {
                    foreach (var method in type.Methods) {
                        if (!method.HasBody)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            if (instruction.OpCode.Code != Code.Call && instruction.OpCode.Code != Code.Callvirt)
                                continue;
                            var target = instruction.Operand as MethodDef;
                            if (target == null)
                                continue;
                            MemberRef dispatchRef;
                            if (!dispatchRefs.TryGetValue(target, out dispatchRef))
                                continue;
                            instruction.OpCode = OpCodes.Callvirt;
                            instruction.Operand = dispatchRef;
                        }
                    }
                }
            }

            void CreateBodyMethod(ModuleDef module, MethodDef target, MemberRef interfaceRef, RandomGenerator random, IMarkerService marker) {
                var bodyMethod = new MethodDefUser(
                    MetadataProtectionUtils.UniqueMethodName(target.DeclaringType, random),
                    target.MethodSig.Clone(),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Final | MethodAttributes.Virtual |
                    MethodAttributes.NewSlot | MethodAttributes.HideBySig);
                target.DeclaringType.Methods.Add(bodyMethod);
                marker.Mark(bodyMethod, Parent);

                var body = new CilBody();
                for (int i = 0; i < bodyMethod.Parameters.Count; i++)
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, bodyMethod.Parameters[i]));
                body.Instructions.Add(Instruction.Create(OpCodes.Call, target));
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                bodyMethod.Body = body;
                bodyMethod.Overrides.Add(new MethodOverride(bodyMethod, interfaceRef));
            }
        }
    }
}
