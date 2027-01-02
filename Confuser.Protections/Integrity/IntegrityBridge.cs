using System;
using System.Security.Cryptography;
using Confuser.Core;
using dnlib.DotNet;
using dnlib.DotNet.Writer;

namespace Confuser.Protections.Integrity
{
    /// <summary>
    ///     Internal bridge used by anti-tamper to bind encrypted method bodies to the signed
    ///     integrity manifest.
    /// </summary>
    internal static class IntegrityBridge
    {
        public static IntegrityContext GetContext(ConfuserContext context, ModuleDef module)
        {
            if (context == null || module == null)
                return null;
            var ctx = context.Annotations.Get<IntegrityContext>(module, IntegrityProtection.ContextKey);
            return ctx;
        }

        public static void RegisterAntiTamper(ConfuserContext context, ModuleDef module, bool jitFusion)
        {
            var ctx = GetContext(context, module);
            if (ctx == null)
                return;
            ctx.AntiTamperTransformDeferred = true;
            if (jitFusion)
                ctx.AntiTamperJitFusion = true;
        }

        public static byte[] GetFusionKey(ConfuserContext context, ModuleDef module)
        {
            var ctx = GetContext(context, module);
            return ctx != null ? ctx.FusionKey : null;
        }

        public static void RecordMethodDigest(ConfuserContext context, ModuleDef module, uint token, byte[] ilBytes)
        {
            var ctx = GetContext(context, module);
            if (ctx == null)
                return;
            if (ctx.MethodDigests == null)
                ctx.MethodDigests = new System.Collections.Generic.Dictionary<uint, byte[]>();
            if (ctx.MethodLengths == null)
                ctx.MethodLengths = new System.Collections.Generic.Dictionary<uint, int>();
            if (ilBytes == null)
                ilBytes = new byte[0];
            using (var sha = SHA256.Create())
                ctx.MethodDigests[token] = sha.ComputeHash(ilBytes);
            ctx.MethodLengths[token] = ilBytes.Length;
        }

        public static void NotifyTransformComplete(ConfuserContext context, ModuleWriterBase writer)
        {
            NotifyTransformComplete(context, writer, 0, 0);
        }

        public static void NotifyTransformComplete(ConfuserContext context, ModuleWriterBase writer, long excludeOffset, int excludeSize)
        {
            if (context == null || writer == null || writer.Module == null)
                return;
            var ctx = GetContext(context, writer.Module);
            if (ctx == null || !ctx.AntiTamperTransformDeferred)
                return;
            ctx.PeExcludeOffset = excludeOffset;
            ctx.PeExcludeSize = excludeSize;
            if (ctx.FinalizeAction != null)
                ctx.FinalizeAction(writer);
        }
    }
}
