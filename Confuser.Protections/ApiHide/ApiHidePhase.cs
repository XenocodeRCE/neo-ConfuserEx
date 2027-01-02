using System;
using System.Collections.Generic;
using System.Linq;
using Confuser.Core;
using Confuser.Core.Helpers;
using Confuser.Core.Services;
using Confuser.Renamer;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;

namespace Confuser.Protections.ApiHide {
	internal class ApiHidePhase : ProtectionPhase {
		const int HeaderMix = unchecked((int)0x2C1B3C6D);
		const int DllLenMix = unchecked((int)0x297A2D39);
		const int EntryLenMix = unchecked((int)0x7F4A7C15);
		const int TypeMix = unchecked((int)0x165667B1);
		const int WordMix = unchecked((int)0x5BD1E995);
		const int WordStep = unchecked((int)0x27D4EB2F);

		readonly Dictionary<string, TypeDef> delegateTypes = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
		readonly Dictionary<TypeDef, MethodDef> wrappers = new Dictionary<TypeDef, MethodDef>();
		readonly Dictionary<string, int> slots = new Dictionary<string, int>(StringComparer.Ordinal);
		readonly List<SlotDesc> descs = new List<SlotDesc>();

		ConfuserContext context;
		ModuleDef module;
		INameService nameService;
		IMarkerService markerService;
		RandomGenerator random;
		TypeDef holderType;
		FieldDef initMarkerField;
		MethodDef initializeMethod;
		MethodDef getSlotMethod;
		int moduleKey;

		public ApiHidePhase(ApiHideProtection parent)
			: base(parent) { }

		public override ProtectionTargets Targets {
			get { return ProtectionTargets.Modules; }
		}

		public override string Name {
			get { return "Hiding native API imports"; }
		}

		protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
			if (!parameters.Targets.OfType<ModuleDef>().Contains(context.CurrentModule))
				return;

			this.context = context;
			module = context.CurrentModule;
			nameService = context.Registry.GetService<INameService>();
			markerService = context.Registry.GetService<IMarkerService>();
			random = context.Registry.GetService<IRandomService>().GetRandomGenerator(ApiHideProtection._FullId);
			delegateTypes.Clear();
			wrappers.Clear();
			slots.Clear();
			descs.Clear();
			holderType = null;
			initMarkerField = null;
			initializeMethod = null;
			getSlotMethod = null;
			moduleKey = 0;

			var methods = new List<MethodDef>();
			foreach (TypeDef type in module.GetTypes().ToArray()) {
				foreach (MethodDef method in type.Methods.ToArray()) {
					if (!method.IsPinvokeImpl || method.ImplMap == null || method.ImplMap.Module == null)
						continue;
					methods.Add(method);
				}
			}
			if (methods.Count == 0)
				return;

			moduleKey = random.NextInt32();
			EnsureHolder();
			InjectRuntime();

			foreach (MethodDef method in methods) {
				ProcessMethod(method);
				context.CheckCancellation();
			}

			ObfuscateUnusedModuleRefs();

			if (descs.Count > 0)
				FinalizeModule();
		}

		void EnsureHolder() {
			if (holderType != null)
				return;

			holderType = new TypeDefUser(string.Empty, nameService.RandomName(), module.CorLibTypes.Object.ToTypeDefOrRef());
			holderType.Attributes = TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit;
			module.Types.Add(holderType);
			nameService.MarkHelper(holderType, markerService, (Protection)Parent);
			ExcludeFromAll(holderType);

			initMarkerField = new FieldDefUser(nameService.RandomName(),
				new FieldSig(module.CorLibTypes.Int32),
				FieldAttributes.Assembly | FieldAttributes.Static);
			holderType.Fields.Add(initMarkerField);
			nameService.MarkHelper(initMarkerField, markerService, (Protection)Parent);
			ExcludeFromAll(initMarkerField);
		}

		void InjectRuntime() {
			if (getSlotMethod != null)
				return;

			TypeDef runtimeType = context.Registry.GetService<IRuntimeService>().GetRuntimeType("Confuser.Runtime.ApiHide");
			TypeDef injected = InjectHelper.Inject(runtimeType, module);
			module.Types.Add(injected);
			initializeMethod = injected.FindMethod("Initialize");
			getSlotMethod = injected.FindMethod("GetSlot");
			foreach (IDnlibDef def in injected.FindDefinitions()) {
				context.Annotations.Set(def, ProtectionAnnotations.InjectedHelper, true);
				nameService.MarkHelper(def, markerService, (Protection)Parent);
				ExcludeFromAll(def);
			}
		}

		void ExcludeFromAll(IDnlibDef def) {
			ProtectionSettings settings = ProtectionParameters.GetParameters(context, def);
			if (settings != null)
				settings.Clear();
		}

		void MarkGenerated(IDnlibDef def) {
			context.Annotations.Set(def, ProtectionAnnotations.InjectedHelper, true);
			markerService.Mark(def, (Protection)Parent);
			nameService.SetCanRename(def, false);
			ExcludeFromAll(def);
		}

		static bool IsSupportedType(TypeSig type) {
			if (type == null || type.IsInvalid || type.IsGenericParameter)
				return false;
			string fullName = type.FullName;
			if (fullName == "System.TypedReference" || fullName == "System.ArgIterator" ||
			    fullName == "System.RuntimeArgumentHandle")
				return false;
			return true;
		}

		void ProcessMethod(MethodDef method) {
			ImplMap map = method.ImplMap;
			if (map == null || map.Module == null)
				return;
			if (!method.IsStatic || method.IsConstructor || method.IsStaticConstructor)
				return;
			if (method.DeclaringType.HasGenericParameters || method.HasGenericParameters)
				return;
			if (method.MethodSig.ExplicitThis || method.MethodSig.ParamsAfterSentinel != null)
				return;
			if (!IsSupportedType(method.ReturnType))
				return;
			foreach (TypeSig paramType in method.MethodSig.Params) {
				if (!IsSupportedType(paramType))
					return;
			}

			string dll = map.Module.Name.String;
			string entry = map.Name.String;
			if (string.IsNullOrEmpty(entry))
				entry = method.Name.String;
			if (string.IsNullOrEmpty(dll) || string.IsNullOrEmpty(entry))
				return;

			int suffixMode = GetSuffixMode(map);
			int callingConvention = GetCallingConvention(map);
			int charSet = GetCharSet(map);
			string delegateKey = BuildDelegateKey(method, map, callingConvention, charSet);

			TypeDef delegateType;
			if (!delegateTypes.TryGetValue(delegateKey, out delegateType)) {
				delegateType = CreateDelegateType(method, map, callingConvention, charSet);
				delegateTypes[delegateKey] = delegateType;
			}

			MethodDef wrapper;
			if (!wrappers.TryGetValue(delegateType, out wrapper)) {
				wrapper = CreateWrapper(delegateType);
				wrappers[delegateType] = wrapper;
			}

			string slotKey = dll + "\0" + entry + "\0" + suffixMode + "\0" + delegateKey;
			int slotIndex;
			if (!slots.TryGetValue(slotKey, out slotIndex)) {
				slotIndex = descs.Count;
				descs.Add(new SlotDesc {
					Dll = dll,
					Entry = entry,
					SuffixMode = suffixMode,
					DelegateType = delegateType
				});
				slots[slotKey] = slotIndex;
			}

			ReplacePInvoke(method, wrapper, slotIndex);
		}

		void ReplacePInvoke(MethodDef method, MethodDef wrapper, int slotIndex) {
			method.ImplMap = null;
			method.Attributes &= ~MethodAttributes.PinvokeImpl;
			method.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed;
			for (int i = method.CustomAttributes.Count - 1; i >= 0; i--) {
				if (method.CustomAttributes[i].TypeFullName == "System.Runtime.InteropServices.DllImportAttribute")
					method.CustomAttributes.RemoveAt(i);
			}

			var body = new CilBody();
			body.InitLocals = true;
			for (int i = 0; i < method.Parameters.Count; i++)
				body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, method.Parameters[i]));

			int key = random.NextInt32();
			int encoded = unchecked(slotIndex + key);
			body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, encoded));
			body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, key));
			body.Instructions.Add(Instruction.Create(OpCodes.Sub));
			body.Instructions.Add(Instruction.Create(OpCodes.Call, wrapper));
			body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			method.Body = body;
		}

		TypeDef CreateDelegateType(MethodDef method, ImplMap map, int callingConvention, int charSet) {
			var delegateType = new TypeDefUser(string.Empty, nameService.RandomName(), module.CorLibTypes.GetTypeRef("System", "MulticastDelegate"));
			delegateType.Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed;

			TypeSig intPtrSig = module.CorLibTypes.GetTypeRef("System", "IntPtr").ToTypeSig();
			var ctor = new MethodDefUser(".ctor",
				MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.Object, intPtrSig),
				MethodImplAttributes.Runtime,
				MethodAttributes.Assembly | MethodAttributes.HideBySig | MethodAttributes.RTSpecialName | MethodAttributes.SpecialName);
			delegateType.Methods.Add(ctor);

			TypeSig[] paramTypes = method.MethodSig.Params.ToArray();
			var invoke = new MethodDefUser("Invoke",
				MethodSig.CreateInstance(method.ReturnType, paramTypes),
				MethodImplAttributes.Runtime,
				MethodAttributes.Assembly | MethodAttributes.HideBySig | MethodAttributes.Virtual | MethodAttributes.NewSlot);

			for (int i = 0; i < paramTypes.Length; i++) {
				Parameter origParam = method.Parameters[i];
				ParamDef origDef = origParam.HasParamDef ? origParam.ParamDef : null;
				ParamAttributes attributes = origDef != null
					? origDef.Attributes & (ParamAttributes.In | ParamAttributes.Out | ParamAttributes.Optional)
					: 0;
				var paramDef = new ParamDefUser(origDef != null ? origDef.Name : (UTF8String)string.Empty,
					(ushort)(i + 1), attributes);
				if (origDef != null && origDef.HasMarshalType)
					paramDef.MarshalType = new MarshalType(origDef.MarshalType.NativeType);
				invoke.ParamDefs.Add(paramDef);
			}

			Parameter returnParam = method.Parameters.ReturnParameter;
			if (returnParam != null && returnParam.HasParamDef) {
				ParamDef returnDef = returnParam.ParamDef;
				if (returnDef.HasMarshalType) {
					ParamAttributes returnAttributes = returnDef.Attributes & (ParamAttributes.In | ParamAttributes.Out | ParamAttributes.Optional);
					var returnParamDef = new ParamDefUser(string.Empty, 0, returnAttributes);
					returnParamDef.MarshalType = new MarshalType(returnDef.MarshalType.NativeType);
					invoke.ParamDefs.Add(returnParamDef);
				}
			}

			delegateType.Methods.Add(invoke);
			delegateType.CustomAttributes.Add(CreateUnmanagedFunctionPointerAttribute(map, callingConvention, charSet));
			module.Types.Add(delegateType);
			MarkGenerated(delegateType);
			MarkGenerated(ctor);
			MarkGenerated(invoke);
			return delegateType;
		}

		CustomAttribute CreateUnmanagedFunctionPointerAttribute(ImplMap map, int callingConvention, int charSet) {
			TypeRef attrRef = module.CorLibTypes.GetTypeRef("System.Runtime.InteropServices", "UnmanagedFunctionPointerAttribute");
			TypeRef convRef = module.CorLibTypes.GetTypeRef("System.Runtime.InteropServices", "CallingConvention");
			TypeRef charSetRef = module.CorLibTypes.GetTypeRef("System.Runtime.InteropServices", "CharSet");
			TypeSig convSig = convRef.ToTypeSig();
			TypeSig charSetSig = charSetRef.ToTypeSig();
			var ctor = new MemberRefUser(module, ".ctor",
				MethodSig.CreateInstance(module.CorLibTypes.Void, convSig), attrRef);
			var ca = new CustomAttribute(ctor);
			ca.ConstructorArguments.Add(new CAArgument(convSig, callingConvention));
			ca.NamedArguments.Add(new CANamedArgument(true, charSetSig, "CharSet", new CAArgument(charSetSig, charSet)));
			ca.NamedArguments.Add(new CANamedArgument(true, module.CorLibTypes.Boolean, "SetLastError",
				new CAArgument(module.CorLibTypes.Boolean, map.SupportsLastError)));
			ca.NamedArguments.Add(new CANamedArgument(true, module.CorLibTypes.Boolean, "BestFitMapping",
				new CAArgument(module.CorLibTypes.Boolean, map.IsBestFitEnabled)));
			ca.NamedArguments.Add(new CANamedArgument(true, module.CorLibTypes.Boolean, "ThrowOnUnmappableChar",
				new CAArgument(module.CorLibTypes.Boolean, map.IsThrowOnUnmappableCharEnabled)));
			return ca;
		}

		MethodDef CreateWrapper(TypeDef delegateType) {
			MethodDef invoke = delegateType.FindMethod("Invoke");
			MethodSig wrapperSig = invoke.MethodSig.Clone();
			wrapperSig.HasThis = false;
			wrapperSig.ExplicitThis = false;
			int paramCount = wrapperSig.Params.Count;
			wrapperSig.Params.Add(module.CorLibTypes.Int32);

			var wrapper = new MethodDefUser(nameService.RandomName(), wrapperSig,
				MethodImplAttributes.IL | MethodImplAttributes.Managed,
				MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
			var body = new CilBody();
			body.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, initMarkerField));
			body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, wrapper.Parameters[paramCount]));
			body.Instructions.Add(Instruction.Create(OpCodes.Call, getSlotMethod));
			body.Instructions.Add(Instruction.Create(OpCodes.Castclass, delegateType));
			for (int i = 0; i < paramCount; i++)
				body.Instructions.Add(Instruction.Create(OpCodes.Ldarg, wrapper.Parameters[i]));
			body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, invoke));
			body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			wrapper.Body = body;

			delegateType.Methods.Add(wrapper);
			MarkGenerated(wrapper);
			return wrapper;
		}

		static int GetSuffixMode(ImplMap map) {
			if (map.IsNoMangle)
				return 0;
			if (map.IsCharSetUnicode)
				return 2;
			if (map.IsCharSetAuto)
				return 3;
			return 1;
		}

		static int GetCallingConvention(ImplMap map) {
			if (map.IsCallConvCdecl)
				return 2;
			if (map.IsCallConvStdcall)
				return 3;
			if (map.IsCallConvThiscall)
				return 4;
			if (map.IsCallConvFastcall)
				return 5;
			return 1;
		}

		static int GetCharSet(ImplMap map) {
			if (map.IsCharSetUnicode)
				return 3;
			if (map.IsCharSetAuto)
				return 4;
			return 2;
		}

		static string BuildDelegateKey(MethodDef method, ImplMap map, int callingConvention, int charSet) {
			var parts = new List<string>();
			parts.Add(method.ReturnType.FullName);
			Parameter returnParam = method.Parameters.ReturnParameter;
			if (returnParam != null && returnParam.HasParamDef && returnParam.ParamDef.HasMarshalType)
				parts.Add("R:" + (int)returnParam.ParamDef.MarshalType.NativeType);
			else
				parts.Add("R:-1");
			TypeSig[] paramTypes = method.MethodSig.Params.ToArray();
			for (int i = 0; i < paramTypes.Length; i++) {
				parts.Add(paramTypes[i].FullName);
				Parameter param = method.Parameters[i];
				if (param.HasParamDef) {
					ParamDef def = param.ParamDef;
					parts.Add((def.HasMarshalType ? (int)def.MarshalType.NativeType : -1).ToString());
					parts.Add(((int)(def.Attributes & (ParamAttributes.In | ParamAttributes.Out | ParamAttributes.Optional))).ToString());
				}
				else {
					parts.Add("-1");
					parts.Add("0");
				}
			}
			parts.Add(callingConvention.ToString());
			parts.Add(charSet.ToString());
			parts.Add(map.SupportsLastError ? "1" : "0");
			parts.Add(map.IsBestFitEnabled ? "1" : "0");
			parts.Add(map.IsThrowOnUnmappableCharEnabled ? "1" : "0");
			return string.Join("|", parts.ToArray());
		}

		void ObfuscateUnusedModuleRefs() {
			bool hasRemaining = false;
			foreach (TypeDef type in module.GetTypes()) {
				foreach (MethodDef method in type.Methods) {
					if (method.IsPinvokeImpl && method.HasImplMap) {
						hasRemaining = true;
						break;
					}
				}
				if (hasRemaining)
					break;
			}
			if (hasRemaining)
				return;

			foreach (ModuleRef moduleRef in module.GetModuleRefs())
				moduleRef.Name = nameService.RandomName();
		}

		void FinalizeModule() {
			var cctor = new MethodDefUser(".cctor",
				MethodSig.CreateStatic(module.CorLibTypes.Void),
				MethodImplAttributes.IL | MethodImplAttributes.Managed,
				MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig |
				MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
			cctor.Body = new CilBody();
			cctor.Body.InitLocals = true;
			holderType.Methods.Add(cctor);
			MarkGenerated(cctor);

			int dataLength = 0;
			foreach (SlotDesc desc in descs) {
				dataLength += 4;
				dataLength += (desc.Dll.Length + 1) / 2;
				dataLength += (desc.Entry.Length + 1) / 2;
			}

			IList<Instruction> instrs = cctor.Body.Instructions;
			instrs.Add(Instruction.Create(OpCodes.Ldc_I4, dataLength));
			instrs.Add(Instruction.Create(OpCodes.Newarr, module.CorLibTypes.Int32.ToTypeDefOrRef()));
			int dataIndex = 0;
			for (int i = 0; i < descs.Count; i++) {
				SlotDesc desc = descs[i];
				AddArrayEntry(instrs, dataIndex++, Encode(desc.SuffixMode, moduleKey, i, HeaderMix));
				AddArrayEntry(instrs, dataIndex++, Encode(desc.Dll.Length, moduleKey, i, DllLenMix));
				AddArrayEntry(instrs, dataIndex++, Encode(desc.Entry.Length, moduleKey, i, EntryLenMix));
				desc.TypeTokenInstr = AddArrayEntry(instrs, dataIndex++, 0);
				dataIndex = AddEncodedString(instrs, desc.Dll, dataIndex, i, moduleKey);
				dataIndex = AddEncodedString(instrs, desc.Entry, dataIndex, i, moduleKey);
			}
			instrs.Add(Instruction.Create(OpCodes.Ldc_I4, moduleKey));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I4, descs.Count));
			instrs.Add(Instruction.Create(OpCodes.Call, initializeMethod));
			instrs.Add(Instruction.Create(OpCodes.Ret));

			var tokenDescs = new List<SlotDesc>(descs);
			int key = moduleKey;
			context.CurrentModuleWriterListener.OnWriterEvent += (sender, e) => OnWriterEvent(sender, e, tokenDescs, key);
		}

		static int Encode(int value, int key, int slot, int mix) {
			return unchecked(value ^ key ^ (slot * mix));
		}

		static Instruction AddArrayEntry(IList<Instruction> instrs, int index, int value) {
			instrs.Add(Instruction.Create(OpCodes.Dup));
			instrs.Add(Instruction.Create(OpCodes.Ldc_I4, index));
			Instruction valueInstr = Instruction.Create(OpCodes.Ldc_I4, value);
			instrs.Add(valueInstr);
			instrs.Add(Instruction.Create(OpCodes.Stelem_I4));
			return valueInstr;
		}

		static int AddEncodedString(IList<Instruction> instrs, string value, int dataIndex, int slot, int key) {
			int length = value.Length;
			int words = (length + 1) / 2;
			for (int w = 0; w < words; w++) {
				int lo = value[w * 2];
				int hi = w * 2 + 1 < length ? value[w * 2 + 1] : 0;
				int word = lo | (hi << 16);
				int encoded = unchecked(word ^ key ^ (slot * WordMix) ^ (w * WordStep));
				AddArrayEntry(instrs, dataIndex++, encoded);
			}
			return dataIndex;
		}

		void OnWriterEvent(object sender, ModuleWriterListenerEventArgs e, List<SlotDesc> tokenDescs, int key) {
			var writer = (ModuleWriterBase)sender;
			if (e.WriterEvent != ModuleWriterEvent.MDMemberDefRidsAllocated)
				return;

			for (int i = 0; i < tokenDescs.Count; i++) {
				SlotDesc desc = tokenDescs[i];
				uint typeToken = writer.Metadata.GetToken(desc.DelegateType).Raw;
				desc.TypeTokenInstr.OpCode = OpCodes.Ldc_I4;
				desc.TypeTokenInstr.Operand = unchecked((int)(typeToken ^ (uint)key ^ (uint)(i * TypeMix)));
			}
		}

		sealed class SlotDesc {
			public string Dll;
			public string Entry;
			public int SuffixMode;
			public TypeDef DelegateType;
			public Instruction TypeTokenInstr;
		}
	}
}
