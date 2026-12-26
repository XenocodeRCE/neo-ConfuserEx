using Confuser.Core;
using Confuser.Protections.TypeScramble.Scrambler;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Confuser.Protections.TypeScramble {
    class AnalyzePhase : ProtectionPhase {

        const int DefaultMaxGenericParameters = 128;

        public AnalyzePhase(TypeScrambleProtection parent) : base(parent){
        }

        public override ProtectionTargets Targets => ProtectionTargets.Types | ProtectionTargets.Methods;

        public override string Name => "Type scanner";

        protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {

            CreateGenericsForTypes(context, parameters);
            CreateGenericsForMethods(context, parameters);
        }


        private void CreateGenericsForTypes(ConfuserContext context, ProtectionParameters parameters) {
            TypeService service = context.Registry.GetService<TypeService>();
            var candidates = new List<ScannedType>();

            var derivedTypes = new HashSet<TypeDef>();
            foreach (var module in context.Modules) {
                foreach (var type in module.GetTypes()) {
                    var baseDef = type.BaseType as TypeDef;
                    if (baseDef != null)
                        derivedTypes.Add(baseDef);
                }
            }

            IEnumerable<TypeDef> types = parameters.Targets.OfType<TypeDef>()
                .OrderBy(t => t.MDToken.Raw);

            foreach (TypeDef type in types.WithProgress(context.Logger)) {
                if (!CanScrambleType(type, derivedTypes))
                    continue;

                int maxGenericParameters = GetMaxGenericParameters(context, parameters, type);
                var scanned = new ScannedType(service, type, maxGenericParameters);
                scanned.Scan();
                if (scanned.IsScrambled)
                    candidates.Add(scanned);
                context.CheckCancellation();
            }

            foreach (var scanned in FilterAcyclic(candidates)) {
                service.AddScannedItem(scanned);
                context.CheckCancellation();
            }
        }

        private static List<ScannedType> FilterAcyclic(IList<ScannedType> candidates) {
            if (candidates.Count == 0)
                return new List<ScannedType>();

            var byType = new Dictionary<TypeDef, ScannedType>();
            foreach (var candidate in candidates) {
                byType[candidate.TargetType] = candidate;
            }

            var dependencies = new Dictionary<ScannedType, HashSet<ScannedType>>();
            foreach (var candidate in candidates) {
                var deps = new HashSet<ScannedType>();
                foreach (var trueType in candidate.TrueTypes) {
                    CollectCandidateTypes(trueType, byType, deps);
                }
                dependencies[candidate] = deps;
            }

            var cyclic = new HashSet<ScannedType>();
            foreach (var start in candidates) {
                var visited = new HashSet<ScannedType>();
                var stack = new Stack<ScannedType>();
                foreach (var dep in dependencies[start]) {
                    stack.Push(dep);
                }

                bool inCycle = false;
                while (stack.Count > 0) {
                    var current = stack.Pop();
                    if (current == start) {
                        inCycle = true;
                        break;
                    }
                    if (!visited.Add(current))
                        continue;
                    foreach (var dep in dependencies[current]) {
                        stack.Push(dep);
                    }
                }

                if (inCycle)
                    cyclic.Add(start);
            }

            return candidates.Where(c => !cyclic.Contains(c)).ToList();
        }

        private static void CollectCandidateTypes(TypeSig sig, IDictionary<TypeDef, ScannedType> byType, ISet<ScannedType> result) {
            if (sig == null)
                return;

            var genericInst = sig as GenericInstSig;
            if (genericInst != null) {
                CollectCandidateTypes(genericInst.GenericType, byType, result);
                foreach (var arg in genericInst.GenericArguments) {
                    CollectCandidateTypes(arg, byType, result);
                }
                return;
            }

            var nonLeaf = sig as NonLeafSig;
            if (nonLeaf != null) {
                CollectCandidateTypes(nonLeaf.Next, byType, result);
                return;
            }

            var typeDefOrRef = sig as TypeDefOrRefSig;
            if (typeDefOrRef != null) {
                var def = typeDefOrRef.TypeDefOrRef as TypeDef;
                if (def == null) {
                    var typeRef = typeDefOrRef.TypeDefOrRef as TypeRef;
                    if (typeRef != null && (typeRef.ResolutionScope is ModuleDef || typeRef.ResolutionScope is ModuleRef)) {
                        try {
                            def = typeRef.ResolveTypeDef();
                        } catch {
                            def = null;
                        }
                    }
                }

                if (def != null) {
                    ScannedType scanned;
                    if (byType.TryGetValue(def, out scanned))
                        result.Add(scanned);
                }
            }
        }

        static bool CanScrambleType(TypeDef type, ISet<TypeDef> derivedTypes) {
            if (type == null || type.Module == null)
                return false;
            if (type.IsNested || type.NestedTypes.Count > 0)
                return false;
            if (type.IsInterface || type.IsEnum || type.IsDelegate || type.IsValueType)
                return false;
            if (type.HasGenericParameters)
                return false;
            if (type.IsPublic)
                return false;
            if (type.CustomAttributes.Count > 0)
                return false;
            if (type.Interfaces.Count > 0)
                return false;
            if (type.Events.Count > 0)
                return false;
            if (type.BaseType == null || type.BaseType.FullName != "System.Object")
                return false;
            if (type.IsAbstract && !type.IsSealed)
                return false;
            if (type.IsExplicitLayout || type.IsImport)
                return false;
            if (type.Module.EntryPoint != null && type.Module.EntryPoint.DeclaringType == type)
                return false;
            if (derivedTypes.Contains(type))
                return false;
            if (type.Methods.Any(m => m.IsVirtual || m.IsAbstract || m.IsPinvokeImpl || !m.IsManaged))
                return false;

            bool hasField = false;
            foreach (var field in type.Fields) {
                if (field.IsLiteral)
                    continue;
                hasField = true;
                if (field.HasFieldRVA || field.HasFieldMarshal)
                    return false;
                if (field.FieldType == null || field.FieldType.ContainsGenericParameter)
                    return false;
                if (HasUnsupportedType(field.FieldType))
                    return false;
            }

            return hasField;
        }

        static bool HasUnsupportedType(TypeSig sig) {
            if (sig == null)
                return true;
            if (sig.IsByRef || sig.IsPointer || sig is FnPtrSig)
                return true;

            var genericInst = sig as GenericInstSig;
            if (genericInst != null) {
                foreach (var arg in genericInst.GenericArguments) {
                    if (HasUnsupportedType(arg))
                        return true;
                }
                return false;
            }

            var nonLeaf = sig as NonLeafSig;
            if (nonLeaf != null)
                return HasUnsupportedType(nonLeaf.Next);

            return false;
        }

        static int GetMaxGenericParameters(ConfuserContext context, ProtectionParameters parameters, IDnlibDef target) {
            int maxGenericParameters = parameters.GetParameter<int>(context, target, "maxGenericParams", DefaultMaxGenericParameters);
            if (maxGenericParameters < 0)
                maxGenericParameters = DefaultMaxGenericParameters;
            if (maxGenericParameters > ushort.MaxValue)
                maxGenericParameters = ushort.MaxValue;
            return maxGenericParameters;
        }

        private void CreateGenericsForMethods(ConfuserContext context, ProtectionParameters parameters) {
            TypeService service = context.Registry.GetService<TypeService>();
            var scannedMethods = new List<ScannedMethod>();
            var scannedByMethod = new Dictionary<MethodDef, ScannedMethod>();

            IEnumerable<MethodDef> methods = parameters.Targets.OfType<MethodDef>()
                .OrderBy(m => m.MDToken.Raw);

            foreach(MethodDef method in methods.WithProgress(context.Logger)) {
                if (service.IsTypeScrambled(method.DeclaringType))
                    continue;
                if (!CanScrambleMethod(method))
                    continue;

                int maxGenericParameters = GetMaxGenericParameters(context, parameters, method);

                var scanned = new ScannedMethod(service, method, maxGenericParameters);
                service.AddScannedItem(scanned);
                scannedMethods.Add(scanned);
                scannedByMethod[method] = scanned;
                context.CheckCancellation();
            }

            PropagateTrueTypes(scannedMethods, scannedByMethod);
        }

        static void PropagateTrueTypes(IList<ScannedMethod> scannedMethods, IDictionary<MethodDef, ScannedMethod> scannedByMethod) {
            var callEdges = new Dictionary<ScannedMethod, List<ScannedMethod>>();

            foreach (var caller in scannedMethods) {
                var targets = new List<ScannedMethod>();
                var seen = new HashSet<ScannedMethod>();

                if (caller.TargetMethod.HasBody) {
                    foreach (var instruction in caller.TargetMethod.Body.Instructions) {
                        var methodDef = instruction.Operand as MethodDef;
                        if (methodDef == null)
                            continue;

                        ScannedMethod callee;
                        if (!scannedByMethod.TryGetValue(methodDef, out callee))
                            continue;
                        if (callee == caller)
                            continue;
                        if (!seen.Add(callee))
                            continue;

                        targets.Add(callee);
                    }
                }

                callEdges[caller] = targets;
            }

            bool changed;
            do {
                changed = false;
                foreach (var caller in scannedMethods) {
                    if (caller.Generics.Count >= caller.MaxGenericParameters)
                        continue;

                    foreach (var callee in callEdges[caller]) {
                        if (caller.PropagateTypesFrom(callee))
                            changed = true;
                        if (caller.Generics.Count >= caller.MaxGenericParameters)
                            break;
                    }
                }
            } while (changed);
        }

        static bool CanScrambleMethod(MethodDef method) {
            if (method == null || method.Module == null || method.DeclaringType == null)
                return false;
            if (method.Module.EntryPoint == method)
                return false;
            if (!method.IsManaged)
                return false;
            if (!method.HasBody)
                return false;
            if (method.HasOverrides || method.IsAbstract || method.IsVirtual)
                return false;
            if (method.IsConstructor || method.IsGetter || method.IsSetter)
                return false;
            if (method.DeclaringType.IsInterface || method.DeclaringType.IsDelegate)
                return false;
            if (method.DeclaringType.IsComImport() || method.DeclaringType.IsGlobalModuleType)
                return false;
            if (method.DeclaringType.HasGenericParameters || method.HasGenericParameters)
                return false;
            if (method.IsPinvokeImpl)
                return false;
            if (method.DeclaringType.FindMethods(method.Name).Take(2).Count() > 1)
                return false;
            if (method.MethodSig != null) {
                if (method.MethodSig.RetType.IsByRef || method.MethodSig.RetType.IsPointer)
                    return false;
                foreach (TypeSig param in method.MethodSig.Params) {
                    if (param.IsByRef || param.IsPointer)
                        return false;
                }
            }
            return true;
        }
    }
}
