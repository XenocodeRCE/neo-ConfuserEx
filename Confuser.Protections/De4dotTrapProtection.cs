using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class De4dotTrapProtection : Protection {
        public const string _Id = "de4dot trap";
        public const string _FullId = "BahNahNah.De4dotTrap";

        public override string Name => "de4dot Metadata Trap";
        public override string Description => "Creates generic interface MemberRefs with invisible Unicode names that stress de4dot's legacy dnlib resolver and renamer.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new De4dotTrapPhase(this));
        }

        class De4dotTrapPhase : ProtectionPhase {
            static readonly char[] InvisibleChars = Enumerable.Range(0x200b, 5)
                .Concat(Enumerable.Range(0x2029, 6))
                .Concat(Enumerable.Range(0x206a, 6))
                .Where(c => c != '\u2029')
                .Select(c => (char)c)
                .ToArray();

            public De4dotTrapPhase(De4dotTrapProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Methods;
            public override string Name => "de4dot generic-interface Unicode trap";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxMethods = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxMethods", 16);
                if (maxMethods <= 0)
                    return;

                ModuleDef module = context.CurrentModule;
                if (module == null)
                    return;

                var targets = parameters.Targets.OfType<MethodDef>()
                    .Where(CanInject)
                    .OrderBy(m => m.MDToken.Raw)
                    .Take(maxMethods)
                    .ToList();
                if (targets.Count == 0)
                    return;

                var corLib = module.CorLibTypes;
                var objectRef = corLib.GetTypeRef("System", "Object");

                var ifaceName = UnicodeName(random);
                var iface = new TypeDefUser(ifaceName, (ITypeDefOrRef)null);
                iface.Attributes = TypeAttributes.Interface | TypeAttributes.Abstract |
                    TypeAttributes.NotPublic | TypeAttributes.AutoLayout |
                    TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit;
                iface.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.Contravariant,
                    MetadataProtectionUtils.RandomName(random, 1, 2)));
                module.Types.Add(iface);
                marker.Mark(iface, Parent);

                string methodName = UnicodeName(random);
                var ifaceMethodSignature = MethodSig.CreateInstance(corLib.Void, new GenericVar(0));
                var ifaceMethod = new MethodDefUser(
                    methodName,
                    ifaceMethodSignature,
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.Virtual |
                    MethodAttributes.Abstract | MethodAttributes.HideBySig);
                iface.Methods.Add(ifaceMethod);
                marker.Mark(ifaceMethod, Parent);

                var impl = new TypeDefUser(UnicodeName(random), objectRef);
                impl.Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed |
                    TypeAttributes.Class | TypeAttributes.AnsiClass |
                    TypeAttributes.AutoLayout | TypeAttributes.BeforeFieldInit;
                module.Types.Add(impl);
                marker.Mark(impl, Parent);

                var ifaceSpec = new GenericInstSig(new ClassSig(iface), corLib.Object);
                var ifaceSpecType = new TypeSpecUser(ifaceSpec);
                impl.Interfaces.Add(new InterfaceImplUser(ifaceSpecType));

                var objectCtorRef = new MemberRefUser(
                    module,
                    ".ctor",
                    MethodSig.CreateInstance(corLib.Void),
                    objectRef);
                var implCtor = new MethodDefUser(
                    ".ctor",
                    MethodSig.CreateInstance(corLib.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.HideBySig |
                    MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
                var implCtorBody = new CilBody();
                implCtorBody.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
                implCtorBody.Instructions.Add(Instruction.Create(OpCodes.Call, objectCtorRef));
                implCtorBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                implCtor.Body = implCtorBody;
                impl.Methods.Add(implCtor);
                marker.Mark(implCtor, Parent);

                var implMethod = new MethodDefUser(
                    methodName,
                    MethodSig.CreateInstance(corLib.Void, corLib.Object),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Public | MethodAttributes.Final |
                    MethodAttributes.Virtual | MethodAttributes.NewSlot |
                    MethodAttributes.HideBySig);
                var implMethodBody = new CilBody();
                implMethodBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                implMethod.Body = implMethodBody;
                impl.Methods.Add(implMethod);
                marker.Mark(implMethod, Parent);

                var validIfaceMethodRef = new MemberRefUser(
                    module,
                    ifaceMethod.Name,
                    ifaceMethod.MethodSig,
                    ifaceSpecType);
                var badIfaceMethodRef = new MemberRefUser(
                    module,
                    ifaceMethod.Name,
                    MethodSig.CreateInstance(corLib.Void, corLib.Object),
                    ifaceSpecType);

                var invoker = new MethodDefUser(
                    MetadataProtectionUtils.RandomName(random),
                    MethodSig.CreateStatic(corLib.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
                var invokerBody = new CilBody();
                invokerBody.Instructions.Add(Instruction.Create(OpCodes.Newobj, implCtor));
                invokerBody.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                invokerBody.Instructions.Add(Instruction.Create(OpCodes.Callvirt, validIfaceMethodRef));
                invokerBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                invoker.Body = invokerBody;
                impl.Methods.Add(invoker);
                marker.Mark(invoker, Parent);

                var badInvoker = new MethodDefUser(
                    MetadataProtectionUtils.RandomName(random),
                    MethodSig.CreateStatic(corLib.Void),
                    MethodImplAttributes.IL | MethodImplAttributes.Managed,
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig);
                var badInvokerBody = new CilBody();
                badInvokerBody.Instructions.Add(Instruction.Create(OpCodes.Newobj, implCtor));
                badInvokerBody.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                badInvokerBody.Instructions.Add(Instruction.Create(OpCodes.Callvirt, badIfaceMethodRef));
                badInvokerBody.Instructions.Add(Instruction.Create(OpCodes.Ret));
                badInvoker.Body = badInvokerBody;
                impl.Methods.Add(badInvoker);
                marker.Mark(badInvoker, Parent);

                foreach (var target in targets)
                    target.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Call, invoker));
            }

            static bool CanInject(MethodDef method) {
                if (method == null || method.Module == null || method.DeclaringType == null)
                    return false;
                if (!method.HasBody || method.Body == null || method.Body.Instructions.Count == 0)
                    return false;
                if (!method.IsManaged || method.IsPinvokeImpl || method.IsAbstract)
                    return false;
                if (method.IsConstructor || method.IsSpecialName)
                    return false;
                if (method.DeclaringType.IsGlobalModuleType)
                    return false;
                if (method.Module.EntryPoint == method)
                    return false;
                return true;
            }

            static string UnicodeName(RandomGenerator random) {
                int length = random.NextInt32(5, 11);
                var chars = new char[length + 1];
                for (int i = 0; i < length; i++)
                    chars[i] = InvisibleChars[random.NextInt32(InvisibleChars.Length)];
                chars[length] = '\u202e';
                return new string(chars);
            }
        }
    }
}
