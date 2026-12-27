using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class EcmaMetadataTrapsProtection : Protection {
        public const string _Id = "ecma metadata traps";
        public const string _FullId = "BahNahNah.EcmaMetadataTraps";

        public override string Name => "ECMA metadata traps";
        public override string Description => "Injects warning-only ECMA metadata patterns: duplicate InterfaceImpl/MemberRef rows, Other/Fire MethodSemantics and a vararg MemberRef with a MethodDef parent.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.OptimizeMethods, new EcmaMetadataTrapsPhase(this));
        }

        class EcmaMetadataTrapsPhase : ProtectionPhase {
            public EcmaMetadataTrapsPhase(EcmaMetadataTrapsProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Modules;
            public override string Name => "ECMA warning-only metadata traps";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxDuplicateInterfaces = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxDuplicateInterfaces", 8);
                int maxDuplicateMemberRefs = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxDuplicateMemberRefs", 8);

                foreach (ModuleDef module in parameters.Targets.OfType<ModuleDef>()) {
                    if (module == null)
                        continue;
                    if (maxDuplicateInterfaces > 0)
                        DuplicateInterfaces(context, module, maxDuplicateInterfaces);
                    if (maxDuplicateMemberRefs > 0)
                        DuplicateMemberRefs(module, maxDuplicateMemberRefs, random, marker);
                    CreateSemanticAndVarargTraps(module, random, marker);
                }
            }

            void DuplicateInterfaces(ConfuserContext context, ModuleDef module, int max) {
                int added = 0;
                foreach (var type in module.GetTypes().OrderBy(t => t.MDToken.Raw)) {
                    if (added >= max)
                        break;
                    if (!MetadataProtectionUtils.IsTargeted(context, Parent, type))
                        continue;
                    if (type.IsInterface || type.Interfaces.Count == 0)
                        continue;
                    var existing = type.Interfaces.ToList();
                    foreach (var iface in existing) {
                        if (added >= max)
                            break;
                        type.Interfaces.Add(new InterfaceImplUser(iface.Interface));
                        added++;
                    }
                }
            }

            void DuplicateMemberRefs(ModuleDef module, int max, RandomGenerator random, IMarkerService marker) {
                var corLib = module.CorLibTypes;
                MemberRef prototype = FindDuplicateMemberRefPrototype(module);
                ITypeDefOrRef parent;
                UTF8String name;
                MethodSig signature;
                if (prototype != null) {
                    parent = prototype.DeclaringType;
                    name = prototype.Name;
                    signature = prototype.MethodSig;
                }
                else {
                    parent = corLib.GetTypeRef("System", "Object");
                    name = "ToString";
                    signature = MethodSig.CreateInstance(new ClassSig(corLib.GetTypeRef("System", "String")));
                }
                int pairs = Math.Max(1, max / 2);
                var body = new CilBody();
                for (int i = 0; i < pairs; i++) {
                    var mr1 = new MemberRefUser(module, name, signature.Clone(), parent);
                    var mr2 = new MemberRefUser(module, name, signature.Clone(), parent);
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                    body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, mr1));
                    body.Instructions.Add(Instruction.Create(OpCodes.Pop));
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                    body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, mr2));
                    body.Instructions.Add(Instruction.Create(OpCodes.Pop));
                }
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));

                var trapType = CreateTrapType(module, random, marker);
                var method = new MethodDefUser(
                    MetadataProtectionUtils.RandomName(random, 3, 7),
                    MethodSig.CreateStatic(corLib.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig);
                method.Body = body;
                trapType.Methods.Add(method);
                marker.Mark(method, Parent);
            }

            static MemberRef FindDuplicateMemberRefPrototype(ModuleDef module) {
                foreach (var type in module.GetTypes()) {
                    foreach (var method in type.Methods) {
                        if (!method.HasBody || method.Body == null)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            var memberRef = instruction.Operand as MemberRef;
                            if (memberRef == null || memberRef.DeclaringType == null || memberRef.MethodSig == null)
                                continue;
                            if (!memberRef.MethodSig.HasThis || memberRef.MethodSig.Params.Count != 0)
                                continue;
                            if (memberRef.MethodSig.CallingConvention != CallingConvention.Default)
                                continue;
                            return memberRef;
                        }
                    }
                }
                return null;
            }

            TypeDef CreateTrapType(ModuleDef module, RandomGenerator random, IMarkerService marker) {
                var type = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "Object"));
                type.Attributes =
                    TypeAttributes.NotPublic |
                    TypeAttributes.AutoLayout |
                    TypeAttributes.Class |
                    TypeAttributes.AnsiClass |
                    TypeAttributes.Sealed |
                    TypeAttributes.BeforeFieldInit;
                module.Types.Add(type);
                marker.Mark(type, Parent);
                return type;
            }

            void CreateSemanticAndVarargTraps(ModuleDef module, RandomGenerator random, IMarkerService marker) {
                var corLib = module.CorLibTypes;
                var trapType = CreateTrapType(module, random, marker);

                var getter = CreateMethod(module, corLib.Int32, "get_" + MetadataProtectionUtils.RandomName(random, 3, 6), null);
                var other = CreateMethod(module, corLib.Void, MetadataProtectionUtils.RandomName(random, 3, 6), null);
                trapType.Methods.Add(getter);
                trapType.Methods.Add(other);
                marker.Mark(getter, Parent);
                marker.Mark(other, Parent);

                var property = new PropertyDefUser(
                    MetadataProtectionUtils.RandomName(random, 3, 6),
                    PropertySig.CreateStatic(corLib.Int32));
                property.GetMethod = getter;
                property.OtherMethods.Add(other);
                trapType.Properties.Add(property);
                marker.Mark(property, Parent);

                var eventHandlerRef = corLib.GetTypeRef("System", "EventHandler");
                var addMethod = CreateMethod(module, corLib.Void, MetadataProtectionUtils.RandomName(random, 3, 6),
                    new[] { new ClassSig(eventHandlerRef) });
                var removeMethod = CreateMethod(module, corLib.Void, MetadataProtectionUtils.RandomName(random, 3, 6),
                    new[] { new ClassSig(eventHandlerRef) });
                var fireMethod = CreateMethod(module, corLib.String, MetadataProtectionUtils.RandomName(random, 3, 6), null);
                var otherEventMethod = CreateMethod(module, corLib.Void, MetadataProtectionUtils.RandomName(random, 3, 6), null);
                trapType.Methods.Add(addMethod);
                trapType.Methods.Add(removeMethod);
                trapType.Methods.Add(fireMethod);
                trapType.Methods.Add(otherEventMethod);
                marker.Mark(addMethod, Parent);
                marker.Mark(removeMethod, Parent);
                marker.Mark(fireMethod, Parent);
                marker.Mark(otherEventMethod, Parent);

                var evt = new EventDefUser(MetadataProtectionUtils.RandomName(random, 3, 6), eventHandlerRef);
                evt.AddMethod = addMethod;
                evt.RemoveMethod = removeMethod;
                evt.InvokeMethod = fireMethod;
                evt.OtherMethods.Add(otherEventMethod);
                trapType.Events.Add(evt);
                marker.Mark(evt, Parent);

                var varargSig = new MethodSig(
                    CallingConvention.VarArg,
                    0,
                    corLib.Void,
                    new List<TypeSig> { corLib.Int32 },
                    null);
                var varargTarget = new MethodDefUser(
                    MetadataProtectionUtils.RandomName(random, 3, 6),
                    varargSig,
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig);
                var varargBody = new CilBody();
                varargBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                varargTarget.Body = varargBody;
                trapType.Methods.Add(varargTarget);
                marker.Mark(varargTarget, Parent);

                var varargRef = new MemberRefUser(module, varargTarget.Name, varargSig.Clone(), varargTarget);
                var varargCaller = CreateMethod(module, corLib.Void, MetadataProtectionUtils.RandomName(random, 3, 6), null);
                var callerBody = new CilBody();
                callerBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
                callerBody.Instructions.Add(Instruction.Create(OpCodes.Call, varargRef));
                callerBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                varargCaller.Body = callerBody;
                trapType.Methods.Add(varargCaller);
                marker.Mark(varargCaller, Parent);
            }

            static MethodDef CreateMethod(ModuleDef module, TypeSig retType, string name, TypeSig[] paramTypes) {
                var sig = paramTypes == null
                    ? MethodSig.CreateStatic(retType)
                    : MethodSig.CreateStatic(retType, paramTypes);
                var method = new MethodDefUser(
                    name,
                    sig,
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig);
                var body = new CilBody();
                if (!MetadataProtectionUtils.IsVoid(retType)) {
                    if (retType.ElementType == ElementType.String)
                        body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                    else
                        body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
                }
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                method.Body = body;
                return method;
            }
        }
    }
}
