using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SchemaScout.Domain.Identity;

namespace SchemaScout.WebApi.Auth;

/// <summary>Token emitido, con la expiración calculada en el mismo lugar que la firma (evita que el llamador la recalcule y se desincronice).</summary>
public sealed record IssuedToken(string AccessToken, DateTimeOffset ExpiresAt);

/// <summary>Emite el JWT de sesión. El rol viaja como <see cref="ClaimTypes.Role"/> con el nombre exacto de <see cref="UserRole"/> — así <c>RequireRole</c> lo reconoce sin una tabla de traducción aparte.</summary>
public sealed class JwtTokenService(IOptions<JwtOptions> options, TimeProvider clock)
{
    public IssuedToken IssueToken(AppUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var opts = options.Value;

        if (string.IsNullOrWhiteSpace(opts.SigningKey))
        {
            throw new InvalidOperationException("Jwt:SigningKey no está configurado.");
        }

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(opts.SigningKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var now = clock.GetUtcNow();
        var expiresAt = now.AddMinutes(opts.AccessTokenLifetimeMinutes);

        var token = new JwtSecurityToken(
            issuer: opts.Issuer,
            audience: opts.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return new IssuedToken(new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}
