using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Confuser.Core;
using dnlib.DotNet;

namespace Confuser.Protections.Integrity
{
    internal static class IntegrityManifestBuilder
    {
        public const string DefaultResourcePattern = @"^(?!i\.[mk]\.|integrity\.).*";

        public static IList<IntegritySegmentDescriptor> BuildResourceSegments(
            ModuleDef module,
            string resourcePattern)
        {
            var segments = new List<IntegritySegmentDescriptor>();
            var namesSeen = new HashSet<string>(StringComparer.Ordinal);
            var regex = new Regex(resourcePattern ?? DefaultResourcePattern);

            var resources = new List<Resource>(module.Resources);
            resources.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));

            int id = 0;
            using (var sha = SHA256.Create())
            {
                foreach (var resource in resources)
                {
                    if (resource == null) continue;

                    if (!regex.IsMatch(resource.Name))
                        continue;

                    if (!namesSeen.Add(resource.Name))
                        throw new InvalidOperationException(
                            "Duplicate resource name: " + resource.Name);

                    var embedded = resource as EmbeddedResource;
                    if (embedded == null)
                        throw new InvalidOperationException(
                            "Non-embedded resource matched pattern: " + resource.Name +
                            " (" + resource.GetType().Name + ")");

                    var raw = IntegrityCanonicalizer.CanonicalizeEmbedded(embedded);
                    var digest = sha.ComputeHash(raw);

                    segments.Add(new IntegritySegmentDescriptor
                    {
                        Id = id++,
                        Kind = "EmbeddedResource",
                        Name = resource.Name,
                        Length = raw.LongLength,
                        Digest = digest
                    });
                }
            }

            return segments;
        }

        public static List<MethodDef> BuildMethodTargets(ConfuserContext context, ModuleDef module)
        {
            var targets = new List<MethodDef>();
            foreach (TypeDef type in module.GetTypes())
            {
                if (type == null)
                    continue;
                foreach (MethodDef method in type.Methods)
                {
                    if (method == null || !method.HasBody || method.Body == null)
                        continue;
                    if (method.IsAbstract || method.ImplMap != null ||
                        (method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                        continue;
                    if ((method.ImplAttributes & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL)
                        continue;
                    targets.Add(method);
                }
            }
            return targets;
        }
    }
}
