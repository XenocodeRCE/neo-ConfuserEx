using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    // ECMA-335 II.22.37 requires every runtime type to have a TypeDef, so the closest
    // one-way equivalent to renaming is consolidating whole TypeDefs into surviving ones.
    [BeforeProtection("BahNahNah.typescramble")]
    internal class TypeErasureProtection : Protection {
        public const string _Id = "type erasure";
        public const string _FullId = "BahNahNah.TypeErasure";

        public override string Name => "Type Erasure";
        public override string Description => "Erases eligible type definitions into a synthetic static root or closed instantiations of a shared generic template.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.Inspection, new TypeErasurePhase(this));
        }

        class TypeErasurePhase : ProtectionPhase {
            public TypeErasurePhase(TypeErasureProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Modules;
            public override string Name => "One-way type erasure";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxTypes = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxTypes", 128);
                if (maxTypes <= 0)
                    return;

                foreach (ModuleDef module in parameters.Targets.OfType<ModuleDef>()) {
                    var candidates = module.Types
                        .Where(t => CanErase(t))
                        .OrderBy(t => t.MDToken.Raw)
                        .Take(maxTypes)
                        .ToList();
                    if (candidates.Count > 0) {
                        var targetSet = new HashSet<TypeDef>(candidates);
                        var unsupported = FindUnsupportedReferences(module, targetSet);
                        candidates = candidates.Where(t => !unsupported.Contains(t)).ToList();
                    }
                    if (candidates.Count > 0) {
                        bool beforeFieldInit = candidates.All(t => t.IsBeforeFieldInit);
                        var canonical = new TypeDefUser(string.Empty, MetadataProtectionUtils.UniqueTypeName(module, random));
                        canonical.BaseType = module.CorLibTypes.GetTypeRef("System", "Object");
                        canonical.Attributes =
                            TypeAttributes.NotPublic |
                            TypeAttributes.AutoLayout |
                            TypeAttributes.Class |
                            TypeAttributes.AnsiClass |
                            TypeAttributes.Abstract |
                            TypeAttributes.Sealed |
                            (beforeFieldInit ? TypeAttributes.BeforeFieldInit : 0);
                        module.Types.Add(canonical);
                        marker.Mark(canonical, Parent);

                        var cctors = new List<MethodDef>();
                        foreach (var type in candidates) {
                            foreach (var field in type.Fields.ToList()) {
                                field.Name = UniqueFieldName(canonical, random);
                                field.DeclaringType = canonical;
                            }

                            foreach (var method in type.Methods.ToList()) {
                                if (method.Name == ".cctor") {
                                    cctors.Add(method);
                                    continue;
                                }
                                method.Name = UniqueMethodName(canonical, random);
                                method.DeclaringType = canonical;
                            }

                            foreach (var nested in type.NestedTypes.ToList()) {
                                nested.DeclaringType = canonical;
                                RenameNestedTree(nested, random);
                            }
                        }

                        MergeConstructors(canonical, cctors, marker, module, Parent);

                        foreach (var type in candidates)
                            module.Types.Remove(type);

                        var targetSet = new HashSet<TypeDef>(candidates);
                        RewriteTypeOperands(module, targetSet, canonical);
                    }

                    TemplateTypeErasure.Apply(module, random, marker, Parent);
                }
            }

            static bool CanErase(TypeDef type) {
                if (type == null || type.Module == null)
                    return false;
                if (type.IsNested || type.DeclaringType != null || type.IsGlobalModuleType)
                    return false;
                if (!type.IsAbstract || !type.IsSealed)
                    return false;
                if (type.IsInterface || type.IsEnum || type.IsValueType || type.IsDelegate)
                    return false;
                if (type.GenericParameters.Count != 0)
                    return false;
                if (type.CustomAttributes.Count != 0)
                    return false;
                if (type.Interfaces.Count != 0 || type.Properties.Count != 0 || type.Events.Count != 0)
                    return false;
                if (type.BaseType == null || type.BaseType.FullName != "System.Object")
                    return false;
                if (type.ClassLayout != null)
                    return false;
                if (!AreAllNestedCompilerGenerated(type))
                    return false;

                foreach (var field in type.Fields) {
                    if (!field.IsStatic)
                        return false;
                }
                foreach (var method in type.Methods) {
                    if (!method.IsStatic || !method.IsIL || !method.IsManaged)
                        return false;
                    if (method.IsAbstract || method.IsPinvokeImpl || method.HasOverrides)
                        return false;
                    if (method.IsConstructor && method.Name != ".cctor")
                        return false;
                    if (method.Name != ".cctor" && method.IsSpecialName)
                        return false;
                    if (!method.IsAbstract && !method.IsPinvokeImpl && !method.HasBody)
                        return false;
                }
                return true;
            }

            static bool AreAllNestedCompilerGenerated(TypeDef type) {
                foreach (var nested in type.NestedTypes) {
                    if (!MetadataProtectionUtils.IsCompilerGenerated(nested) &&
                        !nested.Name.StartsWith("<", StringComparison.Ordinal))
                        return false;
                    if (!AreAllNestedCompilerGenerated(nested))
                        return false;
                }
                return true;
            }

            static HashSet<TypeDef> FindUnsupportedReferences(ModuleDef module, HashSet<TypeDef> targets) {
                var bad = new HashSet<TypeDef>();

                Action<TypeSig> checkSig = null;
                Action<MethodSig> checkMethodSig = null;
                Action<ITypeDefOrRef> checkTypeRef = null;

                checkTypeRef = tdr => {
                    if (tdr == null)
                        return;
                    if (tdr is TypeDef td) {
                        if (targets.Contains(td))
                            bad.Add(td);
                        return;
                    }
                    if (tdr is TypeRef tr) {
                        TypeDef resolved = null;
                        try {
                            resolved = tr.ResolveTypeDef();
                        }
                        catch {
                        }
                        if (resolved != null && targets.Contains(resolved)) {
                            bad.Add(resolved);
                            return;
                        }
                        foreach (var target in targets) {
                            if (tr.FullName == target.FullName)
                                bad.Add(target);
                        }
                        return;
                    }
                    var ts = tdr as TypeSpec;
                    if (ts != null)
                        checkSig(ts.TypeSig);
                };

                checkSig = sig => {
                    if (sig == null)
                        return;
                    var genericInst = sig as GenericInstSig;
                    if (genericInst != null) {
                        checkTypeRef(genericInst.GenericType.TypeDefOrRef);
                        foreach (var arg in genericInst.GenericArguments)
                            checkSig(arg);
                        return;
                    }
                    var tdrSig = sig as TypeDefOrRefSig;
                    if (tdrSig != null) {
                        checkTypeRef(tdrSig.TypeDefOrRef);
                        return;
                    }
                    var fnPtr = sig as FnPtrSig;
                    if (fnPtr != null) {
                        checkMethodSig(fnPtr.Signature as MethodSig);
                        return;
                    }
                    var nonLeaf = sig as NonLeafSig;
                    if (nonLeaf != null)
                        checkSig(nonLeaf.Next);
                };

                checkMethodSig = sig => {
                    if (sig == null)
                        return;
                    checkSig(sig.RetType);
                    if (sig.Params != null) {
                        foreach (var param in sig.Params)
                            checkSig(param);
                    }
                    if (sig.ParamsAfterSentinel != null) {
                        foreach (var param in sig.ParamsAfterSentinel)
                            checkSig(param);
                    }
                };

                foreach (var type in module.GetTypes()) {
                    checkTypeRef(type.BaseType);
                    foreach (var iface in type.Interfaces)
                        checkTypeRef(iface.Interface);
                    foreach (var gp in type.GenericParameters) {
                        foreach (var constraint in gp.GenericParamConstraints)
                            checkTypeRef(constraint.Constraint);
                    }
                    foreach (var field in type.Fields)
                        checkSig(field.FieldType);
                    foreach (var method in type.Methods) {
                        checkMethodSig(method.MethodSig);
                        foreach (var gp in method.GenericParameters) {
                            foreach (var constraint in gp.GenericParamConstraints)
                                checkTypeRef(constraint.Constraint);
                        }
                        if (!method.HasBody || method.Body == null)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            var operand = instruction.Operand;
                            var opTypeDef = operand as TypeDef;
                            if (opTypeDef != null && targets.Contains(opTypeDef))
                                continue;
                            var opTypeRef = operand as TypeRef;
                            if (opTypeRef != null && MatchesTarget(opTypeRef, targets))
                                continue;
                            var opTypeSpec = operand as TypeSpec;
                            if (opTypeSpec != null) {
                                checkSig(opTypeSpec.TypeSig);
                                continue;
                            }
                            var memberRef = operand as MemberRef;
                            if (memberRef != null) {
                                checkTypeRef(memberRef.DeclaringType);
                                checkMethodSig(memberRef.MethodSig);
                                continue;
                            }
                            var methodSpec = operand as MethodSpec;
                            if (methodSpec != null) {
                                var specMethodRef = methodSpec.Method as MemberRef;
                                if (specMethodRef != null) {
                                    checkTypeRef(specMethodRef.DeclaringType);
                                    checkMethodSig(specMethodRef.MethodSig);
                                }
                                if (methodSpec.GenericInstMethodSig != null) {
                                    foreach (var arg in methodSpec.GenericInstMethodSig.GenericArguments)
                                        checkSig(arg);
                                }
                                continue;
                            }
                        }
                    }
                    foreach (var property in type.Properties) {
                        if (property.PropertySig != null)
                            checkSig(property.PropertySig.RetType);
                    }
                    foreach (var evt in type.Events)
                        checkTypeRef(evt.EventType);
                }

                return bad;
            }

            static bool MatchesTarget(TypeRef typeRef, HashSet<TypeDef> targets) {
                if (typeRef == null)
                    return false;
                TypeDef resolved = null;
                try {
                    resolved = typeRef.ResolveTypeDef();
                }
                catch {
                }
                if (resolved != null && targets.Contains(resolved))
                    return true;
                foreach (var target in targets) {
                    if (typeRef.FullName == target.FullName)
                        return true;
                }
                return false;
            }

            static void RewriteTypeOperands(ModuleDef module, HashSet<TypeDef> targets, TypeDef canonical) {
                foreach (var type in module.GetTypes()) {
                    foreach (var method in type.Methods) {
                        if (!method.HasBody || method.Body == null)
                            continue;
                        foreach (var instruction in method.Body.Instructions) {
                            var typeDef = instruction.Operand as TypeDef;
                            if (typeDef != null && targets.Contains(typeDef)) {
                                instruction.Operand = canonical;
                                continue;
                            }
                            var typeRef = instruction.Operand as TypeRef;
                            if (typeRef != null && MatchesTarget(typeRef, targets))
                                instruction.Operand = canonical;
                        }
                    }
                }
            }

            static void RenameNestedTree(TypeDef nested, RandomGenerator random) {
                var parent = nested.DeclaringType;
                if (parent != null && parent != nested) {
                    nested.Name = UniqueNestedName(parent, random);
                }
                foreach (var child in nested.NestedTypes)
                    RenameNestedTree(child, random);
            }

            static void MergeConstructors(TypeDef canonical, List<MethodDef> cctors, IMarkerService marker, ModuleDef module, ConfuserComponent parent) {
                if (cctors.Count == 0)
                    return;
                if (cctors.Count == 1) {
                    cctors[0].DeclaringType = canonical;
                    return;
                }

                var body = new CilBody();
                body.InitLocals = false;
                var sections = new List<List<Instruction>>();
                foreach (var cctor in cctors) {
                    if (cctor.Body == null || cctor.Body.Instructions.Count == 0)
                        continue;
                    body.InitLocals |= cctor.Body.InitLocals;
                    var localMap = new Dictionary<Local, Local>();
                    var copied = new List<Instruction>();
                    foreach (var local in cctor.Body.Variables) {
                        var copy = new Local(local.Type);
                        body.Variables.Add(copy);
                        localMap[local] = copy;
                    }
                    foreach (var instruction in cctor.Body.Instructions) {
                        var local = instruction.Operand as Local;
                        if (local != null && localMap.TryGetValue(local, out var mapped))
                            instruction.Operand = mapped;
                        copied.Add(instruction);
                    }
                    foreach (var handler in cctor.Body.ExceptionHandlers) {
                        var copy = new ExceptionHandler(handler.HandlerType) {
                            TryStart = handler.TryStart,
                            TryEnd = handler.TryEnd,
                            FilterStart = handler.FilterStart,
                            HandlerStart = handler.HandlerStart,
                            HandlerEnd = handler.HandlerEnd,
                            CatchType = handler.CatchType
                        };
                        body.ExceptionHandlers.Add(copy);
                    }
                    sections.Add(copied);
                }

                for (int i = 0; i < sections.Count; i++) {
                    var section = sections[i];
                    if (i < sections.Count - 1) {
                        var nextStart = Instruction.Create(OpCodes.Nop);
                        foreach (var instruction in section) {
                            if (instruction.OpCode.Code == Code.Ret) {
                                instruction.OpCode = OpCodes.Leave;
                                instruction.Operand = nextStart;
                            }
                            body.Instructions.Add(instruction);
                        }
                        body.Instructions.Add(nextStart);
                    }
                    else {
                        foreach (var instruction in section)
                            body.Instructions.Add(instruction);
                    }
                }

                var merged = new MethodDefUser(
                    ".cctor",
                    MethodSig.CreateStatic(module.CorLibTypes.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig |
                    MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
                merged.Body = body;
                canonical.Methods.Add(merged);
                marker.Mark(merged, parent);
            }

            static string UniqueFieldName(TypeDef canonical, RandomGenerator random) {
                while (true) {
                    string name = MetadataProtectionUtils.RandomName(random, 3, 8);
                    if (!canonical.Fields.Any(f => f.Name == name))
                        return name;
                }
            }

            static string UniqueMethodName(TypeDef canonical, RandomGenerator random) {
                while (true) {
                    string name = MetadataProtectionUtils.RandomName(random, 3, 8);
                    if (!canonical.Methods.Any(m => m.Name == name))
                        return name;
                }
            }

            static string UniqueNestedName(TypeDef parent, RandomGenerator random) {
                while (true) {
                    string name = MetadataProtectionUtils.RandomName(random, 4, 9);
                    if (!parent.NestedTypes.Any(t => t.Name == name))
                        return name;
                }
            }
        }
    }
}
