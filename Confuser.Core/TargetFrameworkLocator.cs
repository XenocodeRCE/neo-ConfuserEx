using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Confuser.Core {
	/// <summary>
	///     Locates the on-disk reference/runtime directories used to resolve assemblies
	///     targeting .NET Core / .NET 5+ and .NET Standard.
	/// </summary>
	public static class TargetFrameworkLocator {
		static readonly string[] CoreRefPacks = {
			"Microsoft.NETCore.App.Ref",
			"Microsoft.WindowsDesktop.App.Ref",
			"Microsoft.AspNetCore.App.Ref"
		};

		static readonly string[] CoreSharedFrameworks = {
			"Microsoft.NETCore.App",
			"Microsoft.WindowsDesktop.App",
			"Microsoft.AspNetCore.App"
		};

		/// <summary>
		///     Returns the ordered list of directories to probe for a module targeting
		///     <paramref name="framework" />. Reference packs are preferred over shared
		///     runtimes, and directories matching the framework major version come first.
		/// </summary>
		public static List<string> GetSearchDirectories(TargetFrameworkInfo framework) {
			var result = new List<string>();
			if (framework == null)
				return result;

			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			Action<string> add = dir => {
				if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && seen.Add(dir))
					result.Add(dir);
			};

			if (!framework.IsModernDotNet && !framework.IsNetStandard)
				return result;

			int major = framework.Version != null ? framework.Version.Major : -1;
			int minor = framework.Version != null ? framework.Version.Minor : -1;

			foreach (var root in GetPackRoots()) {
				var shared = Path.Combine(root, "shared");

				if (framework.IsModernDotNet) {
					foreach (var pack in CoreRefPacks) {
						foreach (var packRoot in GetRefPackRoots(root, pack)) {
							foreach (var dir in FindRefPackDirectories(packRoot, major, minor))
								add(dir);
						}
					}
					foreach (var pack in CoreSharedFrameworks) {
						foreach (var dir in FindVersionedDirectories(Path.Combine(shared, pack), major))
							add(dir);
					}
				}
				else if (framework.IsNetStandard) {
					if (IsNetStandard20(framework)) {
						foreach (var dir in GetNetStandard20ReferenceDirectories(root))
							add(dir);
					}
					foreach (var packRoot in GetRefPackRoots(root, "NETStandard.Library.Ref")) {
						foreach (var dir in FindRefPackDirectories(packRoot, -1, -1))
							add(dir);
					}
					// Fallback: modern ref packs ship the netstandard facade.
					foreach (var pack in CoreRefPacks) {
						foreach (var packRoot in GetRefPackRoots(root, pack)) {
							foreach (var dir in FindRefPackDirectories(packRoot, -1, -1))
								add(dir);
						}
					}
				}
			}

			return result;
		}

		/// <summary>
		///     Returns the installed shared-framework implementation directories for
		///     <paramref name="framework" />, newest first.
		/// </summary>
		public static List<string> GetImplementationSearchDirectories(TargetFrameworkInfo framework) {
			var result = new List<string>();
			if (framework == null || (!framework.IsModernDotNet && !framework.IsNetStandard))
				return result;

			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			Action<string> add = dir => {
				if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && seen.Add(dir))
					result.Add(dir);
			};

			int major = framework.Version != null ? framework.Version.Major : -1;
			foreach (var root in GetPackRoots()) {
				var shared = Path.Combine(root, "shared");
				foreach (var pack in CoreSharedFrameworks) {
					foreach (var dir in FindVersionedDirectories(Path.Combine(shared, pack), major))
						add(dir);
				}
			}
			return result;
		}

		/// <summary>
		///     Finds the on-disk path of <paramref name="simpleName" /> in an installed
		///     shared runtime, or <c>null</c> if it is not installed.
		/// </summary>
		public static string FindImplementationAssembly(TargetFrameworkInfo framework, string simpleName) {
			if (string.IsNullOrEmpty(simpleName))
				return null;
			foreach (var dir in GetImplementationSearchDirectories(framework)) {
				var candidate = Path.Combine(dir, simpleName + ".dll");
				if (File.Exists(candidate))
					return candidate;
			}
			return null;
		}

		/// <summary>
		///     Returns roots that may contain a <c>packs</c> and/or <c>shared</c> folder
		///     (installed dotnet root and NuGet global packages folder).
		/// </summary>
		static IEnumerable<string> GetPackRoots() {
			var roots = new List<string>();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			Action<string> add = dir => {
				if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && seen.Add(dir))
					roots.Add(dir);
			};

			add(Environment.GetEnvironmentVariable("DOTNET_ROOT"));
			add(Environment.GetEnvironmentVariable("DOTNET_ROOT(x86)"));
			add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
			add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet"));
			add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet"));

			var path = Environment.GetEnvironmentVariable("PATH");
			if (!string.IsNullOrEmpty(path)) {
				foreach (var entry in path.Split(Path.PathSeparator)) {
					if (string.IsNullOrEmpty(entry))
						continue;
					try {
						if (File.Exists(Path.Combine(entry, "dotnet.exe")) || File.Exists(Path.Combine(entry, "dotnet")))
							add(Path.GetFullPath(entry));
					}
					catch {
					}
				}
			}

			var nugetPackages = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
			if (string.IsNullOrEmpty(nugetPackages)) {
				var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
				nugetPackages = Path.Combine(Path.Combine(profile, ".nuget"), "packages");
			}
			add(nugetPackages);

			return roots;
		}

		static bool IsNetStandard20(TargetFrameworkInfo framework) {
			return framework.Version != null && framework.Version.Major == 2 && framework.Version.Minor == 0;
		}

		/// <summary>
		///     Returns reference assembly directories for .NET Standard 2.0. There is no
		///     <c>NETStandard.Library.Ref</c> 2.0 pack, so probe the NuGet
		///     <c>netstandard.library</c> package and the SDK's bundled reference copy.
		/// </summary>
		static IEnumerable<string> GetNetStandard20ReferenceDirectories(string root) {
			var nugetPackage = Path.Combine(root, "netstandard.library");
			if (Directory.Exists(nugetPackage)) {
				foreach (var versionDir in GetVersionDirectories(nugetPackage, -1)) {
					var refDir = Path.Combine(Path.Combine(versionDir, "build"), "netstandard2.0", "ref");
					if (Directory.Exists(refDir))
						yield return refDir;
				}
			}

			var sdkRoot = Path.Combine(root, "sdk");
			if (Directory.Exists(sdkRoot)) {
				foreach (var versionDir in GetVersionDirectories(sdkRoot, -1)) {
					var refDir = Path.Combine(versionDir, "ref");
					if (File.Exists(Path.Combine(refDir, "netstandard.dll")))
						yield return refDir;
				}
			}
		}

		/// <summary>
		///     Returns the directories that may hold <paramref name="pack" />: the SDK
		///     <c>packs</c> folder and the NuGet global packages folder (lower-cased id).
		/// </summary>
		static IEnumerable<string> GetRefPackRoots(string root, string pack) {
			var sdkPack = Path.Combine(root, "packs", pack);
			if (Directory.Exists(sdkPack))
				yield return sdkPack;

			var nugetPack = Path.Combine(root, pack.ToLowerInvariant());
			if (Directory.Exists(nugetPack) && !string.Equals(nugetPack, sdkPack, StringComparison.OrdinalIgnoreCase))
				yield return nugetPack;
		}

		/// <summary>
		///     Enumerates the <c>ref/&lt;tfm&gt;</c> directories of a reference pack.
		/// </summary>
		static IEnumerable<string> FindRefPackDirectories(string packDirectory, int major, int minor) {
			if (!Directory.Exists(packDirectory))
				yield break;

			var versions = GetVersionDirectories(packDirectory, major);
			int other = major;

			foreach (var versionDir in versions) {
				var refDir = Path.Combine(versionDir, "ref");
				if (!Directory.Exists(refDir))
					continue;

				string preferred = other >= 0 && minor >= 0 ? "net" + other + "." + minor : null;
				var candidates = Directory.GetDirectories(refDir);
				if (preferred != null) {
					var exact = candidates.FirstOrDefault(d => string.Equals(Path.GetFileName(d), preferred, StringComparison.OrdinalIgnoreCase));
					if (exact != null) {
						yield return exact;
						continue;
					}
				}

				foreach (var candidate in candidates)
					yield return candidate;
			}
		}

		/// <summary>
		///     Enumerates the shared-framework version directories matching <paramref name="major" />.
		/// </summary>
		static IEnumerable<string> FindVersionedDirectories(string baseDirectory, int major) {
			if (!Directory.Exists(baseDirectory))
				yield break;
			foreach (var dir in GetVersionDirectories(baseDirectory, major))
				yield return dir;
		}

		/// <summary>
		///     Returns sub-directories that parse as a version, filtered by major version
		///     (when &lt; 0, all versions are returned) and sorted from newest to oldest.
		/// </summary>
		static IEnumerable<string> GetVersionDirectories(string baseDirectory, int major) {
			var entries = new List<Tuple<Version, string>>();
			foreach (var dir in Directory.GetDirectories(baseDirectory)) {
				Version version;
				if (!Version.TryParse(Path.GetFileName(dir), out version))
					continue;
				if (major >= 0 && version.Major != major)
					continue;
				entries.Add(Tuple.Create(version, dir));
			}
			entries.Sort((a, b) => b.Item1.CompareTo(a.Item1));
			return entries.Select(e => e.Item2);
		}
	}
}
