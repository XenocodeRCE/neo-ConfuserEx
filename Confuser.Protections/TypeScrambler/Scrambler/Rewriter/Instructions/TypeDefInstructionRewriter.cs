using dnlib.DotNet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using dnlib.DotNet.Emit;

namespace Confuser.Protections.TypeScramble.Scrambler.Rewriter.Instructions {
    class TypeDefInstructionRewriter : InstructionRewriter<TypeDef> {
        public override void ProcessOperand(TypeService service, MethodDef method, IList<Instruction> body, ref int index, TypeDef operand) {
            ScannedItem t = service.GetItem(operand.MDToken);
            if (t == null || !t.IsScrambled) {
                return;
            }

            var normalized = service.NormalizeTypeDefOrRef(operand, method.DeclaringType);
            if (!ReferenceEquals(normalized, operand))
                body[index].Operand = normalized;
        }
    }
}
