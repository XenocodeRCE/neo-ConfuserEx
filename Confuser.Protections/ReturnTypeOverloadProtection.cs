using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class ReturnTypeOverloadProtection : Protection {
        public const string _Id = "returntype overload";
        public const string _FullId = "BahNahNah.ReturnTypeOverload";

        public override string Name => "Return-Type Overload Protection";
        public override string Description => "Adds metadata-valid method overloads that differ only by return type.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new ReturnTypeOverloadPhase(this));
        }

        class ReturnTypeOverloadPhase : ProtectionPhase {
            public ReturnTypeOverloadPhase(ReturnTypeOverloadProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "Return-type overload generation";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxDecoys = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxDecoys", 64);
                if (maxDecoys <= 0)
                    return;
                bool useCustomModifiers = MetadataProtectionUtils.GetBoolParameter(context, parameters, "customModifiers", true);

                var methods = parameters.Targets.OfType<MethodDef>()
                    .OrderBy(m => m.MDToken.Raw)
                    .ToList();
                var signatureKeys = new Dictionary<TypeDef, HashSet<string>>();
                var modifierTypes = new Dictionary<ModuleDef, TypeDef>();
                int generated = 0;

                foreach (var method in methods) {
                    if (generated >= maxDecoys)
                        break;
                    if (!CanAddReturnOverload(method))
                        continue;

                    HashSet<string> keys;
                    if (!signatureKeys.TryGetValue(method.DeclaringType, out keys)) {
                        keys = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var existing in method.DeclaringType.Methods) {
                            if (existing.MethodSig != null)
                                keys.Add(existing.Name + "|" + MetadataProtectionUtils.MethodSignatureKey(existing.MethodSig));
                        }
                        signatureKeys[method.DeclaringType] = keys;
                    }

                    TypeSig decoyReturn = GetDecoyReturnType(method);
                    if (decoyReturn == null)
                        continue;

                    var decoySig = method.MethodSig.Clone();
                    if (useCustomModifiers) {
                        var modifierType = GetModifierType(method.Module, modifierTypes, random, marker);
                        if (modifierType != null)
                            decoyReturn = new CModOptSig(modifierType, decoyReturn);
                    }
                    decoySig.RetType = decoyReturn;
                    string key = method.Name + "|" + MetadataProtectionUtils.MethodSignatureKey(decoySig);
                    if (keys.Contains(key))
                        continue;

                    var decoy = new MethodDefUser(
                        method.Name,
                        decoySig,
                        MethodImplAttributes.IL | MethodImplAttributes.Managed,
                        MethodAttributes.Private | MethodAttributes.HideBySig | (method.IsStatic ? MethodAttributes.Static : 0));

                    var body = new CilBody();
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                    body.Instructions.Add(Instruction.Create(OpCodes.Throw));
                    decoy.Body = body;
                    method.DeclaringType.Methods.Add(decoy);
                    marker.Mark(decoy, Parent);
                    keys.Add(key);
                    generated++;
                }
            }

            static bool CanAddReturnOverload(MethodDef method) {
                if (method == null || method.Module == null || method.DeclaringType == null)
                    return false;
                if (method.MethodSig == null || method.MethodSig.GenParamCount != 0)
                    return false;
                if (method.DeclaringType.HasGenericParameters || method.DeclaringType.IsNested ||
                    method.DeclaringType.IsGlobalModuleType)
                    return false;
                if (method.DeclaringType.IsInterface || method.DeclaringType.IsEnum ||
                    method.DeclaringType.IsDelegate || method.DeclaringType.IsValueType)
                    return false;
                if (MetadataProtectionUtils.IsVisibleOutsideAssembly(method.DeclaringType))
                    return false;
                if (method.DeclaringType.HasAttribute("System.Reflection.ObfuscationAttribute"))
                    return false;
                if (method.IsConstructor || method.IsSpecialName || method.IsAbstract || method.IsVirtual || method.HasOverrides)
                    return false;
                if (method.HasGenericParameters || !method.HasBody || method.IsPinvokeImpl || !method.IsManaged)
                    return false;
                if (method.MethodSig.RetType.IsByRef || method.MethodSig.RetType.IsPointer || method.MethodSig.RetType is FnPtrSig)
                    return false;
                if (method.Name.String.StartsWith("<", StringComparison.Ordinal))
                    return false;
                return true;
            }

            static TypeSig GetDecoyReturnType(MethodDef method) {
                var corLib = method.Module.CorLibTypes;
                string current = method.ReturnType == null ? string.Empty : method.ReturnType.FullName;
                if (current == corLib.Object.FullName)
                    return corLib.String;
                return corLib.Object;
            }

            TypeDef GetModifierType(ModuleDef module, IDictionary<ModuleDef, TypeDef> cache, RandomGenerator random, IMarkerService marker) {
                TypeDef type;
                if (cache.TryGetValue(module, out type))
                    return type;

                type = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "Object"));
                type.Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed |
                    TypeAttributes.Class | TypeAttributes.AnsiClass |
                    TypeAttributes.AutoLayout | TypeAttributes.BeforeFieldInit;
                module.Types.Add(type);
                marker.Mark(type, Parent);
                cache[module] = type;
                return type;
            }
        }
    }
}
