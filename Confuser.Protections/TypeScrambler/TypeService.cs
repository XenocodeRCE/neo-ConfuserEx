using Confuser.Core;
using Confuser.Protections.TypeScramble.Scrambler;
using dnlib.DotNet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Confuser.Protections.TypeScramble {
    public class TypeService {

        private ConfuserContext content;
        private Dictionary<MDToken, ScannedItem> GenericsMapper = new Dictionary<MDToken, ScannedItem>();
        private Dictionary<TypeDef, ScannedType> ScannedTypesByDef = new Dictionary<TypeDef, ScannedType>();
        private Dictionary<ScannedType, TypeSig> CanonicalTypeSigs = new Dictionary<ScannedType, TypeSig>();
        private HashSet<ScannedType> BuildingCanonical = new HashSet<ScannedType>();
        public static ConfuserContext DebugContext { get; private set; }

        public TypeService(ConfuserContext _context) {
            content = _context;
            DebugContext = content;
        }

        public bool HasScannedTypes {
            get { return ScannedTypesByDef.Count > 0; }
        }

        public void AddScannedItem(ScannedMethod m) {
            AddScannedItemGeneral(m);
        }

        public void AddScannedItem(ScannedType m) {
            AddScannedItemGeneral(m);
            if (m.IsScrambled && m.TargetType != null)
                ScannedTypesByDef[m.TargetType] = m;
        }

        private void AddScannedItemGeneral(ScannedItem m) {
            m.Scan();
            if (!GenericsMapper.ContainsKey(m.GetToken())) {
                GenericsMapper.Add(m.GetToken(), m);
            }
        }

        public void PrepairItems() {
            foreach (var item in GenericsMapper.Values.OfType<ScannedType>()) {
                item.PrepairGenerics();
            }
            foreach (var item in GenericsMapper.Values.OfType<ScannedMethod>()) {
                item.PrepairGenerics();
            }
        }

        public ScannedItem GetItem(MDToken token) {
            ScannedItem i = null;
            GenericsMapper.TryGetValue(token, out i);
            return i;
        }

        public ScannedType GetScannedType(TypeDef type) {
            ScannedType st = null;
            if (type != null)
                ScannedTypesByDef.TryGetValue(type, out st);
            return st;
        }

        public bool IsTypeScrambled(TypeDef type) {
            ScannedType st = GetScannedType(type);
            return st != null && st.IsScrambled;
        }

        public TypeSig GetCanonicalTypeSig(ScannedType st) {
            if (st == null || !st.IsScrambled)
                return st != null ? st.GetTarget() : null;

            TypeSig cached;
            if (CanonicalTypeSigs.TryGetValue(st, out cached))
                return cached;

            if (!BuildingCanonical.Add(st))
                return st.GetTarget();

            var args = new TypeSig[st.TrueTypes.Count];
            for (int i = 0; i < args.Length; i++) {
                args[i] = NormalizeTypeSig(st.TrueTypes[i], null);
            }

            var sig = new GenericInstSig(st.GetTarget(), args);
            CanonicalTypeSigs[st] = sig;
            BuildingCanonical.Remove(st);
            return sig;
        }

        public TypeSig GetSelfTypeSig(ScannedType st) {
            if (st == null || !st.IsScrambled)
                return null;

            var type = st.TargetType;
            if (type.GenericParameters.Count == 0)
                return st.GetTarget();

            var args = new TypeSig[type.GenericParameters.Count];
            for (int i = 0; i < args.Length; i++)
                args[i] = new GenericVar(type.GenericParameters[i].Number);

            return new GenericInstSig(st.GetTarget(), args);
        }

        private TypeDef ResolveLocalTypeDef(TypeDefOrRefSig tdrSig) {
            if (tdrSig == null)
                return null;

            var tdr = tdrSig.TypeDefOrRef;
            var td = tdr as TypeDef;
            if (td != null)
                return td;

            var tr = tdr as TypeRef;
            if (tr != null && (tr.ResolutionScope is ModuleDef || tr.ResolutionScope is ModuleRef)) {
                try {
                    return tr.ResolveTypeDef();
                } catch {
                    return null;
                }
            }

            return null;
        }

        public TypeSig NormalizeTypeSig(TypeSig t, TypeDef contextType) {
            if (t == null || t is GenericSig)
                return t;

            var gi = t as GenericInstSig;
            if (gi != null) {
                bool changed = false;
                var args = new TypeSig[gi.GenericArguments.Count];
                for (int i = 0; i < args.Length; i++) {
                    var oldArg = gi.GenericArguments[i];
                    var newArg = NormalizeTypeSig(oldArg, contextType);
                    if (!ReferenceEquals(newArg, oldArg))
                        changed = true;
                    args[i] = newArg;
                }
                return changed ? new GenericInstSig(gi.GenericType, args) : t;
            }

            var sz = t as SZArraySig;
            if (sz != null) {
                var element = NormalizeTypeSig(sz.Next, contextType);
                return ReferenceEquals(element, sz.Next) ? t : new SZArraySig(element);
            }

            var arr = t as ArraySig;
            if (arr != null) {
                var element = NormalizeTypeSig(arr.Next, contextType);
                return ReferenceEquals(element, arr.Next)
                    ? t
                    : new ArraySig(element, arr.Rank, arr.Sizes, arr.LowerBounds);
            }

            var byRef = t as ByRefSig;
            if (byRef != null) {
                var element = NormalizeTypeSig(byRef.Next, contextType);
                return ReferenceEquals(element, byRef.Next) ? t : new ByRefSig(element);
            }

            var ptr = t as PtrSig;
            if (ptr != null) {
                var element = NormalizeTypeSig(ptr.Next, contextType);
                return ReferenceEquals(element, ptr.Next) ? t : new PtrSig(element);
            }

            var modReq = t as CModReqdSig;
            if (modReq != null) {
                var next = NormalizeTypeSig(modReq.Next, contextType);
                var modifier = NormalizeTypeDefOrRef(modReq.Modifier, contextType);
                return ReferenceEquals(next, modReq.Next) && ReferenceEquals(modifier, modReq.Modifier)
                    ? t
                    : new CModReqdSig(modifier, next);
            }

            var modOpt = t as CModOptSig;
            if (modOpt != null) {
                var next = NormalizeTypeSig(modOpt.Next, contextType);
                var modifier = NormalizeTypeDefOrRef(modOpt.Modifier, contextType);
                return ReferenceEquals(next, modOpt.Next) && ReferenceEquals(modifier, modOpt.Modifier)
                    ? t
                    : new CModOptSig(modifier, next);
            }

            var pinned = t as PinnedSig;
            if (pinned != null) {
                var next = NormalizeTypeSig(pinned.Next, contextType);
                return ReferenceEquals(next, pinned.Next) ? t : new PinnedSig(next);
            }

            var tdr = t as TypeDefOrRefSig;
            if (tdr != null) {
                var def = ResolveLocalTypeDef(tdr);
                if (def != null) {
                    ScannedType st = GetScannedType(def);
                    if (st != null && st.IsScrambled) {
                        if (def == contextType)
                            return GetSelfTypeSig(st);
                        return GetCanonicalTypeSig(st);
                    }
                }
                return t;
            }

            return t;
        }

        public ITypeDefOrRef NormalizeTypeDefOrRef(ITypeDefOrRef tdr, TypeDef contextType) {
            if (tdr == null)
                return null;

            TypeSig sig = tdr.ToTypeSig();
            TypeSig normalized = NormalizeTypeSig(sig, contextType);
            if (ReferenceEquals(normalized, sig))
                return tdr;
            if (normalized is TypeDefOrRefSig tds)
                return tds.TypeDefOrRef;
            return new TypeSpecUser(normalized);
        }

        public FieldSig NormalizeFieldSig(FieldSig sig, TypeDef contextType) {
            if (sig == null)
                return null;

            TypeSig newType = NormalizeTypeSig(sig.Type, contextType);
            if (ReferenceEquals(newType, sig.Type))
                return sig;

            var clone = sig.Clone();
            clone.Type = newType;
            return clone;
        }

        public bool NormalizeMethodBaseSigInPlace(MethodBaseSig sig, TypeDef contextType) {
            if (sig == null)
                return false;

            bool changed = false;
            TypeSig newRet = NormalizeTypeSig(sig.RetType, contextType);
            if (!ReferenceEquals(newRet, sig.RetType)) {
                sig.RetType = newRet;
                changed = true;
            }

            for (int i = 0; i < sig.Params.Count; i++) {
                var oldParam = sig.Params[i];
                var newParam = NormalizeTypeSig(oldParam, contextType);
                if (!ReferenceEquals(newParam, oldParam)) {
                    sig.Params[i] = newParam;
                    changed = true;
                }
            }

            if (sig.ParamsAfterSentinel != null) {
                for (int i = 0; i < sig.ParamsAfterSentinel.Count; i++) {
                    var oldParam = sig.ParamsAfterSentinel[i];
                    var newParam = NormalizeTypeSig(oldParam, contextType);
                    if (!ReferenceEquals(newParam, oldParam)) {
                        sig.ParamsAfterSentinel[i] = newParam;
                        changed = true;
                    }
                }
            }

            return changed;
        }

        public MethodSig NormalizeMethodSig(MethodSig sig, TypeDef contextType) {
            if (sig == null)
                return null;

            var clone = sig.Clone();
            bool changed = NormalizeMethodBaseSigInPlace(clone, contextType);
            return changed ? clone : sig;
        }

    }
}
