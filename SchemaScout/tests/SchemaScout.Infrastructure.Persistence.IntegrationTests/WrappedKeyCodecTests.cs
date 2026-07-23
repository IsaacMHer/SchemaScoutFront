using SchemaScout.Infrastructure.Persistence;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

/// <summary>Sin Docker: el empaquetado Nonce||Ciphertext||Tag de <c>crypto_key.encrypted_key</c> es reversible.</summary>
public sealed class WrappedKeyCodecTests
{
    [Fact]
    public void Combine_and_split_round_trip()
    {
        var nonce = new byte[12];
        var ciphertext = new byte[32];
        var tag = new byte[16];
        Random.Shared.NextBytes(nonce);
        Random.Shared.NextBytes(ciphertext);
        Random.Shared.NextBytes(tag);

        var combined = WrappedKeyCodec.Combine(nonce, ciphertext, tag);
        var (splitNonce, splitCiphertext, splitTag) = WrappedKeyCodec.Split(combined);

        Assert.Equal(nonce, splitNonce);
        Assert.Equal(ciphertext, splitCiphertext);
        Assert.Equal(tag, splitTag);
    }

    [Fact]
    public void Split_throws_on_wrong_length()
    {
        Assert.Throws<InvalidOperationException>(() => WrappedKeyCodec.Split(new byte[10]));
    }
}
