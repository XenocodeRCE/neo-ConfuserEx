using System;
using System.Text;
using dnlib.DotNet;

namespace Confuser.Core {
	/// <summary>
	///     Family of target frameworks a module can be built for.
	/// </summary>
	public enum TargetFrameworkKind {
		/// <summary>The framework could not be determined.</summary>
		Unknown = 0,
		/// <summary>.NET Framework.</summary>
		NetFramework,
		/// <summary>.NET Core / .NET 5+.</summary>
		NetCoreApp,
		/// <summary>.NET Standard.</summary>
		NetStandard
	}

	/// <summary>
	///     Describes the target framework of a module. The value is parsed from the
	///     <c>TargetFrameworkAttribute</c> when present, otherwise inferred from the
	///     module metadata.
	/// </summary>
	public sealed class TargetFrameworkInfo {
		/// <summary>
		///     Full name of the attribute carrying the target framework moniker.
		/// </summary>
		public const string AttributeTypeName = "System.Runtime.Versioning.TargetFrameworkAttribute";

		/// <summary>
		///     Target framework family.
		/// </summary>
		public TargetFrameworkKind Kind { get; private set; }

		/// <summary>
		///     Target framework version, or <c>null</c> when it could not be determined.
		/// </summary>
		public Version Version { get; private set; }

		/// <summary>
		///     Framework identifier (e.g. <c>.NETCoreApp</c>).
		/// </summary>
		public string Identifier { get; private set; }

		/// <summary>
		///     Raw attribute value (e.g. <c>.NETCoreApp,Version=v8.0</c>), if available.
		/// </summary>
		public string RawName { get; private set; }

		/// <summary>
		///     True for .NET Core/.NET 5+ modules (CoreCLR based runtimes).
		/// </summary>
		public bool IsModernDotNet {
			get { return Kind == TargetFrameworkKind.NetCoreApp; }
		}

		/// <summary>
		///     True for .NET Framework modules.
		/// </summary>
		public bool IsNetFramework {
			get { return Kind == TargetFrameworkKind.NetFramework; }
		}

		/// <summary>
		///     True for .NET Standard modules.
		/// </summary>
		public bool IsNetStandard {
			get { return Kind == TargetFrameworkKind.NetStandard; }
		}

		/// <summary>
		///     Human readable framework name.
		/// </summary>
		public string DisplayName {
			get {
				switch (Kind) {
					case TargetFrameworkKind.NetFramework:
						return Version == null ? ".NET Framework" : ".NET Framework " + Version;
					case TargetFrameworkKind.NetCoreApp:
						return Version == null ? ".NET" : ".NET " + Version;
					case TargetFrameworkKind.NetStandard:
						return Version == null ? ".NET Standard" : ".NET Standard " + Version;
					default:
						return "Unknown";
				}
			}
		}

		TargetFrameworkInfo(TargetFrameworkKind kind, Version version, string identifier, string rawName) {
			Kind = kind;
			Version = version;
			Identifier = identifier;
			RawName = rawName;
		}

		/// <summary>
		///     A sentinel instance used when the framework cannot be determined.
		/// </summary>
		public static readonly TargetFrameworkInfo Unknown =
			new TargetFrameworkInfo(TargetFrameworkKind.Unknown, null, null, null);

		/// <summary>
		///     Detects the target framework for <paramref name="module" />.
		/// </summary>
		public static TargetFrameworkInfo FromModule(ModuleDef module) {
			if (module == null)
				return Unknown;

			var assembly = module.Assembly;
			if (assembly != null) {
				var value = FindTargetFrameworkAttributeValue(assembly.CustomAttributes);
				if (!string.IsNullOrEmpty(value)) {
					var parsed = Parse(value);
					if (parsed != null && parsed.Kind != TargetFrameworkKind.Unknown)
						return parsed;
				}
			}

			return InferFromMetadata(module);
		}

		/// <summary>
		///     Detects the target framework using only module metadata, without reading
		///     custom attributes. Safe to call while custom attributes are being loaded.
		/// </summary>
		public static TargetFrameworkInfo FromModuleMetadata(ModuleDef module) {
			if (module == null)
				return Unknown;
			return InferFromMetadata(module);
		}

		/// <summary>
		///     Parses a <c>TargetFrameworkAttribute</c> value such as
		///     <c>.NETCoreApp,Version=v8.0</c>.
		/// </summary>
		public static TargetFrameworkInfo Parse(string value) {
			if (string.IsNullOrEmpty(value))
				return null;

			string identifier = null;
			string versionString = null;
			foreach (var rawPart in value.Split(',')) {
				var part = rawPart.Trim();
				if (part.Length == 0)
					continue;

				int eq = part.IndexOf('=');
				if (eq < 0) {
					if (identifier == null)
						identifier = part;
				}
				else {
					var key = part.Substring(0, eq).Trim();
					var val = part.Substring(eq + 1).Trim();
					if (string.Equals(key, "Version", StringComparison.OrdinalIgnoreCase))
						versionString = val;
				}
			}

			if (identifier == null)
				return null;

			TargetFrameworkKind kind;
			switch (identifier.ToLowerInvariant()) {
				case ".netframework":
					kind = TargetFrameworkKind.NetFramework;
					break;
				case ".netcoreapp":
					kind = TargetFrameworkKind.NetCoreApp;
					break;
				case ".netstandard":
					kind = TargetFrameworkKind.NetStandard;
					break;
				default:
					kind = TargetFrameworkKind.Unknown;
					break;
			}

			Version version = null;
			if (!string.IsNullOrEmpty(versionString)) {
				if (versionString.StartsWith("v", StringComparison.OrdinalIgnoreCase))
					versionString = versionString.Substring(1);
				Version parsed;
				if (Version.TryParse(versionString, out parsed))
					version = parsed;
			}

			return new TargetFrameworkInfo(kind, version, identifier, value);
		}

		static TargetFrameworkInfo InferFromMetadata(ModuleDef module) {
			bool hasCoreLib = false;
			bool hasNetStandard = false;
			bool hasModernFacade = false;
			Version runtimeVersion = null;
			Version netStandardVersion = null;

			foreach (var asmRef in module.GetAssemblyRefs()) {
				var name = asmRef.Name;
				if (name == "System.Private.CoreLib") {
					hasCoreLib = true;
				}
				else if (name == "System.Runtime") {
					var ver = asmRef.Version;
					if (ver != null && IsModernRuntimeVersion(ver))
						runtimeVersion = ToRuntimeFrameworkVersion(ver);
					else if (ver != null && ver.Major == 0 && ver.Minor == 0)
						hasModernFacade = true;
				}
				else if (name == "netstandard") {
					hasNetStandard = true;
					if (asmRef.Version != null)
						netStandardVersion = new Version(asmRef.Version.Major, asmRef.Version.Minor);
				}
			}

			if (runtimeVersion != null || hasCoreLib || hasModernFacade)
				return new TargetFrameworkInfo(TargetFrameworkKind.NetCoreApp, runtimeVersion, ".NETCoreApp", null);
			if (hasNetStandard)
				return new TargetFrameworkInfo(TargetFrameworkKind.NetStandard, netStandardVersion, ".NETStandard", null);
			if (module.IsClr40)
				return new TargetFrameworkInfo(TargetFrameworkKind.NetFramework, new Version(4, 0), ".NETFramework", null);
			if (module.IsClr20)
				return new TargetFrameworkInfo(TargetFrameworkKind.NetFramework, new Version(2, 0), ".NETFramework", null);
			if (module.IsClr1x)
				return new TargetFrameworkInfo(TargetFrameworkKind.NetFramework, new Version(1, 1), ".NETFramework", null);

			return Unknown;
		}

		static bool IsModernRuntimeVersion(Version version) {
			// .NET Framework facades always reference System.Runtime 4.0.0.0. Anything newer
			// (including .NET Core 3.x which uses 4.2.x) is a CoreCLR module.
			return version.Major >= 5 || (version.Major == 4 && (version.Minor > 0 || version.Build > 0));
		}

		static Version ToRuntimeFrameworkVersion(Version assemblyVersion) {
			// .NET Core 3.x ships System.Runtime 4.2.x (3.0 -> 4.2.1.0, 3.1 -> 4.2.2.0); the
			// runtime framework version is what selects the matching reference pack.
			if (assemblyVersion.Major == 4 && assemblyVersion.Minor == 2)
				return assemblyVersion.Build >= 2 ? new Version(3, 1) : new Version(3, 0);
			return new Version(assemblyVersion.Major, assemblyVersion.Minor);
		}

		static string FindTargetFrameworkAttributeValue(CustomAttributeCollection attributes) {
			if (attributes == null)
				return null;
			foreach (var attr in attributes) {
				if (attr.TypeFullName != AttributeTypeName)
					continue;
				return ReadStringArgument(attr);
			}
			return null;
		}

		static string ReadStringArgument(CustomAttribute attr) {
			if (attr.HasConstructorArguments && attr.ConstructorArguments.Count > 0) {
				var value = attr.ConstructorArguments[0].Value;
				if (value is UTF8String)
					return ((UTF8String)value).String;
				var str = value as string;
				if (str != null)
					return str;
			}

			var raw = attr.RawData;
			if (raw == null || raw.Length < 3)
				return null;

			// Skip the CA prolog (0x0001) and read the first SerString.
			int pos = 2;
			return ReadSerString(raw, ref pos);
		}

		static string ReadSerString(byte[] data, ref int pos) {
			if (pos >= data.Length)
				return null;

			byte b0 = data[pos++];
			if (b0 == 0xFF)
				return null;

			int length;
			if ((b0 & 0x80) == 0) {
				length = b0;
			}
			else if ((b0 & 0xC0) == 0x80) {
				if (pos >= data.Length)
					return null;
				length = ((b0 & 0x3F) << 8) | data[pos++];
			}
			else if ((b0 & 0xE0) == 0xC0) {
				if (pos + 2 >= data.Length)
					return null;
				length = ((b0 & 0x1F) << 24) | (data[pos++] << 16) | (data[pos++] << 8) | data[pos++];
			}
			else {
				return null;
			}

			if (length < 0 || pos + length > data.Length)
				return null;

			var result = Encoding.UTF8.GetString(data, pos, length);
			pos += length;
			return result;
		}
	}
}
