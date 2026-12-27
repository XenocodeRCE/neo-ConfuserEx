using Confuser.Core;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Confuser.Protections {
    internal class FieldRvaAliasProtection : Protection {
        public const string _Id = "rva alias";
        public const string _FullId = "BahNahNah.RvaAlias";

        public override string Name => "FieldRVA Alias Capsules";
        public override string Description => "Creates ExplicitLayout views aliasing static RVA data through shared FieldRVA storage.";
        public override string Id => _Id;
        public override string FullId => _FullId;
        public override ProtectionPreset Preset => ProtectionPreset.None;

        protected override void Initialize(ConfuserContext context) {
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline) {
            pipeline.InsertPreStage(PipelineStage.ProcessModule, new FieldRvaAliasPhase(this));
        }

        class FieldRvaAliasPhase : ProtectionPhase {
            public FieldRvaAliasPhase(FieldRvaAliasProtection parent) : base(parent) { }

            public override ProtectionTargets Targets => ProtectionTargets.Modules;
            public override string Name => "FieldRVA alias generation";

            protected override void Execute(ConfuserContext context, ProtectionParameters parameters) {
                var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(_FullId);
                var marker = context.Registry.GetService<IMarkerService>();
                int maxCapsules = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxCapsules", 8);
                int maxBlobSize = MetadataProtectionUtils.GetIntParameter(context, parameters, "maxBlobSize", 256);
                bool useExistingRva = MetadataProtectionUtils.GetBoolParameter(context, parameters, "useExistingRva", true);
                if (maxCapsules <= 0)
                    return;
                if (maxBlobSize < 8)
                    maxBlobSize = 8;

                foreach (var module in parameters.Targets.OfType<ModuleDef>()) {
                    if (module == null)
                        continue;

                    var blobs = new List<byte[]>();
                    if (useExistingRva) {
                        foreach (var field in module.GetTypes()
                            .OrderBy(t => t.MDToken.Raw)
                            .SelectMany(t => t.Fields)
                            .OrderBy(f => f.MDToken.Raw)) {
                            if (!field.IsStatic || !field.HasFieldRVA)
                                continue;
                            var initial = field.InitialValue;
                            if (initial == null || initial.Length < 8 || initial.Length > maxBlobSize)
                                continue;
                            blobs.Add((byte[])initial.Clone());
                            if (blobs.Count >= maxCapsules)
                                break;
                        }
                    }

                    if (blobs.Count == 0) {
                        var fallback = new byte[16];
                        random.NextBytes(fallback, 0, fallback.Length);
                        blobs.Add(fallback);
                    }

                    foreach (var blob in blobs) {
                        CreateCapsule(module, blob, random, marker);
                    }
                }
            }

            void CreateCapsule(ModuleDef module, byte[] blob, RandomGenerator random, IMarkerService marker) {
                var holder = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "Object"));
                holder.Attributes = TypeAttributes.Class | TypeAttributes.NotPublic |
                    TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.AnsiClass |
                    TypeAttributes.AutoLayout | TypeAttributes.BeforeFieldInit;
                module.Types.Add(holder);
                marker.Mark(holder, Parent);

                var views = new List<Tuple<TypeDef, FieldDef>>();
                TypeDef intView = CreateViewType(module, random, blob.Length, module.CorLibTypes.Int32, 4, out FieldDef intField, marker);
                if (intView != null)
                    views.Add(Tuple.Create(intView, intField));

                if (blob.Length >= 8) {
                    TypeDef longView = CreateViewType(module, random, blob.Length, module.CorLibTypes.Int64, 8, out FieldDef longField, marker);
                    if (longView != null)
                        views.Add(Tuple.Create(longView, longField));
                }

                if (blob.Length >= 2 && blob.Length <= 64) {
                    TypeDef shortView = CreateViewType(module, random, blob.Length, module.CorLibTypes.Int16, 2, out FieldDef shortField, marker);
                    if (shortView != null)
                        views.Add(Tuple.Create(shortView, shortField));
                }

                var aliasFields = new List<FieldDef>();
                foreach (var view in views) {
                    string aliasName;
                    do {
                        aliasName = MetadataProtectionUtils.RandomName(random, 3, 6);
                    } while (holder.Fields.Any(f => f.Name == aliasName));

                    var alias = new FieldDefUser(
                        aliasName,
                        new FieldSig(new ValueTypeSig(view.Item1)),
                        FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.HasFieldRVA);
                    alias.InitialValue = (byte[])blob.Clone();
                    alias.HasFieldRVA = true;
                    holder.Fields.Add(alias);
                    marker.Mark(alias, Parent);
                    aliasFields.Add(alias);
                }

                if (views.Count > 0) {
                    var firstView = views[0];
                    var accessor = new MethodDefUser(
                        MetadataProtectionUtils.UniqueMethodName(holder, random),
                        MethodSig.CreateStatic(module.CorLibTypes.Int32),
                        MethodImplAttributes.IL | MethodImplAttributes.Managed,
                        MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig);
                    var body = new CilBody();
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldsflda, aliasFields[0]));
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldfld, firstView.Item2));
                    body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                    accessor.Body = body;
                    holder.Methods.Add(accessor);
                    marker.Mark(accessor, Parent);
                }
            }

            TypeDef CreateViewType(ModuleDef module, RandomGenerator random, int size, CorLibTypeSig fieldType, int fieldSize, out FieldDef firstField, IMarkerService marker) {
                firstField = null;
                int count = size / fieldSize;
                if (count <= 0)
                    return null;

                var view = new TypeDefUser(
                    MetadataProtectionUtils.UniqueTypeName(module, random),
                    module.CorLibTypes.GetTypeRef("System", "ValueType"));
                view.Attributes = TypeAttributes.NotPublic | TypeAttributes.Sealed |
                    TypeAttributes.ExplicitLayout | TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit;
                view.ClassLayout = new ClassLayoutUser(1, (uint)size);
                module.Types.Add(view);
                marker.Mark(view, Parent);

                var usedNames = new HashSet<string>(StringComparer.Ordinal);
                var usedSlots = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < count; i++) {
                    var field = AddViewField(module, view, random, usedNames, usedSlots,
                        fieldType, (uint)(i * fieldSize), marker);
                    if (firstField == null)
                        firstField = field;
                }

                if (size >= 4 && fieldType.ElementType != ElementType.I4)
                    AddViewField(module, view, random, usedNames, usedSlots,
                        module.CorLibTypes.Int32, 0, marker);
                if (size >= 8 && fieldType.ElementType != ElementType.I8)
                    AddViewField(module, view, random, usedNames, usedSlots,
                        module.CorLibTypes.Int64, 0, marker);
                if (size >= 8 && fieldType.ElementType != ElementType.R8)
                    AddViewField(module, view, random, usedNames, usedSlots,
                        module.CorLibTypes.Double, 0, marker);
                if (fieldSize != 1)
                    AddViewField(module, view, random, usedNames, usedSlots,
                        module.CorLibTypes.Byte, 0, marker);

                return view;
            }

            FieldDef AddViewField(ModuleDef module, TypeDef view, RandomGenerator random,
                ISet<string> usedNames, ISet<string> usedSlots, TypeSig fieldType, uint offset,
                IMarkerService marker) {
                string slot = fieldType.FullName + "@" + offset;
                if (!usedSlots.Add(slot))
                    return null;

                string fieldName;
                do {
                    fieldName = MetadataProtectionUtils.RandomName(random, 1, 3);
                } while (!usedNames.Add(fieldName));

                var field = new FieldDefUser(
                    fieldName,
                    new FieldSig(fieldType),
                    FieldAttributes.Public);
                field.FieldOffset = offset;
                view.Fields.Add(field);
                marker.Mark(field, Parent);
                return field;
            }
        }
    }
}
