using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Confuser.Protections {
    internal static class MetadataProtectionUtils {

        const string Alphabet = "abcdefghijklmnopqrstuvwxyz";

        public static string RandomName(RandomGenerator random, int minLength = 3, int maxLength = 7) {
            int length = random.NextInt32(minLength, maxLength + 1);
            var chars = new char[length];
            for (int i = 0; i < length; i++)
                chars[i] = Alphabet[random.NextInt32(Alphabet.Length)];
            return new string(chars);
        }

        public static string UniqueTypeName(ModuleDef module, RandomGenerator random) {
            while (true) {
                string name = RandomName(random, 4, 9);
                if (!module.Types.Any(t => t.Name == name && t.Namespace == string.Empty))
                    return name;
            }
        }

        public static string UniqueMethodName(TypeDef type, RandomGenerator random) {
            while (true) {
                string name = RandomName(random, 3, 8);
                if (!type.FindMethods(name).Any())
                    return name;
            }
        }

        public static bool IsVisibleOutsideAssembly(TypeDef type) {
            if (type == null)
                return false;

            var current = type;
            while (current != null) {
                if (current.IsNested) {
                    if (!current.IsNestedPublic)
                        return false;
                } else if (!current.IsPublic) {
                    return false;
                }
                current = current.DeclaringType;
            }
            return true;
        }

        public static bool IsVisibleOutsideAssembly(MethodDef method) {
            if (method == null || method.DeclaringType == null)
                return false;
            if (!IsVisibleOutsideAssembly(method.DeclaringType))
                return false;
            return method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;
        }

        public static bool IsTargeted(ConfuserContext context, ConfuserComponent parent, IDnlibDef target) {
            if (context == null || parent == null || target == null)
                return false;
            var settings = ProtectionParameters.GetParameters(context, target);
            return settings != null && settings.ContainsKey(parent);
        }

        public static bool IsCompilerGenerated(IHasCustomAttribute member) {
            if (member == null)
                return false;
            return member.CustomAttributes.Any(a =>
                a.TypeFullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute" ||
                a.TypeFullName == "System.Runtime.CompilerServices.IteratorStateMachineAttribute" ||
                a.TypeFullName == "System.Runtime.CompilerServices.AsyncStateMachineAttribute");
        }

        public static string MethodSignatureKey(MethodSig sig) {
            if (sig == null)
                return string.Empty;

            var builder = new StringBuilder();
            builder.Append((int)sig.CallingConvention).Append('|');
            builder.Append(sig.GenParamCount).Append('|');
            builder.Append(GetTypeName(sig.RetType));
            foreach (var param in sig.Params) {
                builder.Append('|').Append(GetTypeName(param));
            }
            return builder.ToString();
        }

        public static string GetTypeName(TypeSig sig) {
            if (sig == null)
                return string.Empty;
            var modifier = sig as ModifierSig;
            if (modifier != null) {
                return (modifier.IsRequiredModifier ? "modreq(" : "modopt(") +
                    modifier.Modifier.FullName + ")" + GetTypeName(modifier.Next);
            }
            var byRef = sig as ByRefSig;
            if (byRef != null)
                return "&" + GetTypeName(byRef.Next);
            var pointer = sig as PtrSig;
            if (pointer != null)
                return "*" + GetTypeName(pointer.Next);
            var szArray = sig as SZArraySig;
            if (szArray != null)
                return GetTypeName(szArray.Next) + "[]";
            var array = sig as ArraySig;
            if (array != null)
                return GetTypeName(array.Next) + "[" + array.Rank + "]";
            var pinned = sig as PinnedSig;
            if (pinned != null)
                return GetTypeName(pinned.Next);
            return sig.FullName;
        }

        public static bool IsVoid(TypeSig sig) {
            return sig != null && sig.ElementType == ElementType.Void;
        }

        public static int GetIntParameter(ConfuserContext context, ProtectionParameters parameters, string name, int defaultValue) {
            var first = parameters.Targets.FirstOrDefault();
            if (first == null)
                return defaultValue;
            int value = parameters.GetParameter<int>(context, first, name, defaultValue);
            return value < 0 ? defaultValue : value;
        }

        public static bool GetBoolParameter(ConfuserContext context, ProtectionParameters parameters, string name, bool defaultValue) {
            var first = parameters.Targets.FirstOrDefault();
            if (first == null)
                return defaultValue;
            return parameters.GetParameter<bool>(context, first, name, defaultValue);
        }
    }
}
