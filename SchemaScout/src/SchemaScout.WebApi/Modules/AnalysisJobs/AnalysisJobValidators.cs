using FluentValidation;

namespace SchemaScout.WebApi.Modules.AnalysisJobs;

public sealed class SubmitAnalysisJobRequestValidator : AbstractValidator<SubmitAnalysisJobRequest>
{
    public SubmitAnalysisJobRequestValidator()
    {
        RuleFor(x => x.DataSourceId).NotEmpty();
    }
}
