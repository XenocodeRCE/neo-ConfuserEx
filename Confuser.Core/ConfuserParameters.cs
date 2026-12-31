using System;
using Confuser.Core.Project;
using Confuser.Core.Services;

namespace Confuser.Core {
	/// <summary>
	///     Parameters that passed to <see cref="ConfuserEngine" />.
	/// </summary>
	public class ConfuserParameters {
		/// <summary>
		///     Gets or sets the project that would be processed.
		/// </summary>
		/// <value>The Confuser project.</value>
		public ConfuserProject Project { get; set; }

		/// <summary>
		///     Gets or sets the logger that used to log the protection process.
		/// </summary>
		/// <value>The logger, or <c>null</c> if logging is not needed.</value>
		public ILogger Logger { get; set; }

		internal bool PackerInitiated { get; set; }

		/// <summary>
		///     Gets or sets the plugin discovery service.
		/// </summary>
		/// <value>The plugin discovery service, or <c>null</c> if default discovery is used.</value>
		public PluginDiscovery PluginDiscovery { get; set; }

		/// <summary>
		///     Gets or sets the marker.
		/// </summary>
		/// <value>The marker, or <c>null</c> if default marker is used.</value>
		public Marker Marker { get; set; }

		/// <summary>
		///     Gets or sets whether the static analysis pass runs before protection.
		///     The pass only logs estimates and never modifies modules or protection behavior.
		/// </summary>
		public bool EnableAnalysis { get; set; }

		/// <summary>
		///     Gets or sets whether the preset optimizer may adjust protection settings per method
		///     before the protection pipeline runs.
		/// </summary>
		public bool EnableOptimization { get; set; }

		/// <summary>
		///     Gets or sets the preset used by the optimizer. When <c>null</c>, the preset is inferred
		///     from the highest preset of the enabled protections.
		/// </summary>
		public ProtectionPreset? OptimizationPreset { get; set; }

		/// <summary>
		///     Gets or sets optional custom utility weights used by the optimizer.
		/// </summary>
		public AnalysisWeights AnalysisWeights { get; set; }

		/// <summary>
		///     Gets or sets optional release budgets evaluated after the analysis pass.
		/// </summary>
		public AnalysisBudget AnalysisBudget { get; set; }

		/// <summary>
		///     Initializes default parameters.
		/// </summary>
		public ConfuserParameters() {
			EnableAnalysis = true;
			EnableOptimization = false;
		}

		/// <summary>
		///     Gets the actual non-null logger.
		/// </summary>
		/// <returns>The logger.</returns>
		internal ILogger GetLogger() {
			return Logger ?? NullLogger.Instance;
		}

		/// <summary>
		///     Gets the actual non-null plugin discovery service.
		/// </summary>
		/// <returns>The plugin discovery service.</returns>
		internal PluginDiscovery GetPluginDiscovery() {
			return PluginDiscovery ?? PluginDiscovery.Instance;
		}

		/// <summary>
		///     Gets the actual non-null marker.
		/// </summary>
		/// <returns>The marker.</returns>
		internal Marker GetMarker() {
			return Marker ?? new ObfAttrMarker();
		}
	}
}