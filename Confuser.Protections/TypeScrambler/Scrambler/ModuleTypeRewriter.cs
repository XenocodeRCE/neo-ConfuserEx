using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Confuser.Protections.TypeScramble.Scrambler {
    class ModuleTypeRewriter {

        private readonly TypeService service;
        private readonly Dictionary<ModuleDef, IMethod> methodFromHandleOverloads = new Dictionary<ModuleDef, IMethod>();

        public ModuleTypeRewriter(TypeService service) {
            this.service = service;
        }

        public void Rewrite(ModuleDef module) {
            if (module == null || !service.HasScannedTypes)
                return;

            foreach (var type in module.GetTypes().ToList()) {
                RewriteType(type);
            }
        }

        private void RewriteType(TypeDef type) {
            TypeDef context = type;

            if (type.BaseType != null) {
                var newBase = service.NormalizeTypeDefOrRef(type.BaseType, context);
                if (!ReferenceEquals(newBase, type.BaseType))
                    type.BaseType = newBase;
            }

            foreach (var iface in type.Interfaces) {
                var newIface = service.NormalizeTypeDefOrRef(iface.Interface, context);
                if (!ReferenceEquals(newIface, iface.Interface))
                    iface.Interface = newIface;
            }

            foreach (var genericParam in type.GenericParameters) {
                foreach (var constraint in genericParam.GenericParamConstraints) {
                    var newConstraint = service.NormalizeTypeDefOrRef(constraint.Constraint, context);
                    if (!ReferenceEquals(newConstraint, constraint.Constraint))
                        constraint.Constraint = newConstraint;
                }
            }

            foreach (var field in type.Fields) {
                if (field.IsLiteral)
                    continue;
                var newType = service.NormalizeTypeSig(field.FieldType, context);
                if (!ReferenceEquals(newType, field.FieldType))
                    field.FieldType = newType;
            }

            foreach (var property in type.Properties) {
                if (property.PropertySig != null)
                    service.NormalizeMethodBaseSigInPlace(property.PropertySig, context);
            }

            foreach (var ev in type.Events) {
                if (ev.EventType != null) {
                    var newEventType = service.NormalizeTypeDefOrRef(ev.EventType, context);
                    if (!ReferenceEquals(newEventType, ev.EventType))
                        ev.EventType = newEventType;
                }
            }

            foreach (var method in type.Methods) {
                RewriteMethod(method, context);
            }
        }

        private void RewriteMethod(MethodDef method, TypeDef context) {
            if (method.MethodSig != null) {
                service.NormalizeMethodBaseSigInPlace(method.MethodSig, context);
            }

            if (!method.HasBody)
                return;

            var body = method.Body;
            foreach (var variable in body.Variables) {
                var newType = service.NormalizeTypeSig(variable.Type, context);
                if (!ReferenceEquals(newType, variable.Type))
                    variable.Type = newType;
            }

            foreach (var handler in body.ExceptionHandlers) {
                if (handler.CatchType != null) {
                    var newCatch = service.NormalizeTypeDefOrRef(handler.CatchType, context);
                    if (!ReferenceEquals(newCatch, handler.CatchType))
                        handler.CatchType = newCatch;
                }
            }

            for (int i = 0; i < body.Instructions.Count; i++) {
                RewriteInstruction(method.Module, context, method, body.Instructions, i);
            }

            FixMethodHandles(method.Module, body);
        }

        private void FixMethodHandles(ModuleDef module, CilBody body) {
            var instructions = body.Instructions;
            for (int i = 0; i + 1 < instructions.Count; i++) {
                var ldtoken = instructions[i];
                if (ldtoken.OpCode.Code != Code.Ldtoken)
                    continue;

                var targetMethod = ldtoken.Operand as IMethod;
                if (targetMethod == null)
                    continue;

                var declaringType = targetMethod.DeclaringType;
                if (!IsScrambledGenericInstantiation(declaringType))
                    continue;

                var call = instructions[i + 1];
                var callMethod = call.Operand as IMethod;
                if (callMethod == null || callMethod.Name != "GetMethodFromHandle" || callMethod.MethodSig == null)
                    continue;
                if (callMethod.MethodSig.Params.Count != 1)
                    continue;

                instructions.Insert(i + 1, Instruction.Create(OpCodes.Ldtoken, declaringType));
                instructions[i + 2].Operand = GetMethodFromHandleOverload(module);
                i++;
            }
        }

        private bool IsScrambledGenericInstantiation(ITypeDefOrRef declaringType) {
            var typeSpec = declaringType as TypeSpec;
            if (typeSpec == null)
                return false;

            var genericInst = typeSpec.TypeSig as GenericInstSig;
            if (genericInst == null)
                return false;

            var typeDef = genericInst.GenericType.TypeDefOrRef as TypeDef;
            return typeDef != null && service.IsTypeScrambled(typeDef);
        }

        private IMethod GetMethodFromHandleOverload(ModuleDef module) {
            IMethod method;
            if (methodFromHandleOverloads.TryGetValue(module, out method))
                return method;

            var methodBase = typeof(MethodBase).GetMethod(
                "GetMethodFromHandle",
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(RuntimeMethodHandle), typeof(RuntimeTypeHandle) },
                null);
            method = module.Import(methodBase);
            methodFromHandleOverloads[module] = method;
            return method;
        }

        private void RewriteInstruction(ModuleDef module, TypeDef context, MethodDef caller, IList<Instruction> instructions, int index) {
            var instruction = instructions[index];
            var operand = instruction.Operand;
            if (operand == null)
                return;

            if (operand is MethodSpec) {
                var newSpec = RewriteMethodSpec(module, (MethodSpec)operand, context);
                if (newSpec != null)
                    instruction.Operand = newSpec;
                return;
            }

            if (operand is MemberRef) {
                var newRef = RewriteMemberRef(module, (MemberRef)operand, context);
                if (newRef != null)
                    instruction.Operand = newRef;
                return;
            }

            if (operand is TypeDef || operand is TypeRef || operand is TypeSpec) {
                var typeRef = (ITypeDefOrRef)operand;
                var newType = service.NormalizeTypeDefOrRef(typeRef, context);
                if (!ReferenceEquals(newType, typeRef))
                    instruction.Operand = newType;
                return;
            }

            if (operand is MethodDef) {
                var target = (MethodDef)operand;
                var newMethod = RewriteMethodDef(module, target, context);
                var scannedTarget = service.GetItem(target.MDToken) as ScannedMethod;
                if (scannedTarget != null && scannedTarget.IsScrambled) {
                    var scannedCaller = caller != null ? service.GetItem(caller.MDToken) as ScannedMethod : null;
                    var genericSig = scannedTarget.CreateGenericMethodSig(scannedCaller);
                    instruction.Operand = new MethodSpecUser(newMethod ?? (IMethodDefOrRef)target, genericSig);
                } else if (newMethod != null) {
                    instruction.Operand = newMethod;
                }
                return;
            }

            if (operand is FieldDef) {
                var newField = RewriteFieldDef(module, (FieldDef)operand, context);
                if (newField != null)
                    instruction.Operand = newField;
            }
        }

        private ITypeDefOrRef GetMemberParent(ScannedType scannedType, TypeDef declaringType, TypeDef context) {
            TypeSig parentSig = declaringType == context
                ? service.GetSelfTypeSig(scannedType)
                : service.GetCanonicalTypeSig(scannedType);
            return new TypeSpecUser(parentSig);
        }

        private MemberRef RewriteMethodDef(ModuleDef module, MethodDef target, TypeDef context) {
            if (target == null || target.MethodSig == null)
                return null;

            var scannedType = service.GetScannedType(target.DeclaringType);
            if (scannedType == null || !scannedType.IsScrambled)
                return null;

            var parent = GetMemberParent(scannedType, target.DeclaringType, context);
            var sig = service.NormalizeMethodSig(target.MethodSig, target.DeclaringType);
            return new MemberRefUser(module, target.Name, sig, parent);
        }

        private MemberRef RewriteFieldDef(ModuleDef module, FieldDef target, TypeDef context) {
            var scannedType = service.GetScannedType(target.DeclaringType);
            if (scannedType == null || !scannedType.IsScrambled)
                return null;

            var parent = GetMemberParent(scannedType, target.DeclaringType, context);
            var fieldType = service.NormalizeTypeSig(target.FieldType, target.DeclaringType);
            return new MemberRefUser(module, target.Name, new FieldSig(fieldType), parent);
        }

        private MemberRef RewriteMemberRef(ModuleDef module, MemberRef memberRef, TypeDef context) {
            bool changed = false;
            IMemberRefParent newClass = memberRef.Class;

            var classType = memberRef.Class as ITypeDefOrRef;
            if (classType != null) {
                var normalizedClass = service.NormalizeTypeDefOrRef(classType, context);
                if (!ReferenceEquals(normalizedClass, classType)) {
                    newClass = (IMemberRefParent)normalizedClass;
                    changed = true;
                }
            }

            var fieldSig = memberRef.FieldSig;
            if (fieldSig != null) {
                var normalizedFieldSig = service.NormalizeFieldSig(fieldSig, context);
                if (!ReferenceEquals(normalizedFieldSig, fieldSig)) {
                    fieldSig = normalizedFieldSig;
                    changed = true;
                }
                if (!changed)
                    return null;
                return new MemberRefUser(module, memberRef.Name, fieldSig, newClass);
            }

            var methodSig = memberRef.MethodSig;
            if (methodSig != null) {
                var normalizedMethodSig = service.NormalizeMethodSig(methodSig, context);
                if (!ReferenceEquals(normalizedMethodSig, methodSig)) {
                    methodSig = normalizedMethodSig;
                    changed = true;
                }
                if (!changed)
                    return null;
                return new MemberRefUser(module, memberRef.Name, methodSig, newClass);
            }

            return null;
        }

        private MethodSpec RewriteMethodSpec(ModuleDef module, MethodSpec methodSpec, TypeDef context) {
            bool changed = false;
            IMethodDefOrRef newMethod = methodSpec.Method;

            if (methodSpec.Method is MethodDef) {
                var memberRef = RewriteMethodDef(module, (MethodDef)methodSpec.Method, context);
                if (memberRef != null) {
                    newMethod = memberRef;
                    changed = true;
                }
            } else if (methodSpec.Method is MemberRef) {
                var memberRef = RewriteMemberRef(module, (MemberRef)methodSpec.Method, context);
                if (memberRef != null) {
                    newMethod = memberRef;
                    changed = true;
                }
            }

            var genericSig = methodSpec.GenericInstMethodSig;
            if (genericSig != null) {
                var oldArgs = genericSig.GenericArguments;
                var newArgs = new TypeSig[oldArgs.Count];
                bool argsChanged = false;
                for (int i = 0; i < oldArgs.Count; i++) {
                    var oldArg = oldArgs[i];
                    var newArg = service.NormalizeTypeSig(oldArg, context);
                    if (!ReferenceEquals(newArg, oldArg))
                        argsChanged = true;
                    newArgs[i] = newArg;
                }
                if (argsChanged) {
                    genericSig = new GenericInstMethodSig(newArgs);
                    changed = true;
                }
            }

            if (!changed)
                return null;

            return new MethodSpecUser(newMethod, genericSig);
        }
    }
}
