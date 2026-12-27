using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    // Replaces eligible reference classes with closed instantiations of one shared
    // Template<T0..Tn, TMarker>. The marker is a nested SZArray TypeSpec so no
    // marker TypeDef is needed. See ECMA-335 I.10.7, II.22.37, II.22.39.
    internal static class TemplateTypeErasure {
        sealed class FieldSlot {
            public TypeDef Source;
            public int Slot;
            public FieldDef TemplateField;
        }

        sealed class MethodSlot {
            public TypeDef Source;
            public MethodDef Method;
        }

        sealed class CtorSlot {
            public TypeDef Source;
            public MethodDef Init;
            public MethodDef Factory;
        }

        sealed class Context {
            public ModuleDef Module;
            public RandomGenerator Random;
            public IMarkerService Marker;
            public ConfuserComponent Parent;
            public TypeDef Template;
            public TypeDef TemplateSource;
            public bool IsValueTemplate;
            public int FieldCount;
            public int MarkerIndex => FieldCount;
            public GenericInstSig SelfTypeSig;
            public TypeSpecUser SelfTypeSpec;
            public readonly Dictionary<TypeDef, GenericInstSig> ConcreteSig = new Dictionary<TypeDef, GenericInstSig>();
            public readonly Dictionary<TypeDef, TypeSpecUser> ConcreteSpec = new Dictionary<TypeDef, TypeSpecUser>();
            public readonly Dictionary<FieldDef, FieldSlot> FieldMap = new Dictionary<FieldDef, FieldSlot>();
            public readonly Dictionary<MethodDef, MethodSlot> MethodMap = new Dictionary<MethodDef, MethodSlot>();
            public readonly Dictionary<MethodDef, CtorSlot> CtorMap = new Dictionary<MethodDef, CtorSlot>();
            public readonly Dictionary<MethodDef, TypeDef> TemplateMethodSource = new Dictionary<MethodDef, TypeDef>();
            public readonly Dictionary<PropertyDef, TypeDef> PropertySource = new Dictionary<PropertyDef, TypeDef>();
            public readonly Dictionary<EventDef, TypeDef> EventSource = new Dictionary<EventDef, TypeDef>();
            public readonly Dictionary<TypeDef, int> MarkerDepth = new Dictionary<TypeDef, int>();
            public readonly Dictionary<TypeDef, TypeSig> MarkerSigs = new Dictionary<TypeDef, TypeSig>();
            public readonly Dictionary<TypeDef, TypeSpecUser> MarkerSpecs = new Dictionary<TypeDef, TypeSpecUser>();
            public TypeSpecUser GenericMarkerSpec;
            public List<FieldDef> TemplateFields;
            public MethodDef PublicCtor;
            public MethodDef SkipCtor;
            public MemberRef MethodHandleOverload;
            public MemberRef FieldHandleOverload;

            public TypeDef SourceOf(MethodDef method) {
                TypeDef source;
                return TemplateMethodSource.TryGetValue(method, out source) ? source : null;
            }
        }

        public static void Apply(ModuleDef module, RandomGenerator random, IMarkerService marker, ConfuserComponent parent, Func<TypeDef, bool> isTargeted = null) {
            if (module == null)
                return;

            var directMemberRefParents = FindDirectMemberRefParents(module);
            var all = module.GetTypes()
                .Where(t => CanErase(t) && !directMemberRefParents.Contains(t) && (isTargeted == null || isTargeted(t)))
                .ToList();
            if (all.Count == 0)
                return;

            var plainClasses = all.Where(t => !t.IsValueType && t.Interfaces.Count == 0).ToList();
            ApplyGroup(module, plainClasses, false, random, marker, parent);

            foreach (var candidate in all.Where(t => !t.IsValueType && t.Interfaces.Count != 0).OrderBy(t => t.MDToken.Raw).ToList()) {
                if (candidate.Module == null)
                    continue;
                ApplyGroup(module, new List<TypeDef> { candidate }, false, random, marker, parent);
            }

            foreach (var candidate in all.Where(t => t.IsValueType).OrderBy(t => t.MDToken.Raw).ToList()) {
                if (candidate.Module == null)
                    continue;
                ApplyGroup(module, new List<TypeDef> { candidate }, true, random, marker, parent);
            }
        }

        static void ApplyGroup(ModuleDef module, List<TypeDef> initialCandidates, bool isValueTemplate, RandomGenerator random, IMarkerService marker, ConfuserComponent parent) {
            var candidates = initialCandidates.Where(t => t.Module != null).ToList();
            if (candidates.Count == 0)
                return;

            var candidateSet = new HashSet<TypeDef>(candidates);
            var dependencies = new Dictionary<TypeDef, HashSet<TypeDef>>();
            foreach (var candidate in candidates) {
                var deps = new HashSet<TypeDef>();
                foreach (var field in candidate.Fields)
                    CollectSelectedTypes(field.FieldType, candidateSet, deps);
                dependencies[candidate] = deps;
            }
            var cyclic = new HashSet<TypeDef>();
            foreach (var candidate in candidates) {
                if (Reaches(candidate, candidate, dependencies, new HashSet<TypeDef>()))
                    cyclic.Add(candidate);
            }
            candidates = candidates.Where(t => !cyclic.Contains(t)).ToList();
            if (candidates.Count == 0)
                return;

            var ctx = new Context {
                Module = module,
                Random = random,
                Marker = marker,
                Parent = parent,
                IsValueTemplate = isValueTemplate,
                TemplateSource = candidates.Count == 1 ? candidates[0] : null,
                FieldCount = candidates.Max(t => t.Fields.Count)
            };

            BuildTemplate(ctx);
            AssignMarkerDepths(ctx, candidates);
            BuildTemplateFields(ctx);
            if (!isValueTemplate)
                BuildTemplateConstructor(ctx);

            foreach (var candidate in candidates) {
                var concrete = GetConcreteSig(ctx, candidate);
                ctx.ConcreteSig[candidate] = concrete;
                ctx.ConcreteSpec[candidate] = new TypeSpecUser(concrete);
            }

            BuildTemplateInterfaces(ctx);

            foreach (var candidate in candidates)
                MoveMembers(ctx, candidate);

            foreach (var candidate in candidates)
                RemoveCandidate(module, candidate);

            MapAllSignatures(ctx);
            if (!isValueTemplate) {
                BuildPublicCtorDispatch(ctx);
                BuildFactoryBodies(ctx);
            }
            RewriteOperands(ctx);
            FixGenericHandles(ctx);
        }

        static void RemoveCandidate(ModuleDef module, TypeDef candidate) {
            if (candidate.DeclaringType != null)
                candidate.DeclaringType = null;
            else
                module.Types.Remove(candidate);
        }

        static bool CanErase(TypeDef type) {
            if (type == null || type.Module == null)
                return false;
            if (type.IsGlobalModuleType)
                return false;
            if (type.IsInterface || type.IsEnum || type.IsDelegate)
                return false;
            if (type.IsAbstract && !type.IsValueType)
                return false;
            if (type.GenericParameters.Count != 0)
                return false;
            if (type.IsNested) {
                if (type.DeclaringType == null || type.DeclaringType.GenericParameters.Count != 0)
                    return false;
                if (MetadataProtectionUtils.IsCompilerGenerated(type) || type.Name.StartsWith("<", StringComparison.Ordinal))
                    return false;
                if (!NestedHasSafeAccess(type))
                    return false;
            }
            if (type.IsValueType) {
                if (type.BaseType == null || type.BaseType.FullName != "System.ValueType")
                    return false;
            }
            else {
                if (type.BaseType == null || type.BaseType.FullName != "System.Object")
                    return false;
                if (HasDerivedType(type))
                    return false;
            }
            if (type.CustomAttributes.Count != 0 || type.NestedTypes.Count != 0)
                return false;
            if (type.FindStaticConstructor() != null)
                return false;
            if (type.Fields.Any(f => f.IsStatic))
                return false;
            if (type.ClassLayout != null && !type.IsValueType)
                return false;
            if ((type.Attributes & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout)
                return false;

            foreach (var field in type.Fields) {
                if (!field.IsStatic) {
                    foreach (var attribute in field.CustomAttributes) {
                        if (attribute.TypeFullName != "System.Runtime.CompilerServices.CompilerGeneratedAttribute")
                            return false;
                    }
                }
                if (field.HasFieldRVA || (field.Attributes & FieldAttributes.HasFieldMarshal) != 0 || field.Constant != null)
                    return false;
            }
            foreach (var method in type.Methods) {
                if (method.Name == ".cctor")
                    return false;
                if (!method.IsIL || !method.IsManaged)
                    return false;
                if (method.IsAbstract || method.IsPinvokeImpl)
                    return false;
                if (method.IsVirtual) {
                    bool interfaceImpl = type.Interfaces.Count != 0 && (method.IsFinal || method.HasOverrides);
                    bool valueTypeOverride = type.IsValueType && !method.IsNewSlot && !method.IsFinal;
                    if (!interfaceImpl && !valueTypeOverride)
                        return false;
                }
                if (method.HasOverrides && type.Interfaces.Count == 0)
                    return false;
                if (method.IsConstructor && method.Name != ".ctor")
                    return false;
                if (!method.HasBody || method.Body == null)
                    return false;
            }
            return true;
        }

        static bool NestedHasSafeAccess(TypeDef type) {
            foreach (var method in type.Methods) {
                if (!method.HasBody || method.Body == null)
                    continue;
                foreach (var instruction in method.Body.Instructions) {
                    var field = instruction.Operand as FieldDef;
                    if (field != null && field.DeclaringType != null && field.DeclaringType != type && field.IsPrivate)
                        return false;
                    var target = instruction.Operand as MethodDef;
                    if (target != null && target.DeclaringType != null && target.DeclaringType != type &&
                        (target.IsPrivate || target.IsFamilyAndAssembly))
                        return false;
                }
            }
            return true;
        }

        static bool HasDerivedType(TypeDef type) {
            foreach (var other in type.Module.GetTypes()) {
                if (other == type || other.BaseType == null)
                    continue;
                if (other.BaseType.FullName == type.FullName)
                    return true;
            }
            return false;
        }

        static HashSet<TypeDef> FindDirectMemberRefParents(ModuleDef module) {
            var result = new HashSet<TypeDef>();
            foreach (var type in module.GetTypes()) {
                foreach (var method in type.Methods) {
                    if (!method.HasBody || method.Body == null)
                        continue;
                    foreach (var instruction in method.Body.Instructions) {
                        var memberRef = instruction.Operand as MemberRef;
                        if (memberRef == null)
                            continue;
                        var parentDef = memberRef.DeclaringType as TypeDef;
                        if (parentDef != null)
                            result.Add(parentDef);
                    }
                }
            }
            return result;
        }

        static void CollectSelectedTypes(TypeSig sig, HashSet<TypeDef> selected, HashSet<TypeDef> found) {
            if (sig == null)
                return;
            var genericInst = sig as GenericInstSig;
            if (genericInst != null) {
                CollectTypeDefOrRef(genericInst.GenericType.TypeDefOrRef, selected, found);
                foreach (var arg in genericInst.GenericArguments)
                    CollectSelectedTypes(arg, selected, found);
                return;
            }
            var tdr = sig as TypeDefOrRefSig;
            if (tdr != null) {
                CollectTypeDefOrRef(tdr.TypeDefOrRef, selected, found);
                return;
            }
            var fnPtr = sig as FnPtrSig;
            if (fnPtr != null) {
                var methodSig = fnPtr.Signature as MethodSig;
                if (methodSig != null) {
                    CollectSelectedTypes(methodSig.RetType, selected, found);
                    foreach (var param in methodSig.Params)
                        CollectSelectedTypes(param, selected, found);
                }
                return;
            }
            var nonLeaf = sig as NonLeafSig;
            if (nonLeaf != null)
                CollectSelectedTypes(nonLeaf.Next, selected, found);
        }

        static void CollectTypeDefOrRef(ITypeDefOrRef tdr, HashSet<TypeDef> selected, HashSet<TypeDef> found) {
            if (tdr == null)
                return;
            var td = tdr as TypeDef;
            if (td != null) {
                if (selected.Contains(td))
                    found.Add(td);
                return;
            }
            var ts = tdr as TypeSpec;
            if (ts != null)
                CollectSelectedTypes(ts.TypeSig, selected, found);
        }

        static bool Reaches(TypeDef start, TypeDef target, Dictionary<TypeDef, HashSet<TypeDef>> graph, HashSet<TypeDef> visited) {
            HashSet<TypeDef> deps;
            if (!graph.TryGetValue(start, out deps))
                return false;
            foreach (var dep in deps) {
                if (dep == target)
                    return true;
                if (visited.Add(dep) && Reaches(dep, target, graph, visited))
                    return true;
            }
            return false;
        }

        static void AssignMarkerDepths(Context ctx, List<TypeDef> candidates) {
            int depth = 1;
            foreach (var candidate in candidates.OrderBy(t => t.MDToken.Raw)) {
                ctx.MarkerDepth[candidate] = depth++;
                var marker = new ArraySig(
                    ctx.Module.CorLibTypes.Int32,
                    1,
                    new uint[0],
                    new[] { depth - 1 });
                ctx.MarkerSigs[candidate] = marker;
                ctx.MarkerSpecs[candidate] = new TypeSpecUser(marker);
            }
        }

        static TypeSig MakeMarker(Context ctx, TypeDef type) {
            return ctx.MarkerSigs[type];
        }

        static void BuildTemplate(Context ctx) {
            var module = ctx.Module;
            ctx.Template = new TypeDefUser(string.Empty, MetadataProtectionUtils.UniqueTypeName(module, ctx.Random));
            if (ctx.IsValueTemplate) {
                ctx.Template.BaseType = module.CorLibTypes.GetTypeRef("System", "ValueType");
                ctx.Template.Attributes =
                    TypeAttributes.NotPublic |
                    TypeAttributes.SequentialLayout |
                    TypeAttributes.AnsiClass |
                    TypeAttributes.Sealed |
                    TypeAttributes.BeforeFieldInit;
            }
            else {
                ctx.Template.BaseType = module.CorLibTypes.GetTypeRef("System", "Object");
                ctx.Template.Attributes =
                    TypeAttributes.NotPublic |
                    TypeAttributes.AutoLayout |
                    TypeAttributes.Class |
                    TypeAttributes.AnsiClass |
                    TypeAttributes.Sealed |
                    TypeAttributes.BeforeFieldInit;
            }
            for (int i = 0; i <= ctx.FieldCount; i++) {
                ctx.Template.GenericParameters.Add(new GenericParamUser(
                    (ushort)i,
                    GenericParamAttributes.NoSpecialConstraint,
                    MetadataProtectionUtils.RandomName(ctx.Random, 1, 3)));
            }
            module.Types.Add(ctx.Template);
            ctx.Marker.Mark(ctx.Template, ctx.Parent);

            var args = new List<TypeSig>();
            for (int i = 0; i <= ctx.FieldCount; i++)
                args.Add(new GenericVar(i));
            var genericType = ctx.IsValueTemplate
                ? (ClassOrValueTypeSig)new ValueTypeSig(ctx.Template)
                : new ClassSig(ctx.Template);
            ctx.SelfTypeSig = new GenericInstSig(genericType, args);
            ctx.SelfTypeSpec = new TypeSpecUser(ctx.SelfTypeSig);
            ctx.GenericMarkerSpec = new TypeSpecUser(new GenericVar(ctx.MarkerIndex));
        }

        static void BuildTemplateInterfaces(Context ctx) {
            if (ctx.TemplateSource == null)
                return;
            foreach (var iface in ctx.TemplateSource.Interfaces.ToList()) {
                var mapped = MapTypeDefOrRef(ctx, iface.Interface, ctx.TemplateSource, ctx.SelfTypeSig);
                if (ctx.Template.Interfaces.Any(existing => existing.Interface.FullName == mapped.FullName))
                    continue;
                ctx.Template.Interfaces.Add(new InterfaceImplUser(mapped));
            }
        }

        static void BuildTemplateFields(Context ctx) {
            ctx.TemplateFields = new List<FieldDef>();
            for (int i = 0; i < ctx.FieldCount; i++) {
                var field = new FieldDefUser(
                    UniqueFieldName(ctx, ctx.Template),
                    new FieldSig(new GenericVar(i)),
                    FieldAttributes.Public);
                ctx.Template.Fields.Add(field);
                ctx.Marker.Mark(field, ctx.Parent);
                ctx.TemplateFields.Add(field);
            }
        }

        static void BuildTemplateConstructor(Context ctx) {
            var module = ctx.Module;
            var objectCtor = new MemberRefUser(
                module,
                ".ctor",
                MethodSig.CreateInstance(module.CorLibTypes.Void),
                module.CorLibTypes.GetTypeRef("System", "Object"));

            ctx.PublicCtor = new MethodDefUser(
                ".ctor",
                MethodSig.CreateInstance(module.CorLibTypes.Void),
                MethodImplAttributes.IL | MethodImplAttributes.Managed,
                MethodAttributes.Public | MethodAttributes.HideBySig |
                MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
            var publicBody = new CilBody();
            publicBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            publicBody.Instructions.Add(Instruction.Create(OpCodes.Call, objectCtor));
            publicBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
            ctx.PublicCtor.Body = publicBody;
            ctx.Template.Methods.Add(ctx.PublicCtor);
            ctx.Marker.Mark(ctx.PublicCtor, ctx.Parent);

            ctx.SkipCtor = new MethodDefUser(
                ".ctor",
                MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.Int32),
                MethodImplAttributes.IL | MethodImplAttributes.Managed,
                MethodAttributes.Private | MethodAttributes.HideBySig |
                MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
            var skipBody = new CilBody();
            skipBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            skipBody.Instructions.Add(Instruction.Create(OpCodes.Call, objectCtor));
            skipBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
            ctx.SkipCtor.Body = skipBody;
            ctx.Template.Methods.Add(ctx.SkipCtor);
            ctx.Marker.Mark(ctx.SkipCtor, ctx.Parent);
        }

        static GenericInstSig GetConcreteSig(Context ctx, TypeDef type) {
            GenericInstSig existing;
            if (ctx.ConcreteSig.TryGetValue(type, out existing))
                return existing;

            var args = new List<TypeSig>();
            for (int i = 0; i < ctx.FieldCount; i++) {
                if (i < type.Fields.Count)
                    args.Add(MapTypeSigConcrete(ctx, type.Fields[i].FieldType));
                else
                    args.Add(ctx.Module.CorLibTypes.Object);
            }
            args.Add(MakeMarker(ctx, type));
            var concreteType = ctx.IsValueTemplate
                ? (ClassOrValueTypeSig)new ValueTypeSig(ctx.Template)
                : new ClassSig(ctx.Template);
            var concrete = new GenericInstSig(concreteType, args);
            ctx.ConcreteSig[type] = concrete;
            return concrete;
        }

        static void MoveMembers(Context ctx, TypeDef candidate) {
            var fieldDefs = candidate.Fields.ToList();
            for (int i = 0; i < fieldDefs.Count; i++) {
                ctx.FieldMap[fieldDefs[i]] = new FieldSlot {
                    Source = candidate,
                    Slot = i,
                    TemplateField = ctx.TemplateFields[i]
                };
                fieldDefs[i].DeclaringType = null;
            }

            foreach (var method in candidate.Methods.ToList()) {
                if (method.IsConstructor && !ctx.IsValueTemplate) {
                    var init = method;
                    init.Name = UniqueMethodName(ctx, ctx.Template);
                    init.Attributes = (init.Attributes & ~(MethodAttributes.SpecialName | MethodAttributes.RTSpecialName));
                    init.DeclaringType = ctx.Template;
                    ctx.TemplateMethodSource[init] = candidate;

                    var paramTypes = new List<TypeSig>();
                    foreach (var param in init.MethodSig.Params)
                        paramTypes.Add(MapTypeSig(ctx, param, candidate, ctx.SelfTypeSig));

                    var access = init.Attributes & MethodAttributes.MemberAccessMask;
                    if (access == 0)
                        access = MethodAttributes.Public;
                    var factory = new MethodDefUser(
                        UniqueMethodName(ctx, ctx.Template),
                        MethodSig.CreateStatic(ctx.SelfTypeSig, paramTypes.ToArray()),
                        MethodImplAttributes.IL | MethodImplAttributes.Managed,
                        access | MethodAttributes.Static | MethodAttributes.HideBySig);
                    ctx.Template.Methods.Add(factory);
                    ctx.Marker.Mark(factory, ctx.Parent);
                    ctx.TemplateMethodSource[factory] = candidate;
                    ctx.CtorMap[method] = new CtorSlot {
                        Source = candidate,
                        Init = init,
                        Factory = factory
                    };

                    RemoveBaseObjectCtorCall(ctx, init);
                }
                else {
                    bool preserveName = method.IsConstructor || method.IsVirtual || method.HasOverrides;
                    if (!preserveName)
                        method.Name = UniqueMethodName(ctx, ctx.Template);
                    method.DeclaringType = ctx.Template;
                    ctx.TemplateMethodSource[method] = candidate;
                    ctx.MethodMap[method] = new MethodSlot {
                        Source = candidate,
                        Method = method
                    };
                    if (!method.IsConstructor)
                        RemoveBaseObjectCtorCall(ctx, method);
                }
            }

            foreach (var property in candidate.Properties.ToList()) {
                property.Name = UniquePropertyName(ctx, ctx.Template);
                property.DeclaringType = ctx.Template;
                ctx.PropertySource[property] = candidate;
            }
            foreach (var evt in candidate.Events.ToList()) {
                evt.Name = UniqueEventName(ctx, ctx.Template);
                evt.DeclaringType = ctx.Template;
                ctx.EventSource[evt] = candidate;
            }
        }

        static void RemoveBaseObjectCtorCall(Context ctx, MethodDef ctor) {
            if (ctor.Body == null)
                return;
            var instructions = ctor.Body.Instructions;
            for (int i = 0; i < instructions.Count - 1; i++) {
                var load = instructions[i];
                var call = instructions[i + 1];
                if (!IsThisLoad(load) || call.OpCode.Code != Code.Call || !IsObjectCtor(call.Operand))
                    continue;
                load.OpCode = OpCodes.Nop;
                load.Operand = null;
                call.OpCode = OpCodes.Nop;
                call.Operand = null;
                return;
            }
        }

        static bool IsThisLoad(Instruction instruction) {
            if (instruction.OpCode.Code == Code.Ldarg_0)
                return true;
            if (instruction.OpCode.Code == Code.Ldarg) {
                var param = instruction.Operand as Parameter;
                return param != null && param.Index == 0;
            }
            return false;
        }

        static bool IsObjectCtor(object operand) {
            var method = operand as IMethod;
            if (method == null)
                return false;
            if (method.Name != ".ctor")
                return false;
            var declaringType = method.DeclaringType;
            return declaringType != null && declaringType.FullName == "System.Object";
        }

        static void MapAllSignatures(Context ctx) {
            foreach (var type in ctx.Module.GetTypes().ToList()) {
                bool isTemplate = type == ctx.Template;
                if (!isTemplate) {
                    type.BaseType = MapTypeDefOrRef(ctx, type.BaseType, null, null);
                    foreach (var iface in type.Interfaces)
                        iface.Interface = MapTypeDefOrRef(ctx, iface.Interface, null, null);
                    foreach (var gp in type.GenericParameters) {
                        foreach (var constraint in gp.GenericParamConstraints)
                            constraint.Constraint = MapTypeDefOrRef(ctx, constraint.Constraint, null, null);
                    }
                    foreach (var field in type.Fields)
                        field.FieldType = MapTypeSig(ctx, field.FieldType, null, null);
                }
                else {
                    type.BaseType = MapTypeDefOrRef(ctx, type.BaseType, null, null);
                    foreach (var iface in type.Interfaces)
                        iface.Interface = MapTypeDefOrRef(ctx, iface.Interface, null, null);
                }

                foreach (var method in type.Methods) {
                    TypeDef source = isTemplate ? ctx.SourceOf(method) : null;
                    var self = source != null ? ctx.SelfTypeSig : null;
                    method.MethodSig = MapMethodSig(ctx, method.MethodSig, source, self);
                    method.Parameters.UpdateParameterTypes();
                    foreach (var gp in method.GenericParameters) {
                        foreach (var constraint in gp.GenericParamConstraints)
                            constraint.Constraint = MapTypeDefOrRef(ctx, constraint.Constraint, source, self);
                    }
                    for (int overrideIndex = 0; overrideIndex < method.Overrides.Count; overrideIndex++) {
                        var methodOverride = method.Overrides[overrideIndex];
                        var declaration = methodOverride.MethodDeclaration;
                        var declarationRef = declaration as MemberRef;
                        if (declarationRef != null) {
                            methodOverride.MethodDeclaration = MapMemberRef(ctx, declarationRef, source, self);
                            method.Overrides[overrideIndex] = methodOverride;
                        }
                        else {
                            var declarationDef = declaration as MethodDef;
                            if (declarationDef != null) {
                                MethodSlot slot;
                                if (ctx.MethodMap.TryGetValue(declarationDef, out slot)) {
                                    methodOverride.MethodDeclaration = MakeMemberRef(ctx, slot.Method, slot.Source, source);
                                    method.Overrides[overrideIndex] = methodOverride;
                                }
                            }
                        }
                    }
                    if (!method.HasBody || method.Body == null)
                        continue;
                    foreach (var local in method.Body.Variables)
                        local.Type = MapTypeSig(ctx, local.Type, source, self);
                    foreach (var handler in method.Body.ExceptionHandlers) {
                        if (handler.CatchType != null)
                            handler.CatchType = MapTypeDefOrRef(ctx, handler.CatchType, null, null);
                    }
                }

                foreach (var property in type.Properties) {
                    TypeDef propertySource;
                    TypeDef source = isTemplate && ctx.PropertySource.TryGetValue(property, out propertySource) ? propertySource : null;
                    if (property.PropertySig != null) {
                        var self = source != null ? ctx.SelfTypeSig : null;
                        var sig = property.PropertySig.Clone();
                        sig.RetType = MapTypeSig(ctx, sig.RetType, source, self);
                        for (int i = 0; i < sig.Params.Count; i++)
                            sig.Params[i] = MapTypeSig(ctx, sig.Params[i], source, self);
                        property.PropertySig = sig;
                    }
                }
                foreach (var evt in type.Events) {
                    TypeDef eventSource;
                    TypeDef source = isTemplate && ctx.EventSource.TryGetValue(evt, out eventSource) ? eventSource : null;
                    if (evt.EventType != null) {
                        var self = source != null ? ctx.SelfTypeSig : null;
                        evt.EventType = MapTypeDefOrRef(ctx, evt.EventType, source, self);
                    }
                }
            }
        }

        static void BuildPublicCtorDispatch(Context ctx) {
            var module = ctx.Module;
            var typeRef = module.CorLibTypes.GetTypeRef("System", "Type");
            var runtimeTypeHandleRef = module.CorLibTypes.GetTypeRef("System", "RuntimeTypeHandle");
            var typeSig = new ClassSig(typeRef);
            var runtimeTypeHandleSig = new ValueTypeSig(runtimeTypeHandleRef);
            var getTypeFromHandle = new MemberRefUser(
                module,
                "GetTypeFromHandle",
                MethodSig.CreateStatic(typeSig, runtimeTypeHandleSig),
                typeRef);
            var typeEquals = new MemberRefUser(
                module,
                "Equals",
                MethodSig.CreateInstance(module.CorLibTypes.Boolean, module.CorLibTypes.Object),
                typeRef);

            var instructions = ctx.PublicCtor.Body.Instructions;
            int insertIndex = instructions.Count - 1;
            foreach (var slot in ctx.CtorMap.Values.Where(s => s.Init.MethodSig.Params.Count == 0)) {
                var next = Instruction.Create(OpCodes.Nop);
                var initRef = new MemberRefUser(module, slot.Init.Name, slot.Init.MethodSig, ctx.SelfTypeSpec);
                var block = new List<Instruction> {
                    Instruction.Create(OpCodes.Ldtoken, ctx.GenericMarkerSpec),
                    Instruction.Create(OpCodes.Call, getTypeFromHandle),
                    Instruction.Create(OpCodes.Ldtoken, ctx.MarkerSpecs[slot.Source]),
                    Instruction.Create(OpCodes.Call, getTypeFromHandle),
                    Instruction.Create(OpCodes.Callvirt, typeEquals),
                    Instruction.Create(OpCodes.Brfalse, next),
                    Instruction.Create(OpCodes.Ldarg_0),
                    Instruction.Create(OpCodes.Call, initRef),
                    next
                };
                for (int i = 0; i < block.Count; i++)
                    instructions.Insert(insertIndex + i, block[i]);
                insertIndex += block.Count;
            }
        }

        static void BuildFactoryBodies(Context ctx) {
            var module = ctx.Module;
            var skipCtorRef = new MemberRefUser(
                module,
                ".ctor",
                MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.Int32),
                ctx.SelfTypeSpec);

            foreach (var pair in ctx.CtorMap) {
                var slot = pair.Value;
                var init = slot.Init;
                var factory = slot.Factory;
                var body = new CilBody();
                body.InitLocals = true;
                var instance = new Local(ctx.SelfTypeSig);
                body.Variables.Add(instance);

                body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
                body.Instructions.Add(Instruction.Create(OpCodes.Newobj, skipCtorRef));
                body.Instructions.Add(Instruction.Create(OpCodes.Stloc, instance));
                body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, instance));
                foreach (var param in factory.Parameters)
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, param));

                var initRef = new MemberRefUser(module, init.Name, init.MethodSig, ctx.SelfTypeSpec);
                body.Instructions.Add(Instruction.Create(OpCodes.Call, initRef));
                body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, instance));
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                factory.Body = body;
            }
        }

        static void RewriteOperands(Context ctx) {
            foreach (var type in ctx.Module.GetTypes().ToList()) {
                bool isTemplate = type == ctx.Template;
                foreach (var method in type.Methods) {
                    if (!method.HasBody || method.Body == null)
                        continue;
                    TypeDef source = isTemplate ? ctx.SourceOf(method) : null;
                    var self = source != null ? ctx.SelfTypeSig : null;
                    foreach (var instruction in method.Body.Instructions)
                        RewriteInstruction(ctx, instruction, source, self);
                }
            }
        }

        static void FixGenericHandles(Context ctx) {
            foreach (var type in ctx.Module.GetTypes().ToList()) {
                foreach (var method in type.Methods) {
                    if (!method.HasBody || method.Body == null)
                        continue;
                    var instructions = method.Body.Instructions;
                    for (int i = 0; i + 1 < instructions.Count; i++) {
                        var ldtoken = instructions[i];
                        if (ldtoken.OpCode.Code != Code.Ldtoken)
                            continue;
                        var targetMethod = ldtoken.Operand as IMethod;
                        var targetField = ldtoken.Operand as IField;
                        var declaringType = targetMethod != null
                            ? targetMethod.DeclaringType
                            : (targetField != null ? targetField.DeclaringType : null);
                        if (!IsTemplateSpec(ctx, declaringType))
                            continue;
                        var call = instructions[i + 1];
                        var callMethod = call.Operand as IMethod;
                        if (callMethod == null || callMethod.MethodSig == null || callMethod.MethodSig.Params.Count != 1)
                            continue;
                        MemberRef overload = null;
                        if (targetMethod != null && callMethod.Name == "GetMethodFromHandle")
                            overload = GetMethodHandleOverload(ctx);
                        else if (targetField != null && callMethod.Name == "GetFieldFromHandle")
                            overload = GetFieldHandleOverload(ctx);
                        if (overload == null)
                            continue;
                        instructions.Insert(i + 1, Instruction.Create(OpCodes.Ldtoken, declaringType));
                        call.Operand = overload;
                        i++;
                    }
                }
            }
        }

        static bool IsTemplateSpec(Context ctx, ITypeDefOrRef type) {
            var typeSpec = type as TypeSpec;
            if (typeSpec == null)
                return false;
            var genericInst = typeSpec.TypeSig as GenericInstSig;
            if (genericInst == null)
                return false;
            return genericInst.GenericType.TypeDefOrRef == ctx.Template;
        }

        static MemberRef GetMethodHandleOverload(Context ctx) {
            if (ctx.MethodHandleOverload != null)
                return ctx.MethodHandleOverload;
            var module = ctx.Module;
            var methodBase = module.CorLibTypes.GetTypeRef("System.Reflection", "MethodBase");
            var runtimeMethodHandle = module.CorLibTypes.GetTypeRef("System", "RuntimeMethodHandle");
            var runtimeTypeHandle = module.CorLibTypes.GetTypeRef("System", "RuntimeTypeHandle");
            ctx.MethodHandleOverload = new MemberRefUser(
                module,
                "GetMethodFromHandle",
                MethodSig.CreateStatic(
                    new ClassSig(methodBase),
                    new ValueTypeSig(runtimeMethodHandle),
                    new ValueTypeSig(runtimeTypeHandle)),
                methodBase);
            return ctx.MethodHandleOverload;
        }

        static MemberRef GetFieldHandleOverload(Context ctx) {
            if (ctx.FieldHandleOverload != null)
                return ctx.FieldHandleOverload;
            var module = ctx.Module;
            var fieldInfo = module.CorLibTypes.GetTypeRef("System.Reflection", "FieldInfo");
            var runtimeFieldHandle = module.CorLibTypes.GetTypeRef("System", "RuntimeFieldHandle");
            var runtimeTypeHandle = module.CorLibTypes.GetTypeRef("System", "RuntimeTypeHandle");
            ctx.FieldHandleOverload = new MemberRefUser(
                module,
                "GetFieldFromHandle",
                MethodSig.CreateStatic(
                    new ClassSig(fieldInfo),
                    new ValueTypeSig(runtimeFieldHandle),
                    new ValueTypeSig(runtimeTypeHandle)),
                fieldInfo);
            return ctx.FieldHandleOverload;
        }

        static void RewriteInstruction(Context ctx, Instruction instruction, TypeDef source, GenericInstSig self) {
            var operand = instruction.Operand;
            if (operand == null)
                return;

            var typeDef = operand as TypeDef;
            if (typeDef != null) {
                if (source != null && typeDef == source) {
                    instruction.Operand = ctx.SelfTypeSpec;
                    return;
                }
                TypeSpecUser mapped;
                if (ctx.ConcreteSpec.TryGetValue(typeDef, out mapped)) {
                    instruction.Operand = mapped;
                    return;
                }
            }
            var typeRef = operand as TypeRef;
            if (typeRef != null) {
                var resolved = TryResolveTypeDef(typeRef);
                if (resolved != null) {
                    if (source != null && resolved == source) {
                        instruction.Operand = ctx.SelfTypeSpec;
                        return;
                    }
                    if (ctx.ConcreteSpec.TryGetValue(resolved, out var mappedRef)) {
                        instruction.Operand = mappedRef;
                        return;
                    }
                }
            }
            var typeSpec = operand as TypeSpec;
            if (typeSpec != null) {
                var mappedSig = MapTypeSig(ctx, typeSpec.TypeSig, source, self);
                if (!ReferenceEquals(mappedSig, typeSpec.TypeSig))
                    instruction.Operand = new TypeSpecUser(mappedSig);
                return;
            }

            var methodDef = operand as MethodDef;
            if (methodDef != null) {
                RewriteMethodDefOperand(ctx, instruction, methodDef, source);
                return;
            }
            var methodSpec = operand as MethodSpec;
            if (methodSpec != null) {
                RewriteMethodSpecOperand(ctx, instruction, methodSpec, source, self);
                return;
            }
            var memberRef = operand as MemberRef;
            if (memberRef != null) {
                instruction.Operand = MapMemberRef(ctx, memberRef, source, self);
                return;
            }
            var fieldDef = operand as FieldDef;
            if (fieldDef != null) {
                FieldSlot slot;
                if (!ctx.FieldMap.TryGetValue(fieldDef, out slot))
                    return;
                var parent = source != null && slot.Source == source ? ctx.SelfTypeSpec : ctx.ConcreteSpec[slot.Source];
                instruction.Operand = new MemberRefUser(
                    ctx.Module,
                    slot.TemplateField.Name,
                    new FieldSig(new GenericVar(slot.Slot)),
                    parent);
            }
        }

        static void RewriteMethodDefOperand(Context ctx, Instruction instruction, MethodDef methodDef, TypeDef source) {
            CtorSlot ctorSlot;
            if (!ctx.IsValueTemplate && ctx.CtorMap.TryGetValue(methodDef, out ctorSlot)) {
                if (instruction.OpCode.Code == Code.Newobj) {
                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = MakeMemberRef(ctx, ctorSlot.Factory, ctorSlot.Source, source);
                }
                else {
                    instruction.Operand = MakeMemberRef(ctx, ctorSlot.Init, ctorSlot.Source, source);
                }
                return;
            }
            MethodSlot methodSlot;
            if (ctx.MethodMap.TryGetValue(methodDef, out methodSlot))
                instruction.Operand = MakeMemberRef(ctx, methodSlot.Method, methodSlot.Source, source);
        }

        static void RewriteMethodSpecOperand(Context ctx, Instruction instruction, MethodSpec methodSpec, TypeDef source, GenericInstSig self) {
            IMethodDefOrRef targetMethod = methodSpec.Method;
            var targetDef = targetMethod as MethodDef;
            if (targetDef != null) {
                CtorSlot ctorSlot;
                if (ctx.CtorMap.TryGetValue(targetDef, out ctorSlot)) {
                    bool wasNewobj = instruction.OpCode.Code == Code.Newobj;
                    if (wasNewobj)
                        instruction.OpCode = OpCodes.Call;
                    targetMethod = MakeMemberRef(ctx, wasNewobj ? ctorSlot.Factory : ctorSlot.Init, ctorSlot.Source, source);
                }
                else {
                    MethodSlot methodSlot;
                    if (ctx.MethodMap.TryGetValue(targetDef, out methodSlot))
                        targetMethod = MakeMemberRef(ctx, methodSlot.Method, methodSlot.Source, source);
                }
            }
            else {
                var memberRef = targetMethod as MemberRef;
                if (memberRef != null)
                    targetMethod = MapMemberRef(ctx, memberRef, source, self);
            }

            var args = new List<TypeSig>();
            if (methodSpec.GenericInstMethodSig != null) {
                foreach (var arg in methodSpec.GenericInstMethodSig.GenericArguments)
                    args.Add(MapTypeSig(ctx, arg, source, self));
            }
            instruction.Operand = new MethodSpecUser(targetMethod, new GenericInstMethodSig(args.ToArray()));
        }

        static MemberRef MakeMemberRef(Context ctx, MethodDef method, TypeDef targetSource, TypeDef currentSource) {
            var parent = currentSource != null && currentSource == targetSource
                ? (IMemberRefParent)ctx.SelfTypeSpec
                : ctx.ConcreteSpec[targetSource];
            return new MemberRefUser(ctx.Module, method.Name, method.MethodSig, parent);
        }

        static MemberRef MapMemberRef(Context ctx, MemberRef memberRef, TypeDef source, GenericInstSig self) {
            ITypeDefOrRef mappedParent;
            var parentDef = memberRef.DeclaringType as TypeDef;
            if (parentDef != null && ctx.ConcreteSpec.TryGetValue(parentDef, out var concreteParent)) {
                mappedParent = concreteParent;
            }
            else {
                mappedParent = MapTypeDefOrRef(ctx, memberRef.DeclaringType, source, self);
            }

            if (memberRef.MethodSig != null) {
                var mappedSig = MapMethodSig(ctx, memberRef.MethodSig, source, self);
                if (ReferenceEquals(mappedParent, memberRef.DeclaringType) && ReferenceEquals(mappedSig, memberRef.MethodSig))
                    return memberRef;
                return new MemberRefUser(ctx.Module, memberRef.Name, mappedSig, mappedParent);
            }
            if (memberRef.FieldSig != null) {
                var mappedSig = new FieldSig(MapTypeSig(ctx, memberRef.FieldSig.Type, source, self));
                if (ReferenceEquals(mappedParent, memberRef.DeclaringType) && ReferenceEquals(mappedSig.Type, memberRef.FieldSig.Type))
                    return memberRef;
                return new MemberRefUser(ctx.Module, memberRef.Name, mappedSig, mappedParent);
            }
            if (!ReferenceEquals(mappedParent, memberRef.DeclaringType))
                return new MemberRefUser(ctx.Module, memberRef.Name, (MethodSig)null, mappedParent);
            return memberRef;
        }

        static ITypeDefOrRef MapTypeDefOrRef(Context ctx, ITypeDefOrRef tdr, TypeDef source, GenericInstSig self) {
            if (tdr == null)
                return null;
            var td = tdr as TypeDef;
            if (td != null) {
                if (source != null && td == source)
                    return ctx.SelfTypeSpec;
                TypeSpecUser concrete;
                return ctx.ConcreteSpec.TryGetValue(td, out concrete) ? concrete : tdr;
            }
            var tr = tdr as TypeRef;
            if (tr != null) {
                var resolved = TryResolveTypeDef(tr);
                if (resolved != null) {
                    if (source != null && resolved == source)
                        return ctx.SelfTypeSpec;
                    if (ctx.ConcreteSpec.TryGetValue(resolved, out var concreteRef))
                        return concreteRef;
                }
                return tdr;
            }
            var ts = tdr as TypeSpec;
            if (ts != null) {
                var mapped = MapTypeSig(ctx, ts.TypeSig, source, self);
                return ReferenceEquals(mapped, ts.TypeSig) ? tdr : new TypeSpecUser(mapped);
            }
            return tdr;
        }

        static TypeSig MapTypeSigConcrete(Context ctx, TypeSig sig) {
            return MapTypeSig(ctx, sig, null, null);
        }

        static TypeSig MapTypeSig(Context ctx, TypeSig sig, TypeDef source, GenericInstSig self) {
            if (sig == null)
                return null;

            var genericInst = sig as GenericInstSig;
            if (genericInst != null) {
                var genericType = MapTypeSig(ctx, genericInst.GenericType, source, self) as ClassOrValueTypeSig;
                if (genericType == null)
                    genericType = genericInst.GenericType;
                var changed = !ReferenceEquals(genericType, genericInst.GenericType);
                var args = new List<TypeSig>(genericInst.GenericArguments.Count);
                foreach (var arg in genericInst.GenericArguments) {
                    var mappedArg = MapTypeSig(ctx, arg, source, self);
                    if (!ReferenceEquals(mappedArg, arg))
                        changed = true;
                    args.Add(mappedArg);
                }
                if (!changed)
                    return genericInst;
                return new GenericInstSig(genericType, args);
            }

            var tdrSig = sig as TypeDefOrRefSig;
            if (tdrSig != null) {
                var td = tdrSig.TypeDef;
                if (td != null) {
                    if (source != null && td == source)
                        return self;
                    if (ctx.MarkerDepth.ContainsKey(td))
                        return GetConcreteSig(ctx, td);
                    return tdrSig;
                }
                var tdrTypeSpec = tdrSig.TypeSpec;
                if (tdrTypeSpec != null) {
                    var mappedTs = MapTypeSig(ctx, tdrTypeSpec.TypeSig, source, self);
                    return ReferenceEquals(mappedTs, tdrTypeSpec.TypeSig) ? tdrSig : mappedTs;
                }
                return tdrSig;
            }

            var fnPtr = sig as FnPtrSig;
            if (fnPtr != null) {
                var methodSig = fnPtr.Signature as MethodSig;
                if (methodSig == null)
                    return fnPtr;
                var mappedSig = MapMethodSig(ctx, methodSig, source, self);
                return ReferenceEquals(mappedSig, methodSig) ? fnPtr : new FnPtrSig(mappedSig);
            }

            var modSig = sig as ModifierSig;
            if (modSig != null) {
                var mappedModifier = MapTypeDefOrRef(ctx, modSig.Modifier, source, self);
                var mappedNext = MapTypeSig(ctx, modSig.Next, source, self);
                if (ReferenceEquals(mappedModifier, modSig.Modifier) && ReferenceEquals(mappedNext, modSig.Next))
                    return modSig;
                return modSig.IsRequiredModifier
                    ? (TypeSig)new CModReqdSig(mappedModifier, mappedNext)
                    : new CModOptSig(mappedModifier, mappedNext);
            }

            var szArray = sig as SZArraySig;
            if (szArray != null) {
                var mappedNext = MapTypeSig(ctx, szArray.Next, source, self);
                return ReferenceEquals(mappedNext, szArray.Next) ? szArray : new SZArraySig(mappedNext);
            }
            var array = sig as ArraySig;
            if (array != null) {
                var mappedNext = MapTypeSig(ctx, array.Next, source, self);
                if (ReferenceEquals(mappedNext, array.Next))
                    return array;
                return new ArraySig(mappedNext, array.Rank, array.Sizes, array.LowerBounds);
            }
            var byRef = sig as ByRefSig;
            if (byRef != null) {
                var mappedNext = MapTypeSig(ctx, byRef.Next, source, self);
                return ReferenceEquals(mappedNext, byRef.Next) ? byRef : new ByRefSig(mappedNext);
            }
            var ptr = sig as PtrSig;
            if (ptr != null) {
                var mappedNext = MapTypeSig(ctx, ptr.Next, source, self);
                return ReferenceEquals(mappedNext, ptr.Next) ? ptr : new PtrSig(mappedNext);
            }
            var pinned = sig as PinnedSig;
            if (pinned != null) {
                var mappedNext = MapTypeSig(ctx, pinned.Next, source, self);
                return ReferenceEquals(mappedNext, pinned.Next) ? pinned : new PinnedSig(mappedNext);
            }
            return sig;
        }

        static MethodSig MapMethodSig(Context ctx, MethodSig sig, TypeDef source, GenericInstSig self) {
            if (sig == null)
                return null;
            var retType = MapTypeSig(ctx, sig.RetType, source, self);
            var changed = !ReferenceEquals(retType, sig.RetType);
            var parameters = new List<TypeSig>(sig.Params.Count);
            foreach (var param in sig.Params) {
                var mapped = MapTypeSig(ctx, param, source, self);
                if (!ReferenceEquals(mapped, param))
                    changed = true;
                parameters.Add(mapped);
            }
            List<TypeSig> afterSentinel = null;
            if (sig.ParamsAfterSentinel != null) {
                afterSentinel = new List<TypeSig>(sig.ParamsAfterSentinel.Count);
                foreach (var param in sig.ParamsAfterSentinel) {
                    var mapped = MapTypeSig(ctx, param, source, self);
                    if (!ReferenceEquals(mapped, param))
                        changed = true;
                    afterSentinel.Add(mapped);
                }
            }
            if (!changed)
                return sig;
            var result = new MethodSig(sig.CallingConvention, sig.GenParamCount, retType, parameters, afterSentinel);
            return result;
        }

        static TypeDef TryResolveTypeDef(TypeRef typeRef) {
            if (typeRef == null)
                return null;
            try {
                return typeRef.ResolveTypeDef();
            }
            catch {
                return null;
            }
        }

        static string UniqueFieldName(Context ctx, TypeDef template) {
            while (true) {
                string name = MetadataProtectionUtils.RandomName(ctx.Random, 3, 8);
                if (!template.Fields.Any(f => f.Name == name))
                    return name;
            }
        }

        static string UniqueMethodName(Context ctx, TypeDef template) {
            while (true) {
                string name = MetadataProtectionUtils.RandomName(ctx.Random, 3, 8);
                if (!template.Methods.Any(m => m.Name == name))
                    return name;
            }
        }

        static string UniquePropertyName(Context ctx, TypeDef template) {
            while (true) {
                string name = MetadataProtectionUtils.RandomName(ctx.Random, 3, 8);
                if (!template.Properties.Any(p => p.Name == name))
                    return name;
            }
        }

        static string UniqueEventName(Context ctx, TypeDef template) {
            while (true) {
                string name = MetadataProtectionUtils.RandomName(ctx.Random, 3, 8);
                if (!template.Events.Any(e => e.Name == name))
                    return name;
            }
        }
    }
}
