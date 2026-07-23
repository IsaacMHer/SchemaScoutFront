using FluentValidation;

namespace SchemaScout.WebApi.Modules.MaskingRuns;

public sealed class SubmitMaskingRunRequestValidator : AbstractValidator<SubmitMaskingRunRequest>
{
    public SubmitMaskingRunRequestValidator()
    {
        RuleFor(x => x.PolicyId).NotEmpty();
        RuleFor(x => x.SnapshotId).NotEmpty();
        RuleFor(x => x.TargetId).NotEmpty();
        RuleFor(x => x.SinkKind).IsInEnum();
    }
}
