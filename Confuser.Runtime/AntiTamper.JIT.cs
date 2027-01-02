using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Confuser.Runtime {
	internal static unsafe class AntiTamperJIT {
		// Every stubbed method body ends with: ldc.i8 magic; pop; ldc.i4 id; pop; ldnull; throw
		const ulong MarkerMagic = 0x4A5449542D525543;
		const int MarkerSize = 18;

		static uint* ptr;
		static uint len;
		static bool fusion;
		static byte* imageBase;
		static uint imageSize;

		static compileMethodStd originalStd;
		static compileMethodThis originalCore;
		static compileMethodStd handlerStd;

		public static void Initialize() {
			Module m = typeof(AntiTamperNormal).Module;
			string n = m.FullyQualifiedName;
			bool f = n.Length > 0 && n[0] == '<';
			var b = (byte*)Marshal.GetHINSTANCE(m);
			byte* p = b + *(uint*)(b + 0x3c);
			imageBase = b;
			imageSize = *(uint*)(p + 0x18 + 0x38);
			ushort s = *(ushort*)(p + 0x6);
			ushort o = *(ushort*)(p + 0x14);

			uint* e = null;
			uint l = 0;
			var r = (uint*)(p + 0x18 + o);
			uint z = (uint)Mutation.KeyI1, x = (uint)Mutation.KeyI2, c = (uint)Mutation.KeyI3, v = (uint)Mutation.KeyI4;
			for (int i = 0; i < s; i++) {
				uint g = (*r++) * (*r++);
				if (g == (uint)Mutation.KeyI0) {
					e = (uint*)(b + (f ? *(r + 3) : *(r + 1)));
					l = (f ? *(r + 2) : *(r + 0)) >> 2;
				}
				else if (g != 0) {
					var q = (uint*)(b + (f ? *(r + 3) : *(r + 1)));
					uint j = *(r + 2) >> 2;
					for (uint k = 0; k < j; k++) {
						uint t = (z ^ (*q++)) + x + c * v;
						z = x;
						x = c;
						x = v;
						v = t;
					}
				}
				r += 8;
			}

			uint[] y = new uint[0x10], d = new uint[0x10];
			for (int i = 0; i < 0x10; i++) {
				y[i] = v;
				d[i] = x;
				z = (x >> 5) | (x << 27);
				x = (c >> 3) | (c << 29);
				c = (v >> 7) | (v << 25);
				v = (z >> 11) | (z << 21);
			}
			Mutation.Crypt(y, d);

			byte[] fk = GetIntegrityKey();
			fusion = fk != null;
			if (fk != null && fk.Length >= 16) {
				bool any = false;
				for (int i = 0; i < 16; i++)
					if (fk[i] != 0) { any = true; break; }
				if (!any)
					throw new InvalidOperationException("[ConfuserEx Integrity] Invalid signed manifest.");
				uint k0 = (uint)(fk[0] | (fk[1] << 8) | (fk[2] << 16) | (fk[3] << 24));
				uint k1 = (uint)(fk[4] | (fk[5] << 8) | (fk[6] << 16) | (fk[7] << 24));
				uint k2 = (uint)(fk[8] | (fk[9] << 8) | (fk[10] << 16) | (fk[11] << 24));
				uint k3 = (uint)(fk[12] | (fk[13] << 8) | (fk[14] << 16) | (fk[15] << 24));
				for (int i = 0; i < 16; i++) {
					switch (i & 3) {
						case 0: y[i] ^= k0; break;
						case 1: y[i] ^= k1; break;
						case 2: y[i] ^= k2; break;
						default: y[i] ^= k3; break;
					}
				}
			}

			uint h = 0;
			uint* u = e;
			uint oldPl;
			VirtualProtect((IntPtr)e, l << 2, 0x40, out oldPl);
			for (uint i = 0; i < l; i++) {
				*e ^= y[h & 0xf];
				y[h & 0xf] = (y[h & 0xf] ^ (*e++)) + 0x3dbb2819;
				h++;
			}

			ptr = u + 4;
			len = *ptr++;

			PrepareHookMethods();
			if (fk != null)
				WarmupIntegrityChecks();
			if (IsCoreClr())
				HookCoreClr();
			else
				HookFramework(Environment.Version.Major == 4);
		}

		// Replaced by the protection with calls into the injected integrity runtime.
		static byte[] GetIntegrityKey() {
			return null;
		}

		static int GetMethodDigestCount() {
			return 0;
		}

		static int FindMethodDigestIndex(int token) {
			return 0;
		}

		static void CopyMethodDigest(int index, IntPtr dest) {
		}

		static void ComputeMethodHash(IntPtr data, int length, IntPtr dest) {
		}

		static void WarmupIntegrityChecks() {
		}

		static bool IsCoreClr() {
			return typeof(object).Assembly.GetName().Name == "System.Private.CoreLib";
		}

		// Every method executed while the JIT hook is active must already be compiled: compiling a
		// method from inside the hook would re-enter the hook (the JIT can even trigger static
		// constructors while compiling a caller on .NET Framework).
		static void PrepareHookMethods() {
			compileMethodStd frameworkHook = HookFrameworkEntry;
			RuntimeHelpers.PrepareMethod(frameworkHook.Method.MethodHandle);
			compileMethodThis coreClrHook = HookCoreClrFallbackEntry;
			RuntimeHelpers.PrepareMethod(coreClrHook.Method.MethodHandle);
			processMethodDelegate process = ProcessMethod;
			RuntimeHelpers.PrepareMethod(process.Method.MethodHandle);
			isStubDelegate stub = IsStub;
			RuntimeHelpers.PrepareMethod(stub.Method.MethodHandle);
			findBodyDelegate find = FindBody;
			RuntimeHelpers.PrepareMethod(find.Method.MethodHandle);
			keyGetterDelegate keyGetter = GetIntegrityKey;
			RuntimeHelpers.PrepareMethod(keyGetter.Method.MethodHandle);
			GC.KeepAlive(frameworkHook);
			GC.KeepAlive(coreClrHook);
			GC.KeepAlive(process);
			GC.KeepAlive(stub);
			GC.KeepAlive(find);
			GC.KeepAlive(keyGetter);
		}

		[DllImport("kernel32.dll")]
		static extern IntPtr LoadLibrary(string lib);

		[DllImport("kernel32.dll")]
		static extern IntPtr GetProcAddress(IntPtr lib, string proc);

		[DllImport("kernel32.dll")]
		static extern IntPtr GetModuleHandle(string lib);

		[DllImport("kernel32.dll")]
		static extern bool VirtualProtect(IntPtr lpAddress, uint dwSize, uint flNewProtect, out uint lpflOldProtect);

		static IntPtr GetJitModule(string name) {
			IntPtr h = GetModuleHandle(name);
			if (h != IntPtr.Zero)
				return h;
			try {
				string loc = typeof(object).Assembly.Location;
				if (loc != null && loc.Length > 0) {
					int idx = loc.LastIndexOf('\\');
					if (idx > 0) {
						h = LoadLibrary(loc.Substring(0, idx + 1) + name);
						if (h != IntPtr.Zero)
							return h;
					}
				}
			}
			catch {
			}
			return LoadLibrary(name);
		}

		static IntPtr GetJitVTable(string jitName) {
			IntPtr jit = GetJitModule(jitName);
			IntPtr getJitPtr = GetProcAddress(jit, "getJit");
			var getJit = (getJitDelegate)Marshal.GetDelegateForFunctionPointer(getJitPtr, typeof(getJitDelegate));
			return *(IntPtr*)getJit();
		}

		static void HookFramework(bool ver4) {
			IntPtr vtable = GetJitVTable(ver4 ? "clrjit.dll" : "mscorjit.dll");
			IntPtr compileMethod = *(IntPtr*)vtable;

			originalStd = (compileMethodStd)Marshal.GetDelegateForFunctionPointer(compileMethod, typeof(compileMethodStd));
			handlerStd = HookFrameworkEntry;
			PatchVTable(vtable, Marshal.GetFunctionPointerForDelegate(handlerStd));
		}

		static void HookCoreClr() {
			IntPtr vtable = GetJitVTable("clrjit.dll");
			IntPtr compileMethod = *(IntPtr*)vtable;

			originalCore = (compileMethodThis)Marshal.GetDelegateForFunctionPointer(compileMethod, typeof(compileMethodThis));
			WarmupCoreDelegate();

			// HookCoreClrEntry must keep this name (the protection restores it after renaming) and is
			// tagged with UnmanagedCallersOnly by the protection. It is resolved by name because the
			// runtime library itself is compiled without that attribute.
			MethodInfo hookMethod = typeof(AntiTamperJIT).GetMethod("HookCoreClrEntry", BindingFlags.Static | BindingFlags.NonPublic);
			if (hookMethod != null && Environment.Version.Major >= 5) {
				RuntimeHelpers.PrepareMethod(hookMethod.MethodHandle);
				PatchVTable(vtable, hookMethod.MethodHandle.GetFunctionPointer());
			}
			else {
				// .NET Core 3.x has no UnmanagedCallersOnlyAttribute. A reverse P/Invoke delegate
				// overflows the stack when invoked from compileMethod, so call the pre-JITted
				// managed method through its native entry point directly (x64 calling convention
				// matches the compileMethod signature).
				compileMethodThis fallback = HookCoreClrFallbackEntry;
				RuntimeHelpers.PrepareMethod(fallback.Method.MethodHandle);
				PatchVTable(vtable, fallback.Method.MethodHandle.GetFunctionPointer());
			}
		}

		// Force the managed-to-native call path of the delegate to be compiled before installing the hook.
		static void WarmupCoreDelegate() {
			IntPtr stub = Marshal.AllocHGlobal(16);
			try {
				byte* code = (byte*)stub;
				if (IntPtr.Size == 8) {
					code[0] = 0x31;
					code[1] = 0xC0;
					code[2] = 0xC3;
				}
				else {
					code[0] = 0x31;
					code[1] = 0xC0;
					code[2] = 0xC2;
					code[3] = 0x14;
					code[4] = 0x00;
				}
				uint op;
				VirtualProtect(stub, 16, 0x40, out op);
				var dummy = (compileMethodThis)Marshal.GetDelegateForFunctionPointer(stub, typeof(compileMethodThis));
				IntPtr* nativeEntry = null;
				uint* nativeSizeOfCode = null;
				dummy(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, nativeEntry, nativeSizeOfCode);
			}
			finally {
				Marshal.FreeHGlobal(stub);
			}
		}

		static void PatchVTable(IntPtr vtable, IntPtr handler) {
			uint oldPl;
			VirtualProtect(vtable, (uint)IntPtr.Size, 0x40, out oldPl);
			Marshal.WriteIntPtr(vtable, handler);
			VirtualProtect(vtable, (uint)IntPtr.Size, oldPl, out oldPl);
		}

		static uint HookFrameworkEntry(IntPtr self, IntPtr comp, IntPtr info, uint flags, IntPtr* nativeEntry, uint* nativeSizeOfCode) {
			return ProcessMethod(self, comp, info, flags, nativeEntry, nativeSizeOfCode, false);
		}

		static uint HookCoreClrEntry(IntPtr self, IntPtr comp, IntPtr info, uint flags, IntPtr* nativeEntry, uint* nativeSizeOfCode) {
			return ProcessMethod(self, comp, info, flags, nativeEntry, nativeSizeOfCode, true);
		}

		static uint HookCoreClrFallbackEntry(IntPtr self, IntPtr comp, IntPtr info, uint flags, IntPtr* nativeEntry, uint* nativeSizeOfCode) {
			return ProcessMethod(self, comp, info, flags, nativeEntry, nativeSizeOfCode, true);
		}

		static uint ProcessMethod(IntPtr self, IntPtr comp, IntPtr info, uint flags, IntPtr* nativeEntry, uint* nativeSizeOfCode, bool coreClr) {
			if (info != IntPtr.Zero) {
				byte* p = (byte*)info;
				int ps = IntPtr.Size;
				byte* il = *(byte**)(p + 2 * ps);
				uint ilSize = *(uint*)(p + 3 * ps);
				uint id = 0;
				bool isStub = il != null && IsStub(il, ilSize, out id);
				if (isStub) {
					uint* entry = FindBody(id);
					if (entry != null) {
						uint dataLen = *entry;
						uint* newPtr = (uint*)Marshal.AllocHGlobal((int)dataLen << 2);
						try {
							uint* src = entry + 1;
							uint* dst = newPtr;
							uint state = (id + 1) * (uint)Mutation.KeyI0;
							uint counter = state;
							for (uint i = 0; i < dataLen; i++) {
								*dst = *src++ ^ state;
								state += (*dst) ^ counter;
								counter ^= (state >> 5) | (state << 27);
								dst++;
							}

							var data = (MethodData*)newPtr;
							byte* body = (byte*)(data + 1);
							if (fusion) {
								int index = FindMethodDigestIndex(unchecked((int)data->MetadataToken));
								if (index <= 0)
									return unchecked((uint)0x80131500);
								byte* hash = stackalloc byte[32];
								byte* expected = stackalloc byte[32];
								for (int i = 0; i < 32; i++) {
									hash[i] = 0;
									expected[i] = 0;
								}
								ComputeMethodHash((IntPtr)body, (int)data->ILCodeSize, (IntPtr)hash);
								CopyMethodDigest(index, (IntPtr)expected);
								int diff = 0;
								for (int i = 0; i < 32; i++)
									diff |= hash[i] ^ expected[i];
								if (diff != 0)
									return unchecked((uint)0x80131500);
							}
							*(byte**)(p + 2 * ps) = body;
							*(uint*)(p + 3 * ps) = data->ILCodeSize;

							if (coreClr)
								return originalCore(self, comp, info, flags, nativeEntry, nativeSizeOfCode);
							return originalStd(self, comp, info, flags, nativeEntry, nativeSizeOfCode);
						}
						finally {
							Marshal.FreeHGlobal((IntPtr)newPtr);
						}
					}
				}
				else if (fusion && il != null && imageBase != null && il >= imageBase && il < imageBase + imageSize) {
					int count = GetMethodDigestCount();
					if (count <= 0)
						return unchecked((uint)0x80131500);
					byte* hash = stackalloc byte[32];
					byte* expected = stackalloc byte[32];
					for (int i = 0; i < 32; i++)
						hash[i] = 0;
					ComputeMethodHash((IntPtr)il, (int)ilSize, (IntPtr)hash);
					bool allowed = false;
					for (int index = 1; index <= count && !allowed; index++) {
						for (int i = 0; i < 32; i++)
							expected[i] = 0;
						CopyMethodDigest(index, (IntPtr)expected);
						int diff = 0;
						for (int i = 0; i < 32; i++)
							diff |= hash[i] ^ expected[i];
						if (diff == 0)
							allowed = true;
					}
					if (!allowed)
						return unchecked((uint)0x80131500);
				}
			}
			if (coreClr)
				return originalCore(self, comp, info, flags, nativeEntry, nativeSizeOfCode);
			return originalStd(self, comp, info, flags, nativeEntry, nativeSizeOfCode);
		}

		static bool IsStub(byte* il, uint size, out uint id) {
			id = 0;
			if (size < MarkerSize)
				return false;
			byte* m = il + (size - MarkerSize);
			if (m[0] != 0x21 || *(ulong*)(m + 1) != MarkerMagic || m[9] != 0x26 || m[10] != 0x20 ||
			    m[15] != 0x26 || m[16] != 0x14 || m[17] != 0x7A)
				return false;
			id = *(uint*)(m + 11);
			return true;
		}

		static uint* FindBody(uint id) {
			uint lo = 0, hi = len;
			while (lo < hi) {
				uint mid = lo + ((hi - lo) >> 1);
				uint key = *(ptr + (mid << 1));
				if (key == id)
					return ptr + *(ptr + (mid << 1) + 1);
				if (key < id)
					lo = mid + 1;
				else
					hi = mid;
			}
			return null;
		}

		[StructLayout(LayoutKind.Sequential)]
		struct MethodData {
			public readonly uint ILCodeSize;
			public readonly uint MaxStack;
			public readonly uint EHCount;
			public readonly uint LocalVars;
			public readonly uint Options;
			public readonly uint MulSeed;
			public readonly uint MetadataToken;
		}

		[UnmanagedFunctionPointer(CallingConvention.StdCall)]
		delegate uint compileMethodStd(IntPtr self, IntPtr comp, IntPtr info, uint flags, IntPtr* nativeEntry, uint* nativeSizeOfCode);

		[UnmanagedFunctionPointer(CallingConvention.ThisCall)]
		delegate uint compileMethodThis(IntPtr self, IntPtr comp, IntPtr info, uint flags, IntPtr* nativeEntry, uint* nativeSizeOfCode);

		delegate uint processMethodDelegate(IntPtr self, IntPtr comp, IntPtr info, uint flags, IntPtr* nativeEntry, uint* nativeSizeOfCode, bool coreClr);

		delegate bool isStubDelegate(byte* il, uint size, out uint id);

		delegate uint* findBodyDelegate(uint id);

		delegate byte[] keyGetterDelegate();

		delegate IntPtr getJitDelegate();
	}
}
