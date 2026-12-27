using Confuser.Core.Services;
﻿using Confuser.Renamer;
using dnlib.DotNet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Confuser.Protections.TypeScramble.Scrambler {
    public abstract class ScannedItem {

        protected ScannedItem(TypeService service) {
            Service = service;
        }

        public TypeService Service { get; private set; }
        public ModuleDef Module { get; protected set; }
        public bool AddGenericConstraints { get; set; }
        internal Dictionary<string, GenericParam> Generics = new Dictionary<string, GenericParam>();
        public List<TypeSig> TrueTypes = new List<TypeSig>();
        public ushort GenericCount  {get;set;}
        public int MaxGenericParameters { get; set; } = int.MaxValue;
        public bool IsScrambled { get { return Generics.Count > 0; } }

        protected virtual TypeSig NormalizeType(TypeSig t) => t;

        protected virtual GenericSig CreateGenericSignature(GenericParam gp) => new GenericMVar(gp.Number);

        public void ShuffleGenerics(RandomGenerator random) {
            if (random == null || TrueTypes.Count <= 1 || Generics.Count != TrueTypes.Count)
                return;

            var ordered = Generics.Values.OrderBy(g => g.Number).ToList();
            if (ordered.Count != TrueTypes.Count)
                return;

            var pairs = new List<KeyValuePair<GenericParam, TypeSig>>(ordered.Count);
            for (int i = 0; i < ordered.Count; i++) {
                pairs.Add(new KeyValuePair<GenericParam, TypeSig>(ordered[i], TrueTypes[i]));
            }

            random.Shuffle(pairs);
            ushort baseNumber = ordered[0].Number;
            for (int i = 0; i < pairs.Count; i++) {
                pairs[i].Key.Number = (ushort)(baseNumber + i);
                TrueTypes[i] = pairs[i].Value;
            }
        }

        protected void ApplyGenericConstraints() {
            if (!AddGenericConstraints)
                return;

            var ordered = Generics.Values.OrderBy(g => g.Number).ToList();
            for (int i = 0; i < ordered.Count && i < TrueTypes.Count; i++) {
                var generic = ordered[i];
                var trueType = TrueTypes[i];
                if (trueType == null)
                    continue;

                if (trueType.IsValueType) {
                    if (!IsNullableType(trueType))
                        generic.Flags |= GenericParamAttributes.NotNullableValueTypeConstraint;
                } else {
                    generic.Flags |= GenericParamAttributes.ReferenceTypeConstraint;
                }
            }
        }

        static bool IsNullableType(TypeSig type) {
            var genericInst = type as GenericInstSig;
            if (genericInst == null)
                return false;
            var def = genericInst.GenericType.TypeDefOrRef;
            return def != null && def.FullName == "System.Nullable`1";
        }

        static bool IsOpenGeneric(TypeSig t) {
            var tdr = t as TypeDefOrRefSig;
            if (tdr == null)
                return false;
            var def = tdr.TypeDefOrRef;
            if (def == null)
                return false;
            var td = def as TypeDef;
            if (td != null)
                return td.HasGenericParameters;
            string name = def.FullName;
            return name != null && name.IndexOf('`') >= 0;
        }

        static string GetTypeKey(TypeSig t) {
            if (t == null)
                return null;
            string fullName = t.FullName;
            if (string.IsNullOrEmpty(fullName))
                return null;
            var scope = t.ScopeType;
            string asm = null;
            if (scope != null && scope.DefinitionAssembly != null)
                asm = scope.DefinitionAssembly.FullName;
            return fullName + "|" + (asm ?? string.Empty);
        }

        static bool IsAccessibleType(TypeSig t) {
            if (t == null)
                return true;
            if (t is GenericInstSig gi) {
                if (!IsAccessibleType(gi.GenericType))
                    return false;
                foreach (var arg in gi.GenericArguments) {
                    if (!IsAccessibleType(arg))
                        return false;
                }
                return true;
            }
            if (t is NonLeafSig nl)
                return IsAccessibleType(nl.Next);
            var tdr = t as TypeDefOrRefSig;
            if (tdr == null)
                return true;
            var td = tdr.TypeDefOrRef as TypeDef;
            if (td != null) {
                for (var cur = td; cur != null && cur.IsNested; cur = cur.DeclaringType) {
                    if (cur.IsNestedPrivate || cur.IsNestedFamily || cur.IsNestedFamilyAndAssembly)
                        return false;
                }
            }
            return true;
        }

        public bool RegisterGeneric(TypeSig t) {
            t = NormalizeType(t);
            if (t == null)
                return false;
            var byRef = t as ByRefSig;
            if (byRef != null)
                return RegisterGeneric(byRef.Next);
            var szArray = t as SZArraySig;
            if (szArray != null)
                return RegisterGeneric(szArray.Next);
            if (t.IsSingleOrMultiDimensionalArray || t.IsByRef || t.IsPointer)
                return false;
            if (t.ContainsGenericParameter || IsOpenGeneric(t))
                return false;
            if (!IsAccessibleType(t))
                return false;

            string key = GetTypeKey(t);
            if (key == null)
                return false;
            if (Generics.ContainsKey(key))
                return false;
            if (Generics.Count >= MaxGenericParameters)
                return false;

            Generics.Add(key, new GenericParamUser(GenericCount++, GenericParamAttributes.NoSpecialConstraint, "koi"));
            TrueTypes.Add(t);
            return true;
        }

        public bool PropagateTypesFrom(ScannedItem other) {
            if (other == null || other == this)
                return false;

            bool changed = false;
            foreach (var t in other.TrueTypes.ToList()) {
                if (Generics.Count >= MaxGenericParameters)
                    break;
                if (RegisterGeneric(t))
                    changed = true;
            }
            return changed;
        }

        public GenericSig GetGeneric(TypeSig t) {
            return GetGenericFromNormalized(NormalizeType(t));
        }

        protected GenericSig GetGenericFromNormalized(TypeSig t) {
            GenericParam gp = null;

            if (t == null || t.ContainsGenericParameter || t.IsByRef || t.IsPointer)
                return null;

            if (t.IsSingleOrMultiDimensionalArray) {
                var sz = t as SZArraySig;
                if (sz == null)
                    return null;
                t = sz.Next;
                if (t == null || t.ContainsGenericParameter || t.IsByRef || t.IsPointer || IsOpenGeneric(t))
                    return null;
            }
            if (IsOpenGeneric(t))
                return null;

            string key = GetTypeKey(t);
            if (key != null && Generics.TryGetValue(key, out gp))
            {
                return CreateGenericSignature(gp);
            }
            else
            {
                return null;
            }
            
        }

        public TypeSig ConvertToGenericIfAvalible(TypeSig t) {
            TypeSig normalized = NormalizeType(t);
            if (normalized == null)
                return null;

            var wrappers = new List<byte>();
            TypeSig core = normalized;
            while (true) {
                var byRef = core as ByRefSig;
                if (byRef != null) {
                    wrappers.Add(1);
                    core = byRef.Next;
                    continue;
                }
                var szArray = core as SZArraySig;
                if (szArray != null) {
                    wrappers.Add(2);
                    core = szArray.Next;
                    continue;
                }
                break;
            }

            if (wrappers.Count == 0) {
                var direct = GetGenericFromNormalized(normalized);
                return direct ?? normalized;
            }

            if (core == null || core.ContainsGenericParameter || core.IsByRef || core.IsPointer ||
                core.IsSingleOrMultiDimensionalArray || IsOpenGeneric(core))
                return normalized;

            GenericSig generic = GetGenericFromNormalized(core);
            if (generic == null)
                return normalized;

            TypeSig result = generic;
            for (int i = wrappers.Count - 1; i >= 0; i--) {
                if (wrappers[i] == 1)
                    result = new ByRefSig(result);
                else
                    result = new SZArraySig(result);
            }
            return result;
        }

        public GenericInstMethodSig CreateGenericMethodSig(ScannedItem from) {
            if (from == null) {
                return new GenericInstMethodSig(TrueTypes);
            } else {
                TypeSig[] types = TrueTypes.Select(t => from.ConvertToGenericIfAvalible(t)).ToArray();
                return new GenericInstMethodSig(types);
            }

        }

        public GenericInstSig CreateGenericTypeSig(ScannedItem from) {
            if (from == null) {
                return new GenericInstSig(GetTarget(), TrueTypes.ToArray());
            } else {
                TypeSig[] types = TrueTypes.Select(t => from.ConvertToGenericIfAvalible(t)).ToArray();
                return new GenericInstSig(GetTarget(), types);
            }

        }

        public abstract void PrepairGenerics();
        public abstract MDToken GetToken();
        
        public abstract void Scan();
        public abstract ClassOrValueTypeSig GetTarget();
    }
}
