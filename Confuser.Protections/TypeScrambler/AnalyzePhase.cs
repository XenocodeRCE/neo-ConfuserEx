using Confuser.Core;
using Confuser.Core.Services;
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
        const int DefaultGenericNoise = 2;

        class ScrambleSettings {
            public int MaxGenericParameters;
            public bool ShuffleGenerics;
            public int GenericNoise;
            public bool GenericConstraints;
            public bool ScramblePublic;
        }

        public AnalyzePhase(TypeScrambleProtection parent) : base(parent){
        }

        public override ProtectionTargets Targets => ProtectionTargets.Types | ProtectionTargets.Methods;

        public override string Name => "Type scanner";

        protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {

            ExtractEntryPoints(context, parameters);
            CreateGenericsForTypes(context, parameters);
            CreateGenericsForMethods(context, parameters);
        }

        private void ExtractEntryPoints(ConfuserContext context, ProtectionParameters parameters) {
            foreach (var module in context.Modules) {
                var entryPoint = module.EntryPoint;
                if (entryPoint == null || !entryPoint.HasBody || !parameters.Targets.Contains(entryPoint))
                    continue;
                if (entryPoint.HasGenericParameters || entryPoint.DeclaringType == null ||
                    entryPoint.DeclaringType.IsNested || entryPoint.DeclaringType.HasGenericParameters)
                    continue;
                if (!parameters.GetParameter<bool>(context, entryPoint, "entryPointTrampoline", true))
                    continue;

                var marker = context.Registry.GetService<IMarkerService>();
                var random = context.Registry.GetService<IRandomService>()
                    .GetRandomGenerator("TypeScrambler:entry:" + module.Mvid);

                var wrapperType = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "Object"));
                wrapperType.Attributes = TypeAttributes.NotPublic | TypeAttributes.Abstract |
                    TypeAttributes.Sealed | TypeAttributes.AnsiClass | TypeAttributes.AutoLayout |
                    TypeAttributes.BeforeFieldInit;
                module.Types.Add(wrapperType);
                marker.Mark(wrapperType, Parent);

                var wrapperMethod = new MethodDefUser(
                    MetadataProtectionUtils.RandomName(random, 3, 7),
                    entryPoint.MethodSig.Clone(),
                    entryPoint.ImplAttributes,
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
                wrapperType.Methods.Add(wrapperMethod);
                marker.Mark(wrapperMethod, Parent);

                foreach (var attribute in entryPoint.CustomAttributes.ToList()) {
                    entryPoint.CustomAttributes.Remove(attribute);
                    wrapperMethod.CustomAttributes.Add(attribute);
                }

                var access = entryPoint.Attributes & MethodAttributes.MemberAccessMask;
                if (access != MethodAttributes.Public && access != MethodAttributes.Assembly) {
                    entryPoint.Attributes = (entryPoint.Attributes & ~MethodAttributes.MemberAccessMask) |
                        MethodAttributes.Assembly;
                }

                var body = new CilBody();
                for (int i = 0; i < entryPoint.MethodSig.Params.Count; i++)
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, wrapperMethod.Parameters[i]));
                body.Instructions.Add(Instruction.Create(OpCodes.Call, entryPoint));
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                wrapperMethod.Body = body;

                module.EntryPoint = wrapperMethod;
            }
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
            var settingsByType = new Dictionary<ScannedType, ScrambleSettings>();

            foreach (TypeDef type in types.WithProgress(context.Logger)) {
                var settings = GetSettings(context, parameters, type);
                if (!CanScrambleType(type, derivedTypes, settings.ScramblePublic))
                    continue;

                var scanned = new ScannedType(service, type, settings.MaxGenericParameters);
                scanned.AddGenericConstraints = settings.GenericConstraints;
                scanned.Scan();
                candidates.Add(scanned);
                settingsByType[scanned] = settings;
                context.CheckCancellation();
            }

            foreach (var scanned in FilterAcyclic(candidates)) {
                var settings = settingsByType[scanned];
                var random = GetRandom(context, scanned);
                bool seeded = false;
                if (!scanned.IsScrambled && scanned.TargetType.Methods.Count > 0) {
                    AddNoiseGenerics(scanned, Math.Max(1, settings.GenericNoise));
                    seeded = true;
                }
                service.AddScannedItem(scanned);
                if (scanned.IsScrambled) {
                    if (!seeded && settings.GenericNoise > 0)
                        AddNoiseGenerics(scanned, settings.GenericNoise);
                    if (settings.ShuffleGenerics)
                        scanned.ShuffleGenerics(random);
                    RandomizeGenericNames(scanned, random);
                }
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

        static bool CanScrambleType(TypeDef type, ISet<TypeDef> derivedTypes, bool scramblePublic) {
            if (type == null || type.Module == null)
                return false;
            if (type.IsNested || type.NestedTypes.Count > 0)
                return false;
            if (type.IsInterface || type.IsEnum || type.IsDelegate)
                return false;
            if (type.HasGenericParameters)
                return false;
            if (!scramblePublic && type.IsPublic)
                return false;
            if (type.CustomAttributes.Count > 0)
                return false;
            if (type.Interfaces.Count > 0)
                return false;
            if (type.IsValueType) {
                if (type.BaseType == null || type.BaseType.FullName != "System.ValueType")
                    return false;
            } else if (type.BaseType == null || type.BaseType.FullName != "System.Object") {
                return false;
            }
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

            return hasField || type.Methods.Count > 0;
        }

        static bool HasUnsupportedType(TypeSig sig) {
            if (sig == null)
                return true;
            if (sig.IsByRef || sig.IsPointer || sig is FnPtrSig || sig is ModifierSig || sig is PinnedSig)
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

        static ScrambleSettings GetSettings(ConfuserContext context, ProtectionParameters parameters, IDnlibDef target) {
            var settings = new ScrambleSettings();

            int maxGenericParameters = parameters.GetParameter<int>(context, target, "maxGenericParams", DefaultMaxGenericParameters);
            if (maxGenericParameters < 0)
                maxGenericParameters = DefaultMaxGenericParameters;
            if (maxGenericParameters > ushort.MaxValue)
                maxGenericParameters = ushort.MaxValue;
            settings.MaxGenericParameters = maxGenericParameters;

            settings.ShuffleGenerics = parameters.GetParameter<bool>(context, target, "shuffleGenerics", true);

            int noise = parameters.GetParameter<int>(context, target, "genericNoise", DefaultGenericNoise);
            if (noise < 0)
                noise = 0;
            if (noise > 1024)
                noise = 1024;
            settings.GenericNoise = noise;

            string mode = parameters.GetParameter<string>(context, target, "mode", null);
            bool? explicitConstraints = parameters.GetParameter<bool?>(context, target, "genericConstraints", null);
            bool defaultConstraints = mode != null && string.Equals(mode, "verifiable", StringComparison.OrdinalIgnoreCase);
            settings.GenericConstraints = explicitConstraints.HasValue ? explicitConstraints.Value : defaultConstraints;
            settings.ScramblePublic = parameters.GetParameter<bool>(context, target, "scramblePublic", false);
            return settings;
        }

        static void AddNoiseGenerics(ScannedItem item, int count) {
            if (item == null || item.Module == null || count <= 0)
                return;

            var corLib = item.Module.CorLibTypes;
            var candidates = new TypeSig[] {
                corLib.Object, corLib.String, corLib.Boolean, corLib.Char,
                corLib.SByte, corLib.Byte, corLib.Int16, corLib.UInt16,
                corLib.Int32, corLib.UInt32, corLib.Int64, corLib.UInt64,
                corLib.Single, corLib.Double, corLib.IntPtr, corLib.UIntPtr
            };

            int added = 0;
            foreach (var candidate in candidates) {
                if (added >= count || item.Generics.Count >= item.MaxGenericParameters)
                    break;
                if (item.RegisterGeneric(candidate))
                    added++;
            }
        }

        static RandomGenerator GetRandom(ConfuserContext context, ScannedItem item) {
            var randomService = context.Registry.GetService<IRandomService>();
            string id = "TypeScrambler:" + item.Module.Mvid + ":" + item.GetToken().Raw;
            return randomService.GetRandomGenerator(id);
        }

        static bool IsMethodVisibleOutsideAssembly(MethodDef method) {
            if (method == null || method.DeclaringType == null)
                return true;

            var type = method.DeclaringType;
            while (type != null) {
                if (type.IsNested) {
                    if (!type.IsNestedPublic)
                        return false;
                } else if (!type.IsPublic) {
                    return false;
                }
                type = type.DeclaringType;
            }

            return method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;
        }

        private void CreateGenericsForMethods(ConfuserContext context, ProtectionParameters parameters) {
            TypeService service = context.Registry.GetService<TypeService>();
            var scannedMethods = new List<ScannedMethod>();
            var scannedByMethod = new Dictionary<MethodDef, ScannedMethod>();
            var settingsByMethod = new Dictionary<ScannedMethod, ScrambleSettings>();

            IEnumerable<MethodDef> methods = parameters.Targets.OfType<MethodDef>()
                .OrderBy(m => m.MDToken.Raw);

            foreach(MethodDef method in methods.WithProgress(context.Logger)) {
                if (!CanScrambleMethod(method))
                    continue;

                var settings = GetSettings(context, parameters, method);
                if (!settings.ScramblePublic && IsMethodVisibleOutsideAssembly(method))
                    continue;

                var scanned = new ScannedMethod(service, method, settings.MaxGenericParameters);
                scanned.AddGenericConstraints = settings.GenericConstraints;
                service.AddScannedItem(scanned);
                scannedMethods.Add(scanned);
                scannedByMethod[method] = scanned;
                settingsByMethod[scanned] = settings;
                context.CheckCancellation();
            }

            PropagateTrueTypes(scannedMethods, scannedByMethod);

            foreach (var scanned in scannedMethods) {
                var settings = settingsByMethod[scanned];
                if (!scanned.IsScrambled)
                    continue;
                var random = GetRandom(context, scanned);
                if (settings.GenericNoise > 0)
                    AddNoiseGenerics(scanned, settings.GenericNoise);
                if (settings.ShuffleGenerics)
                    scanned.ShuffleGenerics(random);
                RandomizeGenericNames(scanned, random);
            }
        }

        static void RandomizeGenericNames(ScannedItem item, RandomGenerator random) {
            if (item == null || random == null)
                return;
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var generic in item.Generics.Values) {
                string name;
                do {
                    name = MetadataProtectionUtils.RandomName(random, 1, 4);
                } while (!used.Add(name));
                generic.Name = name;
            }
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
            if (method.MethodSig != null) {
                if (method.MethodSig.RetType.IsPointer || method.MethodSig.RetType is FnPtrSig ||
                    method.MethodSig.RetType is ModifierSig)
                    return false;
                foreach (TypeSig param in method.MethodSig.Params) {
                    if (param.IsPointer || param is FnPtrSig || param is ModifierSig)
                        return false;
                }
            }
            return true;
        }
    }
}
