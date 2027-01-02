using System;
using System.Text;

namespace Confuser.Runtime {
	internal static class ConstantLazy {
		static uint[] b;
		static byte[][] cache;

		static void Initialize() {
			b = Mutation.Placeholder(new uint[Mutation.KeyI0]);
			cache = new byte[Mutation.KeyI1][];
		}

		static byte[] LoadChunk(uint index) {
			byte[] c = cache[index];
			if (c != null)
				return c;

			int pos = 0;
			for (int i = 0; i <= (int)index; i++) {
				uint compressedBytes = b[pos];
				uint keySeed = b[pos + 1];
				uint dataWords = b[pos + 2];
				pos += 3;

				if (i == (int)index) {
					if (dataWords == 0) {
						c = new byte[0];
						cache[index] = c;
						return c;
					}

					uint[] w = new uint[16];
					uint[] k = new uint[16];
					uint n = keySeed;
					for (int j = 0; j < 16; j++) {
						n ^= n >> 12;
						n ^= n << 25;
						n ^= n >> 27;
						k[j] = n;
					}

					int wordCount = (int)dataWords;
					byte[] o = new byte[wordCount * 4];
					int s = 0, d = 0;
					while (s < wordCount) {
						for (int j = 0; j < 16; j++)
							w[j] = b[pos + s + j];
						Mutation.Crypt(w, k);
						for (int j = 0; j < 16; j++) {
							uint e = w[j];
							o[d++] = (byte)e;
							o[d++] = (byte)(e >> 8);
							o[d++] = (byte)(e >> 16);
							o[d++] = (byte)(e >> 24);
							k[j] ^= e;
						}
						s += 16;
					}

					byte[] compressed = new byte[(int)compressedBytes];
					Buffer.BlockCopy(o, 0, compressed, 0, (int)compressedBytes);
					c = Lzma.Decompress(compressed);
					cache[index] = c;
					return c;
				}

				pos += (int)dataWords;
			}

			return new byte[0];
		}

		static T Get<T>(uint id) {
			id = (uint)Mutation.Placeholder((int)id);
			uint t = id >> 30;
			uint chunk = (id >> 26) & 0xF;
			int p = (int)(id & 0x3FFFFFF) << 2;

			byte[] c = LoadChunk(chunk);
			T ret = default(T);

			if (t == Mutation.KeyI0) {
				int l = c[p] | (c[p + 1] << 8) | (c[p + 2] << 16) | (c[p + 3] << 24);
				ret = (T)(object)string.Intern(Encoding.UTF8.GetString(c, p + 4, l));
			}
			else if (t == Mutation.KeyI1) {
				var v = new T[1];
				Buffer.BlockCopy(c, p, v, 0, Mutation.Value<int>());
				ret = v[0];
			}
			else if (t == Mutation.KeyI2) {
				int s = c[p] | (c[p + 1] << 8) | (c[p + 2] << 16) | (c[p + 3] << 24);
				int l = c[p + 4] | (c[p + 5] << 8) | (c[p + 6] << 16) | (c[p + 7] << 24);
				Array v = Array.CreateInstance(typeof(T).GetElementType(), l);
				Buffer.BlockCopy(c, p + 8, v, 0, s - 4);
				ret = (T)(object)v;
			}

			return ret;
		}
	}
}
