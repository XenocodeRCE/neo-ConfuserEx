using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Confuser.Core.Project;
using Confuser.Core.Project.Patterns;
using Confuser.Core.Services;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Microsoft.Win32;
using InformationalAttribute = System.Reflection.AssemblyInformationalVersionAttribute;
using ProductAttribute = System.Reflection.AssemblyProductAttribute;
using CopyrightAttribute = System.Reflection.AssemblyCopyrightAttribute;
using MethodAttributes = dnlib.DotNet.MethodAttributes;
using MethodImplAttributes = dnlib.DotNet.MethodImplAttributes;
using TypeAttributes = dnlib.DotNet.TypeAttributes;

namespace Confuser.Core {
	/// <summary>
	///     The processing engine of ConfuserEx.
	/// </summary>
	public static class ConfuserEngine {
		/// <summary>
		///     The version of ConfuserEx.
		/// </summary>
		public static readonly string Version;

		static readonly string Copyright;

		static ConfuserEngine() {
			Assembly assembly = typeof(ConfuserEngine).Assembly;
			var nameAttr = (ProductAttribute)assembly.GetCustomAttributes(typeof(ProductAttribute), false)[0];
			var verAttr = (InformationalAttribute)assembly.GetCustomAttributes(typeof(InformationalAttribute), false)[0];
			var cpAttr = (CopyrightAttribute)assembly.GetCustomAttributes(typeof(CopyrightAttribute), false)[0];
			Version = string.Format("{0} {1}", nameAttr.Product, verAttr.InformationalVersion);
			Copyright = cpAttr.Copyright;

			AppDomain.CurrentDomain.AssemblyResolve += (sender, e) => {
				try {
					var asmName = new AssemblyName(e.Name);
					foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
						if (asm.GetName().Name == asmName.Name)
							return asm;
					return null;
				}
				catch {
					return null;
				}
			};
		}

		/// <summary>
		///     Runs the engine with the specified parameters.
		/// </summary>
		/// <param name="parameters">The parameters.</param>
		/// <param name="token">The token used for cancellation.</param>
		/// <returns>Task to run the engine.</returns>
		/// <exception cref="System.ArgumentNullException">
		///     <paramref name="parameters" />.Project is <c>null</c>.
		/// </exception>
		public static Task Run(ConfuserParameters parameters, CancellationToken? token = null) {
			if (parameters.Project == null)
				throw new ArgumentNullException("parameters");
			if (token == null)
				token = new CancellationTokenSource().Token;
			return Task.Factory.StartNew(() => RunInternal(parameters, token.Value), token.Value);
		}

		/// <summary>
		///     Runs the engine.
		/// </summary>
		/// <param name="parameters">The parameters.</param>
		/// <param name="token">The cancellation token.</param>
		static void RunInternal(ConfuserParameters parameters, CancellationToken token) {
			// 1. Setup context
			var context = new ConfuserContext();
			context.Logger = parameters.GetLogger();
			context.Project = parameters.Project.Clone();
			context.PackerInitiated = parameters.PackerInitiated;
			context.token = token;

			PrintInfo(context);

			bool ok = false;
			try {
				var asmResolver = new ConfuserAssemblyResolver();
				asmResolver.EnableTypeDefCache = true;
				asmResolver.DefaultModuleContext = new ModuleContext(asmResolver);
				context.Resolver = asmResolver;
				context.BaseDirectory = Path.Combine(Environment.CurrentDirectory, parameters.Project.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
				context.OutputDirectory = Path.Combine(parameters.Project.BaseDirectory, parameters.Project.OutputDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
				foreach (string probePath in parameters.Project.ProbePaths)
					asmResolver.PostSearchPaths.Insert(0, Path.Combine(context.BaseDirectory, probePath));

				context.CheckCancellation();

				Marker marker = parameters.GetMarker();

				// 2. Discover plugins
				context.Logger.Debug("Discovering plugins...");

				IList<Protection> prots;
				IList<Packer> packers;
				IList<ConfuserComponent> components;
				parameters.GetPluginDiscovery().GetPlugins(context, out prots, out packers, out components);

				context.Logger.InfoFormat("Discovered {0} protections, {1} packers.", prots.Count, packers.Count);

				context.CheckCancellation();

				// 3. Resolve dependency
				context.Logger.Debug("Resolving component dependency...");
				try {
					var resolver = new DependencyResolver(prots);
					prots = resolver.SortDependency();
				}
				catch (CircularDependencyException ex) {
					context.Logger.ErrorException("", ex);
					throw new ConfuserException(ex);
				}

				components.Insert(0, new CoreComponent(parameters, marker));
				foreach (Protection prot in prots)
					components.Add(prot);
				foreach (Packer packer in packers)
					components.Add(packer);

				context.CheckCancellation();

				// 4. Load modules
				context.Logger.Info("Loading input modules...");
				marker.Initalize(prots, packers);
				MarkerResult markings = marker.MarkProject(parameters.Project, context);
				context.Modules = new ModuleSorter(markings.Modules).Sort().ToList().AsReadOnly();
				foreach (var module in context.Modules)
					module.EnableTypeDefFindCache = false;
				context.OutputModules = Enumerable.Repeat<byte[]>(null, context.Modules.Count).ToArray();
				context.OutputSymbols = Enumerable.Repeat<byte[]>(null, context.Modules.Count).ToArray();
				context.OutputPaths = Enumerable.Repeat<string>(null, context.Modules.Count).ToArray();
				context.Packer = markings.Packer;
				context.ExternalModules = markings.ExternalModules;

				context.CheckCancellation();

				// 5. Initialize components
				context.Logger.Info("Initializing...");
				foreach (ConfuserComponent comp in components) {
					try {
						comp.Initialize(context);
					}
					catch (Exception ex) {
						context.Logger.ErrorException("Error occured during initialization of '" + comp.Name + "'.", ex);
						throw new ConfuserException(ex);
					}
					context.CheckCancellation();
				}

				context.CheckCancellation();

				// 6. Build pipeline
				context.Logger.Debug("Building pipeline...");
				var pipeline = new ProtectionPipeline();
				context.Pipeline = pipeline;
				foreach (ConfuserComponent comp in components) {
					comp.PopulatePipeline(pipeline);
				}

				context.CheckCancellation();

				// Static analysis pass (estimates only; optionally applies preset optimization)
				if ((parameters.EnableAnalysis || parameters.EnableOptimization || parameters.AnalysisBudget != null) && !context.PackerInitiated)
					RunAnalysis(context, parameters.EnableOptimization, parameters.OptimizationPreset, parameters.AnalysisWeights, parameters.AnalysisBudget);

				context.CheckCancellation();

				//7. Run pipeline
				RunPipeline(pipeline, context);

				ok = true;
			}
			catch (AssemblyResolveException ex) {
				context.Logger.ErrorException("Failed to resolve an assembly, check if all dependencies are present in the correct version.", ex);
				PrintEnvironmentInfo(context);
			}
			catch (TypeResolveException ex) {
                context.Logger.ErrorException("Failed to resolve a type, check if all dependencies are present in the correct version.", ex);
				PrintEnvironmentInfo(context);
			}
			catch (MemberRefResolveException ex) {
				context.Logger.ErrorException("Failed to resolve a member, check if all dependencies are present in the correct version.", ex);
				PrintEnvironmentInfo(context);
			}
			catch (IOException ex) {
				context.Logger.ErrorException("An IO error occurred, check if all input/output locations are readable/writable.", ex);
			}
			catch (OperationCanceledException) {
				context.Logger.Error("Operation cancelled.");
			}
			catch (ConfuserException) {
				// Exception is already handled/logged, so just ignore and report failure
			}
			catch (Exception ex) {
				context.Logger.ErrorException("Unknown error occurred.", ex);
			}
			finally {
				if (context.Resolver != null)
					context.Resolver.Clear();
				context.Logger.Finish(ok);
			}
		}

		static readonly string[] AnalysisProtectionOrder = {
			"rename", "typescramble", "anti debug", "anti dump", "api hide", "code splitting",
			"ref proxy", "constants", "resources", "ctrl flow", "anti tamper", "invalid metadata",
			"integrity", "compressor"
		};

		static void RunAnalysis(ConfuserContext context, bool optimize, ProtectionPreset? optimizationPreset, AnalysisWeights weights, AnalysisBudget budget) {
			var analysisService = context.Registry.GetService<IAnalysisService>();
			if (analysisService == null)
				return;

			foreach (ModuleDefMD module in context.Modules) {
				context.CheckCancellation();
				try {
					AnalyzeModule(context, analysisService, module, optimize, optimizationPreset, weights, budget);
				}
				catch (OperationCanceledException) {
					throw;
				}
				catch (Exception ex) {
					context.Logger.WarnFormat("[{0}] Analysis failed: {1}", module.Name, ex.Message);
				}
			}
		}

		static void AnalyzeModule(ConfuserContext context, IAnalysisService analysisService, ModuleDefMD module, bool optimize, ProtectionPreset? optimizationPreset, AnalysisWeights weights, AnalysisBudget budget) {
			var components = new Dictionary<string, ConfuserComponent>(StringComparer.OrdinalIgnoreCase);
			foreach (IDnlibDef def in module.FindDefinitions()) {
				ProtectionSettings settings = ProtectionParameters.GetParameters(context, def);
				if (settings == null)
					continue;
				foreach (ConfuserComponent component in settings.Keys) {
					if (component == null || string.IsNullOrEmpty(component.Id))
						continue;
					if (!components.ContainsKey(component.Id))
						components[component.Id] = component;
				}
			}
			if (context.Packer != null && !components.ContainsKey(context.Packer.Id))
				components[context.Packer.Id] = context.Packer;

			ModuleAnalysis analysis = analysisService.AnalyzeModule(module);
			AssemblyFeatureVector features = analysis.Features;
			context.Logger.InfoFormat("[{0}] Analysis: {1} type(s), {2} method(s), {3} IL byte(s), {4} resource(s), target {5}",
				module.Name, features.TypeCount, features.MethodCount, features.TotalIlBytes, features.ResourceCount,
				features.TargetFramework != null ? features.TargetFramework.DisplayName : "Unknown");

			if (components.Count == 0) {
				context.Logger.InfoFormat("[{0}] Protection plan: none; no cost estimate computed.", module.Name);
				return;
			}

			var ids = new List<string>(components.Keys);
			ids.Sort(CompareAnalysisOrder);
			var parameterMap = new Dictionary<string, ProtectionParameters>(StringComparer.OrdinalIgnoreCase);
			foreach (string id in ids)
				parameterMap[id] = new ProtectionParameters(components[id], new List<IDnlibDef>());

			ProtectionPlan plan = ProtectionPlan.From(ids.ToArray());
			var model = new CostModelContext {
				ConfuserContext = context,
				TargetFramework = features.TargetFramework,
				Weights = weights
			};
			ProtectionPlanReport report = analysisService.EstimatePlan(analysis, plan, parameterMap, model);
			ProtectionCostEstimate combined = report.CombinedEstimate;

			context.Logger.InfoFormat("[{0}] Protection plan: {1}", module.Name, string.Join(", ", ids.ToArray()));
			context.Logger.InfoFormat("[{0}] Predicted impact: size {1}..{2} bytes, build {3}..{4} ms, startup {5}..{6}%, steady {7}..{8}%, allocations {9}..{10} bytes",
				module.Name,
				SignedBytes(combined.OutputSizeBytes.Min), SignedBytes(combined.OutputSizeBytes.Max),
				FormatMs(combined.BuildTime.Min), FormatMs(combined.BuildTime.Max),
				FormatPct(combined.StartupOverheadPercent.Min), FormatPct(combined.StartupOverheadPercent.Max),
				FormatPct(combined.SteadyStateOverheadPercent.Min), FormatPct(combined.SteadyStateOverheadPercent.Max),
				SignedBytes(combined.AllocationOverheadBytes.Min), SignedBytes(combined.AllocationOverheadBytes.Max));
			context.Logger.InfoFormat("[{0}] Predicted risk: compatibility {1}/100, runtime {2}/100, diagnostic {3}/100, benefit {4}/100, confidence {5}",
				module.Name, combined.CompatibilityRisk.Value, combined.RuntimeRisk.Value, combined.DiagnosticImpact.Value,
				combined.ObfuscationBenefit.Value, combined.Confidence);

			foreach (ProtectionCostEstimate estimate in report.IndividualEstimates) {
				context.Logger.DebugFormat("[{0}] Analysis '{1}': size {2}..{3} bytes, build {4}..{5} ms, startup {6}..{7}%, runtime risk {8}/100, compatibility risk {9}/100, benefit {10}/100, confidence {11}",
					module.Name, estimate.ProtectionId,
					SignedBytes(estimate.OutputSizeBytes.Min), SignedBytes(estimate.OutputSizeBytes.Max),
					FormatMs(estimate.BuildTime.Min), FormatMs(estimate.BuildTime.Max),
					FormatPct(estimate.StartupOverheadPercent.Min), FormatPct(estimate.StartupOverheadPercent.Max),
					estimate.RuntimeRisk.Value, estimate.CompatibilityRisk.Value,
					estimate.ObfuscationBenefit.Value, estimate.Confidence);
			}

			if (report.Interactions.Count > 0) {
				var summaries = new List<string>();
				foreach (InteractionEstimate interaction in report.Interactions) {
					summaries.Add(interaction.FirstProtectionId + " + " + interaction.SecondProtectionId +
					              " (build x" + FormatMultiplier(interaction.BuildTimeMultiplier) +
					              ", size x" + FormatMultiplier(interaction.OutputSizeMultiplier) +
					              ", runtime " + SignedInt(interaction.RuntimeRiskAdjustment) + ")");
				}
				context.Logger.InfoFormat("[{0}] Predicted interactions: {1}", module.Name, string.Join("; ", summaries.ToArray()));
			}

			var methodRisks = new Dictionary<MethodAnalysis, int>();
			foreach (MethodProtectionCost methodCost in report.MethodEstimates) {
				if (methodCost.Method == null || methodCost.Estimate == null)
					continue;
				int risk = Math.Max(methodCost.Estimate.CompatibilityRisk.Value, methodCost.Estimate.RuntimeRisk.Value);
				int current;
				if (!methodRisks.TryGetValue(methodCost.Method, out current) || risk > current)
					methodRisks[methodCost.Method] = risk;
			}
			var riskyMethods = methodRisks
				.Where(pair => pair.Value >= 50)
				.OrderByDescending(pair => pair.Value)
				.ThenBy(pair => pair.Key.Identity != null ? pair.Key.Identity.FullName : string.Empty, StringComparer.Ordinal)
				.Take(5)
				.Select(pair => (pair.Key.Identity != null ? pair.Key.Identity.FullName : "?") + " (" + pair.Value + "/100)")
				.ToList();
			if (riskyMethods.Count > 0)
				context.Logger.InfoFormat("[{0}] Highest-risk methods: {1}", module.Name, string.Join("; ", riskyMethods.ToArray()));

			if (budget != null) {
				BudgetEvaluation budgetEvaluation = analysisService.EvaluateBudgets(report, budget);
				context.Logger.InfoFormat("[{0}] Budget evaluation: {1} ({2} violation(s))",
					module.Name, budgetEvaluation.Passed ? "PASS" : "FAIL", budgetEvaluation.Violations.Count);
				foreach (BudgetViolation violation in budgetEvaluation.Violations)
					context.Logger.WarnFormat("[{0}] Budget {1}: {2}", module.Name, violation.Code, violation.Message);
			}

			if (optimize) {
				ProtectionPreset effectivePreset = optimizationPreset ?? InferPreset(context, module, components);
				ProtectionOptimizationReport optimization = analysisService.OptimizePlan(analysis, plan, effectivePreset, parameterMap, model);
				ApplyOptimization(context, module, components, optimization);
			}
		}

		static ProtectionPreset InferPreset(ConfuserContext context, ModuleDef module, IDictionary<string, ConfuserComponent> components) {
			ProtectionPreset result = ProtectionPreset.None;
			Dictionary<Rule, PatternExpression> rules = context.Annotations.Get<Dictionary<Rule, PatternExpression>>(module, Marker.RulesKey);
			if (rules != null) {
				foreach (Rule rule in rules.Keys) {
					if (rule.Preset > result)
						result = rule.Preset;
				}
			}

			if (result == ProtectionPreset.None) {
				foreach (ConfuserComponent component in components.Values) {
					var protection = component as Protection;
					if (protection != null && protection.Preset > result)
						result = protection.Preset;
				}
			}
			return result == ProtectionPreset.None ? ProtectionPreset.Normal : result;
		}

		static void ApplyOptimization(ConfuserContext context, ModuleDefMD module, IDictionary<string, ConfuserComponent> components, ProtectionOptimizationReport optimization) {
			int exclusions = 0, tunings = 0;
			foreach (ProtectionOptimizationDecision decision in optimization.Decisions) {
				if (decision.Action == ProtectionOptimizationAction.Keep || decision.Method == null || decision.Method.Method == null)
					continue;

				ConfuserComponent component;
				if (!components.TryGetValue(decision.ProtectionId, out component))
					continue;

				ProtectionSettings settings = ProtectionParameters.GetParameters(context, decision.Method.Method);
				if (settings == null || !settings.ContainsKey(component))
					continue;

				if (decision.Action == ProtectionOptimizationAction.Exclude) {
					settings.Remove(component);
					exclusions++;
					context.Logger.DebugFormat("[{0}] Auto-optimization: excluded '{1}' from {2} ({3})",
						module.Name, decision.ProtectionId,
						decision.Method.Identity != null ? decision.Method.Identity.FullName : "?", decision.Reason);
				}
				else if (decision.Action == ProtectionOptimizationAction.LowerIntensity && !string.IsNullOrEmpty(decision.ParameterName)) {
					Dictionary<string, string> arguments = settings[component];
					if (arguments == null)
						continue;
					arguments[decision.ParameterName] = decision.SuggestedValue;
					tunings++;
					context.Logger.DebugFormat("[{0}] Auto-optimization: {1} {2} {3}->{4} on {5} ({6})",
						module.Name, decision.ProtectionId, decision.ParameterName,
						decision.CurrentValue, decision.SuggestedValue,
						decision.Method.Identity != null ? decision.Method.Identity.FullName : "?", decision.Reason);
				}
			}

			context.Logger.InfoFormat("[{0}] Auto-optimization ({1} preset): {2} exclusion(s), {3} tuning(s) applied.",
				module.Name, optimization.Preset, exclusions, tunings);
		}

		static int CompareAnalysisOrder(string first, string second) {
			int firstOrder = IndexOfAnalysisProtection(first);
			int secondOrder = IndexOfAnalysisProtection(second);
			if (firstOrder != secondOrder)
				return firstOrder.CompareTo(secondOrder);
			return string.Compare(first, second, StringComparison.OrdinalIgnoreCase);
		}

		static int IndexOfAnalysisProtection(string protectionId) {
			for (int i = 0; i < AnalysisProtectionOrder.Length; i++) {
				if (string.Equals(protectionId, AnalysisProtectionOrder[i], StringComparison.OrdinalIgnoreCase))
					return i;
			}
			return AnalysisProtectionOrder.Length;
		}

		static string SignedBytes(long value) {
			return value.ToString("+#,0;-#,0;0", CultureInfo.InvariantCulture);
		}

		static string SignedInt(int value) {
			return value.ToString("+0;-0;0", CultureInfo.InvariantCulture);
		}

		static string FormatMs(TimeSpan value) {
			return value.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture);
		}

		static string FormatPct(double value) {
			return value.ToString("0.00", CultureInfo.InvariantCulture);
		}

		static string FormatMultiplier(EstimateRange<double> range) {
			return range.Min.ToString("0.00", CultureInfo.InvariantCulture) + ".." + range.Max.ToString("0.00", CultureInfo.InvariantCulture);
		}

		/// <summary>
		///     Runs the protection pipeline.
		/// </summary>
		/// <param name="pipeline">The protection pipeline.</param>
		/// <param name="context">The context.</param>
		static void RunPipeline(ProtectionPipeline pipeline, ConfuserContext context) {
			Func<IList<IDnlibDef>> getAllDefs = () => context.Modules.SelectMany(module => module.FindDefinitions()).ToList();
			Func<ModuleDef, IList<IDnlibDef>> getModuleDefs = module => module.FindDefinitions().ToList();

			context.CurrentModuleIndex = -1;

			pipeline.ExecuteStage(PipelineStage.Inspection, Inspection, () => getAllDefs(), context);

			var options = new ModuleWriterOptionsBase[context.Modules.Count];
			var listeners = new ModuleWriterListener[context.Modules.Count];
			for (int i = 0; i < context.Modules.Count; i++) {
				context.CurrentModuleIndex = i;
				context.CurrentModuleWriterOptions = null;
				context.CurrentModuleWriterListener = null;

				pipeline.ExecuteStage(PipelineStage.BeginModule, BeginModule, () => getModuleDefs(context.CurrentModule), context);
				pipeline.ExecuteStage(PipelineStage.ProcessModule, ProcessModule, () => getModuleDefs(context.CurrentModule), context);
				pipeline.ExecuteStage(PipelineStage.OptimizeMethods, OptimizeMethods, () => getModuleDefs(context.CurrentModule), context);
				pipeline.ExecuteStage(PipelineStage.EndModule, EndModule, () => getModuleDefs(context.CurrentModule), context);

				options[i] = context.CurrentModuleWriterOptions;
				listeners[i] = context.CurrentModuleWriterListener;
			}

			for (int i = 0; i < context.Modules.Count; i++) {
				context.CurrentModuleIndex = i;
				context.CurrentModuleWriterOptions = options[i];
				context.CurrentModuleWriterListener = listeners[i];

				pipeline.ExecuteStage(PipelineStage.WriteModule, WriteModule, () => getModuleDefs(context.CurrentModule), context);

				context.OutputModules[i] = context.CurrentModuleOutput;
				context.OutputSymbols[i] = context.CurrentModuleSymbol;
				context.CurrentModuleWriterOptions = null;
				context.CurrentModuleWriterListener = null;
				context.CurrentModuleOutput = null;
				context.CurrentModuleSymbol = null;
			}

			context.CurrentModuleIndex = -1;

			pipeline.ExecuteStage(PipelineStage.Debug, Debug, () => getAllDefs(), context);
			pipeline.ExecuteStage(PipelineStage.Pack, Pack, () => getAllDefs(), context);
			pipeline.ExecuteStage(PipelineStage.SaveModules, SaveModules, () => getAllDefs(), context);

			if (!context.PackerInitiated)
				context.Logger.Info("Done.");
		}

		static void Inspection(ConfuserContext context) {
			var frameworkResolver = context.Resolver as ConfuserAssemblyResolver;
			foreach (var module in context.Modules) {
				var framework = frameworkResolver != null
					? frameworkResolver.GetTargetFramework(module)
					: TargetFrameworkInfo.FromModule(module);
				context.Logger.InfoFormat("[{0}] Target framework: {1}", module.Name, framework.DisplayName);
				TargetGuard.LogModuleGuards(module, context.Logger);
			}

			context.Logger.Info("Resolving dependencies...");
			foreach (var dependency in context.Modules
			                                  .SelectMany(module => module.GetAssemblyRefs().Select(asmRef => Tuple.Create(asmRef, module)))) {
				try {
					AssemblyDef assembly = context.Resolver.ResolveOrThrow(dependency.Item1, dependency.Item2);
				}
				catch (AssemblyResolveException ex) {
					context.Logger.ErrorException("Failed to resolve dependency of '" + dependency.Item2.Name + "'.", ex);
					throw new ConfuserException(ex);
				}
			}

			context.Logger.Debug("Checking Strong Name...");
			foreach (ModuleDefMD module in context.Modules) {
				var snKey = context.Annotations.Get<StrongNameKey>(module, Marker.SNKey);
				if (snKey == null && module.IsStrongNameSigned)
					context.Logger.WarnFormat("[{0}] SN Key is not provided for a signed module, the output may not be working.", module.Name);
				else if (snKey != null && !module.IsStrongNameSigned)
					context.Logger.WarnFormat("[{0}] SN Key is provided for an unsigned module, the output may not be working.", module.Name);
				else if (snKey != null && module.IsStrongNameSigned &&
				         !module.Assembly.PublicKey.Data.SequenceEqual(snKey.PublicKey))
					context.Logger.WarnFormat("[{0}] Provided SN Key and signed module's public key do not match, the output may not be working.", module.Name);
			}

			var marker = context.Registry.GetService<IMarkerService>();

			context.Logger.Debug("Creating global .cctors...");
			foreach (ModuleDefMD module in context.Modules) {
				TypeDef modType = module.GlobalType;
				if (modType == null) {
					modType = new TypeDefUser("", "<Module>", null);
					modType.Attributes = TypeAttributes.AnsiClass;
					module.Types.Add(modType);
					marker.Mark(modType, null);
				}
				MethodDef cctor = modType.FindOrCreateStaticConstructor();
				if (!marker.IsMarked(cctor))
					marker.Mark(cctor, null);
			}

			context.Logger.Debug("Watermarking...");
			foreach (ModuleDefMD module in context.Modules) {
				TypeRef attrRef = module.CorLibTypes.GetTypeRef("System", "Attribute");
				var attrType = new TypeDefUser("", "ConfusedByAttribute", attrRef);
				module.Types.Add(attrType);
				marker.Mark(attrType, null);

				var ctor = new MethodDefUser(
					".ctor",
					MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String),
					MethodImplAttributes.Managed,
					MethodAttributes.HideBySig | MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
				ctor.Body = new CilBody();
				ctor.Body.MaxStack = 1;
				ctor.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
				ctor.Body.Instructions.Add(OpCodes.Call.ToInstruction(new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void), attrRef)));
				ctor.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				attrType.Methods.Add(ctor);
				marker.Mark(ctor, null);

				var attr = new CustomAttribute(ctor);
				attr.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, Version));

				module.CustomAttributes.Add(attr);
			}
		}

		static void CopyPEHeaders(PEHeadersOptions writerOptions, ModuleDefMD module) {
			var image = module.Metadata.PEImage;
			writerOptions.MajorImageVersion = image.ImageNTHeaders.OptionalHeader.MajorImageVersion;
			writerOptions.MajorLinkerVersion = image.ImageNTHeaders.OptionalHeader.MajorLinkerVersion;
			writerOptions.MajorOperatingSystemVersion = image.ImageNTHeaders.OptionalHeader.MajorOperatingSystemVersion;
			writerOptions.MajorSubsystemVersion = image.ImageNTHeaders.OptionalHeader.MajorSubsystemVersion;
			writerOptions.MinorImageVersion = image.ImageNTHeaders.OptionalHeader.MinorImageVersion;
			writerOptions.MinorLinkerVersion = image.ImageNTHeaders.OptionalHeader.MinorLinkerVersion;
			writerOptions.MinorOperatingSystemVersion = image.ImageNTHeaders.OptionalHeader.MinorOperatingSystemVersion;
			writerOptions.MinorSubsystemVersion = image.ImageNTHeaders.OptionalHeader.MinorSubsystemVersion;
		}

		static void BeginModule(ConfuserContext context) {
			context.Logger.InfoFormat("Processing module '{0}'...", context.CurrentModule.Name);

			// ReadyToRun images carry native code that is not protected; write them as
			// IL-only modules instead of preserving a stale managed native header.
			TargetGuard.StripReadyToRun(context.CurrentModule);

			context.CurrentModuleWriterListener = new ModuleWriterListener();
			context.CurrentModuleWriterListener.OnWriterEvent += (sender, e) => context.CheckCancellation();
			var writerOptions = new ModuleWriterOptions(context.CurrentModule);
			var writerListener = context.CurrentModuleWriterListener;
			writerOptions.WriterEvent += (sender, e) => writerListener.Raise(e.Writer, e.Event);
			context.CurrentModuleWriterOptions = writerOptions;
			CopyPEHeaders(context.CurrentModuleWriterOptions.PEHeadersOptions, context.CurrentModule);

			if (!context.CurrentModule.IsILOnly || context.CurrentModule.VTableFixups != null)
				context.RequestNative();
			
			var snKey = context.Annotations.Get<StrongNameKey>(context.CurrentModule, Marker.SNKey);
			context.CurrentModuleWriterOptions.InitializeStrongNameSigning(context.CurrentModule, snKey);

			foreach (TypeDef type in context.CurrentModule.GetTypes())
				foreach (MethodDef method in type.Methods) {
					if (method.Body != null) {
						method.Body.Instructions.SimplifyMacros(method.Body.Variables, method.Parameters);
					}
				}
		}

		static void ProcessModule(ConfuserContext context) { }

		static void OptimizeMethods(ConfuserContext context) {
			foreach (TypeDef type in context.CurrentModule.GetTypes())
				foreach (MethodDef method in type.Methods) {
					if (method.Body != null)
						method.Body.Instructions.OptimizeMacros();
				}
		}

		static void EndModule(ConfuserContext context) {
			string output = context.Modules[context.CurrentModuleIndex].Location;
			if (output != null) {
				if (!Path.IsPathRooted(output))
					output = Path.Combine(Environment.CurrentDirectory, output);
				output = Utils.GetRelativePath(output, context.BaseDirectory);
			}
			else {
				output = context.CurrentModule.Name;
			}
			context.OutputPaths[context.CurrentModuleIndex] = output;
		}

		static void WriteModule(ConfuserContext context) {
			context.Logger.InfoFormat("Writing module '{0}'...", context.CurrentModule.Name);

			MemoryStream pdb = null, output = new MemoryStream();

            if (context.CurrentModule.PdbState != null) {
				pdb = new MemoryStream();
				context.CurrentModuleWriterOptions.WritePdb = true;
				context.CurrentModuleWriterOptions.PdbFileName = Path.ChangeExtension(Path.GetFileName(context.OutputPaths[context.CurrentModuleIndex]), "pdb");
				context.CurrentModuleWriterOptions.PdbStream = pdb;
			}

			if (context.CurrentModuleWriterOptions is ModuleWriterOptions)
				context.CurrentModule.Write(output, (ModuleWriterOptions)context.CurrentModuleWriterOptions);
			else
				context.CurrentModule.NativeWrite(output, (NativeModuleWriterOptions)context.CurrentModuleWriterOptions);

			context.CurrentModuleOutput = output.ToArray();
			if (context.CurrentModule.PdbState != null)
				context.CurrentModuleSymbol = pdb.ToArray();
		}

		static void Debug(ConfuserContext context) {
			context.Logger.Info("Finalizing...");
			for (int i = 0; i < context.OutputModules.Count; i++) {
				if (context.OutputSymbols[i] == null)
					continue;
				string path = Path.GetFullPath(Path.Combine(context.OutputDirectory, context.OutputPaths[i]));
				string dir = Path.GetDirectoryName(path);
				if (!Directory.Exists(dir))
					Directory.CreateDirectory(dir);
				File.WriteAllBytes(Path.ChangeExtension(path, "pdb"), context.OutputSymbols[i]);
			}
		}

		static void Pack(ConfuserContext context) {
			if (context.Packer != null) {
				context.Logger.Info("Packing...");
				context.Packer.Pack(context, new ProtectionParameters(context.Packer, context.Modules.OfType<IDnlibDef>().ToList()));
			}
		}

		static void SaveModules(ConfuserContext context) {
			context.Resolver.Clear();
			for (int i = 0; i < context.OutputModules.Count; i++) {
				string path = Path.GetFullPath(Path.Combine(context.OutputDirectory, context.OutputPaths[i]));
				string dir = Path.GetDirectoryName(path);
				if (!Directory.Exists(dir))
					Directory.CreateDirectory(dir);
				context.Logger.DebugFormat("Saving to '{0}'...", path);
				File.WriteAllBytes(path, context.OutputModules[i]);
			}
		}

		/// <summary>
		///     Prints the copyright stuff and environment information.
		/// </summary>
		/// <param name="context">The working context.</param>
		static void PrintInfo(ConfuserContext context) {
			if (context.PackerInitiated) {
				context.Logger.Info("Protecting packer stub...");
			}
			else {
				context.Logger.InfoFormat("{0} {1}", Version, Copyright);

				Type mono = Type.GetType("Mono.Runtime");
				string runtimeName;
				if (mono != null)
					runtimeName = (string)mono.GetMethod("GetDisplayName", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
				else {
#if NETCOREAPP
					runtimeName = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
#else
					runtimeName = ".NET Framework v" + Environment.Version;
#endif
				}
				context.Logger.InfoFormat("Running on {0}, {1}, {2} bits",
				                          Environment.OSVersion,
				                          runtimeName,
				                          IntPtr.Size * 8);
			}
		}

		static IEnumerable<string> GetFrameworkVersions() {
			// http://msdn.microsoft.com/en-us/library/hh925568.aspx

			using (RegistryKey ndpKey =
				RegistryKey.OpenRemoteBaseKey(RegistryHive.LocalMachine, "").
				            OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\")) {
				foreach (string versionKeyName in ndpKey.GetSubKeyNames()) {
					if (!versionKeyName.StartsWith("v"))
						continue;

					RegistryKey versionKey = ndpKey.OpenSubKey(versionKeyName);
					var name = (string)versionKey.GetValue("Version", "");
					string sp = versionKey.GetValue("SP", "").ToString();
					string install = versionKey.GetValue("Install", "").ToString();
					if (install == "" || sp != "" && install == "1")
						yield return versionKeyName + "  " + name;

					if (name != "")
						continue;

					foreach (string subKeyName in versionKey.GetSubKeyNames()) {
						RegistryKey subKey = versionKey.OpenSubKey(subKeyName);
						name = (string)subKey.GetValue("Version", "");
						if (name != "")
							sp = subKey.GetValue("SP", "").ToString();
						install = subKey.GetValue("Install", "").ToString();

						if (install == "")
							yield return versionKeyName + "  " + name;
						else if (install == "1")
							yield return "  " + subKeyName + "  " + name;
					}
				}
			}

			using (RegistryKey ndpKey =
				RegistryKey.OpenRemoteBaseKey(RegistryHive.LocalMachine, "").
				            OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full\")) {
				if (ndpKey.GetValue("Release") == null)
					yield break;
				var releaseKey = (int)ndpKey.GetValue("Release");
				yield return "v4.5 " + releaseKey;
			}
		}

		/// <summary>
		///     Prints the environment information when error occurred.
		/// </summary>
		/// <param name="context">The working context.</param>
		static void PrintEnvironmentInfo(ConfuserContext context) {
			if (context.PackerInitiated)
				return;

			context.Logger.Error("---BEGIN DEBUG INFO---");

			context.Logger.Error("Installed Framework Versions:");
			foreach (string ver in GetFrameworkVersions()) {
				context.Logger.ErrorFormat("    {0}", ver.Trim());
			}
			context.Logger.Error("");

			if (context.Resolver != null) {
				context.Logger.Error("Cached assemblies:");
				foreach (AssemblyDef asm in context.Resolver.GetCachedAssemblies()) {
					if (string.IsNullOrEmpty(asm.ManifestModule.Location))
						context.Logger.ErrorFormat("    {0}", asm.FullName);
					else
						context.Logger.ErrorFormat("    {0} ({1})", asm.FullName, asm.ManifestModule.Location);
					foreach (var reference in asm.Modules.OfType<ModuleDefMD>().SelectMany(m => m.GetAssemblyRefs()))
						context.Logger.ErrorFormat("        {0}", reference.FullName);
				}
			}

			context.Logger.Error("---END DEBUG INFO---");
		}
	}
}
