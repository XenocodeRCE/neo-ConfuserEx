using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Confuser.Core;
using Confuser.Core.Helpers;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Writer;

namespace Confuser.Protections.Integrity
{
    internal class IntegrityWriterPhase : ProtectionPhase
    {
        public IntegrityWriterPhase(IntegrityProtection parent)
            : base(parent) { }

        public override ProtectionTargets Targets => ProtectionTargets.Modules;

        public override string Name => "Integrity manifest writing";

        protected override void Execute(ConfuserContext context, ProtectionParameters parameters)
        {
            var module = context.CurrentModule;

            var ctx = context.Annotations.Get<IntegrityContext>(
                module, IntegrityProtection.ContextKey);
            if (ctx == null) return;

            var signer = context.Annotations.Get<IBuildSigningService>(
                module, IntegrityContext.SignerKey);
            if (signer == null) return;

            string resourcePattern = parameters.GetParameter(
                context, module, "resourcePattern", IntegrityManifestBuilder.DefaultResourcePattern);

            var segments = new List<IntegritySegmentDescriptor>(
                IntegrityManifestBuilder.BuildResourceSegments(module, resourcePattern));
            ctx.ResourceSegments = new Dictionary<string, IntegritySegmentDescriptor>();
            foreach (var resourceSegment in segments)
                ctx.ResourceSegments[resourceSegment.Name] = resourceSegment;

            ctx.MethodTargets = IntegrityManifestBuilder.BuildMethodTargets(context, module);
            ctx.MethodSegments = new Dictionary<MethodDef, IntegritySegmentDescriptor>();
            ctx.MethodTokens = new Dictionary<MethodDef, uint>();
            ctx.MethodDigests = new Dictionary<uint, byte[]>();
            ctx.MethodLengths = new Dictionary<uint, int>();
            int nextId = 0;
            foreach (var existing in segments)
                if (existing.Id >= nextId)
                    nextId = existing.Id + 1;

            foreach (MethodDef method in ctx.MethodTargets)
            {
                var segment = new IntegritySegmentDescriptor
                {
                    Id = nextId++,
                    Kind = "MethodBody",
                    Name = "00000000",
                    Length = 0,
                    Digest = new byte[32]
                };
                segments.Add(segment);
                ctx.MethodSegments[method] = segment;
            }

            var peSegment = new IntegritySegmentDescriptor
            {
                Id = nextId,
                Kind = "PEImage",
                Name = "module:00000000:00000000",
                Length = 0,
                Digest = new byte[32]
            };
            segments.Add(peSegment);
            ctx.Segments = segments;

            var random = context.Registry.GetService<IRandomService>().GetRandomGenerator(IntegrityProtection._FullId);
            ctx.FusionSeed = random.NextBytes(32);
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(ctx.FusionSeed);
                ctx.FusionKey = new byte[16];
                Array.Copy(hash, ctx.FusionKey, 16);
            }

            ctx.BuildId = IntegrityManifestSerializer.ComputeBuildId(segments, ctx.FusionSeed);
            byte[] placeholderUnsigned = IntegrityManifestSerializer.SerializeUnsigned(
                ctx.BuildId, segments, ctx.FusionSeed, IntegrityManifestSerializer.SignatureAlgorithm);
            byte[] placeholderSignature = signer.Sign(placeholderUnsigned);
            byte[] placeholderManifest = IntegrityManifestSerializer.AppendSignature(
                placeholderUnsigned, placeholderSignature);

            foreach (var res in module.Resources)
                if (res != null && res.Name == ctx.ManifestResourceName)
                    throw new InvalidOperationException(
                        "Integrity manifest resource name collision: " + ctx.ManifestResourceName);

            module.Resources.Add(new EmbeddedResource(
                ctx.ManifestResourceName, placeholderManifest,
                ManifestResourceAttributes.Private));

            MutationHelper.InjectKey(ctx.VerifyMethod, 8, ctx.AntiTamperJitFusion ? 1 : 0);
            ctx.FinalizeAction = writer => FinalizeManifest(ctx, writer, signer, placeholderManifest);

            context.CurrentModuleWriterListener.OnWriterEvent += (sender, e) =>
            {
                var writer = sender as ModuleWriterBase;
                if (writer == null)
                    return;
                if (e.WriterEvent == ModuleWriterEvent.MDMemberDefCustomAttributesWritten)
                {
                    CaptureResourceDigests(ctx);
                }
                else if (e.WriterEvent == ModuleWriterEvent.MDBeginWriteMethodBodies)
                {
                    foreach (MethodDef method in ctx.MethodTargets)
                    {
                        try
                        {
                            ctx.MethodTokens[method] = writer.Metadata.GetToken(method).Raw;
                        }
                        catch
                        {
                        }
                    }
                }
                else if (e.WriterEvent == ModuleWriterEvent.MDEndWriteMethodBodies)
                {
                    foreach (MethodDef method in ctx.MethodTargets)
                    {
                        uint token;
                        if (!ctx.MethodTokens.TryGetValue(method, out token))
                            continue;
                        if (ctx.MethodDigests.ContainsKey(token))
                            continue;
                        var body = writer.Metadata.GetMethodBody(method);
                        if (body != null && body.Code != null)
                            RecordDigest(ctx, token, ExtractILBytes(body.Code));
                    }
                }
                else if (e.WriterEvent == ModuleWriterEvent.BeginStrongNameSign)
                {
                    if (!ctx.AntiTamperTransformDeferred)
                        FinalizeManifest(ctx, writer, signer, placeholderManifest);
                }
            };
        }

        static void CaptureResourceDigests(IntegrityContext ctx)
        {
            if (ctx.ResourceSegments == null || ctx.ResourceSegments.Count == 0 || ctx.Module == null)
                return;
            foreach (var pair in ctx.ResourceSegments)
            {
                Resource resource = null;
                foreach (var res in ctx.Module.Resources)
                {
                    if (res != null && res.Name == pair.Key)
                    {
                        resource = res;
                        break;
                    }
                }
                if (resource == null)
                    continue;
                var embedded = resource as EmbeddedResource;
                if (embedded == null)
                    continue;
                byte[] raw = IntegrityCanonicalizer.CanonicalizeEmbedded(embedded);
                using (var sha = SHA256.Create())
                    pair.Value.Digest = sha.ComputeHash(raw);
                pair.Value.Length = raw.LongLength;
            }
        }

        static void RecordDigest(IntegrityContext ctx, uint token, byte[] il)
        {
            il = il ?? new byte[0];
            using (var sha = SHA256.Create())
                ctx.MethodDigests[token] = sha.ComputeHash(il);
            ctx.MethodLengths[token] = il.Length;
        }

        internal static byte[] ExtractILBytes(byte[] methodBodyCode)
        {
            if (methodBodyCode == null || methodBodyCode.Length == 0)
                return new byte[0];
            if ((methodBodyCode[0] & 3) == 2)
            {
                int size = methodBodyCode[0] >> 2;
                if (size < 0 || 1 + size > methodBodyCode.Length)
                    size = methodBodyCode.Length - 1;
                var il = new byte[size];
                Array.Copy(methodBodyCode, 1, il, 0, size);
                return il;
            }
            if (methodBodyCode.Length >= 12)
            {
                int size = ReadInt32(methodBodyCode, 4);
                if (size >= 0 && 12 + size <= methodBodyCode.Length)
                {
                    var il = new byte[size];
                    Array.Copy(methodBodyCode, 12, il, 0, size);
                    return il;
                }
            }
            return methodBodyCode;
        }

        static void FinalizeManifest(
            IntegrityContext ctx,
            ModuleWriterBase writer,
            IBuildSigningService signer,
            byte[] placeholderManifest)
        {
            if (ctx.Finalized)
                return;
            ctx.Finalized = true;

            Stream stream = writer.DestinationStream;
            long oldPosition = stream.Position;
            stream.Position = 0;
            var file = new byte[stream.Length];
            int read = 0;
            while (read < file.Length)
            {
                int n = stream.Read(file, read, file.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read != file.Length)
                throw new InvalidOperationException("Integrity: failed to read output module bytes.");

            int manifestOffset = IndexOf(file, placeholderManifest);
            if (manifestOffset < 0)
                throw new InvalidOperationException(
                    "Integrity: embedded manifest placeholder was not found in the output stream.");

            var missing = new List<string>();
            foreach (var pair in ctx.MethodSegments)
            {
                MethodDef method = pair.Key;
                IntegritySegmentDescriptor segment = pair.Value;
                uint token;
                if (!ctx.MethodTokens.TryGetValue(method, out token))
                    token = writer.Metadata.GetToken(method).Raw;
                byte[] digest;
                if (!ctx.MethodDigests.TryGetValue(token, out digest))
                {
                    var body = writer.Metadata.GetMethodBody(method);
                    byte[] il = body != null ? ExtractILBytes(body.Code) : null;
                    if (il == null)
                    {
                        missing.Add(method.FullName);
                        il = new byte[0];
                    }
                    RecordDigest(ctx, token, il);
                    digest = ctx.MethodDigests[token];
                }
                int ilLength;
                if (!ctx.MethodLengths.TryGetValue(token, out ilLength))
                    ilLength = 0;
                segment.Name = token.ToString("x8");
                segment.Length = ilLength;
                segment.Digest = digest;
            }
            if (missing.Count > 0)
                ctx.Context.Logger.DebugFormat(
                    "Integrity: {0} method(s) had no IL available and were recorded empty: {1}",
                    missing.Count, string.Join(", ", missing.ToArray()));

            IntegritySegmentDescriptor peSegment = null;
            foreach (var segment in ctx.Segments)
                if (segment.Kind == "PEImage")
                {
                    peSegment = segment;
                    break;
                }
            if (peSegment != null)
            {
                peSegment.Length = file.Length;
                peSegment.Name = "module:" + (ctx.PeExcludeOffset & 0xffffffffL).ToString("x8") +
                                  ":" + ((uint)ctx.PeExcludeSize).ToString("x8");
                peSegment.Digest = ComputePeDigest(file, manifestOffset, placeholderManifest.Length,
                    ctx.PeExcludeOffset, ctx.PeExcludeSize);
            }

            ctx.BuildId = IntegrityManifestSerializer.ComputeBuildId(ctx.Segments, ctx.FusionSeed);
            byte[] unsignedPayload = IntegrityManifestSerializer.SerializeUnsigned(
                ctx.BuildId, ctx.Segments, ctx.FusionSeed, IntegrityManifestSerializer.SignatureAlgorithm);
            byte[] signature = signer.Sign(unsignedPayload);
            byte[] finalManifest = IntegrityManifestSerializer.AppendSignature(unsignedPayload, signature);
            if (finalManifest.Length != placeholderManifest.Length)
                throw new InvalidOperationException(
                    "Integrity: final manifest size differs from placeholder (" +
                    finalManifest.Length + " vs " + placeholderManifest.Length + ").");

            stream.Position = manifestOffset;
            stream.Write(finalManifest, 0, finalManifest.Length);
            stream.Flush();
            stream.Position = Math.Min(oldPosition, stream.Length);

            ctx.Context.Logger.InfoFormat(
                "Integrity: {0} segments signed ({1} method(s), PE image), build {2}, key {3}",
                ctx.Segments.Count, ctx.MethodSegments.Count, ctx.BuildId, signer.KeyFingerprint);
        }

        static int IndexOf(byte[] haystack, byte[] needle)
        {
            if (haystack == null || needle == null || needle.Length == 0 || needle.Length > haystack.Length)
                return -1;
            int first = needle[0];
            int limit = haystack.Length - needle.Length;
            for (int i = 0; i <= limit; i++)
            {
                if (haystack[i] != first)
                    continue;
                int j = 1;
                while (j < needle.Length && haystack[i + j] == needle[j])
                    j++;
                if (j == needle.Length)
                    return i;
            }
            return -1;
        }

        internal static byte[] ComputePeDigest(byte[] file, int manifestOffset, int manifestLength,
            long excludeOffset = 0, int excludeSize = 0)
        {
            var copy = (byte[])file.Clone();
            if (manifestOffset >= 0 && manifestLength > 0 && manifestOffset + manifestLength <= copy.Length)
                Array.Clear(copy, manifestOffset, manifestLength);
            if (excludeOffset >= 0 && excludeSize > 0 && excludeOffset + excludeSize <= copy.Length)
                Array.Clear(copy, (int)excludeOffset, excludeSize);
            ZeroPeMutableFields(copy);
            using (var sha = SHA256.Create())
                return sha.ComputeHash(copy);
        }

        internal static void ZeroPeMutableFields(byte[] image)
        {
            try
            {
                if (image == null || image.Length < 0x40)
                    return;
                int pe = ReadInt32(image, 0x3c);
                if (pe <= 0 || pe + 24 >= image.Length || ReadUInt32(image, pe) != 0x00004550)
                    return;

                if (pe + 12 <= image.Length)
                    Array.Clear(image, pe + 8, 4);
                uint checksum = (uint)(pe + 24 + 64);
                if (checksum + 4 <= image.Length)
                    Array.Clear(image, (int)checksum, 4);

                int optSize = ReadUInt16(image, pe + 20);
                int opt = pe + 24;
                if (opt + 2 > image.Length)
                    return;
                ushort magic = ReadUInt16(image, opt);
                int dataDir = opt + (magic == 0x20b ? 112 : 96);
                int cliDir = dataDir + 14 * 8;
                if (cliDir + 8 > image.Length)
                    return;
                uint cliRva = ReadUInt32(image, cliDir);
                uint cliSize = ReadUInt32(image, cliDir + 4);
                if (cliRva == 0 || cliSize < 40)
                    return;
                int cliOffset = RvaToFileOffset(image, pe, optSize, cliRva);
                if (cliOffset < 0 || cliOffset + 40 > image.Length)
                    return;
                uint snRva = ReadUInt32(image, cliOffset + 32);
                uint snSize = ReadUInt32(image, cliOffset + 36);
                if (snRva == 0 || snSize == 0)
                    return;
                int snOffset = RvaToFileOffset(image, pe, optSize, snRva);
                if (snOffset >= 0 && snOffset + (long)snSize <= image.Length)
                    Array.Clear(image, snOffset, (int)snSize);
            }
            catch
            {
            }
        }

        static int RvaToFileOffset(byte[] image, int pe, int optSize, uint rva)
        {
            int sections = ReadUInt16(image, pe + 6);
            int sectionTable = pe + 24 + optSize;
            for (int i = 0; i < sections; i++)
            {
                int off = sectionTable + i * 40;
                if (off + 40 > image.Length)
                    break;
                uint virtualSize = ReadUInt32(image, off + 8);
                uint virtualAddress = ReadUInt32(image, off + 12);
                uint rawSize = ReadUInt32(image, off + 16);
                uint rawPtr = ReadUInt32(image, off + 20);
                uint size = virtualSize > rawSize ? virtualSize : rawSize;
                if (rva >= virtualAddress && rva < virtualAddress + size)
                    return (int)(rawPtr + (rva - virtualAddress));
            }
            return -1;
        }

        static ushort ReadUInt16(byte[] data, int offset)
        {
            return (ushort)(data[offset] | (data[offset + 1] << 8));
        }

        static uint ReadUInt32(byte[] data, int offset)
        {
            return (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
        }

        static int ReadInt32(byte[] data, int offset)
        {
            return data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);
        }
    }
}
