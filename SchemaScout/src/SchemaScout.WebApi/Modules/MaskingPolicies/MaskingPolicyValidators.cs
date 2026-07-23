using FluentValidation;

namespace SchemaScout.WebApi.Modules.MaskingPolicies;

public sealed class CreatePolicyRequestValidator : AbstractValidator<CreatePolicyRequest>
{
    public CreatePolicyRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Version).GreaterThan(0).When(x => x.Version.HasValue);
    }
}

public sealed class AddIdentityDomainRequestValidator : AbstractValidator<AddIdentityDomainRequest>
{
    public AddIdentityDomainRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Method).IsInEnum();
        RuleFor(x => x.Format).NotNull();
        RuleFor(x => x.Canonicalization).NotNull();
        RuleFor(x => x.SchemeVersion).GreaterThan(0);
    }
}

public sealed class AddRuleRequestValidator : AbstractValidator<AddRuleRequest>
{
    public AddRuleRequestValidator()
    {
        RuleFor(x => x.SchemaName).NotEmpty();
        RuleFor(x => x.TableName).NotEmpty();
        RuleFor(x => x.ColumnName).NotEmpty();
        RuleFor(x => x.Method).IsInEnum().When(x => x.Method.HasValue);
        RuleFor(x => x)
            .Must(x => x.IdentityDomainId is not null || x.Method is not null)
            .WithMessage("La regla necesita un IdentityDomainId (hereda método) o un Method propio (standalone).");
    }
}

public sealed class PreviewMaskingRequestValidator : AbstractValidator<PreviewMaskingRequest>
{
    public PreviewMaskingRequestValidator()
    {
        RuleFor(x => x.Method).IsInEnum().When(x => x.Method.HasValue);
        RuleFor(x => x.NormalizedType).NotEmpty();
        RuleFor(x => x.SampleValues).NotEmpty()
            .Must(v => v.Count <= 20).WithMessage("Máximo 20 valores de ejemplo por preview.");
        RuleForEach(x => x.SampleValues).NotEmpty().MaximumLength(500);
        RuleFor(x => x)
            .Must(x => x.IdentityDomainId is not null || x.Method is not null)
            .WithMessage("El preview necesita un IdentityDomainId (hereda método) o un Method standalone.");
    }
}
