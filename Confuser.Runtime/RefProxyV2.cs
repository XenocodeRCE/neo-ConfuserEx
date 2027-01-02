using System;
using System.Reflection;
using System.Reflection.Emit;

namespace Confuser.Runtime {
	internal static class RefProxyV2 {
		public static object[] Initialize(int[] data, int key) {
			Module module = typeof(RefProxyV2).Module;
			int count = data.Length / 3;
			var slots = new object[count];
			unchecked {
				for (int i = 0; i < count; i++) {
					int baseIndex = i * 3;
					int flags = data[baseIndex] ^ key;
					int methodToken = data[baseIndex + 1] ^ key ^ unchecked(i * (int)0x9E3779B9);
					int typeToken = data[baseIndex + 2] ^ key ^ unchecked(i * (int)0x85EBCA6B);
					MethodBase method = module.ResolveMethod(methodToken);
					if ((flags & 4) != 0) {
						slots[i] = method.MethodHandle.GetFunctionPointer();
					}
					else {
						Type delegateType = module.ResolveType(typeToken);
						slots[i] = CreateDelegate(method, delegateType, flags & 3);
					}
				}
			}
			return slots;
		}

		static Delegate CreateDelegate(MethodBase method, Type delegateType, int flags) {
			MethodInfo invoke = null;
			foreach (MethodInfo candidate in delegateType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
				if (candidate.Name == "Invoke" && candidate.DeclaringType == delegateType) {
					invoke = candidate;
					break;
				}
			}
			if (invoke == null)
				throw new MissingMethodException(delegateType.FullName, "Invoke");

			ParameterInfo[] invokeParams = invoke.GetParameters();
			var argTypes = new Type[invokeParams.Length];
			for (int i = 0; i < argTypes.Length; i++)
				argTypes[i] = invokeParams[i].ParameterType;

			if (method.IsStatic && !method.IsConstructor && CanBindDirectly((MethodInfo)method, invoke))
				return Delegate.CreateDelegate(delegateType, (MethodInfo)method);

			Type declaringType = method.DeclaringType;
			Type owner = (method.IsStatic || declaringType.IsInterface || declaringType.IsArray || declaringType.IsValueType)
				? delegateType
				: declaringType;
			var dynamicMethod = new DynamicMethod(string.Empty, invoke.ReturnType, argTypes, owner, true);
			ILGenerator il = dynamicMethod.GetILGenerator();

			ParameterInfo[] parameters = method.GetParameters();
			bool isConstructor = method.IsConstructor;
			bool isStatic = method.IsStatic;
			int argIndex = 0;
			if (!isStatic && !isConstructor) {
				EmitLdarg(il, 0);
				EmitCast(il, declaringType);
				argIndex = 1;
			}
			for (int i = 0; i < parameters.Length; i++) {
				EmitLdarg(il, argIndex + i);
				EmitCast(il, parameters[i].ParameterType);
			}

			if (isConstructor)
				il.Emit(OpCodes.Newobj, (ConstructorInfo)method);
			else if (!isStatic || flags == 1)
				il.Emit(OpCodes.Callvirt, (MethodInfo)method);
			else
				il.Emit(OpCodes.Call, (MethodInfo)method);
			il.Emit(OpCodes.Ret);

			return dynamicMethod.CreateDelegate(delegateType);
		}

		static bool CanBindDirectly(MethodInfo method, MethodInfo invoke) {
			if (method.ReturnType != invoke.ReturnType)
				return false;
			ParameterInfo[] methodParams = method.GetParameters();
			ParameterInfo[] invokeParams = invoke.GetParameters();
			if (methodParams.Length != invokeParams.Length)
				return false;
			for (int i = 0; i < methodParams.Length; i++) {
				if (methodParams[i].ParameterType != invokeParams[i].ParameterType)
					return false;
			}
			return true;
		}

		static void EmitLdarg(ILGenerator il, int index) {
			switch (index) {
				case 0:
					il.Emit(OpCodes.Ldarg_0);
					break;
				case 1:
					il.Emit(OpCodes.Ldarg_1);
					break;
				case 2:
					il.Emit(OpCodes.Ldarg_2);
					break;
				case 3:
					il.Emit(OpCodes.Ldarg_3);
					break;
				default:
					if (index <= byte.MaxValue)
						il.Emit(OpCodes.Ldarg_S, (byte)index);
					else
						il.Emit(OpCodes.Ldarg, (short)index);
					break;
			}
		}

		static void EmitCast(ILGenerator il, Type type) {
			if (type.IsClass && !type.IsPointer && !type.IsByRef)
				il.Emit(OpCodes.Castclass, type);
		}
	}
}
