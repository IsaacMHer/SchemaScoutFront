/**
 * Heurística de "posibles datos personales" — 100% frontend, a propósito. El backend no tiene (ni
 * documenta tener, docs/masking-engine.md §6.8: "detectar PII... es roadmap, no v1") ningún concepto
 * de columna sensible/PII: ni en el modelo de dominio, ni en la BD, ni en ColumnResponse. Esto es
 * un patrón sobre el NOMBRE de columna, nada más — no analiza valores, no es autoritativo, y debe
 * presentarse en la UI como sugerencia editable por el analista, no como un hecho verificado.
 */
const PII_NAME_PATTERNS: Array<{ pattern: RegExp; reason: string }> = [
  { pattern: /(^|_)(email|correo|e_mail)(_|$)/, reason: 'correo electrónico' },
  { pattern: /(^|_)(nombre|apellido|first_?name|last_?name|full_?name|surname)(_|$)/, reason: 'nombre de persona' },
  { pattern: /(^|_)(telefono|tel|celular|movil|phone|mobile)(_|$)/, reason: 'teléfono' },
  { pattern: /(^|_)(direccion|domicilio|address|street|calle)(_|$)/, reason: 'dirección postal' },
  { pattern: /(^|_)(curp)(_|$)/, reason: 'CURP' },
  { pattern: /(^|_)(rfc)(_|$)/, reason: 'RFC' },
  { pattern: /(^|_)(nss|social_security|ssn)(_|$)/, reason: 'número de seguridad social' },
  { pattern: /(^|_)(dni|passport|pasaporte|cedula|ine|ife)(_|$)/, reason: 'documento de identidad' },
  { pattern: /(^|_)(tarjeta|card_?number|pan|credit_?card)(_|$)/, reason: 'número de tarjeta' },
  { pattern: /(^|_)(cvv|cvc)(_|$)/, reason: 'código de seguridad de tarjeta' },
  { pattern: /(^|_)(iban|clabe|account_?number|cuenta)(_|$)/, reason: 'cuenta bancaria' },
  { pattern: /(^|_)(salario|salary|sueldo|income|ingreso)(_|$)/, reason: 'información salarial' },
  { pattern: /(^|_)(fecha_?nacimiento|birth_?date|date_?of_?birth|dob)(_|$)/, reason: 'fecha de nacimiento' },
  { pattern: /(^|_)(genero|gender|sexo)(_|$)/, reason: 'género' },
  { pattern: /(^|_)(nacionalidad|nationality)(_|$)/, reason: 'nacionalidad' },
  { pattern: /(^|_)(ip|ip_?address|mac_?address)(_|$)/, reason: 'identificador de red/dispositivo' },
  { pattern: /(^|_)(password|contrasena|contraseña|pwd|passwd)(_|$)/, reason: 'credencial' },
  { pattern: /(^|_)(foto|photo|picture|avatar|biometric|biometria|huella|fingerprint)(_|$)/, reason: 'dato biométrico/imagen' },
  { pattern: /(^|_)(religion|orientacion|orientation|etnia|ethnicity)(_|$)/, reason: 'dato sensible (categoría especial)' },
  { pattern: /(^|_)(salud|health|diagnostico|diagnosis|enfermedad|padecimiento)(_|$)/, reason: 'dato de salud' },
  { pattern: /(^|_)(usuario|username|user_?id)(_|$)/, reason: 'identificador de usuario' },
];

export interface PiiHeuristicResult {
  isLikelyPersonalData: boolean;
  reasons: string[];
}

export function evaluatePiiHeuristic(columnName: string): PiiHeuristicResult {
  const normalized = columnName
    .toLowerCase()
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, ''); // quita marcas diacriticas combinantes para matchear variantes con/sin acento

  const reasons = PII_NAME_PATTERNS.filter(({ pattern }) => pattern.test(normalized)).map(({ reason }) => reason);

  return { isLikelyPersonalData: reasons.length > 0, reasons };
}
