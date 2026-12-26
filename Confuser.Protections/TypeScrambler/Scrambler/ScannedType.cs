using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using dnlib.DotNet;

namespace Confuser.Protections.TypeScramble.Scrambler {
    public class ScannedType : ScannedItem {
        public TypeDef TargetType { get; private set; }

        public ScannedType(TypeService service, TypeDef _t, int maxGenericParameters = int.MaxValue) : base(service) {
            TargetType = _t;
            Module = _t.Module;
            MaxGenericParameters = maxGenericParameters;
        }

        protected override GenericSig CreateGenericSignature(GenericParam gp) => new GenericVar(gp.Number);

        public override void Scan() {
            foreach(var field in TargetType.Fields) {
                if (field.IsLiteral)
                    continue;
                RegisterGeneric(field.FieldType);
            }
        }

        public override void PrepairGenerics() {
            if (Generics.Count == 0)
                return;

            foreach (var generic in Generics.Values.OrderBy(g => g.Number)) {
                TargetType.GenericParameters.Add(generic);
            }

            ApplyGenericConstraints();

            foreach (var field in TargetType.Fields) {
                if (field.IsLiteral)
                    continue;
                field.FieldType = ConvertToGenericIfAvalible(field.FieldType);
            }
        }

        public override MDToken GetToken() => TargetType.MDToken;

        public override ClassOrValueTypeSig GetTarget() {
            if (TargetType.IsValueType)
                return new ValueTypeSig(TargetType);
            return new ClassSig(TargetType);
        }
    }
}
