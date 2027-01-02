using System;
using System.IO;
using dnlib.DotNet;
using dnlib.PE;

namespace Confuser.Core {
	/// <summary>
	///     Describes whether an input file can be processed by ConfuserEx.
	/// </summary>
	public enum InputImageKind {
		/// <summary>The input is a managed IL assembly.</summary>
		Managed,
		/// <summary>The input is a .NET single-file bundle.</summary>
		SingleFileBundle,
		/// <summary>The input is a native image or a NativeAOT executable (no CLI metadata).</summary>
		NativeAotOrNative,
		/// <summary>The input is not a valid PE image.</summary>
		InvalidPe,
		/// <summary>The input file does not exist.</summary>
		Missing
	}

	/// <summary>
	///     Validates input modules against modern .NET deployment formats and reports
	///     format-specific compatibility information.
	/// </summary>
	public static class TargetGuard {
		// Bundle header marker written by the .NET single-file host (apphost).
		static readonly byte[] SingleFileBundleMarker = {
			0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38,
			0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
			0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18,
			0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae
		};

		/// <summary>
		///     Resolves the path of a project module relative to the project base directory.
		/// </summary>
		/// <param name="modulePath">The module path from the project file.</param>
		/// <param name="baseDirectory">The project base directory.</param>
		/// <returns>The combined module path.</returns>
		public static string GetInputPath(string modulePath, string baseDirectory) {
			if (string.IsNullOrEmpty(modulePath))
				return modulePath;
			if (string.IsNullOrEmpty(baseDirectory))
				return modulePath;
			return Path.Combine(baseDirectory, modulePath);
		}

		/// <summary>
		///     Classifies an input file without loading it with dnlib.
		/// </summary>
		/// <param name="path">The input file path.</param>
		/// <returns>The detected input image kind.</returns>
		public static InputImageKind InspectInputFile(string path) {
			if (string.IsNullOrEmpty(path) || !File.Exists(path))
				return InputImageKind.Missing;

			try {
				using (var pe = new PEImage(path)) {
					var clrHeader = pe.ImageNTHeaders.OptionalHeader.DataDirectories[14];
					if (clrHeader.VirtualAddress != 0 && clrHeader.Size != 0)
						return InputImageKind.Managed;
				}
			}
			catch (BadImageFormatException) {
				return HasSingleFileBundleMarker(path) ? InputImageKind.SingleFileBundle : InputImageKind.InvalidPe;
			}

			return HasSingleFileBundleMarker(path) ? InputImageKind.SingleFileBundle : InputImageKind.NativeAotOrNative;
		}

		/// <summary>
		///     Validates an input file and logs a clear error before throwing when the input
		///     format is not supported (single-file bundle, NativeAOT/native image or invalid PE).
		/// </summary>
		/// <param name="path">The input file path.</param>
		/// <param name="logger">The logger used to report unsupported inputs.</param>
		/// <exception cref="ConfuserException">The input format cannot be protected.</exception>
		public static void EnsureSupportedInput(string path, ILogger logger) {
			InputImageKind kind = InspectInputFile(path);
			switch (kind) {
				case InputImageKind.Managed:
				case InputImageKind.Missing:
					return;
				case InputImageKind.SingleFileBundle:
					logger.ErrorFormat(
						"Input '{0}' is a .NET single-file bundle. ConfuserEx can only protect individual managed IL assemblies " +
						"(.dll/.exe). Publish without PublishSingleFile=true, or protect the managed assemblies before bundling.",
						path);
					break;
				case InputImageKind.NativeAotOrNative:
					logger.ErrorFormat(
						"Input '{0}' is a native image or a NativeAOT executable (no CLI metadata). ConfuserEx requires a managed " +
						"IL assembly; NativeAOT is not supported.",
						path);
					break;
				default:
					logger.ErrorFormat("Input '{0}' is not a valid PE/.NET assembly.", path);
					break;
			}
			throw new ConfuserException(null);
		}

		/// <summary>
		///     Returns whether the module contains a ReadyToRun managed native header.
		/// </summary>
		/// <param name="module">The module to inspect.</param>
		/// <returns><c>true</c> when the module is a ReadyToRun image.</returns>
		public static bool IsReadyToRun(ModuleDef module) {
			var moduleDefMD = module as ModuleDefMD;
			if (moduleDefMD == null || moduleDefMD.Metadata == null)
				return false;
			try {
				var header = moduleDefMD.Metadata.ImageCor20Header.ManagedNativeHeader;
				if (header.VirtualAddress == 0 || header.Size < 4)
					return false;
				var pe = moduleDefMD.Metadata.PEImage;
				if ((uint)pe.ToFileOffset(header.VirtualAddress) == 0)
					return false;
				var reader = pe.CreateReader(header.VirtualAddress, 4);
				return reader.Length == 4 && reader.ReadUInt32() == 0x00525452;
			}
			catch {
				return false;
			}
		}

		/// <summary>
		///     Logs format-specific warnings for a loaded module (ReadyToRun, mixed-mode).
		/// </summary>
		/// <param name="module">The loaded module.</param>
		/// <param name="logger">The logger used to report compatibility information.</param>
		public static void LogModuleGuards(ModuleDefMD module, ILogger logger) {
			if (module == null)
				return;
			if (IsReadyToRun(module)) {
				logger.WarnFormat(
					"[{0}] ReadyToRun image detected: native R2R code will be discarded and the output will be IL-only. " +
					"Rebuild with PublishReadyToRun=false when possible.",
					module.Name);
			}
			else if (!module.IsILOnly && module.VTableFixups == null) {
				logger.WarnFormat(
					"[{0}] Mixed-mode module detected: native code is preserved, IL protections apply to managed code only.",
					module.Name);
			}
		}

		/// <summary>
		///     Converts a ReadyToRun module to an IL-only module so it is written with the
		///     standard managed writer instead of preserving an invalid native header.
		/// </summary>
		/// <param name="module">The module to prepare.</param>
		/// <returns><c>true</c> when the module was a ReadyToRun image.</returns>
		public static bool StripReadyToRun(ModuleDefMD module) {
			if (!IsReadyToRun(module))
				return false;
			module.IsILOnly = true;
			return true;
		}

		static bool HasSingleFileBundleMarker(string path) {
			try {
				using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
					int markerLength = SingleFileBundleMarker.Length;
					byte[] buffer = new byte[64 * 1024 + markerLength];
					int carry = 0;
					while (true) {
						int read = stream.Read(buffer, carry, buffer.Length - carry);
						if (read <= 0)
							return false;
						int total = carry + read;
						int limit = total - markerLength;
						for (int i = 0; i <= limit; i++) {
							int j = 0;
							while (j < markerLength && buffer[i + j] == SingleFileBundleMarker[j])
								j++;
							if (j == markerLength)
								return true;
						}
						int keep = Math.Min(markerLength - 1, total);
						Buffer.BlockCopy(buffer, total - keep, buffer, 0, keep);
						carry = keep;
					}
				}
			}
			catch {
				return false;
			}
		}
	}
}
