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

            //CreateGenericsForTypes(context, parameters.Targets.OfType<TypeDef>().WithProgress(context.Logger));

            CreateGenericsForMethods(context, parameters);
        }


        private void CreateGenericsForTypes(ConfuserContext context, IEnumerable<TypeDef> types) {
            TypeService service = context.Registry.GetService<TypeService>();

            foreach (TypeDef type in types) {
                if(type.Module.EntryPoint.DeclaringType != type) {
                    service.AddScannedItem(new ScannedType(type));
                    context.CheckCancellation();
                }
                
            }
        }

        private void CreateGenericsForMethods(ConfuserContext context, ProtectionParameters parameters) {
            TypeService service = context.Registry.GetService<TypeService>();
            var scannedMethods = new List<ScannedMethod>();
            var scannedByMethod = new Dictionary<MethodDef, ScannedMethod>();

            IEnumerable<MethodDef> methods = parameters.Targets.OfType<MethodDef>()
                .OrderBy(m => m.MDToken.Raw);

            foreach(MethodDef method in methods.WithProgress(context.Logger)) {
                if (!CanScrambleMethod(method))
                    continue;

                int maxGenericParameters = parameters.GetParameter<int>(context, method, "maxGenericParams", DefaultMaxGenericParameters);
                if (maxGenericParameters < 0)
                    maxGenericParameters = DefaultMaxGenericParameters;
                if (maxGenericParameters > ushort.MaxValue)
                    maxGenericParameters = ushort.MaxValue;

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
