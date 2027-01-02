using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Confuser.Runtime
{
    internal static class Integrity
    {
        struct SegmentInfo
        {
            public string Kind;
            public string Name;
            public long Length;
            public byte[] Digest;
        }

        struct ParsedManifest
        {
            public SegmentInfo[] Segments;
            public byte[] FusionSeed;
            public int[] MethodTokens;
            public int[] MethodLengths;
            public byte[][] MethodDigests;
        }

        static ParsedManifest parsed;
        static byte[] manifestRaw;
        static byte[] fusionKey;
        static bool parseAttempted;
        static bool manifestValid;
        static bool corrupted;
        static bool verified;
#pragma warning disable 414
        static bool enforceRan;
#pragma warning restore 414
        const int Valid = 0; const int ManifestMissing = 1; const int InvalidSignature = 2; const int Modified = 3;
        static int parseStatus = Valid;

        static void EnsureManifest()
        {
            if (parseAttempted)
                return;
            parseAttempted = true;
            try
            {
                Module module = typeof(Integrity).Module;

                string manifestName = ReadKeyString(Mutation.KeyI0, Mutation.KeyI1,
                                                    Mutation.KeyI2, Mutation.KeyI3);
                string publicKeyName = ReadKeyString(Mutation.KeyI4, Mutation.KeyI5,
                                                     Mutation.KeyI6, Mutation.KeyI7);

                if (string.IsNullOrEmpty(manifestName) || string.IsNullOrEmpty(publicKeyName))
                {
                    parseStatus = ManifestMissing;
                    return;
                }

                byte[] manifestData = LoadResource(module.Assembly, manifestName);
                byte[] publicKey = LoadResource(module.Assembly, publicKeyName);

                if (manifestData == null || manifestData.Length < 4)
                {
                    parseStatus = ManifestMissing;
                    return;
                }
                if (publicKey == null || publicKey.Length == 0)
                {
                    parseStatus = InvalidSignature;
                    return;
                }

                ParsedManifest p;
                if (!TryParse(manifestData, out p) || p.Segments == null ||
                    p.FusionSeed == null || p.MethodTokens == null)
                {
                    parseStatus = InvalidSignature;
                    return;
                }

                byte[] payload;
                byte[] signature;
                if (!ExtractSignedParts(manifestData, out payload, out signature) ||
                    payload == null || signature == null)
                {
                    parseStatus = InvalidSignature;
                    return;
                }

                byte[] hash = Sha256.ComputeHash(payload);
                bool signatureValid = false;
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.ImportParameters(ParseCspPublicKey(publicKey));
                    signatureValid = rsa.VerifyHash(hash, "SHA256", signature);
                }
                if (!signatureValid)
                {
                    parseStatus = InvalidSignature;
                    return;
                }

                manifestRaw = manifestData;
                parsed = p;
                fusionKey = Sha256.ComputeHash(p.FusionSeed);
                manifestValid = true;
                parseStatus = Valid;
            }
            catch
            {
                parseStatus = InvalidSignature;
            }
        }

        static RSAParameters ParseCspPublicKey(byte[] blob)
        {
            if (blob == null || blob.Length < 20)
                throw new InvalidDataException("Invalid public key blob");
            uint magic = ReadUInt32LE(blob, 8);
            if (magic != 0x31415352) // "RSA1"
                throw new InvalidDataException("Invalid public key magic");
            int bitLen = (int)ReadUInt32LE(blob, 12);
            int modLen = bitLen / 8;
            if (modLen <= 0 || blob.Length < 20 + modLen)
                throw new InvalidDataException("Invalid public key length");

            var exponent = new byte[4];
            for (int i = 0; i < 4; i++)
                exponent[i] = blob[16 + (3 - i)];
            int expStart = 0;
            while (expStart < exponent.Length - 1 && exponent[expStart] == 0)
                expStart++;
            var trimmedExponent = new byte[exponent.Length - expStart];
            Array.Copy(exponent, expStart, trimmedExponent, 0, trimmedExponent.Length);

            var modulus = new byte[modLen];
            for (int i = 0; i < modLen; i++)
                modulus[i] = blob[20 + (modLen - 1 - i)];

            return new RSAParameters { Modulus = modulus, Exponent = trimmedExponent };
        }

        internal static int Verify()
        {
            verified = false;
            if (corrupted)
                return Modified;
            EnsureManifest();
            if (!parseAttempted || !manifestValid)
                return parseStatus != Valid ? parseStatus : InvalidSignature;

            Module module = typeof(Integrity).Module;
            Assembly assembly = module.Assembly;
            bool skipMethods = (Mutation.KeyI8 & 1) != 0;

            for (int i = 0; i < parsed.Segments.Length; i++)
            {
                SegmentInfo seg = parsed.Segments[i];
                if (seg.Kind == "EmbeddedResource")
                {
                    byte[] current = LoadResource(assembly, seg.Name);
                    if (current == null || current.LongLength != seg.Length)
                        return Modified;
                    byte[] currentHash = Sha256.ComputeHash(current);
                    if (currentHash.Length != seg.Digest.Length)
                        return Modified;
                    int diff = 0;
                    for (int j = 0; j < currentHash.Length; j++)
                        diff |= currentHash[j] ^ seg.Digest[j];
                    if (diff != 0)
                        return Modified;
                }
                else if (seg.Kind == "MethodBody")
                {
                    if (skipMethods)
                        continue;
                    int token = ParseHex(seg.Name);
                    if (token == 0)
                        return Modified;
                    MethodBase method;
                    try
                    {
                        method = module.ResolveMethod(token);
                    }
                    catch
                    {
                        continue;
                    }
                    if (method == null)
                        return Modified;
                    MethodBody body = method.GetMethodBody();
                    if (body == null)
                        return Modified;
                    byte[] il = body.GetILAsByteArray();
                    if (il == null)
                        il = new byte[0];
                    if (il.LongLength != seg.Length)
                        return Modified;
                    byte[] ilHash = Sha256.ComputeHash(il);
                    if (ilHash.Length != seg.Digest.Length)
                        return Modified;
                    int diff = 0;
                    for (int j = 0; j < ilHash.Length; j++)
                        diff |= ilHash[j] ^ seg.Digest[j];
                    if (diff != 0)
                        return Modified;
                }
                else if (seg.Kind == "PEImage")
                {
                    byte[] peDigest = ComputePeImageDigest(assembly, seg);
                    if (peDigest == null || peDigest.Length != seg.Digest.Length)
                        return Modified;
                    int diff = 0;
                    for (int j = 0; j < peDigest.Length; j++)
                        diff |= peDigest[j] ^ seg.Digest[j];
                    if (diff != 0)
                        return Modified;
                }
                else
                {
                    return Modified;
                }
            }

            verified = true;
            return Valid;
        }

        internal static byte[] GetDerivedKey()
        {
            var key = new byte[16];
            EnsureManifest();
            if (!manifestValid || fusionKey == null)
                return key;
            try
            {
                WarmupIntegrityChecks();
            }
            catch
            {
            }
            Array.Copy(fusionKey, 0, key, 0, 16);
            return key;
        }

        internal static int GetMethodDigestCount()
        {
            return parsed.MethodTokens != null ? parsed.MethodTokens.Length : 0;
        }

        internal static int FindMethodDigestIndex(int token)
        {
            if (parsed.MethodTokens == null)
                return 0;
            for (int i = 0; i < parsed.MethodTokens.Length; i++)
            {
                if (parsed.MethodTokens[i] == token)
                    return i + 1;
            }
            return 0;
        }

        internal static unsafe void CopyMethodDigest(int indexPlusOne, IntPtr dest)
        {
            if (dest == IntPtr.Zero || indexPlusOne <= 0 || parsed.MethodDigests == null)
                return;
            int index = indexPlusOne - 1;
            if (index >= parsed.MethodDigests.Length)
                return;
            byte[] digest = parsed.MethodDigests[index];
            if (digest == null)
                return;
            byte* d = (byte*)dest;
            int n = digest.Length < 32 ? digest.Length : 32;
            for (int i = 0; i < n; i++)
                d[i] = digest[i];
            for (int i = n; i < 32; i++)
                d[i] = 0;
        }

        internal static unsafe void ComputeMethodHash(IntPtr data, int length, IntPtr dest)
        {
            if (dest == IntPtr.Zero)
                return;
            byte* d = (byte*)dest;
            for (int i = 0; i < 32; i++)
                d[i] = 0;
            if (length < 0 || (data == IntPtr.Zero && length > 0))
                return;
            Sha256.ComputeHashPointer(data, length, d);
        }

        internal static unsafe void WarmupIntegrityChecks()
        {
            var digest = new byte[32];
            fixed (byte* p = digest)
            {
                GetMethodDigestCount();
                FindMethodDigestIndex(0);
                CopyMethodDigest(0, IntPtr.Zero);
                ComputeMethodHash(IntPtr.Zero, 0, (IntPtr)p);
            }
        }

        internal static void Enforce(int status)
        {
            enforceRan = true;
            if (status == Valid && verified)
                return;
            if (status == Valid)
                status = InvalidSignature;
            int reaction = Mutation.KeyI9;
            switch (reaction)
            {
                case 0:
                    Environment.FailFast("[ConfuserEx Integrity] Verification failed: " + status.ToString());
                    break;
                case 1:
                    Environment.Exit(1);
                    break;
                case 2:
                    corrupted = true;
                    manifestValid = false;
                    fusionKey = null;
                    manifestRaw = null;
                    parsed = default(ParsedManifest);
                    break;
                default:
                    throw new InvalidOperationException(
                        "[ConfuserEx Integrity] Verification failed: " + status.ToString());
            }
        }

        static byte[] ComputePeImageDigest(Assembly assembly, SegmentInfo segment)
        {
            try
            {
                string location = assembly.Location;
                if (string.IsNullOrEmpty(location) || !File.Exists(location))
                    return null;
                byte[] file = File.ReadAllBytes(location);
                if (file.LongLength != segment.Length || manifestRaw == null)
                    return null;
                int offset = IndexOf(file, manifestRaw);
                if (offset < 0)
                    return null;
                var copy = (byte[])file.Clone();
                Array.Clear(copy, offset, manifestRaw.Length);
                long excludeOffset;
                int excludeSize;
                if (TryParsePeExclude(segment.Name, out excludeOffset, out excludeSize) &&
                    excludeSize > 0 && excludeOffset >= 0 && excludeOffset + excludeSize <= copy.Length)
                    Array.Clear(copy, (int)excludeOffset, excludeSize);
                ZeroPeMutableFields(copy);
                return Sha256.ComputeHash(copy);
            }
            catch
            {
                return null;
            }
        }

        static bool TryParsePeExclude(string name, out long offset, out int size)
        {
            offset = 0;
            size = 0;
            if (string.IsNullOrEmpty(name) || name.Length != 24 || !name.StartsWith("module:"))
                return false;
            string offHex = name.Substring(7, 8);
            string sizeHex = name.Substring(16, 8);
            uint offValue, sizeValue;
            if (!TryParseHexUInt(offHex, out offValue) || !TryParseHexUInt(sizeHex, out sizeValue))
                return false;
            offset = offValue;
            size = (int)sizeValue;
            return true;
        }

        static bool TryParseHexUInt(string s, out uint value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s) || s.Length > 8)
                return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                uint digit;
                if (c >= '0' && c <= '9') digit = (uint)(c - '0');
                else if (c >= 'a' && c <= 'f') digit = (uint)(c - 'a' + 10);
                else if (c >= 'A' && c <= 'F') digit = (uint)(c - 'A' + 10);
                else return false;
                value = (value << 4) | digit;
            }
            return true;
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

        static void ZeroPeMutableFields(byte[] image)
        {
            try
            {
                if (image == null || image.Length < 0x40)
                    return;
                int pe = ReadInt32LE(image, 0x3c);
                if (pe <= 0 || pe + 24 >= image.Length || ReadUInt32LE(image, pe) != 0x00004550)
                    return;

                if (pe + 12 <= image.Length)
                    Array.Clear(image, pe + 8, 4);
                uint checksum = (uint)(pe + 24 + 64);
                if (checksum + 4 <= image.Length)
                    Array.Clear(image, (int)checksum, 4);

                int optSize = ReadUInt16LE(image, pe + 20);
                int opt = pe + 24;
                if (opt + 2 > image.Length)
                    return;
                ushort magic = ReadUInt16LE(image, opt);
                int dataDir = opt + (magic == 0x20b ? 112 : 96);
                int cliDir = dataDir + 14 * 8;
                if (cliDir + 8 > image.Length)
                    return;
                uint cliRva = ReadUInt32LE(image, cliDir);
                uint cliSize = ReadUInt32LE(image, cliDir + 4);
                if (cliRva == 0 || cliSize < 40)
                    return;
                int cliOffset = RvaToFileOffset(image, pe, optSize, cliRva);
                if (cliOffset < 0 || cliOffset + 40 > image.Length)
                    return;
                uint snRva = ReadUInt32LE(image, cliOffset + 32);
                uint snSize = ReadUInt32LE(image, cliOffset + 36);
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
            int sections = ReadUInt16LE(image, pe + 6);
            int sectionTable = pe + 24 + optSize;
            for (int i = 0; i < sections; i++)
            {
                int off = sectionTable + i * 40;
                if (off + 40 > image.Length)
                    break;
                uint virtualSize = ReadUInt32LE(image, off + 8);
                uint virtualAddress = ReadUInt32LE(image, off + 12);
                uint rawSize = ReadUInt32LE(image, off + 16);
                uint rawPtr = ReadUInt32LE(image, off + 20);
                uint size = virtualSize > rawSize ? virtualSize : rawSize;
                if (rva >= virtualAddress && rva < virtualAddress + size)
                    return (int)(rawPtr + (rva - virtualAddress));
            }
            return -1;
        }

        // ── Parsing ──────────────────────────────────────────────

        static bool TryParse(byte[] data, out ParsedManifest result)
        {
            result = default(ParsedManifest);
            try
            {
                int pos = 0;
                if (pos + 4 > data.Length || ReadInt32LE(data, pos) != 0x49584543) return false;
                pos += 4;
                if (pos + 4 > data.Length || ReadInt32LE(data, pos) != 2) return false;
                pos += 4;

                if (!SkipLengthString(data, ref pos)) return false;
                if (!SkipLengthString(data, ref pos)) return false;

                if (pos + 4 > data.Length) return false;
                int segCount = ReadInt32LE(data, pos);
                pos += 4;
                if (segCount < 0 || segCount > 200000) return false;

                var segments = new SegmentInfo[segCount];
                int methodCount = 0;
                for (int i = 0; i < segCount; i++)
                {
                    if (pos + 4 > data.Length) return false;
                    pos += 4; // id
                    string kind;
                    if (!ReadLengthString(data, ref pos, out kind)) return false;
                    string name;
                    if (!ReadLengthString(data, ref pos, out name)) return false;
                    if (pos + 8 > data.Length) return false;
                    long length = ReadInt64LE(data, pos);
                    pos += 8;
                    if (length < 0 || length > int.MaxValue) return false;
                    if (pos + 4 > data.Length) return false;
                    int digestLen = ReadInt32LE(data, pos);
                    pos += 4;
                    if (digestLen < 0 || digestLen > 512) return false;
                    if (pos + digestLen > data.Length) return false;
                    var digest = new byte[digestLen];
                    Array.Copy(data, pos, digest, 0, digestLen);
                    pos += digestLen;
                    segments[i] = new SegmentInfo { Kind = kind, Name = name, Length = length, Digest = digest };
                    if (kind == "MethodBody")
                        methodCount++;
                }

                if (pos + 4 > data.Length) return false;
                int seedLen = ReadInt32LE(data, pos);
                pos += 4;
                if (seedLen < 0 || seedLen > 256 || pos + seedLen > data.Length) return false;
                var fusionSeed = new byte[seedLen];
                Array.Copy(data, pos, fusionSeed, 0, seedLen);
                pos += seedLen;

                string sigAlgo;
                if (!ReadLengthString(data, ref pos, out sigAlgo)) return false;

                var tokens = new int[methodCount];
                var lengths = new int[methodCount];
                var digests = new byte[methodCount][];
                int mi = 0;
                for (int i = 0; i < segCount; i++)
                {
                    if (segments[i].Kind != "MethodBody")
                        continue;
                    tokens[mi] = ParseHex(segments[i].Name);
                    lengths[mi] = (int)segments[i].Length;
                    digests[mi] = segments[i].Digest;
                    mi++;
                }

                result.Segments = segments;
                result.FusionSeed = fusionSeed;
                result.MethodTokens = tokens;
                result.MethodLengths = lengths;
                result.MethodDigests = digests;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool ExtractSignedParts(byte[] data, out byte[] payload, out byte[] signature)
        {
            payload = null;
            signature = null;
            try
            {
                int pos = 0;
                if (pos + 8 > data.Length) return false;
                if (ReadInt32LE(data, pos) != 0x49584543) return false;
                pos += 4;
                if (ReadInt32LE(data, pos) != 2) return false;
                pos += 4;

                if (!SkipLengthString(data, ref pos)) return false;
                if (!SkipLengthString(data, ref pos)) return false;

                if (pos + 4 > data.Length) return false;
                int segCount = ReadInt32LE(data, pos);
                pos += 4;
                if (segCount < 0 || segCount > 200000) return false;
                for (int i = 0; i < segCount; i++)
                {
                    if (pos + 4 > data.Length) return false;
                    pos += 4;
                    if (!SkipLengthString(data, ref pos)) return false;
                    if (!SkipLengthString(data, ref pos)) return false;
                    if (pos + 8 > data.Length) return false;
                    pos += 8;
                    if (pos + 4 > data.Length) return false;
                    int digestLen = ReadInt32LE(data, pos);
                    pos += 4;
                    if (digestLen < 0 || digestLen > 512 || pos + digestLen > data.Length) return false;
                    pos += digestLen;
                }

                if (pos + 4 > data.Length) return false;
                int seedLen = ReadInt32LE(data, pos);
                pos += 4;
                if (seedLen < 0 || seedLen > 256 || pos + seedLen > data.Length) return false;
                pos += seedLen;
                if (!SkipLengthString(data, ref pos)) return false;

                payload = new byte[pos];
                Array.Copy(data, 0, payload, 0, pos);

                if (pos + 4 > data.Length) return false;
                int sigLen = ReadInt32LE(data, pos);
                pos += 4;
                if (sigLen < 0 || sigLen > 16384 || pos + sigLen > data.Length) return false;
                signature = new byte[sigLen];
                Array.Copy(data, pos, signature, 0, sigLen);
                return true;
            }
            catch
            {
                return false;
            }
        }

        static byte[] LoadResource(Assembly asm, string name)
        {
            try
            {
                using (var stream = asm.GetManifestResourceStream(name))
                {
                    if (stream == null) return null;
                    var ms = new MemoryStream();
                    var buf = new byte[4096];
                    int read;
                    while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                        ms.Write(buf, 0, read);
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }

        static bool ReadLengthString(byte[] data, ref int pos, out string result)
        {
            result = null;
            if (pos + 4 > data.Length) return false;
            int len = ReadInt32LE(data, pos);
            pos += 4;
            if (len < 0 || len > 65536 || pos + len > data.Length) return false;
            result = Encoding.UTF8.GetString(data, pos, len);
            pos += len;
            return true;
        }

        static bool SkipLengthString(byte[] data, ref int pos)
        {
            if (pos + 4 > data.Length) return false;
            int len = ReadInt32LE(data, pos);
            pos += 4;
            if (len < 0 || len > 65536 || pos + len > data.Length) return false;
            pos += len;
            return true;
        }

        static string ReadKeyString(int a, int b, int c, int d)
        {
            var buf = new byte[16];
            WriteInt(buf, 0, a); WriteInt(buf, 4, b);
            WriteInt(buf, 8, c); WriteInt(buf, 12, d);
            int len = 0;
            while (len < 16 && buf[len] != 0) len++;
            return Encoding.UTF8.GetString(buf, 0, len);
        }

        static void WriteInt(byte[] buf, int off, int v)
        {
            buf[off] = (byte)(v & 0xff);
            buf[off + 1] = (byte)((v >> 8) & 0xff);
            buf[off + 2] = (byte)((v >> 16) & 0xff);
            buf[off + 3] = (byte)((v >> 24) & 0xff);
        }

        static ushort ReadUInt16LE(byte[] data, int pos)
        {
            return (ushort)(data[pos] | (data[pos + 1] << 8));
        }

        static int ReadInt32LE(byte[] data, int pos)
        {
            return data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16) | (data[pos + 3] << 24);
        }

        static uint ReadUInt32LE(byte[] data, int pos)
        {
            return (uint)(data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16) | (data[pos + 3] << 24));
        }

        static long ReadInt64LE(byte[] data, int pos)
        {
            return (long)data[pos] | ((long)data[pos + 1] << 8) |
                   ((long)data[pos + 2] << 16) | ((long)data[pos + 3] << 24) |
                   ((long)data[pos + 4] << 32) | ((long)data[pos + 5] << 40) |
                   ((long)data[pos + 6] << 48) | ((long)data[pos + 7] << 56);
        }

        static int ParseHex(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int value = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                int digit;
                if (c >= '0' && c <= '9') digit = c - '0';
                else if (c >= 'a' && c <= 'f') digit = c - 'a' + 10;
                else if (c >= 'A' && c <= 'F') digit = c - 'A' + 10;
                else return 0;
                value = (value << 4) | digit;
            }
            return value;
        }

        // ── SHA-256 ─────────────────────────────────────────────────

        static class Sha256
        {
            static readonly uint[] K;

            static Sha256()
            {
                K = new uint[64];
                K[0] = 0x428a2f98; K[1] = 0x71374491; K[2] = 0xb5c0fbcf; K[3] = 0xe9b5dba5;
                K[4] = 0x3956c25b; K[5] = 0x59f111f1; K[6] = 0x923f82a4; K[7] = 0xab1c5ed5;
                K[8] = 0xd807aa98; K[9] = 0x12835b01; K[10] = 0x243185be; K[11] = 0x550c7dc3;
                K[12] = 0x72be5d74; K[13] = 0x80deb1fe; K[14] = 0x9bdc06a7; K[15] = 0xc19bf174;
                K[16] = 0xe49b69c1; K[17] = 0xefbe4786; K[18] = 0x0fc19dc6; K[19] = 0x240ca1cc;
                K[20] = 0x2de92c6f; K[21] = 0x4a7484aa; K[22] = 0x5cb0a9dc; K[23] = 0x76f988da;
                K[24] = 0x983e5152; K[25] = 0xa831c66d; K[26] = 0xb00327c8; K[27] = 0xbf597fc7;
                K[28] = 0xc6e00bf3; K[29] = 0xd5a79147; K[30] = 0x06ca6351; K[31] = 0x14292967;
                K[32] = 0x27b70a85; K[33] = 0x2e1b2138; K[34] = 0x4d2c6dfc; K[35] = 0x53380d13;
                K[36] = 0x650a7354; K[37] = 0x766a0abb; K[38] = 0x81c2c92e; K[39] = 0x92722c85;
                K[40] = 0xa2bfe8a1; K[41] = 0xa81a664b; K[42] = 0xc24b8b70; K[43] = 0xc76c51a3;
                K[44] = 0xd192e819; K[45] = 0xd6990624; K[46] = 0xf40e3585; K[47] = 0x106aa070;
                K[48] = 0x19a4c116; K[49] = 0x1e376c08; K[50] = 0x2748774c; K[51] = 0x34b0bcb5;
                K[52] = 0x391c0cb3; K[53] = 0x4ed8aa4a; K[54] = 0x5b9cca4f; K[55] = 0x682e6ff3;
                K[56] = 0x748f82ee; K[57] = 0x78a5636f; K[58] = 0x84c87814; K[59] = 0x8cc70208;
                K[60] = 0x90befffa; K[61] = 0xa4506ceb; K[62] = 0xbef9a3f7; K[63] = 0xc67178f2;
            }

            public static byte[] ComputeHash(byte[] data)
            {
                var h = new uint[8];
                h[0] = 0x6a09e667; h[1] = 0xbb67ae85; h[2] = 0x3c6ef372; h[3] = 0xa54ff53a;
                h[4] = 0x510e527f; h[5] = 0x9b05688c; h[6] = 0x1f83d9ab; h[7] = 0x5be0cd19;
                long bitLen = (long)data.Length * 8;
                int padLen = 64 - ((data.Length + 8 + 1) % 64);
                if (padLen == 64) padLen = 0;
                int totalLen = data.Length + 1 + padLen + 8;
                var padded = new byte[totalLen];
                Array.Copy(data, padded, data.Length);
                padded[data.Length] = 0x80;
                for (int i = 0; i < 8; i++)
                    padded[totalLen - 1 - i] = (byte)((bitLen >> (i * 8)) & 0xff);

                for (int chunk = 0; chunk < totalLen; chunk += 64)
                {
                    var w = new uint[64];
                    for (int i = 0; i < 16; i++)
                    {
                        int off = chunk + i * 4;
                        w[i] = ((uint)padded[off] << 24) | ((uint)padded[off + 1] << 16) | ((uint)padded[off + 2] << 8) | padded[off + 3];
                    }
                    Compress(h, w);
                }
                var result = new byte[32];
                for (int i = 0; i < 8; i++)
                {
                    result[i * 4] = (byte)((h[i] >> 24) & 0xff);
                    result[i * 4 + 1] = (byte)((h[i] >> 16) & 0xff);
                    result[i * 4 + 2] = (byte)((h[i] >> 8) & 0xff);
                    result[i * 4 + 3] = (byte)(h[i] & 0xff);
                }
                return result;
            }

            static void Compress(uint[] h, uint[] w)
            {
                for (int i = 16; i < 64; i++)
                {
                    uint s0 = RR(w[i - 15], 7) ^ RR(w[i - 15], 18) ^ (w[i - 15] >> 3);
                    uint s1 = RR(w[i - 2], 17) ^ RR(w[i - 2], 19) ^ (w[i - 2] >> 10);
                    w[i] = w[i - 16] + s0 + w[i - 7] + s1;
                }
                uint a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
                for (int i = 0; i < 64; i++)
                {
                    uint S1 = RR(e, 6) ^ RR(e, 11) ^ RR(e, 25);
                    uint ch = (e & f) ^ ((~e) & g);
                    uint t1 = hh + S1 + ch + K[i] + w[i];
                    uint S0 = RR(a, 2) ^ RR(a, 13) ^ RR(a, 22);
                    uint maj = (a & b) ^ (a & c) ^ (b & c);
                    uint t2 = S0 + maj;
                    hh = g; g = f; f = e; e = d + t1;
                    d = c; c = b; b = a; a = t1 + t2;
                }
                h[0] += a; h[1] += b; h[2] += c; h[3] += d;
                h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
            }

            public static unsafe void ComputeHashPointer(IntPtr data, int length, byte* dest)
            {
                byte* ptr = (byte*)data;
                uint* h = stackalloc uint[8];
                byte* block = stackalloc byte[64];
                h[0] = 0x6a09e667; h[1] = 0xbb67ae85; h[2] = 0x3c6ef372; h[3] = 0xa54ff53a;
                h[4] = 0x510e527f; h[5] = 0x9b05688c; h[6] = 0x1f83d9ab; h[7] = 0x5be0cd19;

                uint* w = stackalloc uint[64];
                int offset = 0;
                while (length - offset >= 64)
                {
                    for (int i = 0; i < 16; i++)
                    {
                        int p = offset + i * 4;
                        w[i] = ((uint)ptr[p] << 24) | ((uint)ptr[p + 1] << 16) | ((uint)ptr[p + 2] << 8) | ptr[p + 3];
                    }
                    CompressPointer(h, w);
                    offset += 64;
                }

                int remaining = length - offset;
                for (int i = 0; i < 64; i++)
                    block[i] = 0;
                for (int i = 0; i < remaining; i++)
                    block[i] = ptr[offset + i];
                block[remaining] = 0x80;
                if (remaining >= 56)
                {
                    for (int i = 0; i < 16; i++)
                        w[i] = ((uint)block[i * 4] << 24) | ((uint)block[i * 4 + 1] << 16) | ((uint)block[i * 4 + 2] << 8) | block[i * 4 + 3];
                    CompressPointer(h, w);
                    for (int i = 0; i < 64; i++)
                        block[i] = 0;
                }
                long bitLen = (long)length * 8;
                for (int i = 0; i < 8; i++)
                    block[63 - i] = (byte)((bitLen >> (i * 8)) & 0xff);
                for (int i = 0; i < 16; i++)
                    w[i] = ((uint)block[i * 4] << 24) | ((uint)block[i * 4 + 1] << 16) | ((uint)block[i * 4 + 2] << 8) | block[i * 4 + 3];
                CompressPointer(h, w);

                for (int i = 0; i < 8; i++)
                {
                    uint hv = h[i];
                    int o = i * 4;
                    dest[o] = (byte)((hv >> 24) & 0xff);
                    dest[o + 1] = (byte)((hv >> 16) & 0xff);
                    dest[o + 2] = (byte)((hv >> 8) & 0xff);
                    dest[o + 3] = (byte)(hv & 0xff);
                }
            }

            static unsafe void CompressPointer(uint* h, uint* w)
            {
                for (int i = 16; i < 64; i++)
                {
                    uint s0 = RR(w[i - 15], 7) ^ RR(w[i - 15], 18) ^ (w[i - 15] >> 3);
                    uint s1 = RR(w[i - 2], 17) ^ RR(w[i - 2], 19) ^ (w[i - 2] >> 10);
                    w[i] = w[i - 16] + s0 + w[i - 7] + s1;
                }
                uint a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
                for (int i = 0; i < 64; i++)
                {
                    uint S1 = RR(e, 6) ^ RR(e, 11) ^ RR(e, 25);
                    uint ch = (e & f) ^ ((~e) & g);
                    uint t1 = hh + S1 + ch + K[i] + w[i];
                    uint S0 = RR(a, 2) ^ RR(a, 13) ^ RR(a, 22);
                    uint maj = (a & b) ^ (a & c) ^ (b & c);
                    uint t2 = S0 + maj;
                    hh = g; g = f; f = e; e = d + t1;
                    d = c; c = b; b = a; a = t1 + t2;
                }
                h[0] += a; h[1] += b; h[2] += c; h[3] += d;
                h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
            }

            static uint RR(uint v, int n) { return (v >> n) | (v << (32 - n)); }
        }
    }
}
