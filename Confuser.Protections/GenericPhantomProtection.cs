using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class GenericPhantomProtection : Protection {
        public const string _Id = "generic phantom";
        public const string _FullId = "BahNahNah.GenericPhantom";

        public override string Name => "Generic Phantom Constrained Proxies";
        public override string Description => "Routes selected calls through phantom generic proxies using constrained calls.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new GenericPhantomPhase(this));
        }

        class GenericPhantomPhase : ProtectionPhase {
            public GenericPhantomPhase(GenericPhantomProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "Generic phantom proxy generation";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxTargets = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxTargets", 64);
                if (maxTargets <= 0)
                    return;
                bool customModifiers = MetadataProtectionUtils.GetBoolParameter(context, parameters, "customModifiers", true);
                bool useRequiredModifiers = MetadataProtectionUtils.GetBoolParameter(context, parameters, "useRequiredModifiers", false);

                ModuleDef module = context.CurrentModule;
                if (module == null)
                    return;

                var callSites = new Dictionary<MethodDef, List<Instruction>>();
                foreach (var caller in parameters.Targets.OfType<MethodDef>().OrderBy(m => m.MDToken.Raw)) {
                    if (!caller.HasBody)
                        continue;
                    var instructions = caller.Body.Instructions;
                    for (int i = 0; i < instructions.Count; i++) {
                        var instruction = instructions[i];
                        if (instruction.OpCode.Code != Code.Call && instruction.OpCode.Code != Code.Callvirt)
                            continue;
                        if (i > 0 && instructions[i - 1].OpCode.OpCodeType == OpCodeType.Prefix)
                            continue;

                        var target = instruction.Operand as MethodDef;
                        if (target == null || !CanProxyTarget(target, module))
                            continue;

                        List<Instruction> sites;
                        if (!callSites.TryGetValue(target, out sites)) {
                            sites = new List<Instruction>();
                            callSites[target] = sites;
                        }
                        sites.Add(instruction);
                    }
                }

                var targets = callSites.Keys
                    .OrderBy(t => t.MDToken.Raw)
                    .Take(maxTargets)
                    .ToList();
                if (targets.Count == 0)
                    return;

                var phantomInterface = CreatePhantomInterface(module, random, marker, out MethodDef touchMethod);
                var markerPairs = new List<Tuple<TypeDef, TypeDef>>();
                for (int i = 0; i < 4; i++)
                    markerPairs.Add(CreateMarkerPair(module, random, marker, phantomInterface, touchMethod));
                TypeDef modifierType = customModifiers ? CreateModifierType(module, random, marker) : null;

                foreach (var target in targets) {
                    var proxy = CreateProxy(module, target, random, marker, touchMethod, phantomInterface, modifierType, useRequiredModifiers);
                    if (proxy == null)
                        continue;

                    var specs = new MethodSpecUser[markerPairs.Count];
                    for (int i = 0; i < markerPairs.Count; i++) {
                        var structMarker = markerPairs[i].Item1;
                        var classMarker = markerPairs[i].Item2;
                        var genericSig = new GenericInstMethodSig(
                            new TypeSig[] {
                                new ValueTypeSig(structMarker),
                                new ClassSig(classMarker)
                            });
                        specs[i] = new MethodSpecUser(proxy, genericSig);
                    }

                    foreach (var instruction in callSites[target]) {
                        instruction.OpCode = OpCodes.Call;
                        instruction.Operand = specs[random.NextInt32(specs.Length)];
                    }
                }
            }

            static bool CanProxyTarget(MethodDef target, ModuleDef module) {
                if (target == null || target.Module != module || target.DeclaringType == null)
                    return false;
                if (target.IsConstructor || target.IsSpecialName || target.IsAbstract || target.IsVirtual)
                    return false;
                if (!target.HasBody || !target.IsManaged || target.IsPinvokeImpl)
                    return false;
                if (target.HasGenericParameters || target.DeclaringType.HasGenericParameters)
                    return false;

                var type = target.DeclaringType;
                if (type.IsInterface || type.IsEnum || type.IsDelegate || type.IsValueType ||
                    type.IsGlobalModuleType)
                    return false;
                if (MetadataProtectionUtils.IsCompilerGenerated(type))
                    return false;
                if (target.Name.String.StartsWith("<", StringComparison.Ordinal))
                    return false;

                var sig = target.MethodSig;
                if (sig == null)
                    return false;
                if ((sig.CallingConvention & CallingConvention.Mask) != CallingConvention.Default)
                    return false;
                if (sig.ParamsAfterSentinel != null && sig.ParamsAfterSentinel.Count > 0)
                    return false;
                if (sig.RetType.IsByRef || sig.RetType.IsPointer || sig.RetType is FnPtrSig)
                    return false;
                foreach (var param in sig.Params) {
                    if (param.IsPointer || param is FnPtrSig)
                        return false;
                }
                return true;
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

            static TypeSig AddModifier(TypeSig sig, TypeDef modifierType, bool required) {
                if (modifierType == null || sig == null || MetadataProtectionUtils.IsVoid(sig))
                    return sig;
                return required ? (TypeSig)new CModReqdSig(modifierType, sig) : new CModOptSig(modifierType, sig);
            }

            TypeDef CreatePhantomInterface(ModuleDef module, RandomGenerator random, IMarkerService marker, out MethodDef touchMethod) {
                var iface = new TypeDefUser(MetadataProtectionUtils.UniqueTypeName(module, random), (ITypeDefOrRef)null);
                iface.Attributes = TypeAttributes.Interface | TypeAttributes.Abstract |
                    TypeAttributes.NotPublic | TypeAttributes.AutoLayout | TypeAttributes.AnsiClass |
                    TypeAttributes.BeforeFieldInit;
                iface.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.Covariant,
                    MetadataProtectionUtils.RandomName(random, 2, 4)));
                module.Types.Add(iface);
                marker.Mark(iface, Parent);

                touchMethod = new MethodDefUser(
                    MetadataProtectionUtils.RandomName(random, 3, 6),
                    MethodSig.CreateInstance(module.CorLibTypes.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.Virtual |
                    MethodAttributes.Abstract | MethodAttributes.HideBySig);
                iface.Methods.Add(touchMethod);
                marker.Mark(touchMethod, Parent);
                return iface;
            }

            Tuple<TypeDef, TypeDef> CreateMarkerPair(ModuleDef module, RandomGenerator random, IMarkerService marker, TypeDef iface, MethodDef touchMethod) {
                var structType = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "ValueType"));
                structType.Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed |
                    TypeAttributes.SequentialLayout | TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit;
                module.Types.Add(structType);
                marker.Mark(structType, Parent);

                var classType = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "Object"));
                classType.Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed |
                    TypeAttributes.Class | TypeAttributes.AnsiClass |
                    TypeAttributes.AutoLayout | TypeAttributes.BeforeFieldInit;
                module.Types.Add(classType);
                marker.Mark(classType, Parent);

                structType.Interfaces.Add(new InterfaceImplUser(new TypeSpecUser(
                    new GenericInstSig(new ClassSig(iface), new ClassSig(classType)))));
                classType.Interfaces.Add(new InterfaceImplUser(new TypeSpecUser(
                    new GenericInstSig(new ClassSig(iface), new ValueTypeSig(structType)))));

                AddMarkerTouchMethod(module, structType, touchMethod, marker);
                AddMarkerTouchMethod(module, classType, touchMethod, marker);
                return new Tuple<TypeDef, TypeDef>(structType, classType);
            }

            void AddMarkerTouchMethod(ModuleDef module, TypeDef type, MethodDef touchMethod, IMarkerService marker) {
                var touch = new MethodDefUser(
                    touchMethod.Name,
                    MethodSig.CreateInstance(module.CorLibTypes.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.Final |
                    MethodAttributes.Virtual | MethodAttributes.HideBySig);
                var body = new CilBody();
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                touch.Body = body;
                type.Methods.Add(touch);
                marker.Mark(touch, Parent);
            }

            MethodDef CreateProxy(ModuleDef module, MethodDef target, RandomGenerator random, IMarkerService marker, MethodDef touchMethod, TypeDef phantomInterface, TypeDef modifierType, bool useRequiredModifiers) {
                var sig = target.MethodSig;
                TypeSig retType = AddModifier(sig.RetType, modifierType, useRequiredModifiers);
                var proxyParams = new List<TypeSig>();
                if (!target.IsStatic)
                    proxyParams.Add(AddModifier(new ClassSig(target.DeclaringType), modifierType, useRequiredModifiers));
                foreach (var param in sig.Params)
                    proxyParams.Add(AddModifier(param, modifierType, useRequiredModifiers));

                var proxySig = MethodSig.CreateStaticGeneric(2, retType, proxyParams.ToArray());
                var proxy = new MethodDefUser(
                    MetadataProtectionUtils.UniqueMethodName(target.DeclaringType, random),
                    proxySig,
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);

                var valueParam = new GenericParamUser(0, GenericParamAttributes.NotNullableValueTypeConstraint | GenericParamAttributes.DefaultConstructorConstraint, MetadataProtectionUtils.RandomName(random, 2, 4));
                valueParam.GenericParamConstraints.Add(new GenericParamConstraintUser(module.CorLibTypes.GetTypeRef("System", "ValueType")));
                valueParam.GenericParamConstraints.Add(new GenericParamConstraintUser(new TypeSpecUser(
                    new GenericInstSig(new ClassSig(phantomInterface), new GenericMVar(1)))));
                proxy.GenericParameters.Add(valueParam);

                var refParam = new GenericParamUser(1, GenericParamAttributes.ReferenceTypeConstraint, MetadataProtectionUtils.RandomName(random, 2, 4));
                refParam.GenericParamConstraints.Add(new GenericParamConstraintUser(new TypeSpecUser(
                    new GenericInstSig(new ClassSig(phantomInterface), new GenericMVar(0)))));
                proxy.GenericParameters.Add(refParam);

                var body = new CilBody();
                body.InitLocals = true;
                var local = new Local(new GenericMVar(0));
                body.Variables.Add(local);

                var genericTypeSpec = new TypeSpecUser(new GenericMVar(0));
                body.Instructions.Add(Instruction.Create(OpCodes.Ldloca, local));
                body.Instructions.Add(Instruction.Create(OpCodes.Initobj, genericTypeSpec));
                body.Instructions.Add(Instruction.Create(OpCodes.Ldloca, local));
                body.Instructions.Add(Instruction.Create(OpCodes.Constrained, genericTypeSpec));
                var phantomInst = new TypeSpecUser(new GenericInstSig(new ClassSig(phantomInterface), new GenericMVar(1)));
                body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, new MemberRefUser(module, touchMethod.Name, touchMethod.MethodSig.Clone(), phantomInst)));

                for (int i = 0; i < proxy.Parameters.Count; i++)
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, proxy.Parameters[i]));

                body.Instructions.Add(Instruction.Create(target.IsStatic ? OpCodes.Call : OpCodes.Callvirt, target));
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                proxy.Body = body;

                target.DeclaringType.Methods.Add(proxy);
                marker.Mark(proxy, Parent);
                return proxy;
            }
        }
    }
}
