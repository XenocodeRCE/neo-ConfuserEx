using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class MultiDimTableProtection : Protection {
        public const string _Id = "array tables";
        public const string _FullId = "BahNahNah.MultiDimTables";

        public override string Name => "Multi-Dimensional Table Dispatch";
        public override string Description => "Stores selected constants in rank-2 arrays and routes switch dispatch through non-zero lower-bound arrays.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new MultiDimTablePhase(this));
        }

        class ConstantSite {
            public MethodDef Method;
            public Instruction Instruction;
            public int Value;
        }

        class SwitchSite {
            public MethodDef Method;
            public Instruction Instruction;
        }

        class MultiDimTablePhase : ProtectionPhase {
            public MultiDimTablePhase(MultiDimTableProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "Multi-dimensional constant and dispatch tables";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxConstants = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxConstants", 128);
                int maxSwitches = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxSwitches", 64);
                if (maxConstants <= 0 && maxSwitches <= 0)
                    return;

                ModuleDef module = context.CurrentModule;
                if (module == null)
                    return;

                var constantSites = new List<ConstantSite>();
                var switchSites = new List<SwitchSite>();
                var valueIds = new Dictionary<int, int>();
                var values = new List<int>();

                foreach (var method in parameters.Targets.OfType<MethodDef>().OrderBy(m => m.MDToken.Raw)) {
                    if (!method.HasBody || method.Body == null || method.Body.Instructions.Count == 0)
                        continue;
                    var body = method.Body;
                    var protectedInstructions = CollectProtectedInstructions(body);
                    for (int i = 0; i < body.Instructions.Count; i++) {
                        var instruction = body.Instructions[i];
                        if (i > 0 && body.Instructions[i - 1].OpCode.OpCodeType == OpCodeType.Prefix)
                            continue;
                        if (instruction.OpCode.OpCodeType == OpCodeType.Prefix)
                            continue;
                        if (protectedInstructions.Contains(instruction))
                            continue;

                        if (constantSites.Count < maxConstants && instruction.IsLdcI4()) {
                            int value = instruction.GetLdcI4Value();
                            int id;
                            if (!valueIds.TryGetValue(value, out id)) {
                                id = values.Count;
                                valueIds[value] = id;
                                values.Add(value);
                            }
                            constantSites.Add(new ConstantSite { Method = method, Instruction = instruction, Value = value });
                            continue;
                        }

                        if (switchSites.Count < maxSwitches && instruction.OpCode.Code == Code.Switch && instruction.Operand is Instruction[])
                            switchSites.Add(new SwitchSite { Method = method, Instruction = instruction });
                    }
                    if (constantSites.Count >= maxConstants && switchSites.Count >= maxSwitches)
                        break;
                    context.CheckCancellation();
                }

                if (constantSites.Count == 0 && switchSites.Count == 0)
                    return;

                var helperType = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "Object"));
                helperType.Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Class |
                    TypeAttributes.Abstract | TypeAttributes.AnsiClass | TypeAttributes.AutoLayout |
                    TypeAttributes.BeforeFieldInit;
                module.Types.Add(helperType);
                marker.Mark(helperType, Parent);

                var corLib = module.CorLibTypes;
                var intTypeRef = corLib.GetTypeRef("System", "Int32");
                var typeRef = corLib.GetTypeRef("System", "Type");
                var runtimeTypeHandleRef = corLib.GetTypeRef("System", "RuntimeTypeHandle");
                var arrayRef = corLib.GetTypeRef("System", "Array");
                var arrayClassSig = new ClassSig(arrayRef);
                var intArraySig = new SZArraySig(corLib.Int32);

                FieldDef constantTableField = null;
                FieldDef dispatchTableField = null;
                MethodDef getConstantMethod = null;
                MethodDef mapDispatchMethod = null;
                TypeSpec array2DType = null;
                TypeSpec dispatchArrayType = null;
                int dispatchCount = 0;
                int lowerBound = 0;
                int dispatchMask = 0;

                if (values.Count > 0) {
                    constantTableField = new FieldDefUser(
                        MetadataProtectionUtils.RandomName(random),
                        new FieldSig(new ArraySig(corLib.Int32, 2)),
                        FieldAttributes.Private | FieldAttributes.Static);
                    helperType.Fields.Add(constantTableField);
                    marker.Mark(constantTableField, Parent);
                    array2DType = new TypeSpecUser(new ArraySig(corLib.Int32, 2));

                    getConstantMethod = new MethodDefUser(
                        MetadataProtectionUtils.RandomName(random),
                        MethodSig.CreateStatic(corLib.Int32, corLib.Int32),
                        MethodImplAttributes.IL | MethodImplAttributes.Managed,
                        MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
                    var getBody = new CilBody();
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, constantTableField));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, 2));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Div));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, 2));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Rem));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Callvirt, MakeMemberRef(module, arrayRef, "GetValue",
                        MethodSig.CreateInstance(corLib.Object, corLib.Int32, corLib.Int32))));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Unbox_Any, intTypeRef));
                    getBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                    getConstantMethod.Body = getBody;
                    helperType.Methods.Add(getConstantMethod);
                    marker.Mark(getConstantMethod, Parent);
                }

                if (switchSites.Count > 0) {
                    int maxTargets = 1;
                    foreach (var site in switchSites) {
                        var targets = site.Instruction.Operand as Instruction[];
                        if (targets != null && targets.Length > maxTargets)
                            maxTargets = targets.Length;
                    }
                    dispatchCount = Math.Min(64, Math.Max(1, maxTargets));
                    lowerBound = 3 + random.NextInt32(5);
                    dispatchMask = 0x1357 + random.NextInt32(0x2000);

                    var dispatchArraySig = new ArraySig(
                        corLib.Int32,
                        1,
                        new uint[] { (uint)dispatchCount },
                        new int[] { lowerBound });
                    dispatchArrayType = new TypeSpecUser(dispatchArraySig);
                    dispatchTableField = new FieldDefUser(
                        MetadataProtectionUtils.RandomName(random),
                        new FieldSig(dispatchArraySig),
                        FieldAttributes.Private | FieldAttributes.Static);
                    helperType.Fields.Add(dispatchTableField);
                    marker.Mark(dispatchTableField, Parent);

                    mapDispatchMethod = new MethodDefUser(
                        MetadataProtectionUtils.RandomName(random),
                        MethodSig.CreateStatic(corLib.Int32, corLib.Int32),
                        MethodImplAttributes.IL | MethodImplAttributes.Managed,
                        MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
                    var mapBody = new CilBody();
                    var outRange = Instruction.Create(OpCodes.Ldarg_0);
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Blt, outRange));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, dispatchCount));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Bge, outRange));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, dispatchTableField));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, lowerBound));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Add));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Callvirt, MakeMemberRef(module, arrayRef, "GetValue",
                        MethodSig.CreateInstance(corLib.Object, corLib.Int32))));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Unbox_Any, intTypeRef));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, dispatchMask));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Xor));
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                    mapBody.Instructions.Add(outRange);
                    mapBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                    mapDispatchMethod.Body = mapBody;
                    helperType.Methods.Add(mapDispatchMethod);
                    marker.Mark(mapDispatchMethod, Parent);
                }

                var cctor = new MethodDefUser(
                    ".cctor",
                    MethodSig.CreateStatic(corLib.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.SpecialName |
                    MethodAttributes.RTSpecialName | MethodAttributes.HideBySig);
                var cctorBody = new CilBody();
                cctorBody.InitLocals = true;
                Local lengthsLocal = null;
                Local boundsLocal = null;
                if (dispatchTableField != null) {
                    lengthsLocal = new Local(intArraySig);
                    boundsLocal = new Local(intArraySig);
                    cctorBody.Variables.Add(lengthsLocal);
                    cctorBody.Variables.Add(boundsLocal);
                }
                var getTypeMethod = MakeMemberRef(module, typeRef, "GetTypeFromHandle",
                    MethodSig.CreateStatic(new ClassSig(typeRef), new ValueTypeSig(runtimeTypeHandleRef)));

                if (constantTableField != null) {
                    int rows = (values.Count + 1) / 2;
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldtoken, intTypeRef));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Call, getTypeMethod));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, rows));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, 2));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Call, MakeMemberRef(module, arrayRef, "CreateInstance",
                        MethodSig.CreateStatic(arrayClassSig, new ClassSig(typeRef), corLib.Int32, corLib.Int32))));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Castclass, array2DType));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Stsfld, constantTableField));

                    for (int i = 0; i < values.Count; i++) {
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, constantTableField));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, values[i]));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Box, intTypeRef));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, i / 2));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, i % 2));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Callvirt, MakeMemberRef(module, arrayRef, "SetValue",
                            MethodSig.CreateInstance(corLib.Void, corLib.Object, corLib.Int32, corLib.Int32))));
                    }
                }

                if (dispatchTableField != null) {
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_1));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Newarr, intTypeRef));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Stloc, lengthsLocal));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldloc, lengthsLocal));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, dispatchCount));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Stelem_I4));

                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_1));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Newarr, intTypeRef));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Stloc, boundsLocal));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldloc, boundsLocal));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, lowerBound));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Stelem_I4));

                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldtoken, intTypeRef));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Call, getTypeMethod));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldloc, lengthsLocal));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldloc, boundsLocal));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Call, MakeMemberRef(module, arrayRef, "CreateInstance",
                        MethodSig.CreateStatic(arrayClassSig, new ClassSig(typeRef), intArraySig, intArraySig))));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Castclass, dispatchArrayType));
                    cctorBody.Instructions.Add(Instruction.Create(OpCodes.Stsfld, dispatchTableField));

                    for (int i = 0; i < dispatchCount; i++) {
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, dispatchTableField));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, i ^ dispatchMask));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Box, intTypeRef));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, i + lowerBound));
                        cctorBody.Instructions.Add(Instruction.Create(OpCodes.Callvirt, MakeMemberRef(module, arrayRef, "SetValue",
                            MethodSig.CreateInstance(corLib.Void, corLib.Object, corLib.Int32))));
                    }
                }

                cctorBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                cctor.Body = cctorBody;
                helperType.Methods.Add(cctor);
                marker.Mark(cctor, Parent);

                foreach (var site in constantSites) {
                    var instruction = site.Instruction;
                    int id = valueIds[site.Value];
                    instruction.OpCode = OpCodes.Ldc_I4;
                    instruction.Operand = id;
                    int index = site.Method.Body.Instructions.IndexOf(instruction);
                    site.Method.Body.Instructions.Insert(index + 1, Instruction.Create(OpCodes.Call, getConstantMethod));
                }

                foreach (var site in switchSites) {
                    var instruction = site.Instruction;
                    int index = site.Method.Body.Instructions.IndexOf(instruction);
                    site.Method.Body.Instructions.Insert(index, Instruction.Create(OpCodes.Call, mapDispatchMethod));
                }
            }

            static MemberRefUser MakeMemberRef(ModuleDef module, ITypeDefOrRef declaringType, string name, MethodSig sig) {
                return new MemberRefUser(module, name, sig, declaringType);
            }

            static HashSet<Instruction> CollectProtectedInstructions(CilBody body) {
                var result = new HashSet<Instruction>();
                foreach (var instruction in body.Instructions) {
                    var target = instruction.Operand as Instruction;
                    if (target != null)
                        result.Add(target);
                    var targets = instruction.Operand as Instruction[];
                    if (targets != null) {
                        foreach (var branch in targets)
                            result.Add(branch);
                    }
                }
                foreach (var handler in body.ExceptionHandlers) {
                    if (handler.TryStart != null) result.Add(handler.TryStart);
                    if (handler.TryEnd != null) result.Add(handler.TryEnd);
                    if (handler.HandlerStart != null) result.Add(handler.HandlerStart);
                    if (handler.HandlerEnd != null) result.Add(handler.HandlerEnd);
                    if (handler.FilterStart != null) result.Add(handler.FilterStart);
                }
                return result;
            }
        }
    }
}
