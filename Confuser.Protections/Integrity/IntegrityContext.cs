using System;
using System.Collections.Generic;
using Confuser.Core;
using dnlib.DotNet;
using dnlib.DotNet.Writer;

namespace Confuser.Protections.Integrity
{
    internal sealed class IntegrityContext
    {
        /// <summary>Annotation key for IBuildSigningService.</summary>
        internal static readonly object SignerKey = new object();

        public ConfuserContext Context;
        public ModuleDef Module;
        public IntegrityProtection Protection;
        public MethodDef VerifyMethod;
        public MethodDef EnforceMethod;
        public FieldDef VerifiedField;
        public FieldDef EnforceRanField;
        public MethodDef EnsureManifestMethod;
        public MethodDef GetDerivedKeyMethod;
        public MethodDef GetMethodDigestCountMethod;
        public MethodDef FindMethodDigestIndexMethod;
        public MethodDef CopyMethodDigestMethod;
        public MethodDef ComputeMethodHashMethod;
        public MethodDef WarmupIntegrityChecksMethod;
        public string ManifestResourceName;
        public string PublicKeyResourceName;
        public byte[] PublicKey;
        public byte[] FusionSeed;
        public byte[] FusionKey;
        public string BuildId;
        public string CheckMode;
        public int Reaction;
        public List<IntegritySegmentDescriptor> Segments;
        public List<MethodDef> MethodTargets;
        public Dictionary<string, IntegritySegmentDescriptor> ResourceSegments;
        public Dictionary<MethodDef, IntegritySegmentDescriptor> MethodSegments;
        public Dictionary<MethodDef, uint> MethodTokens;
        public Dictionary<uint, byte[]> MethodDigests;
        public Dictionary<uint, int> MethodLengths;
        public bool AntiTamperTransformDeferred;
        public bool AntiTamperJitFusion;
        public bool Finalized;
        public long PeExcludeOffset;
        public int PeExcludeSize;
        public Action<ModuleWriterBase> FinalizeAction;
    }
}
