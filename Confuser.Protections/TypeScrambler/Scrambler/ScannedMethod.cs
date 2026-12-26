using Confuser.Protections.TypeScramble.Scrambler.Analyzers;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Confuser.Protections.TypeScramble.Scrambler {
    public class ScannedMethod : ScannedItem {

        public MethodDef TargetMethod { get; private set; }

        ContextAnalyzerFactory analyzers;

        public ScannedMethod(TypeService service, MethodDef target, int maxGenericParameters = int.MaxValue) : base(service) {

            TargetMethod = target;
            Module = target.Module;
            MaxGenericParameters = maxGenericParameters;

            GenericCount = (ushort)TargetMethod.GenericParameters.Count();

            analyzers = new ContextAnalyzerFactory(this) {
                new MemberRefAnalyzer(),
                new TypeRefAnalyzer(),
                new MethodSpecAnalyzer()
            };

        }

        protected override TypeSig NormalizeType(TypeSig t) {
            return Service == null ? t : Service.NormalizeTypeSig(t, null);
        }

        public override void Scan() {

             if (TargetMethod.HasBody)
            {
                foreach (var v in TargetMethod.Body.Variables)
                {
                    RegisterGeneric(v.Type);
                }
            }
            
            if (TargetMethod.ReturnType != TargetMethod.Module.CorLibTypes.Void) {
                RegisterGeneric(TargetMethod.ReturnType);
            }
            foreach (var param in TargetMethod.Parameters) {
                if (param.Index == 0 && !TargetMethod.IsStatic) {
                    continue;
                }
                RegisterGeneric(param.Type);
            }

            if (TargetMethod.HasBody) {
                foreach (var i in TargetMethod.Body.Instructions) {
                    if(i.Operand != null) {
                        analyzers.Analyze(i.Operand);
                    }
                }
            }
        }

        public override void PrepairGenerics() {
            if (Generics.Count == 0)
                return;

            foreach (var generic in Generics.Values.OrderBy(g => g.Number)) {
                TargetMethod.GenericParameters.Add(generic);
            }

            ApplyGenericConstraints();

            if (TargetMethod.HasBody)
            {
                foreach (var v in TargetMethod.Body.Variables)
                {
                    v.Type = ConvertToGenericIfAvalible(v.Type);
                }
            }

            foreach (var p in TargetMethod.Parameters) {
                if (p.Index == 0 && !TargetMethod.IsStatic) {
                    continue;
                }
                p.Type = ConvertToGenericIfAvalible(p.Type);
                p.Name = string.Empty;
            }

            if (TargetMethod.ReturnType != TargetMethod.Module.CorLibTypes.Void) {
                TargetMethod.ReturnType = ConvertToGenericIfAvalible(TargetMethod.ReturnType);
            }

            TargetMethod.MethodSig.GenParamCount = (uint)TargetMethod.GenericParameters.Count;
            TargetMethod.MethodSig.Generic = true;
        }

        public override MDToken GetToken() {
            return TargetMethod.MDToken;
        }

        public override ClassOrValueTypeSig GetTarget() {
            if (TargetMethod.DeclaringType.IsValueType)
                return new ValueTypeSig(TargetMethod.DeclaringType);
            return new ClassSig(TargetMethod.DeclaringType);
        }
    }
}
