using System;
using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace Confuser.Runtime {
	internal static class ApiHide {
		const int HeaderMix = unchecked((int)0x2C1B3C6D);
		const int DllLenMix = unchecked((int)0x297A2D39);
		const int EntryLenMix = unchecked((int)0x7F4A7C15);
		const int TypeMix = unchecked((int)0x165667B1);
		const int WordMix = unchecked((int)0x5BD1E995);
		const int WordStep = unchecked((int)0x27D4EB2F);

		static object[] slots;
		static string[] dllNames;
		static string[] entryNames;
		static int[] suffixModes;
		static Type[] delegateTypes;
		static Hashtable loadedLibraries;
		static Hashtable resolvedExports;
		static MethodInfo nativeLoad;
		static MethodInfo nativeGetExport;
		static MethodInfo loadLibraryA;
		static MethodInfo getProcAddress;

		public static void Initialize(int[] data, int key, int count) {
			Module module = typeof(ApiHide).Module;
			slots = new object[count];
			dllNames = new string[count];
			entryNames = new string[count];
			suffixModes = new int[count];
			delegateTypes = new Type[count];

			int offset = 0;
			unchecked {
				for (int i = 0; i < count; i++) {
					int header = data[offset++] ^ key ^ (i * HeaderMix);
					int dllLen = data[offset++] ^ key ^ (i * DllLenMix);
					int entryLen = data[offset++] ^ key ^ (i * EntryLenMix);
					int typeToken = data[offset++] ^ key ^ (i * TypeMix);

					char[] dllChars = new char[dllLen];
					int words = (dllLen + 1) / 2;
					for (int w = 0; w < words; w++) {
						int raw = data[offset++] ^ key ^ (i * WordMix) ^ (w * WordStep);
						dllChars[w * 2] = (char)(raw & 0xFFFF);
						if (w * 2 + 1 < dllLen)
							dllChars[w * 2 + 1] = (char)((raw >> 16) & 0xFFFF);
					}

					char[] entryChars = new char[entryLen];
					words = (entryLen + 1) / 2;
					for (int w = 0; w < words; w++) {
						int raw = data[offset++] ^ key ^ (i * WordMix) ^ (w * WordStep);
						entryChars[w * 2] = (char)(raw & 0xFFFF);
						if (w * 2 + 1 < entryLen)
							entryChars[w * 2 + 1] = (char)((raw >> 16) & 0xFFFF);
					}

					suffixModes[i] = header;
					dllNames[i] = new string(dllChars);
					entryNames[i] = new string(entryChars);
					delegateTypes[i] = module.ResolveType(typeToken);
				}
			}

			loadedLibraries = new Hashtable();
			resolvedExports = new Hashtable();
			ResolveLoader();
		}

		static void ResolveLoader() {
			nativeLoad = null;
			nativeGetExport = null;
			loadLibraryA = null;
			getProcAddress = null;

			Type nativeLibraryType = Type.GetType("System.Runtime.InteropServices.NativeLibrary");
			if (nativeLibraryType == null)
				nativeLibraryType = Type.GetType("System.Runtime.InteropServices.NativeLibrary, System.Runtime.InteropServices");

			if (nativeLibraryType != null) {
				nativeLoad = nativeLibraryType.GetMethod("Load", BindingFlags.Public | BindingFlags.Static, null,
					new[] { typeof(string) }, null);
				nativeGetExport = nativeLibraryType.GetMethod("GetExport", BindingFlags.Public | BindingFlags.Static, null,
					new[] { typeof(IntPtr), typeof(string) }, null);
			}

			if (nativeLoad == null || nativeGetExport == null)
				InitLegacyLoader();
		}

		static void InitLegacyLoader() {
			AssemblyBuilder assemblyBuilder;
			var assemblyName = new AssemblyName("Confuser.ApiHide." + Guid.NewGuid().ToString("N"));
			MethodInfo defineAssembly = typeof(AssemblyBuilder).GetMethod("DefineDynamicAssembly",
				BindingFlags.Public | BindingFlags.Static, null,
				new[] { typeof(AssemblyName), typeof(AssemblyBuilderAccess) }, null);
			if (defineAssembly != null) {
				assemblyBuilder = (AssemblyBuilder)defineAssembly.Invoke(null,
					new object[] { assemblyName, AssemblyBuilderAccess.Run });
			}
			else {
				AppDomain domain = AppDomain.CurrentDomain;
				defineAssembly = domain.GetType().GetMethod("DefineDynamicAssembly",
					BindingFlags.Public | BindingFlags.Instance, null,
					new[] { typeof(AssemblyName), typeof(AssemblyBuilderAccess) }, null);
				assemblyBuilder = (AssemblyBuilder)defineAssembly.Invoke(domain,
					new object[] { assemblyName, AssemblyBuilderAccess.Run });
			}

			ModuleBuilder moduleBuilder = assemblyBuilder.DefineDynamicModule("Confuser.ApiHide");
			TypeBuilder typeBuilder = moduleBuilder.DefineType("Native",
				TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);

			MethodInfo definePInvoke = typeof(TypeBuilder).GetMethod("DefinePInvokeMethod",
				BindingFlags.Public | BindingFlags.Instance, null,
				new[] {
					typeof(string), typeof(string), typeof(string), typeof(MethodAttributes),
					typeof(CallingConventions), typeof(Type), typeof(Type[]),
					typeof(CallingConvention), typeof(CharSet)
				}, null);

			MethodBuilder load = (MethodBuilder)definePInvoke.Invoke(typeBuilder, new object[] {
				"LoadLibraryA", "kernel32.dll", "LoadLibraryA",
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.PinvokeImpl,
				CallingConventions.Standard, typeof(IntPtr), new[] { typeof(string) },
				CallingConvention.Winapi, CharSet.Ansi
			});
			load.SetImplementationFlags(MethodImplAttributes.PreserveSig);

			MethodBuilder proc = (MethodBuilder)definePInvoke.Invoke(typeBuilder, new object[] {
				"GetProcAddress", "kernel32.dll", "GetProcAddress",
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.PinvokeImpl,
				CallingConventions.Standard, typeof(IntPtr), new[] { typeof(IntPtr), typeof(string) },
				CallingConvention.Winapi, CharSet.Ansi
			});
			proc.SetImplementationFlags(MethodImplAttributes.PreserveSig);

			Type nativeType = typeBuilder.CreateType();
			loadLibraryA = nativeType.GetMethod("LoadLibraryA");
			getProcAddress = nativeType.GetMethod("GetProcAddress");
		}

		static IntPtr LoadNativeLibrary(string name) {
			try {
				if (nativeLoad != null)
					return (IntPtr)nativeLoad.Invoke(null, new object[] { name });
				return (IntPtr)loadLibraryA.Invoke(null, new object[] { name });
			}
			catch (TargetInvocationException ex) {
				if (ex.InnerException != null)
					throw ex.InnerException;
				throw;
			}
		}

		static IntPtr GetNativeExport(IntPtr library, string name) {
			try {
				if (nativeGetExport != null)
					return (IntPtr)nativeGetExport.Invoke(null, new object[] { library, name });
				return (IntPtr)getProcAddress.Invoke(null, new object[] { library, name });
			}
			catch (TargetInvocationException ex) {
				if (ex.InnerException != null)
					throw ex.InnerException;
				throw;
			}
		}

		static IntPtr TryGetNativeExport(IntPtr library, string name) {
			try {
				return GetNativeExport(library, name);
			}
			catch (EntryPointNotFoundException) {
				return IntPtr.Zero;
			}
		}

		static IntPtr ResolveExport(IntPtr library, string entry, int suffixMode) {
			IntPtr proc = TryGetNativeExport(library, entry);
			if (proc != IntPtr.Zero || suffixMode == 0)
				return proc;

			bool unicodeFirst = suffixMode == 2 || suffixMode == 3;
			proc = TryGetNativeExport(library, entry + (unicodeFirst ? "W" : "A"));
			if (proc != IntPtr.Zero)
				return proc;
			return TryGetNativeExport(library, entry + (unicodeFirst ? "A" : "W"));
		}

		public static object GetSlot(int index) {
			object[] currentSlots = slots;
			if (currentSlots == null)
				throw new InvalidOperationException("ApiHide is not initialized.");

			object value = currentSlots[index];
			if (value != null)
				return value;

			lock (currentSlots) {
				value = currentSlots[index];
				if (value != null)
					return value;

				string dll = dllNames[index];
				string entry = entryNames[index];
				int suffixMode = suffixModes[index];

				IntPtr library;
				object cachedLibrary = loadedLibraries[dll];
				if (cachedLibrary != null) {
					library = (IntPtr)cachedLibrary;
				}
				else {
					library = LoadNativeLibrary(dll);
					if (library == IntPtr.Zero)
						throw new DllNotFoundException(dll);
					loadedLibraries[dll] = library;
				}

				string exportKey = dll + "\0" + entry + "\0" + suffixMode;
				IntPtr proc;
				object cachedProc = resolvedExports[exportKey];
				if (cachedProc != null) {
					proc = (IntPtr)cachedProc;
				}
				else {
					proc = ResolveExport(library, entry, suffixMode);
					if (proc == IntPtr.Zero)
						throw new EntryPointNotFoundException(entry);
					resolvedExports[exportKey] = proc;
				}

				Delegate del = Marshal.GetDelegateForFunctionPointer(proc, delegateTypes[index]);
				currentSlots[index] = del;
				return del;
			}
		}
	}
}
