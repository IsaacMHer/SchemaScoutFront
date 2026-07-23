using FluentValidation;

namespace SchemaScout.WebApi.Modules.MaskedTargets;

public sealed class RegisterMaskedTargetRequestValidator : AbstractValidator<RegisterMaskedTargetRequest>
{
    public RegisterMaskedTargetRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Engine).IsInEnum();
        RuleFor(x => x.Host).NotEmpty().MaximumLength(255);
        RuleFor(x => x.Port).InclusiveBetween(1, 65535);
        RuleFor(x => x.DatabaseName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Username).NotEmpty();
        RuleFor(x => x.Password).NotEmpty();
    }
}

public sealed class RotateTargetSecretRequestValidator : AbstractValidator<RotateTargetSecretRequest>
{
    public RotateTargetSecretRequestValidator()
    {
        RuleFor(x => x.Username).NotEmpty();
        RuleFor(x => x.Password).NotEmpty();
    }
}
