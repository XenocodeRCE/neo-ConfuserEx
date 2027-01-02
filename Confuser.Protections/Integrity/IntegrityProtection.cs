using Confuser.Core;

namespace Confuser.Protections.Integrity
{
    [BeforeProtection("Ki.AntiTamper")]
    internal sealed class IntegrityProtection : Protection
    {
        public const string _Id = "integrity";
        public const string _FullId = "Ki.Integrity";
        internal static readonly object ContextKey = new object();

        internal static bool IsIntegrityResourceName(string name)
        {
            return !string.IsNullOrEmpty(name) &&
                   (name.StartsWith("i.m.", System.StringComparison.Ordinal) ||
                    name.StartsWith("i.k.", System.StringComparison.Ordinal));
        }

        public override string Name
        {
            get { return "Signed integrity manifest"; }
        }

        public override string Description
        {
            get { return "Verifies signed digests of selected resources."; }
        }

        public override string Id { get { return _Id; } }
        public override string FullId { get { return _FullId; } }

        public override ProtectionPreset Preset
        {
            get { return ProtectionPreset.Maximum; }
        }

        protected override void Initialize(ConfuserContext context) { }

        /// <summary>Checks whether this protection is active for the given module.</summary>
        internal bool IsActiveFor(ConfuserContext context, dnlib.DotNet.ModuleDef module)
        {
            var parameters = ProtectionParameters.GetParameters(context, module);
            return parameters != null && parameters.ContainsKey(this);
        }

        protected override void PopulatePipeline(ProtectionPipeline pipeline)
        {
            pipeline.InsertPreStage(
                PipelineStage.OptimizeMethods,
                new IntegrityInjectPhase(this));

            pipeline.InsertPreStage(
                PipelineStage.EndModule,
                new IntegrityWriterPhase(this));
        }
    }
}
