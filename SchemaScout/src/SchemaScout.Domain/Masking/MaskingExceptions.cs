namespace SchemaScout.Domain.Masking;

/// <summary>
/// El valor no pertenece al dominio de valores declarado (carácter fuera del alfabeto,
/// longitud incorrecta, fecha fuera de rango...). NUNCA incluye material de clave ni el
/// valor original completo en el mensaje: solo información estructural.
/// </summary>
public sealed class FormatNotMaskableException : Exception
{
    public FormatNotMaskableException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Se pidió enmascarar con una clave que el vault no puede resolver (destruida por
/// crypto-shredding, versión inexistente, master incorrecta). El mensaje jamás contiene
/// material de clave.
/// </summary>
public sealed class KeyUnavailableException : Exception
{
    public KeyUnavailableException(string message)
        : base(message)
    {
    }

    public KeyUnavailableException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Invariante criptográfica rota (p. ej. el cycle-walking supera el tope defensivo). Es un
/// bug, no un error de datos: con 2ⁿ &lt; 2N es criptográficamente inalcanzable (§3.4).
/// </summary>
public sealed class MaskingInvariantViolationException : Exception
{
    public MaskingInvariantViolationException(string message)
        : base(message)
    {
    }
}
