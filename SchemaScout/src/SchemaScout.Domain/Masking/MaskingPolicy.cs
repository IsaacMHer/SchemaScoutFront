namespace SchemaScout.Domain.Masking;

/// <summary>Ciclo de vida de una versión de política (§4.4 arquitectura, refleja <c>masking_policy.status</c>).</summary>
public enum MaskingPolicyStatus
{
    Draft,
    Active,
    Superseded
}

/// <summary>
/// Agregado raíz de una política de enmascarado, versionada (§4.4 arquitectura). Root de
/// <see cref="IdentityDomain"/> y <see cref="MaskingRule"/>: viven bajo el mismo root porque la
/// invariante de dominio de identidad debe cambiar atómicamente sobre todas las reglas del
/// dominio — por eso se edita solo en <see cref="MaskingPolicyStatus.Draft"/>.
/// </summary>
public sealed class MaskingPolicy
{
    private readonly List<IdentityDomain> _identityDomains;
    private readonly List<MaskingRule> _rules;

    private MaskingPolicy(
        Guid id,
        Guid dataSourceId,
        string name,
        int version,
        MaskingPolicyStatus status,
        DateTimeOffset createdAt,
        List<IdentityDomain> identityDomains,
        List<MaskingRule> rules)
    {
        Id = id;
        DataSourceId = dataSourceId;
        Name = name;
        Version = version;
        Status = status;
        CreatedAt = createdAt;
        _identityDomains = identityDomains;
        _rules = rules;
    }

    public Guid Id { get; }
    public Guid DataSourceId { get; }
    public string Name { get; }
    public int Version { get; }
    public MaskingPolicyStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public IReadOnlyList<IdentityDomain> IdentityDomains => _identityDomains;
    public IReadOnlyList<MaskingRule> Rules => _rules;

    public static MaskingPolicy CreateDraft(Guid id, Guid dataSourceId, string name, int version, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new MaskingPolicy(id, dataSourceId, name, version, MaskingPolicyStatus.Draft, createdAt, [], []);
    }

    /// <summary>Reconstruye una política ya persistida con sus dominios y reglas. Uso exclusivo del repositorio.</summary>
    /// <exception cref="InvalidOperationException">Una regla referencia un IdentityDomain ajeno a esta política.</exception>
    public static MaskingPolicy Reconstitute(
        Guid id,
        Guid dataSourceId,
        string name,
        int version,
        MaskingPolicyStatus status,
        DateTimeOffset createdAt,
        IEnumerable<IdentityDomain> identityDomains,
        IEnumerable<MaskingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(identityDomains);
        ArgumentNullException.ThrowIfNull(rules);

        var domains = identityDomains.ToList();
        var domainIds = domains.Select(d => d.Id).ToHashSet();
        var ruleList = rules.ToList();

        foreach (var rule in ruleList.Where(r => r.IdentityDomainId is not null))
        {
            if (!domainIds.Contains(rule.IdentityDomainId!.Value))
            {
                throw new InvalidOperationException(
                    $"La regla {rule.SchemaName}.{rule.TableName}.{rule.ColumnName} referencia un IdentityDomain que no pertenece a esta política.");
            }
        }

        return new MaskingPolicy(id, dataSourceId, name, version, status, createdAt, domains, ruleList);
    }

    /// <exception cref="DomainConflictException">La política no está en Draft, o el nombre ya existe.</exception>
    public IdentityDomain AddIdentityDomain(
        Guid id, string name, MaskingMethod method, ValueDomainDescriptor format, CanonicalizationRules canonicalization, int schemeVersion = 1)
    {
        RequireDraft();

        if (_identityDomains.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal)))
        {
            throw new DomainConflictException($"La política {Id} ya tiene un dominio de identidad llamado '{name}'.");
        }

        var domain = new IdentityDomain(id, name, method, format, canonicalization, schemeVersion);
        _identityDomains.Add(domain);
        return domain;
    }

    /// <exception cref="DomainConflictException">
    /// La política no está en Draft, la regla referencia un dominio ajeno, o ya existe una regla para esa columna.
    /// </exception>
    public void AddRule(MaskingRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        RequireDraft();

        if (rule.IdentityDomainId is { } domainId && _identityDomains.All(d => d.Id != domainId))
        {
            throw new DomainConflictException($"El IdentityDomain {domainId} no pertenece a la política {Id}.");
        }

        if (_rules.Any(r => string.Equals(r.SchemaName, rule.SchemaName, StringComparison.Ordinal)
                          && string.Equals(r.TableName, rule.TableName, StringComparison.Ordinal)
                          && string.Equals(r.ColumnName, rule.ColumnName, StringComparison.Ordinal)))
        {
            throw new DomainConflictException($"Ya existe una regla para {rule.SchemaName}.{rule.TableName}.{rule.ColumnName} en esta política.");
        }

        _rules.Add(rule);
    }

    /// <exception cref="DomainConflictException">La política no está en Draft.</exception>
    public void Activate()
    {
        RequireDraft();
        Status = MaskingPolicyStatus.Active;
    }

    /// <exception cref="DomainConflictException">La política no está Activa.</exception>
    public void Supersede()
    {
        if (Status != MaskingPolicyStatus.Active)
        {
            throw new DomainConflictException($"La política {Id} no está activa (está {Status}): no se puede reemplazar.");
        }

        Status = MaskingPolicyStatus.Superseded;
    }

    private void RequireDraft()
    {
        if (Status != MaskingPolicyStatus.Draft)
        {
            throw new DomainConflictException($"La política {Id} está {Status}: solo se edita en Draft.");
        }
    }
}
