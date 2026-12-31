using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.IO;

namespace Confuser.Core
{
    /// <summary>
    ///     Provides a set of utility methods about dnlib
    /// </summary>
    public static class DnlibUtils
    {
        /// <summary>
        ///     Finds all definitions of interest in a module.
        /// </summary>
        /// <param name="module">The module.</param>
        /// <returns>A collection of all required definitions</returns>
        public static IEnumerable<IDnlibDef> FindDefinitions(this ModuleDef module)
        {
            yield return module;
            foreach (TypeDef type in module.GetTypes())
            {
                yield return type;

                foreach (MethodDef method in type.Methods)
                    yield return method;

                foreach (FieldDef field in type.Fields)
                    yield return field;

                foreach (PropertyDef prop in type.Properties)
                    yield return prop;

                foreach (EventDef evt in type.Events)
                    yield return evt;
            }
        }

        /// <summary>
        ///     Finds all definitions of interest in a type.
        /// </summary>
        /// <param name="typeDef">The type.</param>
        /// <returns>A collection of all required definitions</returns>
        public static IEnumerable<IDnlibDef> FindDefinitions(this TypeDef typeDef)
        {
            yield return typeDef;

            foreach (TypeDef nestedType in typeDef.NestedTypes)
                yield return nestedType;

            foreach (MethodDef method in typeDef.Methods)
                yield return method;

            foreach (FieldDef field in typeDef.Fields)
                yield return field;

            foreach (PropertyDef prop in typeDef.Properties)
                yield return prop;

            foreach (EventDef evt in typeDef.Events)
                yield return evt;
        }

        /// <summary>
        /// Determines whether the specified type is visible outside the containing assembly.
        /// </summary>
        /// <param name="typeDef">The type.</param>
        /// <param name="exeNonPublic">Visibility of executable modules.</param>
        /// <param name="hideInternals">if set to <c>true</c> [hide internals].</param>
        /// <returns>
        ///   <c>true</c> if the specified type is visible outside the containing assembly; otherwise, <c>false</c>.
        /// </returns>
        /// <exception cref="UnreachableException"></exception>
        public static bool IsVisibleOutside(this TypeDef typeDef, bool exeNonPublic = true, bool hideInternals = true)
        {
            // Assume executable modules' type is not visible
            if (exeNonPublic && (typeDef.Module.Kind == ModuleKind.Windows || typeDef.Module.Kind == ModuleKind.Console))
                return false;

            if (typeDef.IsSerializable)
            {
                return true;
            }

            do
            {
                if (typeDef.DeclaringType == null)
                    return typeDef.IsPublic || !hideInternals;

                if (hideInternals)
                {
                    if ((!typeDef.IsNestedPublic && !typeDef.IsNestedFamily && !typeDef.IsNestedFamilyOrAssembly))
                    {
                        return false;
                    }
                }
                else
                {
                    if ((typeDef.IsNotPublic || typeDef.IsNestedPrivate) && !typeDef.IsNestedPublic && !typeDef.IsNestedFamily && !typeDef.IsNestedFamilyOrAssembly)
                    {
                        return false;
                    }
                }

                typeDef = typeDef.DeclaringType;
            } while (typeDef != null);

            throw new UnreachableException();
        }

        /// <summary>
        ///     Determines whether the object has the specified custom attribute.
        /// </summary>
        /// <param name="obj">The object.</param>
        /// <param name="fullName">The full name of the type of custom attribute.</param>
        /// <returns><c>true</c> if the specified object has custom attribute; otherwise, <c>false</c>.</returns>
        public static bool HasAttribute(this IHasCustomAttribute obj, string fullName)
        {
            return obj.CustomAttributes.Any(attr => attr.TypeFullName == fullName);
        }

        /// <summary>
        ///     Determines whether the specified type is COM import.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <returns><c>true</c> if specified type is COM import; otherwise, <c>false</c>.</returns>
        public static bool IsComImport(this TypeDef type)
        {
            return type.IsImport ||
                   type.HasAttribute("System.Runtime.InteropServices.ComImportAttribute") ||
                   type.HasAttribute("System.Runtime.InteropServices.TypeLibTypeAttribute");
        }

        /// <summary>
        ///     Determines whether the specified type is compiler generated.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <returns><c>true</c> if specified type is compiler generated; otherwise, <c>false</c>.</returns>
        public static bool IsCompilerGenerated(this TypeDef type)
        {
            return type.HasAttribute("System.Runtime.CompilerServices.CompilerGeneratedAttribute");
        }

        /// <summary>
        ///     Determines whether the specified type is a delegate.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <returns><c>true</c> if the specified type is a delegate; otherwise, <c>false</c>.</returns>
        public static bool IsDelegate(this TypeDef type)
        {
            if (type.BaseType == null)
                return false;

            string fullName = type.BaseType.FullName;
            return fullName == "System.Delegate" || fullName == "System.MulticastDelegate";
        }

        /// <summary>
        ///     Determines whether the specified type is inherited from a base type in corlib.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <param name="baseType">The full name of base type.</param>
        /// <returns><c>true</c> if the specified type is inherited from a base type; otherwise, <c>false</c>.</returns>
        public static bool InheritsFromCorlib(this TypeDef type, string baseType)
        {
            if (type.BaseType == null)
                return false;

            TypeDef bas = type;
            do
            {
                bas = bas.BaseType.ResolveTypeDefOrThrow();
                if (bas.ReflectionFullName == baseType)
                    return true;
            } while (bas.BaseType != null && bas.BaseType.DefinitionAssembly.IsCorLib());
            return false;
        }

        /// <summary>
        ///     Determines whether the specified type is inherited from a base type.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <param name="baseType">The full name of base type.</param>
        /// <returns><c>true</c> if the specified type is inherited from a base type; otherwise, <c>false</c>.</returns>
        public static bool InheritsFrom(this TypeDef type, string baseType)
        {
            if (type.BaseType == null)
                return false;

            TypeDef bas = type;
            do
            {
                bas = bas.BaseType.ResolveTypeDefOrThrow();
                if (bas.ReflectionFullName == baseType)
                    return true;
            } while (bas.BaseType != null);
            return false;
        }

        /// <summary>
        ///     Determines whether the specified type implements the specified interface.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <param name="fullName">The full name of the type of interface.</param>
        /// <returns><c>true</c> if the specified type implements the interface; otherwise, <c>false</c>.</returns>
        public static bool Implements(this TypeDef type, string fullName)
        {
            do
            {
                foreach (InterfaceImpl iface in type.Interfaces)
                {
                    if (iface.Interface.ReflectionFullName == fullName)
                        return true;
                }

                if (type.BaseType == null)
                    return false;

                type = type.BaseType.ResolveTypeDefOrThrow();
            } while (type != null);
            throw new UnreachableException();
        }

        /// <summary>
        ///     Resolves the method.
        /// </summary>
        /// <param name="method">The method to resolve.</param>
        /// <returns>A <see cref="MethodDef" /> instance.</returns>
        /// <exception cref="MemberRefResolveException">The method couldn't be resolved.</exception>
        public static MethodDef ResolveOrThrow(this IMethod method)
        {
            var def = method as MethodDef;
            if (def != null)
                return def;

            var spec = method as MethodSpec;
            if (spec != null)
                return spec.Method.ResolveOrThrow();

            return ((MemberRef)method).ResolveMethodOrThrow();
        }

        /// <summary>
        ///     Resolves the field.
        /// </summary>
        /// <param name="field">The field to resolve.</param>
        /// <returns>A <see cref="FieldDef" /> instance.</returns>
        /// <exception cref="MemberRefResolveException">The method couldn't be resolved.</exception>
        public static FieldDef ResolveOrThrow(this IField field)
        {
            var def = field as FieldDef;
            if (def != null)
                return def;

            return ((MemberRef)field).ResolveFieldOrThrow();
        }

        /// <summary>
        ///     Find the basic type reference.
        /// </summary>
        /// <param name="typeSig">The type signature to get the basic type.</param>
        /// <returns>A <see cref="ITypeDefOrRef" /> instance, or null if the typeSig cannot be resolved to basic type.</returns>
        public static ITypeDefOrRef ToBasicTypeDefOrRef(this TypeSig typeSig)
        {
            while (typeSig.Next != null)
                typeSig = typeSig.Next;

            if (typeSig is GenericInstSig)
                return ((GenericInstSig)typeSig).GenericType.TypeDefOrRef;
            if (typeSig is TypeDefOrRefSig)
                return ((TypeDefOrRefSig)typeSig).TypeDefOrRef;
            return null;
        }

        /// <summary>
        ///     Find the type references within the specified type signature.
        /// </summary>
        /// <param name="typeSig">The type signature to find the type references.</param>
        /// <returns>A list of <see cref="ITypeDefOrRef" /> instance.</returns>
        public static IList<ITypeDefOrRef> FindTypeRefs(this TypeSig typeSig)
        {
            var ret = new List<ITypeDefOrRef>();
            FindTypeRefsInternal(typeSig, ret);
            return ret;
        }

        static void FindTypeRefsInternal(TypeSig typeSig, IList<ITypeDefOrRef> ret)
        {
            while (typeSig?.Next != null)
            {
                if (typeSig is ModifierSig)
                    ret.Add(((ModifierSig)typeSig).Modifier);
                typeSig = typeSig.Next;
            }

            if (typeSig is GenericInstSig)
            {
                var genInst = (GenericInstSig)typeSig;
                ret.Add(genInst.GenericType.TypeDefOrRef);
                foreach (TypeSig genArg in genInst.GenericArguments)
                    FindTypeRefsInternal(genArg, ret);
            }
            else if (typeSig is TypeDefOrRefSig)
            {
                var type = ((TypeDefOrRefSig)typeSig).TypeDefOrRef;
                while (type != null)
                {
                    ret.Add(type);
                    type = type.DeclaringType;
                }
            }
        }

        /// <summary>
        ///     Determines whether the specified property is public.
        /// </summary>
        /// <param name="property">The property.</param>
        /// <returns><c>true</c> if the specified property is public; otherwise, <c>false</c>.</returns>
        public static bool IsPublic(this PropertyDef property)
        {
            return property.AllMethods().Any(method => method.IsPublic);
        }

        /// <summary>
        ///   <c>true</c> if <see cref="MethodAttributes.FamORAssem" /> is set.
        /// </summary>
        /// <param name="property">The property.</param>
        /// <returns>
        ///   <c>true</c> if [is family or assembly] [the specified property]; otherwise, <c>false</c>.
        /// </returns>
        public static bool IsFamilyOrAssembly(this PropertyDef property)
        {
            return property.AllMethods().Any(method => method.IsFamilyOrAssembly);
        }

        /// <summary>
        /// Determines whether this instance is family.
        /// </summary>
        /// <param name="property">The property.</param>
        /// <returns>
        ///   <c>true</c> if the specified property is family; otherwise, <c>false</c>.
        /// </returns>
        public static bool IsFamily(this PropertyDef property)
        {
            return property.AllMethods().Any(method => method.IsFamily);
        }

        /// <summary>
        /// Determines whether this instance has private flags for all prop methods.
        /// </summary>
        /// <param name="property">The property.</param>
        /// <returns>
        ///   <c>true</c> if the specified property is family; otherwise, <c>false</c>.
        /// </returns>
        public static bool HasAllPrivateFlags(this PropertyDef property)
        {
            return property.AllMethods().All(method => method.HasPrivateFlags());
        }

        /// <summary>
        ///     Determines whether the specified property is static.
        /// </summary>
        /// <param name="property">The property.</param>
        /// <returns><c>true</c> if the specified property is static; otherwise, <c>false</c>.</returns>
        public static bool IsStatic(this PropertyDef property)
        {
            return property.AllMethods().Any(method => method.IsStatic);
        }

        /// <summary>
        ///     Determines whether the specified event is public.
        /// </summary>
        /// <param name="evt">The event.</param>
        /// <returns><c>true</c> if the specified event is public; otherwise, <c>false</c>.</returns>
        public static bool IsPublic(this EventDef evt)
        {
            return evt.AllMethods().Any(method => method.IsPublic);
        }

        /// <summary>
        ///     Determines whether the specified event is family.
        /// </summary>
        /// <param name="evt">The event.</param>
        /// <returns><c>true</c> if the specified event is public; otherwise, <c>false</c>.</returns>
        public static bool IsFamily(this EventDef evt)
        {
            return evt.AllMethods().Any(method => method.IsFamily);
        }

        /// <summary>
        ///     Determines whether the specified event is family or assembly.
        /// </summary>
        /// <param name="evt">The event.</param>
        /// <returns><c>true</c> if the specified event is public; otherwise, <c>false</c>.</returns>
        public static bool IsFamilyOrAssembly(this EventDef evt)
        {
            return evt.AllMethods().Any(method => method.IsFamilyOrAssembly);
        }

        /// <summary>
        /// Determines whether this specified event has private flags for all event methods.
        /// </summary>
        /// <param name="evt">The event.</param>
        /// <returns>
        ///   <c>true</c> if the specified property is family; otherwise, <c>false</c>.
        /// </returns>
        public static bool HasAllPrivateFlags(this EventDef evt)
        {
            return evt.AllMethods().All(method => method.HasPrivateFlags());
        }

        /// <summary>
        ///     Determines whether the specified event is static.
        /// </summary>
        /// <param name="evt">The event.</param>
        /// <returns><c>true</c> if the specified event is static; otherwise, <c>false</c>.</returns>
        public static bool IsStatic(this EventDef evt)
        {
            return evt.AllMethods().Any(method => method.IsStatic);
        }

        /// <summary>
        ///     Determines whether the specified method is an explictly implemented interface member.
        /// </summary>
        /// <param name="method">The method.</param>
        /// <returns><c>true</c> if the specified method is an explictly implemented interface member; otherwise, <c>false</c>.</returns>
        public static bool IsExplicitlyImplementedInterfaceMember(this MethodDef method)
        {
            return method.IsFinal && method.IsPrivate;
        }

        /// <summary>
        /// Determines whether this specified method has private flags.
        /// </summary>
        /// <param name="method">The method.</param>
        /// <returns>
        ///   <c>true</c> if the specified method is private; otherwise, <c>false</c>.
        /// </returns>
        public static bool HasPrivateFlags(this MethodDef method)
        {
            return method.IsPrivate || method.IsPrivateScope || method.IsCompilerControlled;
        }

        /// <summary>
        /// Determines whether this specified field has private flags.
        /// </summary>
        /// <param name="field">The field.</param>
        /// <returns>
        ///   <c>true</c> if the specified field is private; otherwise, <c>false</c>.
        /// </returns>
        public static bool HasPrivateFlags(this FieldDef field)
        {
            return field.IsPrivate || field.IsPrivateScope || field.IsCompilerControlled;
        }

        /// <summary>
        ///     Determines whether the specified property is an explictly implemented interface member.
        /// </summary>
        /// <param name="property">The method.</param>
        /// <returns><c>true</c> if the specified property is an explictly implemented interface member; otherwise, <c>false</c>.</returns>
        public static bool IsExplicitlyImplementedInterfaceMember(this PropertyDef property)
        {
            return property.AllMethods().Any(IsExplicitlyImplementedInterfaceMember);
        }

        /// <summary>
        ///     Determines whether the specified event is an explictly implemented interface member.
        /// </summary>
        /// <param name="evt">The event.</param>
        /// <returns><c>true</c> if the specified eve is an explictly implemented interface member; otherwise, <c>false</c>.</returns>
        public static bool IsExplicitlyImplementedInterfaceMember(this EventDef evt)
        {
            return evt.AllMethods().Any(IsExplicitlyImplementedInterfaceMember);
        }

        private static IEnumerable<MethodDef> AllMethods(this EventDef evt)
        {
            return new[] { evt.AddMethod, evt.RemoveMethod, evt.InvokeMethod }
                .Concat(evt.OtherMethods)
                .Where(m => m != null);
        }

        private static IEnumerable<MethodDef> AllMethods(this PropertyDef property)
        {
            return new[] { property.GetMethod, property.SetMethod }
                .Concat(property.OtherMethods)
                .Where(m => m != null);
        }

        /// <summary>
        ///     Replaces the specified instruction reference with another instruction.
        /// </summary>
        /// <param name="body">The method body.</param>
        /// <param name="target">The instruction to replace.</param>
        /// <param name="newInstr">The new instruction.</param>
        public static void ReplaceReference(this CilBody body, Instruction target, Instruction newInstr)
        {
            foreach (ExceptionHandler eh in body.ExceptionHandlers)
            {
                if (eh.TryStart == target)
                    eh.TryStart = newInstr;
                if (eh.TryEnd == target)
                    eh.TryEnd = newInstr;
                if (eh.HandlerStart == target)
                    eh.HandlerStart = newInstr;
                if (eh.HandlerEnd == target)
                    eh.HandlerEnd = newInstr;
            }
            foreach (Instruction instr in body.Instructions)
            {
                if (instr.Operand == target)
                    instr.Operand = newInstr;
                else if (instr.Operand is Instruction[])
                {
                    var targets = (Instruction[])instr.Operand;
                    for (int i = 0; i < targets.Length; i++)
                        if (targets[i] == target)
                            targets[i] = newInstr;
                }
            }
        }

        /// <summary>
        ///     Determines whether the specified method is array accessors.
        /// </summary>
        /// <param name="method">The method.</param>
        /// <returns><c>true</c> if the specified method is array accessors; otherwise, <c>false</c>.</returns>
        public static bool IsArrayAccessors(this IMethod method)
        {
            var declType = method.DeclaringType.ToTypeSig();
            if (declType is GenericInstSig)
                declType = ((GenericInstSig)declType).GenericType;

            if (declType.IsArray)
            {
                return method.Name == "Get" || method.Name == "Set" || method.Name == "Address";
            }
            return false;
        }

        /// <summary>
        ///     Creates a reference to <c>System.Runtime.CompilerServices.RuntimeHelpers.InitializeArray</c>
        ///     using the target module's corlib.
        /// </summary>
        /// <param name="module">The target module.</param>
        /// <returns>The method reference.</returns>
        public static IMethod GetInitializeArrayMethod(this ModuleDef module)
        {
            var corLib = module.CorLibTypes;
            var runtimeHelpers = corLib.GetTypeRef("System.Runtime.CompilerServices", "RuntimeHelpers");
            var arrayType = corLib.GetTypeRef("System", "Array").ToTypeSig();
            var fieldHandleType = corLib.GetTypeRef("System", "RuntimeFieldHandle").ToTypeSig();
            var signature = MethodSig.CreateStatic(corLib.Void, arrayType, fieldHandleType);
            return new MemberRefUser(module, "InitializeArray", signature, runtimeHelpers);
        }
    }


}
