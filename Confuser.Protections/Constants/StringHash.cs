namespace Confuser.Protections.Constants {
	internal static class StringHash {
		public static ulong Compute(string s, ulong seed) {
			unchecked {
				ulong h = seed ^ 0x9E3779B97F4A7C15UL;
				int len = s.Length;
				h ^= (ulong)(uint)len * 0xC2B2AE3D27D4EB4FUL;
				int i = 0;
				while (i + 1 < len) {
					uint k = (uint)s[i] | ((uint)s[i + 1] << 16);
					h ^= (ulong)k * 0x9E3779B97F4A7C15UL;
					h = (h << 27) | (h >> 37);
					h = h * 5UL + 0x52DCE729UL;
					i += 2;
				}
				if (i < len) {
					h ^= (ulong)(uint)s[i] * 0xBF58476D1CE4E5B9UL;
					h = (h << 27) | (h >> 37);
					h = h * 5UL + 0x52DCE729UL;
				}
				h ^= h >> 33;
				h *= 0xFF51AFD7ED558CCDUL;
				h ^= h >> 33;
				h *= 0xC4CEB9FE1A85EC53UL;
				h ^= h >> 33;
				return h;
			}
		}
	}
}
