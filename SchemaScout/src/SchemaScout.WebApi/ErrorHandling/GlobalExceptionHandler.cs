using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using SchemaScout.Domain;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Ports;
using SchemaScout.WebApi.Modules.MaskingRuns;

namespace SchemaScout.WebApi.ErrorHandling;

/// <summary>
/// Traduce excepciones a ProblemDetails (RFC 7807) para todo el host:
/// <see cref="KeyNotFoundException"/> → 404, <see cref="DomainConflictException"/> → 409
/// (conflicto REAL con el estado del dominio: job terminal, política no en Draft, hipótesis ya
/// revisada, nombre duplicado al registrar...), <see cref="ArgumentException"/> → 400,
/// <see cref="UnauthorizedAccessException"/> → 403,
/// <see cref="MaskingRunPreflightFailedException"/>/<see cref="MaskingRunPreflightWarningsException"/>
/// (ADR-014) → 422 con los issues estructurados en <c>extensions.issues</c>.
///
/// Una <see cref="InvalidOperationException"/> genérica NO es un 409: es un error de programación
/// (p. ej. un fallo de materialización de Dapper, con nombres de tipos de infraestructura en el
/// mensaje) y cae al caso 500. Todo 500 lleva detail genérico y un <c>traceId</c> correlacionable;
/// el mensaje y el stack trace van SOLO al log estructurado — en Development sí se expone el
/// detalle completo para depurar.
/// </summary>
public sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService, IHostEnvironment environment, ILogger<GlobalExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (statusCode, title) = exception switch
        {
            KeyNotFoundException => (StatusCodes.Status404NotFound, "Recurso no encontrado"),
            MaskingRunPreflightFailedException => (StatusCodes.Status422UnprocessableEntity, "El preflight de integridad referencial bloqueó el run"),
            MaskingRunPreflightWarningsException => (StatusCodes.Status422UnprocessableEntity, "El preflight tiene advertencias sin reconocer"),
            DomainConflictException => (StatusCodes.Status409Conflict, "Conflicto con el estado actual del recurso"),
            ReadOnlyGuaranteeViolationException => (StatusCodes.Status409Conflict, "La fuente no garantiza solo lectura"),
            NotSupportedException => (StatusCodes.Status400BadRequest, "Operación no soportada"),
            ArgumentException => (StatusCodes.Status400BadRequest, "Solicitud inválida"),
            UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "Acceso denegado"),
            _ => (StatusCodes.Status500InternalServerError, "Error interno")
        };

        var isUnhandled = statusCode == StatusCodes.Status500InternalServerError;
        if (isUnhandled)
        {
            // El mensaje y el stack trace completos SOLO aquí, correlacionables por traceId.
            logger.LogError(exception, "Error no manejado en {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        }

        httpContext.Response.StatusCode = statusCode;

        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = isUnhandled
                ? environment.IsDevelopment()
                    // Solo en Development: en Producción ni tipos ni firmas de infraestructura salen al cliente.
                    ? exception.ToString()
                    : "Error interno no manejado. Reporta el traceId para correlacionarlo con los logs."
                : exception.Message
        };

        // Correlación cliente ↔ log estructurado en toda respuesta de error, no solo en los 500.
        problemDetails.Extensions["traceId"] = Activity.Current?.Id ?? httpContext.TraceIdentifier;

        switch (exception)
        {
            case MaskingRunPreflightFailedException preflightFailed:
                problemDetails.Extensions["issues"] = preflightFailed.Issues.Select(PreflightIssueResponse.From).ToList();
                break;
            case MaskingRunPreflightWarningsException preflightWarnings:
                problemDetails.Extensions["issues"] = preflightWarnings.Warnings.Select(PreflightIssueResponse.From).ToList();
                break;
        }

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = problemDetails
        }).ConfigureAwait(false);
    }
}
