using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    [BeforeProtection("Ki.ControlFlow")]
    internal class ModifierOverloadProtection : Protection {
        public const string _Id = "modifier overloads";
        public const string _FullId = "BahNahNah.ModifierOverloads";

        public override string Name => "Custom-modifier overloads";
        public override string Description => "Creates methods and fields distinguished only by modopt/modreq signatures and rewires direct references.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.OptimizeMethods, new ModifierOverloadPhase(this));
        }

        class ModifierOverloadPhase : ProtectionPhase {
            public ModifierOverloadPhase(ModifierOverloadProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Modules;
            public override string Name => "Custom-modifier overloads";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxMethods = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxMethods", 64);
                int maxFields = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxFields", 64);
                bool useRequired = MetadataProtectionUtils.GetBoolParameter(context, parameters, "useRequiredModifiers", false);
                if (maxMethods <= 0 && maxFields <= 0)
                    return;

                foreach (ModuleDef module in parameters.Targets.OfType<ModuleDef>()) {
                    if (module == null)
                        continue;
                    var modifierType = CreateModifierType(module, random, marker);
                    var stringLiterals = CollectStringLiterals(module);
                    var metadataRefs = CollectMetadataReferences(module);

                    if (maxFields > 0)
                        CreateFieldShadows(context, module, modifierType, marker, stringLiterals, metadataRefs, maxFields, useRequired);
                    if (maxMethods > 0)
                        CreateMethodShadows(context, module, modifierType, marker, stringLiterals, maxMethods, useRequired);
                }
            }

            TypeDef CreateModifierType(ModuleDef module, RandomGenerator random, IMarkerService marker) {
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

            static HashSet<string> CollectStringLiterals(ModuleDef module) {
                var result = new HashSet<string>(StringComparer.Ordinal);
                foreach (var type in module.GetTypes()) {
                    foreach (var method in type.Methods) {
                        if (!method.HasBody || method.Body == null)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            if (instruction.OpCode.Code == Code.Ldstr && instruction.Operand != null)
                                result.Add(instruction.Operand.ToString());
                        }
                    }
                }
                return result;
            }

            static HashSet<string> CollectMetadataReferences(ModuleDef module) {
                var result = new HashSet<string>(StringComparer.Ordinal);
                foreach (var type in module.GetTypes()) {
                    foreach (var method in type.Methods) {
                        if (!method.HasBody || method.Body == null)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            var memberRef = instruction.Operand as MemberRef;
                            if (memberRef == null)
                                continue;
                            result.Add(MemberKey(memberRef.DeclaringType, memberRef.Name));
                        }
                    }
                }
                return result;
            }

            static HashSet<FieldDef> CollectFieldHandleReferences(ModuleDef module) {
                var result = new HashSet<FieldDef>();
                foreach (var type in module.GetTypes()) {
                    foreach (var method in type.Methods) {
                        if (!method.HasBody || method.Body == null)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            if (instruction.OpCode.Code != Code.Ldtoken)
                                continue;
                            var field = instruction.Operand as FieldDef;
                            if (field != null)
                                result.Add(field);
                        }
                    }
                }
                return result;
            }

            static string MemberKey(ITypeDefOrRef type, UTF8String name) {
                return (type == null ? string.Empty : type.FullName) + "::" + name;
            }

            void CreateFieldShadows(ConfuserContext context, ModuleDef module, TypeDef modifierType, IMarkerService marker,
                HashSet<string> stringLiterals, HashSet<string> metadataRefs, int maxFields, bool useRequired) {
                var handleFields = CollectFieldHandleReferences(module);
                var map = new Dictionary<FieldDef, FieldDef>();
                var selected = new List<FieldDef>();

                foreach (var type in module.GetTypes().OrderBy(t => t.MDToken.Raw)) {
                    if (!MetadataProtectionUtils.IsTargeted(context, Parent, type))
                        continue;
                    if (type.IsGlobalModuleType || type.IsValueType || type.HasGenericParameters ||
                        type.IsInterface || type.CustomAttributes.Count != 0)
                        continue;
                    foreach (var field in type.Fields.OrderBy(f => f.MDToken.Raw)) {
                        if (selected.Count >= maxFields)
                            break;
                        if (!MetadataProtectionUtils.IsTargeted(context, Parent, field))
                            continue;
                        if (field.IsLiteral || field.IsStatic && field.HasFieldRVA)
                            continue;
                        if ((field.Attributes & FieldAttributes.HasFieldMarshal) != 0 || field.Constant != null)
                            continue;
                        if (field.FieldType == null || field.FieldType.IsByRef || field.FieldType.IsPointer ||
                            field.FieldType is FnPtrSig || field.FieldType is ModifierSig)
                            continue;
                        if (field.FieldType.ContainsGenericParameter)
                            continue;
                        if (handleFields.Contains(field))
                            continue;
                        if (stringLiterals.Contains(field.Name.ToString()))
                            continue;
                        if (metadataRefs.Contains(MemberKey(type, field.Name)))
                            continue;
                        selected.Add(field);
                    }
                    if (selected.Count >= maxFields)
                        break;
                }

                foreach (var field in selected) {
                    var shadow = new FieldDefUser(
                        field.Name,
                        new FieldSig(AddModifier(field.FieldType, modifierType, useRequired)),
                        field.Attributes);
                    field.DeclaringType.Fields.Add(shadow);
                    marker.Mark(shadow, Parent);
                    map[field] = shadow;
                }
                if (map.Count == 0)
                    return;

                foreach (var type in module.GetTypes()) {
                    if (!MetadataProtectionUtils.IsTargeted(context, Parent, type))
                        continue;
                    foreach (var method in type.Methods) {
                        if (!MetadataProtectionUtils.IsTargeted(context, Parent, method))
                            continue;
                        if (!method.HasBody || method.Body == null)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            FieldDef shadow;
                            var field = instruction.Operand as FieldDef;
                            if (field != null && map.TryGetValue(field, out shadow))
                                instruction.Operand = shadow;
                        }
                    }
                }
            }

            void CreateMethodShadows(ConfuserContext context, ModuleDef module, TypeDef modifierType, IMarkerService marker,
                HashSet<string> stringLiterals, int maxMethods, bool useRequired) {
                var map = new Dictionary<MethodDef, MethodDef>();
                var selected = new List<MethodDef>();

                foreach (var type in module.GetTypes().OrderBy(t => t.MDToken.Raw)) {
                    if (!MetadataProtectionUtils.IsTargeted(context, Parent, type))
                        continue;
                    if (type.IsGlobalModuleType || type.IsValueType || type.HasGenericParameters ||
                        type.IsInterface || type.CustomAttributes.Count != 0 || type.IsDelegate)
                        continue;
                    foreach (var method in type.Methods.OrderBy(m => m.MDToken.Raw)) {
                        if (selected.Count >= maxMethods)
                            break;
                        if (!MetadataProtectionUtils.IsTargeted(context, Parent, method))
                            continue;
                        if (!CanShadowMethod(method, stringLiterals))
                            continue;
                        selected.Add(method);
                    }
                    if (selected.Count >= maxMethods)
                        break;
                }

                foreach (var method in selected) {
                    var shadow = CreateShadowMethod(module, method, modifierType, marker, useRequired);
                    method.DeclaringType.Methods.Add(shadow);
                    marker.Mark(shadow, Parent);
                    map[method] = shadow;
                }
                if (map.Count == 0)
                    return;

                var shadowSet = new HashSet<MethodDef>(map.Values);
                foreach (var type in module.GetTypes()) {
                    if (!MetadataProtectionUtils.IsTargeted(context, Parent, type))
                        continue;
                    foreach (var method in type.Methods) {
                        if (!MetadataProtectionUtils.IsTargeted(context, Parent, method))
                            continue;
                        if (shadowSet.Contains(method) || !method.HasBody || method.Body == null)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            if (instruction.OpCode.Code != Code.Call && instruction.OpCode.Code != Code.Callvirt)
                                continue;
                            var target = instruction.Operand as MethodDef;
                            MethodDef shadow;
                            if (target != null && map.TryGetValue(target, out shadow))
                                instruction.Operand = shadow;
                        }
                    }
                }
            }

            static bool CanShadowMethod(MethodDef method, HashSet<string> stringLiterals) {
                if (method == null || method.DeclaringType == null)
                    return false;
                if (method.IsConstructor || method.IsSpecialName || method.IsVirtual || method.IsAbstract)
                    return false;
                if (method.IsPinvokeImpl || method.HasOverrides || method.HasGenericParameters)
                    return false;
                if (!method.IsIL || !method.IsManaged || !method.HasBody || method.Body == null)
                    return false;
                if (method.Module != null && method.Module.EntryPoint == method)
                    return false;
                if (method.MethodSig == null || method.MethodSig.ParamsAfterSentinel != null)
                    return false;
                if (method.MethodSig.GenParamCount != 0)
                    return false;
                if (stringLiterals.Contains(method.Name.ToString()))
                    return false;
                var sig = method.MethodSig;
                if (sig.RetType == null)
                    return false;
                if (!IsModifiableType(sig.RetType))
                    return false;
                foreach (var param in sig.Params) {
                    if (!IsModifiableType(param))
                        return false;
                }
                if (MetadataProtectionUtils.IsVoid(sig.RetType) && sig.Params.Count == 0)
                    return false;
                return true;
            }

            static bool IsModifiableType(TypeSig sig) {
                if (sig == null)
                    return false;
                if (sig.IsByRef || sig.IsPointer || sig is FnPtrSig || sig is ModifierSig || sig is GenericSig)
                    return false;
                if (sig.ContainsGenericParameter)
                    return false;
                if (sig is ByRefSig || sig is PtrSig || sig is PinnedSig)
                    return false;
                return true;
            }

            static MethodDef CreateShadowMethod(ModuleDef module, MethodDef method, TypeDef modifierType,
                IMarkerService marker, bool useRequired) {
                var sourceSig = method.MethodSig;
                var retType = MetadataProtectionUtils.IsVoid(sourceSig.RetType)
                    ? sourceSig.RetType
                    : AddModifier(sourceSig.RetType, modifierType, useRequired);
                var parameters = new List<TypeSig>();
                foreach (var param in sourceSig.Params)
                    parameters.Add(AddModifier(param, modifierType, useRequired));
                var shadowSig = new MethodSig(
                    sourceSig.CallingConvention,
                    0,
                    retType,
                    parameters,
                    null);
                var access = method.Attributes & MethodAttributes.MemberAccessMask;
                if (access == 0)
                    access = MethodAttributes.Private;
                var shadow = new MethodDefUser(
                    method.Name,
                    shadowSig,
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    access | (method.IsStatic ? MethodAttributes.Static : 0) | MethodAttributes.HideBySig);

                var body = new CilBody();
                body.InitLocals = false;
                if (!method.IsStatic)
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
                int baseIndex = method.IsStatic ? 0 : 1;
                for (int i = 0; i < sourceSig.Params.Count; i++)
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, shadow.Parameters[baseIndex + i]));
                body.Instructions.Add(Instruction.Create(OpCodes.Call, method));
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                shadow.Body = body;
                return shadow;
            }

            static TypeSig AddModifier(TypeSig sig, TypeDef modifierType, bool required) {
                if (sig == null || MetadataProtectionUtils.IsVoid(sig))
                    return sig;
                return required
                    ? (TypeSig)new CModReqdSig(modifierType, sig)
                    : new CModOptSig(modifierType, sig);
            }
        }
    }
}
