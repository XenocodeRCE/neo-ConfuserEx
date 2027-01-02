using System;
using System.Text;

namespace Confuser.Runtime {
	internal static class ConstantInline {
		public static string DecodeString(uint[] words, int length, int seed) {
			byte[] bytes = new byte[length];
			uint state = (uint)seed;
			int o = 0;
			for (int i = 0; i < words.Length; i++) {
				state ^= state << 13;
				state ^= state >> 17;
				state ^= state << 5;
				uint w = words[i] ^ state;
				for (int j = 0; j < 4 && o < length; j++)
					bytes[o++] = (byte)(w >> (j * 8));
			}
			return string.Intern(Encoding.UTF8.GetString(bytes));
		}
	}
}
