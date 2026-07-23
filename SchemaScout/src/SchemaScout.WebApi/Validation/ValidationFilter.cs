using FluentValidation;

namespace SchemaScout.WebApi.Validation;

/// <summary>
/// Ejecuta el <see cref="IValidator{T}"/> de FluentValidation registrado para <typeparamref name="T"/>
/// (si hay uno) sobre el primer argumento del endpoint de ese tipo, antes del handler. Sin
/// validador registrado, no bloquea nada — así los DTOs sin reglas propias (p. ej. sin body)
/// no necesitan un validador vacío solo para pasar por aquí.
/// </summary>
public sealed class ValidationFilter<T> : IEndpointFilter where T : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var argument = context.Arguments.OfType<T>().FirstOrDefault();
        if (argument is not null)
        {
            var validator = context.HttpContext.RequestServices.GetService<IValidator<T>>();
            if (validator is not null)
            {
                var result = await validator.ValidateAsync(argument).ConfigureAwait(false);
                if (!result.IsValid)
                {
                    return Results.ValidationProblem(result.ToDictionary());
                }
            }
        }

        return await next(context).ConfigureAwait(false);
    }
}

public static class ValidationFilterExtensions
{
    /// <summary>Adjunta validación FluentValidation de <typeparamref name="T"/> a un endpoint minimal API.</summary>
    public static RouteHandlerBuilder WithValidation<T>(this RouteHandlerBuilder builder) where T : class =>
        builder.AddEndpointFilter<ValidationFilter<T>>();
}
