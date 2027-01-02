using System;
using System.Security.Cryptography;
using Confuser.Core;
using Confuser.Core.Helpers;
using Confuser.Core.Services;
using Confuser.Renamer;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Protections.Integrity
{
    internal class IntegrityInjectPhase : ProtectionPhase
    {
        public IntegrityInjectPhase(IntegrityProtection parent)
            : base(parent) { }

        public override ProtectionTargets Targets => ProtectionTargets.Modules;

        public override string Name => "Integrity runtime injection";

        protected override void Execute(ConfuserContext context, ProtectionParameters parameters)
        {
            var module = context.CurrentModule;

            // Skip if integrity is not configured for this module
            if (!((IntegrityProtection)Parent).IsActiveFor(context, module))
            {
                context.Logger.Debug("Integrity not active for this module, skipping injection.");
                return;
            }

            // Load signer (fails early if env var is missing)
            IBuildSigningService signer;
            try
            {
                signer = new RsaBuildSigningService();
            }
            catch (Exception ex)
            {
                context.Logger.Error("Integrity protection: " + ex.Message);
                throw;
            }

            context.Logger.Info("Integrity: public key fingerprint " + signer.KeyFingerprint);

            string checkMode = (parameters.GetParameter(context, module, "checkMode", "startup") ?? "startup").Trim().ToLowerInvariant();
            if (checkMode != "startup" && checkMode != "manual")
                throw new ConfuserException(new ArgumentException(
                    "Invalid integrity checkMode '" + checkMode + "'. Expected startup or manual."));

            string reactionName = (parameters.GetParameter(context, module, "reaction", "failfast") ?? "failfast").Trim().ToLowerInvariant();
            int reaction;
            switch (reactionName)
            {
                case "failfast": reaction = 0; break;
                case "exit": reaction = 1; break;
                case "corrupt": reaction = 2; break;
                case "callback": reaction = 3; break;
                default:
                    throw new ConfuserException(new ArgumentException(
                        "Invalid integrity reaction '" + reactionName + "'. Expected failfast, exit, corrupt or callback."));
            }

            byte[] publicKey = signer.GetPublicKey();
            var ctx = new IntegrityContext
            {
                Context = context,
                Module = module,
                Protection = (IntegrityProtection)Parent,
                PublicKey = publicKey,
                CheckMode = checkMode,
                Reaction = reaction
            };
            DeriveResourceNames(ctx);

            context.Annotations.Set(module, IntegrityProtection.ContextKey, ctx);
            context.Annotations.Set(module, IntegrityContext.SignerKey, signer);

            // Inject runtime
            var rt = context.Registry.GetService<IRuntimeService>();
            var name = context.Registry.GetService<INameService>();
            var marker = context.Registry.GetService<IMarkerService>();

            try
            {
                IntegrityRuntimeInjector.Inject(context, (IntegrityProtection)Parent, ctx, rt, name, marker);
            }
            catch (Exception ex)
            {
                context.Logger.Warn("Integrity runtime injection failed, skipping: " + ex.Message);
                context.Logger.Debug(ex.ToString());
                // Clean up annotations to prevent post-processing errors
                context.Annotations.Set(module, IntegrityProtection.ContextKey, (IntegrityContext)null);
                context.Annotations.Set(module, IntegrityContext.SignerKey, (IBuildSigningService)null);
                return;
            }

            // Ensure the module .cctor has ProtectionParameters (it may have
            // been created by the runtime injection, after the marking phase).
            var moduleCctor = module.GlobalType.FindOrCreateStaticConstructor();
            if (moduleCctor != null)
            {
                if (ProtectionParameters.GetParameters(context, moduleCctor) == null)
                    ProtectionParameters.SetParameters(context, moduleCctor, new ProtectionSettings());
                marker.Mark(moduleCctor, (IntegrityProtection)Parent);
            }

            if (ctx.EnforceMethod != null)
                MutationHelper.InjectKey(ctx.EnforceMethod, 9, reaction);

            if (checkMode == "startup")
            {
                if (reactionName == "callback")
                {
                    string callbackSpec = parameters.GetParameter(context, module, "callback", "");
                    MethodDef callback = ResolveCallback(module, callbackSpec, name);
                    InjectStartupCallback(module, moduleCctor, ctx, callback);
                }
                else
                {
                    InjectStartupEnforcement(module, moduleCctor, ctx);
                }
            }
        }

        static void DeriveResourceNames(IntegrityContext ctx)
        {
            byte[] key = ctx.PublicKey ?? new byte[0];
            byte[] mvid = (ctx.Module.Mvid ?? Guid.Empty).ToByteArray();
            byte[] seed = new byte[mvid.Length + key.Length];
            Array.Copy(mvid, 0, seed, 0, mvid.Length);
            Array.Copy(key, 0, seed, mvid.Length, key.Length);
            string hex;
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(seed);
                hex = BitConverter.ToString(hash, 0, 6).Replace("-", "").ToLowerInvariant();
            }
            ctx.ManifestResourceName = "i.m." + hex;
            ctx.PublicKeyResourceName = "i.k." + hex;
        }

        static MethodDef ResolveCallback(ModuleDef module, string spec, INameService names)
        {
            if (string.IsNullOrEmpty(spec))
                throw new InvalidOperationException(
                    "Integrity reaction=callback requires the 'callback' argument (Namespace.Type::Method or Namespace.Type.Method).");

            string typeName;
            string methodName;
            int sep = spec.LastIndexOf("::", StringComparison.Ordinal);
            if (sep > 0)
            {
                typeName = spec.Substring(0, sep);
                methodName = spec.Substring(sep + 2);
            }
            else
            {
                int dot = spec.LastIndexOf('.');
                if (dot <= 0 || dot == spec.Length - 1)
                    throw new InvalidOperationException(
                        "Invalid integrity callback '" + spec + "'. Expected Namespace.Type::Method or Namespace.Type.Method.");
                typeName = spec.Substring(0, dot);
                methodName = spec.Substring(dot + 1);
            }
            if (typeName.StartsWith("global::", StringComparison.Ordinal))
                typeName = typeName.Substring("global::".Length);
            typeName = typeName.Replace("+", "/");

            foreach (TypeDef type in module.GetTypes())
            {
                string fullName = type.FullName.Replace("+", "/");
                string originalName = names != null ? names.GetOriginalName(type) : (string)type.Name;
                string originalNamespace = names != null ? names.GetOriginalNamespace(type) : (string)type.Namespace;
                string originalFullName = string.IsNullOrEmpty(originalNamespace)
                    ? originalName
                    : (originalNamespace + "." + originalName).Replace("+", "/");
                if (!string.Equals(type.FullName, typeName, StringComparison.Ordinal) &&
                    !string.Equals(fullName, typeName, StringComparison.Ordinal) &&
                    !string.Equals(type.Name, typeName, StringComparison.Ordinal) &&
                    !string.Equals(originalFullName, typeName, StringComparison.Ordinal) &&
                    !string.Equals(originalName, typeName, StringComparison.Ordinal))
                    continue;

                foreach (MethodDef method in type.Methods)
                {
                    string originalMethodName = names != null ? names.GetOriginalName(method) : (string)method.Name;
                    if (method.Name != methodName && originalMethodName != methodName)
                        continue;
                    if (!method.IsStatic || method.HasGenericParameters)
                        continue;
                    if (method.Parameters.Count != 1 || method.Parameters[0].Type.ElementType != ElementType.I4)
                        continue;
                    if (method.ReturnType.ElementType != ElementType.Void)
                        continue;
                    return method;
                }
            }

            throw new InvalidOperationException(
                "Integrity callback '" + spec + "' was not found. It must be a static void method taking one int32 status parameter.");
        }

        static int FindRetIndex(MethodDef cctor)
        {
            int index = cctor.Body.Instructions.Count - 1;
            while (index > 0 && cctor.Body.Instructions[index].OpCode != OpCodes.Ret)
                index--;
            if (index < 0 || cctor.Body.Instructions[index].OpCode != OpCodes.Ret)
                return cctor.Body.Instructions.Count;
            return index;
        }

        static void InjectStartupEnforcement(ModuleDef module, MethodDef cctor, IntegrityContext ctx)
        {
            int insert = FindRetIndex(cctor);
            Instruction cont;
            if (insert < cctor.Body.Instructions.Count)
                cont = cctor.Body.Instructions[insert];
            else {
                cont = Instruction.Create(OpCodes.Ret);
                cctor.Body.Instructions.Add(cont);
                insert = cctor.Body.Instructions.Count - 1;
            }

            var failFast = new MemberRefUser(
                module, "FailFast",
                MethodSig.CreateStatic(module.CorLibTypes.Void, module.CorLibTypes.String),
                module.CorLibTypes.GetTypeRef("System", "Environment"));

            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Call, ctx.VerifyMethod));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Call, ctx.EnforceMethod));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Ldsfld, ctx.EnforceRanField));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Brtrue, cont));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Ldstr, "[ConfuserEx Integrity] Enforcement bypass"));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Call, failFast));
        }

        static void InjectStartupCallback(ModuleDef module, MethodDef cctor, IntegrityContext ctx, MethodDef callback)
        {
            cctor.Body.InitLocals = true;
            var status = new Local(module.CorLibTypes.Int32);
            cctor.Body.Variables.Add(status);
            int insert = FindRetIndex(cctor);
            bool needRet = insert >= cctor.Body.Instructions.Count;
            Instruction cont = needRet
                ? Instruction.Create(OpCodes.Ret)
                : cctor.Body.Instructions[insert];
            Instruction callCallback = Instruction.Create(OpCodes.Ldloc, status);

            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Call, ctx.VerifyMethod));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Stloc, status));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Ldloc, status));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Brtrue, callCallback));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Ldsfld, ctx.VerifiedField));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Brtrue, cont));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Ldc_I4, 2));
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Stloc, status));
            cctor.Body.Instructions.Insert(insert++, callCallback);
            cctor.Body.Instructions.Insert(insert++, Instruction.Create(OpCodes.Call, callback));
            if (needRet)
                cctor.Body.Instructions.Add(cont);
        }
    }
}
