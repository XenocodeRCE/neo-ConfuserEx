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

                int instantiations = MetadataProtectionUtils.GetIntParameter(context, parameters, "instantiations", 3);
                if (instantiations < 1)
                    instantiations = 1;
                if (instantiations > 8)
                    instantiations = 8;
                bool useJmp = MetadataProtectionUtils.GetBoolParameter(context, parameters, "useJmp", true);
                bool customModifiers = MetadataProtectionUtils.GetBoolParameter(context, parameters, "customModifiers", true);
                bool useRequiredModifiers = MetadataProtectionUtils.GetBoolParameter(context, parameters, "useRequiredModifiers", false);
                TypeDef modifierType = customModifiers ? CreateModifierType(module, random, marker) : null;

                var dispatchRefs = new Dictionary<MethodDef, List<MemberRef>>();
                foreach (var target in targets) {
                    var memberRefs = CreateInterfaceForTarget(module, target, random, marker, instantiations, modifierType, useRequiredModifiers);
                    if (memberRefs != null && memberRefs.Count > 0)
                        dispatchRefs[target] = memberRefs;
                }

                if (dispatchRefs.Count == 0)
                    return;

                RewriteCallSites(module, dispatchRefs, random);

                foreach (var target in dispatchRefs.Keys) {
                    CreateBodyMethod(module, target, dispatchRefs[target], random, marker, useJmp, modifierType, useRequiredModifiers);
                }
            }

            TypeDef CreateModifierType(ModuleDef module, RandomGenerator random, IMarkerService marker) {
                var type = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "Object"));
                type.Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed |
                    TypeAttributes.Class | TypeAttributes.AnsiClass |
                    TypeAttributes.AutoLayout | TypeAttributes.BeforeFieldInit;
                module.Types.Add(type);
                marker.Mark(type, Parent);
                return type;
            }

            static MethodSig DecorateSignature(MethodSig sig, TypeDef modifierType, bool required) {
                if (sig == null || modifierType == null)
                    return sig;
                var clone = sig.Clone();
                if (clone.RetType != null && !MetadataProtectionUtils.IsVoid(clone.RetType))
                    clone.RetType = required ? (TypeSig)new CModReqdSig(modifierType, clone.RetType) : new CModOptSig(modifierType, clone.RetType);
                for (int i = 0; i < clone.Params.Count; i++) {
                    if (clone.Params[i] != null)
                        clone.Params[i] = required ? (TypeSig)new CModReqdSig(modifierType, clone.Params[i]) : new CModOptSig(modifierType, clone.Params[i]);
                }
                return clone;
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

            List<MemberRef> CreateInterfaceForTarget(ModuleDef module, MethodDef target, RandomGenerator random, IMarkerService marker, int instantiations, TypeDef modifierType, bool useRequiredModifiers) {
                var iface = new TypeDefUser(MetadataProtectionUtils.UniqueTypeName(module, random), (ITypeDefOrRef)null);
                iface.Attributes = TypeAttributes.Interface | TypeAttributes.Abstract |
                    TypeAttributes.NotPublic | TypeAttributes.AutoLayout | TypeAttributes.AnsiClass |
                    TypeAttributes.BeforeFieldInit;
                iface.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.Covariant, "T"));
                module.Types.Add(iface);
                marker.Mark(iface, Parent);

                string interfaceMethodName = MetadataProtectionUtils.RandomName(random, 3, 6);
                var interfaceMethod = new MethodDefUser(
                    interfaceMethodName,
                    DecorateSignature(target.MethodSig, modifierType, useRequiredModifiers),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.Virtual |
                    MethodAttributes.Abstract | MethodAttributes.HideBySig);
                iface.Methods.Add(interfaceMethod);
                marker.Mark(interfaceMethod, Parent);

                var corLib = module.CorLibTypes;
                var candidates = new TypeSig[] {
                    corLib.Object, corLib.String, corLib.Int32, corLib.Int64,
                    corLib.Boolean, corLib.Char, corLib.Double, corLib.Single,
                    corLib.Byte, corLib.SByte, corLib.Int16, corLib.UInt16,
                    corLib.UInt32, corLib.UInt64, corLib.IntPtr, corLib.UIntPtr
                };

                var used = new HashSet<string>(StringComparer.Ordinal);
                var refs = new List<MemberRef>();
                for (int i = 0; i < instantiations; i++) {
                    TypeSig argument = null;
                    for (int attempt = 0; attempt < 32; attempt++) {
                        var candidate = candidates[random.NextInt32(candidates.Length)];
                        if (used.Add(candidate.FullName)) {
                            argument = candidate;
                            break;
                        }
                    }
                    if (argument == null)
                        break;

                    var interfaceSpec = new TypeSpecUser(
                        new GenericInstSig(new ClassSig(iface), argument));
                    refs.Add(new MemberRefUser(
                        module,
                        interfaceMethod.Name,
                        interfaceMethod.MethodSig.Clone(),
                        interfaceSpec));
                    target.DeclaringType.Interfaces.Add(new InterfaceImplUser(interfaceSpec));
                }
                return refs;
            }

            void RewriteCallSites(ModuleDef module, IDictionary<MethodDef, List<MemberRef>> dispatchRefs, RandomGenerator random) {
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
                            List<MemberRef> dispatchRefList;
                            if (!dispatchRefs.TryGetValue(target, out dispatchRefList))
                                continue;
                            instruction.OpCode = OpCodes.Callvirt;
                            instruction.Operand = dispatchRefList[random.NextInt32(dispatchRefList.Count)];
                        }
                    }
                }
            }

            void CreateBodyMethod(ModuleDef module, MethodDef target, List<MemberRef> interfaceRefs, RandomGenerator random, IMarkerService marker, bool useJmp, TypeDef modifierType, bool useRequiredModifiers) {
                var bodyMethod = new MethodDefUser(
                    MetadataProtectionUtils.UniqueMethodName(target.DeclaringType, random),
                    DecorateSignature(target.MethodSig, modifierType, useRequiredModifiers),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Final | MethodAttributes.Virtual |
                    MethodAttributes.NewSlot | MethodAttributes.HideBySig);
                target.DeclaringType.Methods.Add(bodyMethod);
                marker.Mark(bodyMethod, Parent);

                var body = new CilBody();
                if (useJmp) {
                    body.Instructions.Add(Instruction.Create(OpCodes.Jmp, target));
                } else {
                    for (int i = 0; i < bodyMethod.Parameters.Count; i++)
                        body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, bodyMethod.Parameters[i]));
                    body.Instructions.Add(Instruction.Create(OpCodes.Call, target));
                    body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                }
                bodyMethod.Body = body;
                foreach (var interfaceRef in interfaceRefs)
                    bodyMethod.Overrides.Add(new MethodOverride(bodyMethod, interfaceRef));
            }
        }
    }
}
