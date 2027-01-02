using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Confuser.Core;
using Confuser.Core.Project;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace Confuser.Testing
{
    static class Program
    {
        static int _passed, _failed;

        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--self-test") { RunAll(); return; }
            Console.WriteLine("Usage: Confuser.Testing.exe --self-test");
        }

        static void RunAll()
        {
            Section("Integrity Protection");
            TestRsaSignVerifyRoundtrip();
            TestRsaDifferentKeyFails();
            TestCexiFormatRoundtrip();
            TestKeyFingerprint();
            TestSha256KnownVector();
            TestSha256EmptyHash();
            TestSha256Deterministic();
            TestResourceNameEncoding();
            TestCexiParserRejectsBadMagic();
            TestCexiParserRejectsTruncated();
            TestFixedTimeEquals();

            Section("Integrity E2E");
            TestIntegrityValidRoundtrip();
            TestIntegrityManifestMissing();
            TestIntegrityModifiedPayload();
            TestIntegrityModifiedSignature();
            TestIntegrityModifiedResource();
            TestIntegrityMissingResource();
            TestIntegrityWrongPublicKey();
            TestIntegrityTruncatedManifest();
            TestIntegrityDeterministicOutput();
            TestIntegrityDifferentResourcesProduceDifferentOutput();
            TestIntegrityNoPrivateKeyLeak();

            Section("Analysis Service");
            TestAnalysisRegistersEstimators();
            TestAnalysisMethodFeatures();
            TestAnalysisAssemblyFeatures();
            TestAnalysisCostEstimates();
            TestAnalysisModuleReportAndApplicability();
            TestAnalysisUnknownProtection();
            TestAnalysisPlanInteractions();
            TestAnalysisBudgets();
            TestAnalysisAdvisor();
            TestAnalysisOptimizationPolicies();
            TestAnalysisOptimizePlan();
            TestAnalysisOptimizerRespectsUserMarking();

            Section("JSON Project Format");
            TestProjectJsonRoundtrip();
            TestProjectJsonValidation();

            Section("Target Guards");
            TestTargetGuardClassification();

            Section("Constants Protection");
            TestStringHashVectors();
            TestProtectionPresetCleanup();
            TestNewProtectionDiscoverability();

            Console.WriteLine();
            Console.WriteLine("Self-Test: ALL PASSED");
            Environment.Exit(0);
        }

        static void Section(string n) { Console.WriteLine(); Console.WriteLine("=== " + n + " ==="); }
        static void Pass(string m) { _passed++; Console.WriteLine("  [PASS] " + _passed + ". " + m); }
        static void Fail(string m) { _failed++; Console.WriteLine("  [FAIL] " + _failed + ". " + m); Console.WriteLine(); Console.WriteLine("Self-Test: " + _passed + " PASSED, " + _failed + " FAILED"); Environment.Exit(1); }

        static void TestRsaSignVerifyRoundtrip()
        {
            using (var r = new RSACryptoServiceProvider(2048))
            {
                var d = Encoding.UTF8.GetBytes("test");
                var s = r.SignData(d, typeof(SHA256));
                Assert(r.VerifyData(d, typeof(SHA256), s), "RSA sign → verify");
            }
        }

        static void TestRsaDifferentKeyFails()
        {
            using (var r1 = new RSACryptoServiceProvider(2048))
            using (var r2 = new RSACryptoServiceProvider(2048))
            {
                var d = Encoding.UTF8.GetBytes("test");
                Assert(!r2.VerifyData(d, typeof(SHA256), r1.SignData(d, typeof(SHA256))), "different key fails");
            }
        }

        static void TestCexiFormatRoundtrip()
        {
            byte[] payload;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(0x49584543); bw.Write(1);
                var b = Encoding.UTF8.GetBytes("bid"); bw.Write(b.Length); bw.Write(b);
                b = Encoding.UTF8.GetBytes("SHA256"); bw.Write(b.Length); bw.Write(b);
                bw.Write(1); bw.Write(0);
                b = Encoding.UTF8.GetBytes("ER"); bw.Write(b.Length); bw.Write(b);
                b = Encoding.UTF8.GetBytes("r.bin"); bw.Write(b.Length); bw.Write(b);
                bw.Write(3L); var h = SHA256.Create().ComputeHash(new byte[] { 1, 2, 3 }); bw.Write(h.Length); bw.Write(h);
                b = Encoding.UTF8.GetBytes("RSA-PKCS1-SHA256"); bw.Write(b.Length); bw.Write(b);
                payload = ms.ToArray();
                var sig = new byte[256]; bw.Write(sig.Length); bw.Write(sig);
            }
            Assert(payload.Length > 4 && payload[0] == 0x43, "CEXI magic");
        }

        static void TestKeyFingerprint()
        {
            using (var r = new RSACryptoServiceProvider(2048))
            {
                var fp = BitConverter.ToString(SHA256.Create().ComputeHash(r.ExportCspBlob(false))).Replace("-", "").ToLowerInvariant();
                Assert(fp.Length == 64, "fingerprint 64 hex");
            }
        }

        static void TestSha256KnownVector()
        {
            var h = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes("abc"));
            Assert(ByteArrayEqual(h, HexToBytes("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")), "SHA-256(abc)");
        }

        static void TestSha256EmptyHash() { var h = SHA256.Create().ComputeHash(new byte[0]); Assert(h.Length == 32 && !IsAllZero(h), "SHA-256 empty"); }
        static void TestSha256Deterministic() { var d = Encoding.UTF8.GetBytes("x"); var h1 = SHA256.Create().ComputeHash(d); var h2 = SHA256.Create().ComputeHash(d); Assert(ByteArrayEqual(h1, h2), "SHA-256 deterministic"); }

        static void TestResourceNameEncoding()
        {
            var n = "cfg1a2b3c4d"; var b = Encoding.UTF8.GetBytes(n); var p = new byte[16]; Array.Copy(b, p, Math.Min(b.Length, 16));
            int l = 0; while (l < 16 && p[l] != 0) l++;
            Assert(Encoding.UTF8.GetString(p, 0, l) == n, "name roundtrip");
        }

        static void TestCexiParserRejectsBadMagic() { bool t = false; try { P( new byte[] { 0xFF, 0xFF, 0xFF, 0xFF } ); } catch { t = true; } Assert(t, "bad magic rejected"); }
        static void TestCexiParserRejectsTruncated() { bool t = false; try { P(new byte[] { 0x43, 0x00 }); } catch { t = true; } Assert(t, "truncated rejected"); }
        static void P(byte[] d) { int p = 0; if (p + 4 > d.Length) throw new InvalidDataException(); if ((d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24)) != 0x49584543) throw new InvalidDataException(); }

        static void TestFixedTimeEquals()
        {
            bool F(byte[] a, byte[] b) { if (a.Length != b.Length) return false; int x = 0; for (int i = 0; i < a.Length; i++) x |= a[i] ^ b[i]; return x == 0; }
            var h1 = SHA256.Create().ComputeHash(new byte[] { 1, 2, 3 });
            Assert(F(h1, SHA256.Create().ComputeHash(new byte[] { 1, 2, 3 })), "FixedTime same");
            Assert(!F(h1, SHA256.Create().ComputeHash(new byte[] { 4, 5, 6 })), "FixedTime diff");
            Assert(!F(h1, new byte[16]), "FixedTime len diff");
        }

        // ── E2E helpers ──────────────────────────────────────────

        static Tuple<byte[], byte[], byte[], Dictionary<string, byte[]>> B(Dictionary<string, byte[]> r, string bid)
        {
            var ns = new List<string>(r.Keys); ns.Sort(StringComparer.Ordinal);
            var segs = new List<Tuple<int, string, string, long, byte[]>>();
            for (int i = 0; i < ns.Count; i++) { var d = r[ns[i]]; byte[] h; using (var s = SHA256.Create()) h = s.ComputeHash(d); segs.Add(Tuple.Create(i, "EmbeddedResource", ns[i], (long)d.Length, h)); }
            byte[] u; using (var ms = new MemoryStream()) using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(0x49584543); bw.Write(2); W(bw, bid); W(bw, "SHA256"); bw.Write(segs.Count);
                foreach (var s in segs) { bw.Write(s.Item1); W(bw, s.Item2); W(bw, s.Item3); bw.Write(s.Item4); bw.Write(s.Item5.Length); bw.Write(s.Item5); }
                var seed = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(bid ?? ""));
                bw.Write(seed.Length); bw.Write(seed);
                W(bw, "RSA-PKCS1-SHA256"); u = ms.ToArray();
            }
            byte[] sig, pk; using (var rsa = new RSACryptoServiceProvider(2048)) { sig = rsa.SignData(u, typeof(SHA256)); pk = rsa.ExportCspBlob(false); }
            var m = new byte[u.Length + 4 + sig.Length]; Array.Copy(u, 0, m, 0, u.Length); int pos = u.Length;
            m[pos++] = (byte)(sig.Length & 0xff); m[pos++] = (byte)((sig.Length >> 8) & 0xff); m[pos++] = (byte)((sig.Length >> 16) & 0xff); m[pos++] = (byte)((sig.Length >> 24) & 0xff);
            Array.Copy(sig, 0, m, pos, sig.Length); return Tuple.Create(m, sig, pk, r);
        }

        static Tuple<byte[], byte[], byte[], Dictionary<string, byte[]>> BK(Dictionary<string, byte[]> r, string bid, RSACryptoServiceProvider rsa)
        {
            var ns = new List<string>(r.Keys); ns.Sort(StringComparer.Ordinal);
            var segs = new List<Tuple<int, string, string, long, byte[]>>();
            for (int i = 0; i < ns.Count; i++) { var d = r[ns[i]]; byte[] h; using (var s = SHA256.Create()) h = s.ComputeHash(d); segs.Add(Tuple.Create(i, "EmbeddedResource", ns[i], (long)d.Length, h)); }
            byte[] u; using (var ms = new MemoryStream()) using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(0x49584543); bw.Write(2); W(bw, bid); W(bw, "SHA256"); bw.Write(segs.Count);
                foreach (var s in segs) { bw.Write(s.Item1); W(bw, s.Item2); W(bw, s.Item3); bw.Write(s.Item4); bw.Write(s.Item5.Length); bw.Write(s.Item5); }
                var seed = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(bid ?? ""));
                bw.Write(seed.Length); bw.Write(seed);
                W(bw, "RSA-PKCS1-SHA256"); u = ms.ToArray();
            }
            var sig = rsa.SignData(u, typeof(SHA256)); var pk = rsa.ExportCspBlob(false);
            var m = new byte[u.Length + 4 + sig.Length]; Array.Copy(u, 0, m, 0, u.Length); int pos = u.Length;
            m[pos++] = (byte)(sig.Length & 0xff); m[pos++] = (byte)((sig.Length >> 8) & 0xff); m[pos++] = (byte)((sig.Length >> 16) & 0xff); m[pos++] = (byte)((sig.Length >> 24) & 0xff);
            Array.Copy(sig, 0, m, pos, sig.Length); return Tuple.Create(m, sig, pk, r);
        }

        static int V(byte[] m, byte[] pk, Dictionary<string, byte[]> cr)
        {
            if (m == null || m.Length < 4) return 1; int p = 0;
            try
            {
                if (p + 4 > m.Length || RI(m, ref p) != 0x49584543 || p + 4 > m.Length || RI(m, ref p) != 2) return 2;
                if (!SL(m, ref p) || !SL(m, ref p) || p + 4 > m.Length) return 2;
                int sc = RI(m, ref p); if (sc < 0 || sc > 65536) return 2;
                var pr = new List<Tuple<string, long, byte[]>>();
                for (int i = 0; i < sc; i++)
                {
                    if (p + 4 > m.Length) return 2; RI(m, ref p);
                    string k, n; if (!RL(m, ref p, out k) || !RL(m, ref p, out n)) return 2;
                    if (p + 8 > m.Length) return 2; long len = R8(m, ref p); if (len < 0 || len > int.MaxValue) return 2;
                    if (p + 4 > m.Length) return 2; int dl = RI(m, ref p); if (dl < 0 || dl > 512) return 2;
                    if (p + dl > m.Length) return 2; var dg = new byte[dl]; Array.Copy(m, p, dg, 0, dl); p += dl;
                    pr.Add(Tuple.Create(n, len, dg));
                }
                if (p + 4 > m.Length) return 2; int seedLen = RI(m, ref p); if (seedLen < 0 || seedLen > 256 || p + seedLen > m.Length) return 2; p += seedLen;
                string sa; if (!RL(m, ref p, out sa)) return 2;
                var sp = new byte[p]; Array.Copy(m, 0, sp, 0, p);
                if (p + 4 > m.Length) return 2; int sl = RI(m, ref p); if (sl < 0 || sl > 8192 || p + sl > m.Length) return 2;
                var sig = new byte[sl]; Array.Copy(m, p, sig, 0, sl);
                byte[] sh; using (var s = SHA256.Create()) sh = s.ComputeHash(sp);
                using (var r = new RSACryptoServiceProvider()) { r.ImportCspBlob(pk); if (!r.VerifyHash(sh, "SHA256", sig)) return 2; }
                foreach (var seg in pr) { byte[] c; if (!cr.TryGetValue(seg.Item1, out c) || c.LongLength != seg.Item2) return 3; byte[] ch; using (var s = SHA256.Create()) ch = s.ComputeHash(c); if (!ByteArrayEqual(ch, seg.Item3)) return 3; }
                return 0;
            }
            catch { return 2; }
        }

        static void W(BinaryWriter bw, string s) { var b = Encoding.UTF8.GetBytes(s ?? ""); bw.Write(b.Length); bw.Write(b); }
        static int RI(byte[] d, ref int p) { int v = d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24); p += 4; return v; }
        static long R8(byte[] d, ref int p) { long v = (long)d[p] | ((long)d[p + 1] << 8) | ((long)d[p + 2] << 16) | ((long)d[p + 3] << 24) | ((long)d[p + 4] << 32) | ((long)d[p + 5] << 40) | ((long)d[p + 6] << 48) | ((long)d[p + 7] << 56); p += 8; return v; }
        static bool RL(byte[] d, ref int p, out string s) { s = null; if (p + 4 > d.Length) return false; int l = RI(d, ref p); if (l < 0 || l > 65536 || p + l > d.Length) return false; var b = new byte[l]; Array.Copy(d, p, b, 0, l); p += l; s = Encoding.UTF8.GetString(b); return true; }
        static bool SL(byte[] d, ref int p) { if (p + 4 > d.Length) return false; int l = RI(d, ref p); if (l < 0 || l > 65536 || p + l > d.Length) return false; p += l; return true; }

        // ── E2E tests ────────────────────────────────────────────

        static void TestIntegrityValidRoundtrip() { var r = B(D("r1", new byte[] { 1, 2, 3 }), "bid"); Assert(V(r.Item1, r.Item3, r.Item4) == 0, "valid → 0"); }
        static void TestIntegrityManifestMissing() { var r = B(D("r", new byte[] { 1 }), "t"); Assert(V(null, r.Item3, r.Item4) == 1, "null → 1"); Assert(V(new byte[0], r.Item3, r.Item4) == 1, "empty → 1"); }
        static void TestIntegrityModifiedPayload() { var r = B(D("r", new byte[] { 1, 2, 3 }), "b"); var t = (byte[])r.Item1.Clone(); t[8] ^= 0xFF; Assert(V(t, r.Item3, r.Item4) == 2, "modified payload → 2"); }
        static void TestIntegrityModifiedSignature() { var r = B(D("r", new byte[] { 1, 2, 3 }), "b"); var t = (byte[])r.Item1.Clone(); t[t.Length - 1] ^= 0xFF; Assert(V(t, r.Item3, r.Item4) == 2, "modified sig → 2"); }
        static void TestIntegrityModifiedResource() { var r = B(D("r", new byte[] { 1, 2, 3 }), "b"); Assert(V(r.Item1, r.Item3, D("r", new byte[] { 1, 2, 4 })) == 3, "modified res → 3"); }
        static void TestIntegrityMissingResource() { var r = B(D("r", new byte[] { 1, 2, 3 }), "b"); Assert(V(r.Item1, r.Item3, new Dictionary<string, byte[]>()) == 3, "missing res → 3"); }
        static void TestIntegrityWrongPublicKey() { var r = B(D("r", new byte[] { 1 }), "b"); byte[] wk; using (var x = new RSACryptoServiceProvider(2048)) wk = x.ExportCspBlob(false); Assert(V(r.Item1, wk, r.Item4) == 2, "wrong key → 2"); }
        static void TestIntegrityTruncatedManifest() { var r = B(D("r", new byte[] { 1 }), "b"); var t = new byte[r.Item1.Length / 2]; Array.Copy(r.Item1, t, t.Length); Assert(V(t, r.Item3, r.Item4) == 2, "truncated → 2"); }
        static void TestIntegrityDeterministicOutput() { var rs = D2("a", new byte[] { 1, 2 }, "b", new byte[] { 3, 4 }); using (var rsa = new RSACryptoServiceProvider(2048)) { var r1 = BK(rs, "det", rsa); var r2 = BK(rs, "det", rsa); Assert(ByteArrayEqual(r1.Item1, r2.Item1), "same key→identical manifest"); Assert(ByteArrayEqual(r1.Item2, r2.Item2), "same key→identical sig"); } }
        static void TestIntegrityDifferentResourcesProduceDifferentOutput() { Assert(!ByteArrayEqual(B(D("x", new byte[] { 1 }), "b").Item1, B(D("x", new byte[] { 2 }), "b").Item1), "diff res→diff manifest"); }
        static void TestIntegrityNoPrivateKeyLeak()
        {
            var rs = D("r", Encoding.UTF8.GetBytes("tc")); byte[] pkb; byte[] m;
            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                pkb = rsa.ExportCspBlob(true);
                var ns = new List<string>(rs.Keys); ns.Sort(StringComparer.Ordinal);
                var segs = new List<Tuple<int, string, string, long, byte[]>>(); int id = 0;
                foreach (var n in ns) { byte[] h; using (var s = SHA256.Create()) h = s.ComputeHash(rs[n]); segs.Add(Tuple.Create(id++, "EmbeddedResource", n, (long)rs[n].Length, h)); }
                byte[] u; using (var ms = new MemoryStream()) using (var bw = new BinaryWriter(ms, Encoding.UTF8))
                { bw.Write(0x49584543); bw.Write(1); W(bw, "lk"); W(bw, "SHA256"); bw.Write(segs.Count); foreach (var s in segs) { bw.Write(s.Item1); W(bw, s.Item2); W(bw, s.Item3); bw.Write(s.Item4); bw.Write(s.Item5.Length); bw.Write(s.Item5); } W(bw, "RSA-PKCS1-SHA256"); u = ms.ToArray(); }
                var sig = rsa.SignData(u, typeof(SHA256));
                m = new byte[u.Length + 4 + sig.Length]; Array.Copy(u, 0, m, 0, u.Length); int p = u.Length; m[p++] = (byte)(sig.Length & 0xff); m[p++] = (byte)((sig.Length >> 8) & 0xff); m[p++] = (byte)((sig.Length >> 16) & 0xff); m[p++] = (byte)((sig.Length >> 24) & 0xff); Array.Copy(sig, 0, m, p, sig.Length);
            }
            if (pkb.Length > 24) { var h = new byte[24]; Array.Copy(pkb, 0, h, 0, 24); Assert(!CS(m, h), "no private key in manifest"); }
        }

        static Dictionary<string, byte[]> D(string k, byte[] v) { return new Dictionary<string, byte[]> { { k, v } }; }
        static Dictionary<string, byte[]> D2(string k1, byte[] v1, string k2, byte[] v2) { return new Dictionary<string, byte[]> { { k1, v1 }, { k2, v2 } }; }
        static bool CS(byte[] h, byte[] n) { if (n.Length > h.Length) return false; for (int i = 0; i <= h.Length - n.Length; i++) { bool m = true; for (int j = 0; j < n.Length; j++) if (h[i + j] != n[j]) { m = false; break; } if (m) return true; } return false; }

        sealed class AnalysisFixture
        {
            public ModuleDef Module;
            public MethodDef Branchy;
            public MethodDef Recursive;
            public MethodDef Target;
            public MethodDef ReturnOnly;
        }

        static AnalysisFixture BuildAnalysisFixture()
        {
            var module = new ModuleDefUser("AnalysisTest.dll", Guid.NewGuid(), new AssemblyRefUser("mscorlib", new Version(4, 0, 0, 0)));
            var type = new TypeDefUser("Test", "Program", module.CorLibTypes.GetTypeRef("System", "Object"));
            type.Attributes = TypeAttributes.Public;
            module.Types.Add(type);

            var target = new MethodDefUser("Target", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodImplAttributes.IL, MethodAttributes.Private | MethodAttributes.Static);
            target.Body = new CilBody();
            target.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            type.Methods.Add(target);

            var returnOnly = new MethodDefUser("ReturnOnly", MethodSig.CreateStatic(module.CorLibTypes.Int32), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
            returnOnly.Body = new CilBody();
            returnOnly.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
            returnOnly.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            type.Methods.Add(returnOnly);

            var branchy = new MethodDefUser("Branchy", MethodSig.CreateStatic(module.CorLibTypes.Int32, module.CorLibTypes.Int32), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
            branchy.Body = new CilBody { MaxStack = 4 };
            branchy.Body.Variables.Add(new Local(module.CorLibTypes.Int32));
            var returnInstruction = Instruction.Create(OpCodes.Ret);
            var switchTarget1 = Instruction.Create(OpCodes.Nop);
            var switchTarget2 = Instruction.Create(OpCodes.Nop);
            branchy.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            branchy.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_1));
            branchy.Body.Instructions.Add(Instruction.Create(OpCodes.Beq, returnInstruction));
            branchy.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "secret"));
            branchy.Body.Instructions.Add(Instruction.Create(OpCodes.Call, target));
            branchy.Body.Instructions.Add(Instruction.Create(OpCodes.Newobj, target));
            branchy.Body.Instructions.Add(Instruction.Create(OpCodes.Switch, new[] { switchTarget1, switchTarget2 }));
            branchy.Body.Instructions.Add(switchTarget1);
            branchy.Body.Instructions.Add(switchTarget2);
            branchy.Body.Instructions.Add(returnInstruction);
            branchy.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch) {
                TryStart = switchTarget1,
                TryEnd = switchTarget2,
                HandlerStart = returnInstruction,
                HandlerEnd = null,
                CatchType = module.CorLibTypes.GetTypeRef("System", "Exception")
            });
            type.Methods.Add(branchy);

            var recursive = new MethodDefUser("Recursive", MethodSig.CreateStatic(module.CorLibTypes.Int32, module.CorLibTypes.Int32), MethodImplAttributes.IL, MethodAttributes.Private | MethodAttributes.Static);
            recursive.Body = new CilBody();
            recursive.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            recursive.Body.Instructions.Add(Instruction.Create(OpCodes.Call, recursive));
            recursive.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            type.Methods.Add(recursive);

            return new AnalysisFixture { Module = module, Branchy = branchy, Recursive = recursive, Target = target, ReturnOnly = returnOnly };
        }

        static MethodAnalysis FindAnalysis(ModuleAnalysis module, MethodDef method)
        {
            foreach (MethodAnalysis analysis in module.Methods) {
                if (analysis.Method == method)
                    return analysis;
            }
            return null;
        }

        static void TestAnalysisRegistersEstimators()
        {
            var service = new AnalysisService();
            var ids = new List<string>();
            foreach (IProtectionCostEstimator estimator in service.GetEstimators())
                ids.Add(estimator.ProtectionId);
            bool all = ids.Contains("rename") && ids.Contains("constants") && ids.Contains("ctrl flow") &&
                       ids.Contains("ref proxy") && ids.Contains("resources") && ids.Contains("anti tamper") &&
                       ids.Contains("invalid metadata");
            Assert(all, "built-in protection estimators registered");
        }

        static void TestAnalysisMethodFeatures()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            ModuleAnalysis module = service.AnalyzeModule(fixture.Module);
            MethodAnalysis branchy = FindAnalysis(module, fixture.Branchy);
            MethodAnalysis recursive = FindAnalysis(module, fixture.Recursive);
            MethodAnalysis target = FindAnalysis(module, fixture.Target);

            Assert(branchy != null && branchy.Features.HasBody, "method analysis exposes an IL body");
            Assert(branchy.Features.InstructionCount >= 8, "instruction count extracted");
            Assert(branchy.Features.BasicBlockCount >= 3, "basic blocks extracted");
            Assert(branchy.Features.CyclomaticComplexity >= 2, "cyclomatic complexity extracted");
            Assert(branchy.Features.BranchCount >= 1 && branchy.Features.SwitchCaseCount == 2, "branch and switch counts extracted");
            Assert(branchy.Features.StringLiteralCount == 1 && branchy.Features.CallCount >= 2, "literal and call counts extracted");
            Assert(branchy.Features.AllocationSiteCount >= 1, "allocation sites extracted");
            Assert(branchy.Features.ExceptionHandlerCount == 1 && branchy.Features.MaxExceptionNesting >= 1, "exception nesting extracted");
            Assert(branchy.Features.LocalCount == 1 && branchy.Features.MaxStack == 4, "locals and max stack extracted");
            Assert(recursive.Features.IsRecursive, "direct recursion detected");
            Assert(target.Features.IncomingCallCount >= 1, "incoming call count built");
        }

        static void TestAnalysisAssemblyFeatures()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            ModuleAnalysis module = service.AnalyzeModule(fixture.Module);

            Assert(module.Features.TypeCount >= 1, "assembly type count extracted");
            Assert(module.Features.MethodCount >= 4, "assembly method count extracted");
            Assert(module.Features.TotalIlBytes > 0, "assembly IL size extracted");
            Assert(module.Features.PublicApiCount >= 2, "public API count extracted");
        }

        static void TestAnalysisCostEstimates()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            ModuleAnalysis module = service.AnalyzeModule(fixture.Module);
            MethodAnalysis branchy = FindAnalysis(module, fixture.Branchy);
            MethodAnalysis target = FindAnalysis(module, fixture.Target);

            ProtectionCostEstimate controlFlow = service.EstimateMethod(branchy, "ctrl flow");
            Assert(controlFlow != null && controlFlow.ProtectionId == "ctrl flow", "control-flow estimate created");
            Assert(controlFlow.OutputSizeBytes.Min <= controlFlow.OutputSizeBytes.Max && controlFlow.OutputSizeBytes.Max > 0, "control-flow output range");
            Assert(controlFlow.BuildTime.Min <= controlFlow.BuildTime.Max, "control-flow build-time range");
            Assert(controlFlow.SteadyStateOverheadPercent.Min <= controlFlow.SteadyStateOverheadPercent.Max, "control-flow overhead range");
            Assert(controlFlow.Confidence != ConfidenceLevel.Unknown && controlFlow.Reasons.Count > 0, "control-flow estimate explained");
            Assert(controlFlow.ObfuscationBenefit.Value > 0, "control-flow benefit scored");

            ProtectionCostEstimate constants = service.EstimateMethod(branchy, "constants");
            ProtectionCostEstimate emptyConstants = service.EstimateMethod(target, "constants");
            Assert(constants.OutputSizeBytes.Max > 0, "constants estimate grows with literals");
            Assert(emptyConstants.OutputSizeBytes.Max == 0, "constants estimate zero without literals");

            ProtectionCostEstimate moduleControlFlow = service.EstimateModule(module, "ctrl flow");
            Assert(moduleControlFlow.OutputSizeBytes.Max > 0, "module control-flow estimate aggregated");
            ProtectionCostEstimate antiTamper = service.EstimateModule(module, "anti tamper");
            Assert(antiTamper.OutputSizeBytes.Max > 0 && antiTamper.ObfuscationBenefit.Value >= 80, "module anti-tamper estimate");
        }

        static void TestAnalysisModuleReportAndApplicability()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            var ids = new[] { "rename", "ctrl flow", "anti tamper" };
            ModuleCostReport report = service.EstimateProtections(fixture.Module, ids);

            Assert(report.Module != null && report.Module.Methods.Count >= 4, "report contains module analysis");
            Assert(report.ProtectionEstimates.Count == ids.Length, "report contains module-level estimates");
            Assert(report.MethodEstimates.Count == ids.Length * report.Module.Methods.Count, "report contains method-level estimates");

            ProtectionApplicability moduleApplicability = service.EvaluateApplicability("resources", new AnalysisContext { Module = report.Module });
            ProtectionApplicability methodApplicability = service.EvaluateApplicability("resources", new AnalysisContext { Module = report.Module, Method = report.Module.Methods[0] });
            Assert(moduleApplicability.IsApplicable, "resources applicable to module");
            Assert(!methodApplicability.IsApplicable, "resources not applicable to a single method");
        }

        static void TestAnalysisUnknownProtection()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            ModuleAnalysis module = service.AnalyzeModule(fixture.Module);
            MethodAnalysis branchy = FindAnalysis(module, fixture.Branchy);

            ProtectionCostEstimate unknown = service.EstimateMethod(branchy, "does not exist");
            Assert(unknown.Confidence == ConfidenceLevel.Unknown && unknown.Reasons.Count > 0 && unknown.Reasons[0].Code == "GEN0000", "unknown protection estimate explained");
            ProtectionApplicability applicability = service.EvaluateApplicability("does not exist", new AnalysisContext());
            Assert(!applicability.IsApplicable, "unknown protection applicability rejected");
        }

        static void TestAnalysisPlanInteractions()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            var plan = ProtectionPlan.From("ctrl flow", "anti tamper", "constants", "ref proxy");
            ProtectionPlanReport report = service.EstimatePlan(fixture.Module, plan);

            Assert(report.Plan == plan && report.IndividualEstimates.Count == 4, "plan report contains individual estimates");
            Assert(report.Interactions.Count >= 2, "plan report contains built-in interactions");
            bool hasControlFlowAntiTamper = false;
            bool hasConstantsRefProxy = false;
            foreach (InteractionEstimate interaction in report.Interactions) {
                string pair = interaction.FirstProtectionId + "+" + interaction.SecondProtectionId;
                if (pair == "ctrl flow+anti tamper")
                    hasControlFlowAntiTamper = true;
                if (pair == "constants+ref proxy")
                    hasConstantsRefProxy = true;
            }
            Assert(hasControlFlowAntiTamper && hasConstantsRefProxy, "expected interactions detected");
            Assert(report.CombinedEstimate.OutputSizeBytes.Min <= report.CombinedEstimate.OutputSizeBytes.Max, "combined output range ordered");
            Assert(report.CombinedEstimate.BuildTime.Min <= report.CombinedEstimate.BuildTime.Max, "combined build-time range ordered");
            Assert(report.CombinedEstimate.Reasons.Count > 0 && report.CombinedEstimate.ObfuscationBenefit.Value > 0, "combined estimate explained");
            Assert(report.MethodEstimates.Count == 4 * report.Module.Methods.Count, "plan report contains method estimates");
        }

        static void TestAnalysisBudgets()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            var plan = ProtectionPlan.From("ctrl flow", "anti tamper");
            ProtectionPlanReport report = service.EstimatePlan(fixture.Module, plan);

            BudgetEvaluation emptyBudget = service.EvaluateBudgets(report, new AnalysisBudget());
            Assert(emptyBudget.Passed && emptyBudget.Violations.Count == 0, "empty budget passes");
            Assert(emptyBudget.Metrics.ContainsKey("outputGrowthPercent") && emptyBudget.Metrics.ContainsKey("startupOverheadPercent"), "budget metrics computed");

            var failingBudget = new AnalysisBudget {
                MaximumOutputGrowthPercent = 0,
                MaximumPredictedStartupCostPercent = 0,
                MaximumHighRiskMethods = 0,
                MinimumRenameCoveragePercent = 100,
                MinimumConfidence = ConfidenceLevel.High,
                HighRiskThreshold = 0
            };
            BudgetEvaluation failing = service.EvaluateBudgets(report, failingBudget);
            bool hasOutput = false, hasStartup = false, hasRisk = false, hasRename = false, hasConfidence = false;
            foreach (BudgetViolation violation in failing.Violations) {
                if (violation.Code == "CFXB1001") hasOutput = true;
                if (violation.Code == "CFXB1002") hasStartup = true;
                if (violation.Code == "CFXB1003") hasRisk = true;
                if (violation.Code == "CFXB1004") hasRename = true;
                if (violation.Code == "CFXB1005") hasConfidence = true;
            }
            Assert(!failing.Passed && hasOutput && hasStartup && hasRisk && hasRename && hasConfidence, "budget violations reported with codes");
        }

        static void TestAnalysisAdvisor()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            var plan = ProtectionPlan.From("rename", "ctrl flow", "anti tamper");
            var budget = new AnalysisBudget { MaximumOutputGrowthPercent = 0 };
            ProtectionAdviceReport advice = service.Advise(fixture.Module, plan, new AnalysisWeights(), budget);

            Assert(advice.ModuleAdvice.Count == plan.ProtectionIds.Count, "advisor returns module-level advice");
            Assert(advice.MethodAdvice.Count == plan.ProtectionIds.Count * advice.Module.Methods.Count, "advisor returns method-level advice");
            Assert(advice.BudgetEvaluation != null && !advice.BudgetEvaluation.Passed, "advisor attaches budget evaluation");
            bool antiTamperRecommended = false;
            bool utilitiesValid = true;
            foreach (ProtectionAdvice item in advice.ModuleAdvice) {
                if (item.ProtectionId == "anti tamper" && item.Recommended)
                    antiTamperRecommended = true;
                if (item.UtilityScore < -1 || item.UtilityScore > 1 || string.IsNullOrEmpty(item.Recommendation))
                    utilitiesValid = false;
            }
            foreach (ProtectionAdvice item in advice.MethodAdvice) {
                if (item.UtilityScore < -1 || item.UtilityScore > 1 || string.IsNullOrEmpty(item.Recommendation))
                    utilitiesValid = false;
            }
            Assert(antiTamperRecommended, "advisor recommends high-benefit protection");
            Assert(utilitiesValid && advice.AverageUtilityScore >= -1 && advice.AverageUtilityScore <= 1, "advisor utility scores are normalized");
        }

        static void TestAnalysisOptimizationPolicies()
        {
            var service = new AnalysisService();
            ProtectionOptimizationPolicy minimum = service.GetOptimizationPolicy(ProtectionPreset.Minimum);
            ProtectionOptimizationPolicy normal = service.GetOptimizationPolicy(ProtectionPreset.Normal);
            ProtectionOptimizationPolicy aggressive = service.GetOptimizationPolicy(ProtectionPreset.Aggressive);
            ProtectionOptimizationPolicy maximum = service.GetOptimizationPolicy(ProtectionPreset.Maximum);
            ProtectionOptimizationPolicy fallback = service.GetOptimizationPolicy(ProtectionPreset.None);
            Assert(minimum.CompatibilityRiskLimit < normal.CompatibilityRiskLimit &&
                   normal.CompatibilityRiskLimit < aggressive.CompatibilityRiskLimit &&
                   aggressive.CompatibilityRiskLimit < maximum.CompatibilityRiskLimit, "preset compatibility limits are ordered");
            Assert(minimum.RelaxedControlFlowIntensity < normal.RelaxedControlFlowIntensity &&
                   normal.RelaxedControlFlowIntensity < aggressive.RelaxedControlFlowIntensity &&
                   aggressive.RelaxedControlFlowIntensity < maximum.RelaxedControlFlowIntensity, "preset intensity limits are ordered");
            Assert(!maximum.AllowUtilityExclusions && !maximum.AllowPerformanceExclusions, "maximum preset keeps protections");
            Assert(fallback.Preset == ProtectionPreset.Normal, "none preset falls back to normal policy");
        }

        static void TestAnalysisOptimizePlan()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            var plan = ProtectionPlan.From("rename", "ctrl flow", "constants", "ref proxy", "anti tamper");
            ModuleAnalysis module = service.AnalyzeModule(fixture.Module);

            ProtectionOptimizationReport minimum = service.OptimizePlan(module, plan, ProtectionPreset.Minimum);
            int excludes = 0, keeps = 0;
            bool reasonsPresent = true;
            foreach (ProtectionOptimizationDecision decision in minimum.Decisions) {
                if (decision.Action == ProtectionOptimizationAction.Exclude) excludes++;
                if (decision.Action == ProtectionOptimizationAction.Keep) keeps++;
                if (string.IsNullOrEmpty(decision.Reason)) reasonsPresent = false;
            }
            Assert(excludes > 0 && keeps > 0 && reasonsPresent, "minimum preset excludes low-value method protections");
            Assert(minimum.ExcludedCount == excludes, "optimization excludes are counted");

            ProtectionOptimizationReport normal = service.OptimizePlan(module, plan, ProtectionPreset.Normal);
            bool controlFlowTuned = false;
            foreach (ProtectionOptimizationDecision decision in normal.Decisions) {
                if (decision.ProtectionId == "ctrl flow" &&
                    decision.Method.Method == fixture.Branchy &&
                    decision.Action == ProtectionOptimizationAction.LowerIntensity &&
                    decision.ParameterName == "intensity" &&
                    decision.SuggestedValue == "40")
                    controlFlowTuned = true;
            }
            Assert(controlFlowTuned, "normal preset lowers control-flow intensity on exception-heavy methods");

            ProtectionOptimizationReport maximum = service.OptimizePlan(module, plan, ProtectionPreset.Maximum);
            Assert(maximum.ExcludedCount == 0 && maximum.TunedCount == 0, "maximum preset keeps method protections");
        }

        static void TestAnalysisOptimizerRespectsUserMarking()
        {
            var fixture = BuildAnalysisFixture();
            var service = new AnalysisService();
            var plan = ProtectionPlan.From("rename", "ctrl flow", "constants", "ref proxy", "anti tamper");
            ModuleAnalysis module = service.AnalyzeModule(fixture.Module);
            var confuserContext = new ConfuserContext();
            confuserContext.Annotations.Set(fixture.Branchy, ProtectionAnnotations.UserExplicitSettings, true);
            confuserContext.Annotations.Set(fixture.Branchy.DeclaringType, ProtectionAnnotations.UserExplicitSettings, true);
            var model = new CostModelContext { ConfuserContext = confuserContext };

            ProtectionOptimizationReport report = service.OptimizePlan(module, plan, ProtectionPreset.Minimum, null, model);
            bool branchySeen = false, branchyKept = true, recursiveSeen = false, recursiveKept = true;
            foreach (ProtectionOptimizationDecision decision in report.Decisions) {
                if (decision.Method.Method == fixture.Branchy) {
                    branchySeen = true;
                    if (decision.Action != ProtectionOptimizationAction.Keep ||
                        decision.Reason == null || decision.Reason.IndexOf("explicitly marked", StringComparison.OrdinalIgnoreCase) < 0)
                        branchyKept = false;
                }
                if (decision.Method.Method == fixture.Recursive) {
                    recursiveSeen = true;
                    if (decision.Action != ProtectionOptimizationAction.Keep)
                        recursiveKept = false;
                }
            }
            Assert(branchySeen && branchyKept, "optimizer keeps explicitly marked method settings");
            Assert(recursiveSeen && recursiveKept, "optimizer respects explicit declaring type marking");
        }

        static void TestProjectJsonRoundtrip()
        {
            var project = new ConfuserProject {
                Seed = "json-seed",
                Debug = true,
                OutputDirectory = "out",
                BaseDirectory = "in"
            };
            project.ProbePaths.Add("probes");
            project.PluginPaths.Add("plugin.dll");

            var rule = new Rule("true", ProtectionPreset.Normal, true);
            var controlFlow = new SettingItem<Protection>("ctrl flow", SettingItemAction.Add);
            controlFlow["intensity"] = "75";
            rule.Add(controlFlow);
            rule.Add(new SettingItem<Protection>("anti debug", SettingItemAction.Remove));
            project.Rules.Add(rule);

            var packer = new SettingItem<Packer>("compressor", SettingItemAction.Add);
            packer["compatibility"] = "false";
            project.Packer = packer;

            var module = new ProjectModule { Path = "app.dll", SNKeyPath = "key.snk", SNKeyPassword = "pwd" };
            module.Rules.Add(new Rule("name('X')", ProtectionPreset.Minimum, false));
            project.Add(module);

            project.Analysis.Optimize = true;
            project.Analysis.Preset = ProtectionPreset.Aggressive;
            project.Analysis.Weights = new AnalysisWeights { Protection = 0.5, Compatibility = 0.2, RuntimePerformance = 0.15, OutputSize = 0.1, BuildTime = 0.05 };
            project.Analysis.Budget = new AnalysisBudget {
                MaximumOutputGrowthPercent = 20,
                MaximumPredictedStartupCostPercent = 5,
                MaximumHighRiskMethods = 3,
                MinimumRenameCoveragePercent = 80,
                MinimumConfidence = ConfidenceLevel.Medium,
                HighRiskThreshold = 55
            };

            string json = ConfuserProjectJson.ToJson(project);
            ConfuserProject parsed = ConfuserProjectJson.Parse(json);
            Assert(parsed.Seed == "json-seed" && parsed.Debug && parsed.OutputDirectory == "out" && parsed.BaseDirectory == "in", "JSON project root roundtrip");
            Assert(parsed.ProbePaths.Count == 1 && parsed.ProbePaths[0] == "probes" && parsed.PluginPaths.Count == 1, "JSON project paths roundtrip");
            Assert(parsed.Packer != null && parsed.Packer.Id == "compressor" && parsed.Packer["compatibility"] == "false", "JSON packer roundtrip");
            Assert(parsed.Rules.Count == 1 && parsed.Rules[0].Preset == ProtectionPreset.Normal && parsed.Rules[0].Inherit &&
                   parsed.Rules[0].Count == 2 && parsed.Rules[0][0].Id == "ctrl flow" && parsed.Rules[0][0]["intensity"] == "75" &&
                   parsed.Rules[0][1].Action == SettingItemAction.Remove, "JSON rules roundtrip");
            Assert(parsed.Count == 1 && parsed[0].Path == "app.dll" && parsed[0].SNKeyPath == "key.snk" &&
                   parsed[0].SNKeyPassword == "pwd" && parsed[0].Rules.Count == 1 &&
                   parsed[0].Rules[0].Pattern == "name('X')" && !parsed[0].Rules[0].Inherit, "JSON modules roundtrip");
            Assert(parsed.Analysis.Enabled && parsed.Analysis.Optimize && parsed.Analysis.Preset == ProtectionPreset.Aggressive, "JSON analysis roundtrip");
            Assert(parsed.Analysis.Weights != null && parsed.Analysis.Weights.Protection == 0.5 &&
                   parsed.Analysis.Weights.OutputSize == 0.1, "JSON weights roundtrip");
            Assert(parsed.Analysis.Budget != null &&
                   parsed.Analysis.Budget.MaximumOutputGrowthPercent == 20 &&
                   parsed.Analysis.Budget.MaximumPredictedStartupCostPercent == 5 &&
                   parsed.Analysis.Budget.MaximumHighRiskMethods == 3 &&
                   parsed.Analysis.Budget.MinimumRenameCoveragePercent == 80 &&
                   parsed.Analysis.Budget.MinimumConfidence == ConfidenceLevel.Medium &&
                   parsed.Analysis.Budget.HighRiskThreshold == 55, "JSON budgets roundtrip");
        }

        static void TestProjectJsonValidation()
        {
            ConfuserProject defaults = ConfuserProjectJson.Parse("{\"modules\":[{\"path\":\"a.dll\"}]}");
            Assert(defaults.BaseDirectory == "." && defaults.OutputDirectory == "output" &&
                   defaults.Analysis.Enabled && !defaults.Analysis.Optimize, "JSON defaults applied");

            bool rejectedComment = false;
            try { ConfuserProjectJson.Parse("// comment\n{}"); }
            catch (Exception) { rejectedComment = true; }
            Assert(rejectedComment, "JSON comments rejected");

            bool rejectedType = false;
            try { ConfuserProjectJson.Parse("{\"rules\":{}}"); }
            catch (ProjectFormatException) { rejectedType = true; }
            Assert(rejectedType, "JSON property type validated");

            bool rejectedRoot = false;
            try { ConfuserProjectJson.Parse("[]"); }
            catch (ProjectFormatException) { rejectedRoot = true; }
            Assert(rejectedRoot, "JSON root must be an object");

            bool rejectedModule = false;
            try { ConfuserProjectJson.Parse("{\"modules\":[{}]}"); }
            catch (ProjectFormatException) { rejectedModule = true; }
            Assert(rejectedModule, "JSON module requires path");
        }

        static void TestTargetGuardClassification()
        {
            string location = typeof(Program).Assembly.Location;
            Assert(TargetGuard.InspectInputFile(location) == InputImageKind.Managed, "managed assembly classified as managed");
            Assert(TargetGuard.InspectInputFile(Path.Combine(Path.GetTempPath(), "confuser-missing-" + Guid.NewGuid().ToString("N") + ".dll")) == InputImageKind.Missing, "missing input classified");

            using (ModuleDefMD module = ModuleDefMD.Load(location))
            {
                Assert(!TargetGuard.IsReadyToRun(module), "IL-only assembly is not ReadyToRun");
                Assert(!TargetGuard.StripReadyToRun(module), "IL-only assembly is not stripped");
            }

            string temp = Path.GetTempFileName();
            try
            {
                byte[] marker = {
                    0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38,
                    0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
                    0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18,
                    0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae
                };
                byte[] content = new byte[128];
                Buffer.BlockCopy(marker, 0, content, 16, marker.Length);
                File.WriteAllBytes(temp, content);
                Assert(TargetGuard.InspectInputFile(temp) == InputImageKind.SingleFileBundle, "single-file bundle marker detected");

                var logger = new CapturingLogger();
                bool rejected = false;
                try { TargetGuard.EnsureSupportedInput(temp, logger); }
                catch (ConfuserException) { rejected = true; }
                Assert(rejected && logger.LastError != null && logger.LastError.IndexOf("single-file", StringComparison.OrdinalIgnoreCase) >= 0,
                    "single-file bundle rejected with a clear error");

                File.WriteAllBytes(temp, new byte[] { 1, 2, 3 });
                Assert(TargetGuard.InspectInputFile(temp) == InputImageKind.InvalidPe, "invalid PE classified");
            }
            finally
            {
                File.Delete(temp);
            }
        }

        static void TestStringHashVectors()
        {
            Type hashType = typeof(Confuser.Protections.IConstantService).Assembly.GetType("Confuser.Protections.Constants.StringHash", true);
            System.Reflection.MethodInfo compute = hashType.GetMethod("Compute", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            ulong alpha = (ulong)compute.Invoke(null, new object[] { "alpha", 0x1122334455667788UL });
            ulong empty = (ulong)compute.Invoke(null, new object[] { "", 0x1122334455667788UL });
            ulong otherSeed = (ulong)compute.Invoke(null, new object[] { "alpha", 0x1234UL });
            Assert(alpha == 0x59d2f9a42cae2958UL && empty == 0xc62730991b6b167fUL, "string hash matches expected vectors");
            Assert(otherSeed == 0x872b2c4830cfecf6UL && alpha != otherSeed, "string hash is seeded");
        }

        static void TestProtectionPresetCleanup()
        {
            System.Reflection.Assembly protections = typeof(Confuser.Protections.IConstantService).Assembly;
            foreach (string typeName in new[] { "Confuser.Protections.AntiDebugProtection", "Confuser.Protections.AntiDumpProtection" })
            {
                Type type = protections.GetType(typeName, true);
                object instance = Activator.CreateInstance(type, true);
                ProtectionPreset preset = (ProtectionPreset)type.GetProperty("Preset").GetValue(instance, null);
                Assert(preset == ProtectionPreset.None, typeName + " is opt-in only");
            }
        }

        static void TestNewProtectionDiscoverability()
        {
            System.Reflection.Assembly protections = typeof(Confuser.Protections.IConstantService).Assembly;
            var expected = new[]
            {
                new[] { "Confuser.Protections.ApiHideProtection", "api hide" },
                new[] { "Confuser.Protections.CodeSplittingProtection", "code splitting" }
            };
            foreach (string[] pair in expected)
            {
                Type type = protections.GetType(pair[0], true);
                object instance = Activator.CreateInstance(type, true);
                string id = (string)type.GetProperty("Id").GetValue(instance, null);
                Assert(id == pair[1], pair[0] + " exposes protection id");
            }
        }

        sealed class CapturingLogger : Confuser.Core.ILogger
        {
            public string LastError { get; private set; }
            public void Debug(string msg) { }
            public void DebugFormat(string format, params object[] args) { }
            public void Info(string msg) { }
            public void InfoFormat(string format, params object[] args) { }
            public void Warn(string msg) { }
            public void WarnFormat(string format, params object[] args) { }
            public void WarnException(string msg, Exception ex) { }
            public void Error(string msg) { LastError = msg; }
            public void ErrorFormat(string format, params object[] args) { LastError = string.Format(format, args); }
            public void ErrorException(string msg, Exception ex) { LastError = msg; }
            public void Progress(int progress, int overall) { }
            public void EndProgress() { }
            public void Finish(bool successful) { }
        }

        static void Assert(bool c, string m) { if (c) Pass(m); else Fail(m); }
        static bool ByteArrayEqual(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
        static byte[] HexToBytes(string h) { var b = new byte[h.Length / 2]; for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16); return b; }
        static bool IsAllZero(byte[] a) { foreach (var b in a) if (b != 0) return false; return true; }
    }
}