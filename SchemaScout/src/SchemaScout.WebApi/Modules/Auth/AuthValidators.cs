using FluentValidation;

namespace SchemaScout.WebApi.Modules.Auth;

public sealed class BootstrapAdminRequestValidator : AbstractValidator<BootstrapAdminRequest>
{
    public BootstrapAdminRequestValidator()
    {
        RuleFor(x => x.Username).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(12)
            .WithMessage("La contraseña del primer Admin debe tener al menos 12 caracteres.");
    }
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Username).NotEmpty();
        RuleFor(x => x.Password).NotEmpty();
    }
}
