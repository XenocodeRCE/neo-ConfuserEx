using System;
using System.Collections.Generic;
using System.Linq;
using Confuser.Core;
using Confuser.Core.Helpers;
using Confuser.Core.Services;
using Confuser.Renamer;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Protections.Integrity
{
    internal static class IntegrityRuntimeInjector
    {
        public static IEnumerable<IDnlibDef> Inject(
            ConfuserContext context,
            IntegrityProtection parent,
            IntegrityContext ctx,
            IRuntimeService rt,
            INameService name,
            IMarkerService marker)
        {
            var module = context.CurrentModule;

            var runtimeType = rt.GetRuntimeType("Confuser.Runtime.Integrity");
            var members = InjectHelper.Inject(runtimeType, module.GlobalType, module);

            // Mark all injected types and methods as integrity helpers so downstream
            // phases (KoiVM, rename, etc.) can exclude them.
            foreach (var member in members)
            {
                context.Annotations.Set(member, ProtectionAnnotations.InjectedHelper, true);
                if (member is MethodDef method)
                {
                    if (method.DeclaringType != null)
                        context.Annotations.Set(method.DeclaringType, ProtectionAnnotations.InjectedHelper, true);
                }
            }

            // Ensure every injected definition has ProtectionParameters so the
            // pipeline Filter() method won't throw "not marked for obfuscation".
            // Empty ProtectionSettings is intentional: it makes the definition
            // known to the pipeline while excluding it from rename, ctrl flow,
            // constants, and KoiVM.
            foreach (var member in members)
                EnsureProtectionParameters(context, member);

            foreach (var member in members)
            {
                var method = member as MethodDef;
                if (method != null)
                {
                    switch (method.Name)
                    {
                        case "Verify": ctx.VerifyMethod = method; break;
                        case "Enforce": ctx.EnforceMethod = method; break;
                        case "EnsureManifest": ctx.EnsureManifestMethod = method; break;
                        case "GetDerivedKey": ctx.GetDerivedKeyMethod = method; break;
                        case "GetMethodDigestCount": ctx.GetMethodDigestCountMethod = method; break;
                        case "FindMethodDigestIndex": ctx.FindMethodDigestIndexMethod = method; break;
                        case "CopyMethodDigest": ctx.CopyMethodDigestMethod = method; break;
                        case "ComputeMethodHash": ctx.ComputeMethodHashMethod = method; break;
                        case "WarmupIntegrityChecks": ctx.WarmupIntegrityChecksMethod = method; break;
                    }
                }
                var field = member as FieldDef;
                if (field != null)
                {
                    switch (field.Name)
                    {
                        case "verified": ctx.VerifiedField = field; break;
                        case "enforceRan": ctx.EnforceRanField = field; break;
                    }
                }
            }

            if (ctx.VerifyMethod == null || ctx.EnforceMethod == null ||
                ctx.EnsureManifestMethod == null || ctx.GetDerivedKeyMethod == null ||
                ctx.GetMethodDigestCountMethod == null || ctx.FindMethodDigestIndexMethod == null ||
                ctx.CopyMethodDigestMethod == null || ctx.ComputeMethodHashMethod == null ||
                ctx.WarmupIntegrityChecksMethod == null ||
                ctx.VerifiedField == null || ctx.EnforceRanField == null)
                throw new InvalidOperationException(
                    "Confuser.Runtime.Integrity entry points not found after injection.");

            foreach (var member in members)
            {
                // Mark helpers via INameService for rename exclusion
                name.MarkHelper(member, marker, parent);
                marker.Mark(member, parent);
                if (member is MethodDef method)
                    ExcludeFromAll(context, method, parent);
            }

            // Mark all static constructors in the injected type hierarchy
            foreach (var member in members)
            {
                if (member is MethodDef m && m.IsStaticConstructor)
                    marker.Mark(m, parent);
            }

            // Embed public key resource with a build-specific name.
            var publicKeyResourceName = ctx.PublicKeyResourceName;
            foreach (var res in module.Resources)
                if (res != null && res.Name == publicKeyResourceName)
                    throw new InvalidOperationException(
                        "Integrity public key resource name collision: " + publicKeyResourceName);

            module.Resources.Add(new EmbeddedResource(
                publicKeyResourceName, ctx.PublicKey,
                ManifestResourceAttributes.Private));

            // KeyI0-3: manifest resource name, KeyI4-7: public key resource name.
            // KeyI8 (verification flags) and KeyI9 (reaction) are patched by the phases.
            var names = new byte[32];
            var manifestBytes = EncodeName(ctx.ManifestResourceName);
            var pkBytes = EncodeName(publicKeyResourceName);
            Array.Copy(manifestBytes, 0, names, 0, 16);
            Array.Copy(pkBytes, 0, names, 16, 16);

            var keys = new int[8];
            var keyIds = new int[8];
            for (int i = 0; i < 8; i++)
            {
                keyIds[i] = i;
                keys[i] = BitConverter.ToInt32(names, i * 4);
            }

            MutationHelper.InjectKeys(ctx.EnsureManifestMethod, keyIds, keys);

            return members;
        }

        static void EnsureProtectionParameters(ConfuserContext context, IDnlibDef def)
        {
            if (ProtectionParameters.GetParameters(context, def) == null)
                ProtectionParameters.SetParameters(context, def, new ProtectionSettings());
        }

        static void ExcludeFromAll(ConfuserContext context, MethodDef method, IntegrityProtection parent)
        {
            // Empty settings exclude the helper from every later protection (rename, constants, etc.).
            EnsureProtectionParameters(context, method);
            var pp = ProtectionParameters.GetParameters(context, method);
            pp.Remove(parent);
        }

        static byte[] EncodeName(string name)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(name ?? "");
            var result = new byte[16];
            Array.Copy(bytes, result, Math.Min(bytes.Length, 16));
            return result;
        }
    }
}
