using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;

namespace Confuser.Core {
	/// <summary>
	///     Assembly resolver aware of modern .NET target frameworks. For modules targeting
	///     .NET Core / .NET 5+ (and .NET Standard), framework assemblies are resolved from the
	///     installed reference packs or shared runtimes before falling back to the GAC.
	/// </summary>
	public sealed class ConfuserAssemblyResolver : AssemblyResolver {
		readonly Dictionary<ModuleDef, TargetFrameworkInfo> moduleFrameworks = new Dictionary<ModuleDef, TargetFrameworkInfo>();
		readonly Dictionary<TargetFrameworkInfo, List<string>> frameworkDirectories = new Dictionary<TargetFrameworkInfo, List<string>>();

		/// <summary>
		///     Returns the cached target framework of <paramref name="module" />.
		/// </summary>
		public TargetFrameworkInfo GetTargetFramework(ModuleDef module) {
			if (module == null)
				return TargetFrameworkInfo.Unknown;

			TargetFrameworkInfo info;
			if (moduleFrameworks.TryGetValue(module, out info))
				return info;

			// Never read custom attributes here: this resolver is invoked while dnlib is
			// evaluating a custom attribute (non-recursive LazyList lock), so enumerating
			// TargetFrameworkAttribute would re-enter the locked collection. Metadata-only
			// inference is enough to pick the right framework search directories.
			info = TargetFrameworkInfo.FromModuleMetadata(module);
			moduleFrameworks[module] = info;
			return info;
		}

		/// <inheritdoc />
		protected override IEnumerable<string> PreFindAssemblies(IAssembly assembly, ModuleDef sourceModule, bool matchExactly) {
			if (sourceModule != null) {
				var framework = GetTargetFramework(sourceModule);
				if (framework.IsModernDotNet || framework.IsNetStandard) {
					foreach (var path in FindInFrameworkDirectories(assembly, framework))
						yield return path;
				}
			}

			foreach (var path in base.PreFindAssemblies(assembly, sourceModule, matchExactly))
				yield return path;
		}

		IEnumerable<string> FindInFrameworkDirectories(IAssembly assembly, TargetFrameworkInfo framework) {
			var simpleName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
			if (string.IsNullOrEmpty(simpleName))
				yield break;

			var extensions = assembly.IsContentTypeWindowsRuntime
				? new[] { ".winmd" }
				: new[] { ".dll", ".exe" };

			foreach (var directory in GetFrameworkDirectories(framework)) {
				foreach (var extension in extensions) {
					var candidate = Path.Combine(directory, simpleName + extension);
					if (File.Exists(candidate))
						yield return candidate;
				}
			}
		}

		IList<string> GetFrameworkDirectories(TargetFrameworkInfo framework) {
			List<string> directories;
			if (!frameworkDirectories.TryGetValue(framework, out directories)) {
				directories = TargetFrameworkLocator.GetSearchDirectories(framework);
				frameworkDirectories[framework] = directories;
			}
			return directories;
		}
	}
}
