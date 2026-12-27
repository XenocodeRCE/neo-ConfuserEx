using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class MemberCollisionProtection : Protection {
        public const string _Id = "member collision";
        public const string _FullId = "BahNahNah.MemberCollision";

        public override string Name => "Member-Kind Collision Protection";
        public override string Description => "Renames fields, methods, properties, events and nested types to overlapping short names.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new MemberCollisionPhase(this));
        }

        class MemberCollisionPhase : ProtectionPhase {
            public MemberCollisionPhase(MemberCollisionProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Types;
            public override string Name => "Member-kind collision generation";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxTypes = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxTypes", 128);
                if (maxTypes <= 0)
                    return;

                int processed = 0;
                foreach (var type in parameters.Targets.OfType<TypeDef>().OrderBy(t => t.MDToken.Raw)) {
                    if (processed >= maxTypes)
                        break;
                    if (!CanProcessType(type))
                        continue;

                    string collisionName = null;
                    for (int attempt = 0; attempt < 16; attempt++) {
                        string candidate = MetadataProtectionUtils.RandomName(random, 1, 2);
                        if (!HasMemberKindCollision(type, candidate)) {
                            collisionName = candidate;
                            break;
                        }
                    }
                    if (collisionName == null)
                        continue;
                    ProcessType(type, collisionName, marker);
                    processed++;
                }
            }

            static bool CanProcessType(TypeDef type) {
                if (type == null || type.Module == null || type.DeclaringType != null || type.IsGlobalModuleType)
                    return false;
                if (type.IsInterface || type.IsEnum || type.IsDelegate)
                    return false;
                if (type.Interfaces.Count > 0)
                    return false;
                if (MetadataProtectionUtils.IsVisibleOutsideAssembly(type))
                    return false;
                if (type.HasAttribute("System.Reflection.ObfuscationAttribute") ||
                    MetadataProtectionUtils.IsCompilerGenerated(type))
                    return false;
                return true;
            }

            static bool HasMemberKindCollision(TypeDef type, string collisionName) {
                return type.Fields.Any(f => f.Name == collisionName) ||
                    type.Properties.Any(p => p.Name == collisionName) ||
                    type.Events.Any(e => e.Name == collisionName) ||
                    type.NestedTypes.Any(n => n.Name == collisionName) ||
                    type.Methods.Any(m => m.Name == collisionName && m.MethodSig != null &&
                        MetadataProtectionUtils.MethodSignatureKey(m.MethodSig) ==
                        MetadataProtectionUtils.MethodSignatureKey(MethodSig.CreateStatic(type.Module.CorLibTypes.Void)));
            }

            void ProcessType(TypeDef type, string collisionName, IMarkerService marker) {
                EnsureField(type, collisionName, marker);
                EnsureMethod(type, collisionName, marker);
                EnsureProperty(type, collisionName, marker);
                EnsureEvent(type, collisionName, marker);
                EnsureNestedType(type, collisionName, marker);
            }

            void EnsureField(TypeDef type, string collisionName, IMarkerService marker) {
                if (type.Fields.Any(f => f.Name == collisionName))
                    return;

                var decoy = new FieldDefUser(
                    collisionName,
                    new FieldSig(type.Module.CorLibTypes.Int32),
                    FieldAttributes.Private | FieldAttributes.Static);
                type.Fields.Add(decoy);
                marker.Mark(decoy, Parent);
            }

            void EnsureMethod(TypeDef type, string collisionName, IMarkerService marker) {
                if (type.Methods.Any(m => m.Name == collisionName &&
                    m.MethodSig != null &&
                    MetadataProtectionUtils.MethodSignatureKey(m.MethodSig) ==
                    MetadataProtectionUtils.MethodSignatureKey(MethodSig.CreateStatic(type.Module.CorLibTypes.Void))))
                    return;

                var decoy = new MethodDefUser(
                    collisionName,
                    MethodSig.CreateStatic(type.Module.CorLibTypes.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig);
                var body = new CilBody();
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                decoy.Body = body;
                type.Methods.Add(decoy);
                marker.Mark(decoy, Parent);
            }

            void EnsureProperty(TypeDef type, string collisionName, IMarkerService marker) {
                if (type.Properties.Any(p => p.Name == collisionName))
                    return;

                var getterName = "get_" + collisionName;
                var setterName = "set_" + collisionName;
                if (type.Methods.Any(m => m.Name == getterName || m.Name == setterName))
                    return;

                var getter = new MethodDefUser(
                    getterName,
                    MethodSig.CreateStatic(type.Module.CorLibTypes.Int32),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.SpecialName);
                var getterBody = new CilBody();
                getterBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
                getterBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                getter.Body = getterBody;
                type.Methods.Add(getter);
                marker.Mark(getter, Parent);

                var setter = new MethodDefUser(
                    setterName,
                    MethodSig.CreateStatic(type.Module.CorLibTypes.Void, type.Module.CorLibTypes.Int32),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.SpecialName);
                var setterBody = new CilBody();
                setterBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                setter.Body = setterBody;
                type.Methods.Add(setter);
                marker.Mark(setter, Parent);

                var property = new PropertyDefUser(
                    collisionName,
                    PropertySig.CreateStatic(type.Module.CorLibTypes.Int32),
                    (PropertyAttributes)0);
                property.GetMethod = getter;
                property.SetMethod = setter;
                type.Properties.Add(property);
                marker.Mark(property, Parent);
            }

            void EnsureEvent(TypeDef type, string collisionName, IMarkerService marker) {
                if (type.Events.Any(e => e.Name == collisionName))
                    return;

                var eventType = type.Module.CorLibTypes.GetTypeRef("System", "Action");
                if (eventType == null)
                    return;

                var addName = "add_" + collisionName;
                var removeName = "remove_" + collisionName;
                if (type.Methods.Any(m => m.Name == addName || m.Name == removeName))
                    return;

                var add = CreateEventAccessor(type, addName, eventType);
                var remove = CreateEventAccessor(type, removeName, eventType);
                type.Methods.Add(add);
                type.Methods.Add(remove);
                marker.Mark(add, Parent);
                marker.Mark(remove, Parent);

                var evt = new EventDefUser(collisionName, eventType, (EventAttributes)0);
                evt.AddMethod = add;
                evt.RemoveMethod = remove;
                type.Events.Add(evt);
                marker.Mark(evt, Parent);
            }

            static MethodDefUser CreateEventAccessor(TypeDef type, string name, ITypeDefOrRef eventType) {
                var method = new MethodDefUser(
                    name,
                    MethodSig.CreateStatic(type.Module.CorLibTypes.Void, eventType.ToTypeSig()),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.SpecialName);
                var body = new CilBody();
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                method.Body = body;
                return method;
            }

            void EnsureNestedType(TypeDef type, string collisionName, IMarkerService marker) {
                if (type.NestedTypes.Any(n => n.Name == collisionName))
                    return;

                var nested = new TypeDefUser(collisionName, type.Module.CorLibTypes.GetTypeRef("System", "Object"));
                nested.Attributes = TypeAttributes.NestedPrivate | TypeAttributes.Sealed |
                    TypeAttributes.Class | TypeAttributes.AnsiClass | TypeAttributes.AutoLayout |
                    TypeAttributes.BeforeFieldInit;
                type.NestedTypes.Add(nested);
                marker.Mark(nested, Parent);
            }
        }
    }
}
