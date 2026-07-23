using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Masking.Providers;
using SchemaScout.Domain.MaskingExecution.Tests.Support;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Domain.MaskingExecution.Tests;

/// <summary>
/// Cubre la secuencia que arma <c>POST /api/masking-policies/{id}/preview</c> (WebApi): regla
/// efímera nunca persistida → <see cref="MaskingRuleResolver"/> → <see cref="MaskingContextFactory"/>
/// → <see cref="CanonicalValueEncoder"/> → <see cref="IMaskingProvider"/> real. El endpoint en sí no
/// se prueba aquí (no hay host WebApi en la suite); esto prueba que la composición de piezas de
/// dominio que el endpoint reutiliza produce exactamente lo que promete: mismo resultado que un run
/// real para el mismo valor canónico, y bloqueo correcto cuando falta clave o proveedor.
/// </summary>
public sealed class MaskingPreviewTests
{
    private static readonly CanonicalValueEncoder Encoder = new();

    [Fact]
    public void MaskingContextFactory_without_a_key_reference_never_touches_the_vault()
    {
        var domain = new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText };

        var context = MaskingContextFactory.Build(null, domain, new FakeKeyVault());

        Assert.Equal(default, context.Key);
        Assert.True(context.Tweak.IsEmpty);
        Assert.Equal(1, context.SchemeVersion);
    }

    [Fact]
    public void MaskingContextFactory_with_a_key_reference_resolves_through_the_vault_and_derives_the_domain_tweak()
    {
        var vault = new FakeKeyVault();
        var domain = new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText };
        var keyRef = new KeyReference(Guid.NewGuid(), 3);

        var context = MaskingContextFactory.Build(keyRef, domain, vault);

        Assert.NotEqual(default, context.Key);
        Assert.Equal(DomainTweak.Build(keyRef.IdentityDomainId, keyRef.KeyVersion), context.Tweak.ToArray());
        Assert.Equal(keyRef.KeyVersion, context.SchemeVersion);
    }

    [Fact]
    public void Preview_of_an_identity_domain_rule_is_deterministic_within_the_same_request()
    {
        var (policy, domain) = TestFixtures.ActivePolicyWithDomain(
            Guid.NewGuid(), "public", "customers", "email", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var ephemeralRule = MaskingRule.ForIdentityDomain(Guid.NewGuid(), "__preview__", "__preview__", "__preview__", domain.Id);
        var resolved = MaskingRuleResolver.Resolve(ephemeralRule, policy);

        Assert.False(resolved.RequiresUnprovisionedKey);

        var provider = new DeterministicTokenProvider();
        var vault = new FakeKeyVault(); // una sola vez, como el `using var vault` del endpoint por request
        var columnType = TestFixtures.TextType();

        string Mask(string sample)
        {
            var canon = Encoder.ToCanonical(sample, columnType, resolved.Canonicalization);
            Assert.True(canon.Success);
            var context = MaskingContextFactory.Build(resolved.KeyReference, resolved.OutputDomain, vault);
            return provider.Mask(canon.Canonical!, context);
        }

        var first = Mask("ana@example.com");
        var second = Mask("ana@example.com");
        var third = Mask("otro@example.com");

        Assert.Equal(first, second); // mismo valor de ejemplo -> mismo resultado dentro del mismo preview
        Assert.NotEqual(first, third);
        Assert.NotEqual("ana@example.com", first); // realmente se enmascaró, no quedó passthrough
    }

    [Fact]
    public void Preview_of_a_standalone_redact_rule_needs_no_key_and_masks_successfully()
    {
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), "test-policy", 1, DateTimeOffset.UtcNow);

        var ephemeralRule = MaskingRule.Standalone(
            Guid.NewGuid(), "__preview__", "__preview__", "__preview__", MaskingMethod.Redact, paramsJson: null);
        var resolved = MaskingRuleResolver.Resolve(ephemeralRule, policy);

        Assert.False(resolved.RequiresUnprovisionedKey);
        Assert.Null(resolved.KeyReference);

        var provider = new RedactProvider();
        var context = MaskingContextFactory.Build(resolved.KeyReference, resolved.OutputDomain, new FakeKeyVault());
        var canon = Encoder.ToCanonical("s3cr3t-value", TestFixtures.TextType(), resolved.Canonicalization);

        Assert.True(canon.Success);
        var masked = provider.Mask(canon.Canonical!, context);
        Assert.NotEqual("s3cr3t-value", masked);
    }

    [Fact]
    public void Preview_of_a_standalone_method_that_needs_a_deterministic_key_is_blocked_with_no_key_provisioning_route()
    {
        // BoundedPerturbation/DateShift/CompositeFormat/DictionarySubstitution: excluidos de
        // IdentityDomain.AllowedMethods y sin key slot propio para reglas standalone (ver el
        // comentario de MaskingRuleResolver) — el preview debe reportarlo, no intentar enmascarar.
        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), "test-policy", 1, DateTimeOffset.UtcNow);

        var ephemeralRule = MaskingRule.Standalone(
            Guid.NewGuid(), "__preview__", "__preview__", "__preview__", MaskingMethod.BoundedPerturbation, paramsJson: null);
        var resolved = MaskingRuleResolver.Resolve(ephemeralRule, policy);

        Assert.True(resolved.RequiresUnprovisionedKey);
        Assert.Null(resolved.KeyReference);
    }

    [Fact]
    public void Preview_reports_a_clean_canonicalization_failure_instead_of_throwing()
    {
        var (policy, domain) = TestFixtures.ActivePolicyWithDomain(
            Guid.NewGuid(), "public", "orders", "total_cents", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var ephemeralRule = MaskingRule.ForIdentityDomain(Guid.NewGuid(), "__preview__", "__preview__", "__preview__", domain.Id);
        var resolved = MaskingRuleResolver.Resolve(ephemeralRule, policy);

        // El analista tipeó un valor de ejemplo que no es un entero válido para una columna integer.
        var canon = Encoder.ToCanonical("not-a-number", TestFixtures.IntegerType(), resolved.Canonicalization);

        Assert.False(canon.Success);
        Assert.Equal(CanonicalizationFailure.Unparseable, canon.Failure);
    }
}
