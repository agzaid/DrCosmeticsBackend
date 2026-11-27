using System.Security.Claims;
using LumaBeauty.Infrastructure.Identity;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace LumaBeauty.Api.Security;

/// <summary>
/// The sign-in credential: a JWT (HS256, signed with a key derived from <c>Jwt:SigningKey</c>). It carries the
/// account id, the e-mail, the roles and the account's security stamp at the time it was issued. The stamp is
/// compared with the database on every request (see <see cref="SessionAuthentication"/>), so signing out, blocking
/// an account or changing its password ends every token issued before.
/// </summary>
public sealed class SessionTokens
{
    /// <summary>The cookie that carries the token for browsers. Scripts may send it as a bearer token instead.</summary>
    public const string CookieName = "luma_auth";

    public const string StampClaim = "stamp";

    private const string Issuer = "LumaBeauty";
    private const string Audience = "LumaBeauty";

    private readonly SymmetricSecurityKey _key;
    private readonly JsonWebTokenHandler _handler = new();

    public SessionTokens(AuthKeys keys)
    {
        _key = new SymmetricSecurityKey(keys.Derive("jwt"));
        Validation = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudience = Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = _key,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role
        };
    }

    public TokenValidationParameters Validation { get; }

    public string Create(ApplicationUser user, IEnumerable<string> roles, DateTime expiresUtc)
    {
        var identity = new ClaimsIdentity();
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, user.Id));
        identity.AddClaim(new Claim(ClaimTypes.Name, user.Email ?? user.UserName ?? user.Id));
        identity.AddClaim(new Claim(StampClaim, user.SecurityStamp ?? string.Empty));
        foreach (var role in roles)
        {
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        }

        return _handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = identity,
            Issuer = Issuer,
            Audience = Audience,
            IssuedAt = DateTime.UtcNow,
            NotBefore = DateTime.UtcNow,
            Expires = expiresUtc,
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)
        });
    }
}
