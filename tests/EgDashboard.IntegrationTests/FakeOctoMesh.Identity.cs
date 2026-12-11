using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using WireMock.RequestBuilders;

namespace EgDashboard.IntegrationTests;

/// <summary>
/// Identity part of the fake OctoMesh: discovery document and signing key (RS256) at the same paths
/// as <c>connect.machasing.com</c>, and access tokens shaped like those of a <c>client_credentials</c>
/// client (<c>tenant_id</c>, <c>client_id</c>, <c>scope</c>).
/// </summary>
public sealed partial class FakeOctoMesh
{
    public const string KeyId = "fake-signing-key-1";

    private readonly RSA _signingKey = RSA.Create(2048);

    /// <summary>The issuer as in the discovery document (with the trailing slash, like the real one).</summary>
    public string Issuer => Url + "/";

    /// <summary>A signing key of an attacker: not published by the fake.</summary>
    public static SecurityKey ForeignKey(string keyId = KeyId) => new RsaSecurityKey(RSA.Create(2048)) { KeyId = keyId };

    /// <summary>
    /// An access token signed with the fake's key (or <paramref name="key"/>; <c>null</c> with
    /// <paramref name="unsigned"/> gives <c>alg: none</c>). Valid for an hour unless <paramref name="expires"/> is given.
    /// </summary>
    public string AccessToken(
        string? tenant = "eg-ttm",
        string? clientId = "eg-ttm-ait",
        DateTimeOffset? expires = null,
        string? issuer = null,
        string? audience = null,
        SecurityKey? key = null,
        bool unsigned = false)
    {
        var now = DateTimeOffset.UtcNow;
        var until = expires ?? now.AddHours(1);
        var claims = new Dictionary<string, object> { ["scope"] = "octo_api", ["jti"] = Guid.NewGuid().ToString("N") };
        if (tenant is not null)
        {
            claims["tenant_id"] = tenant;
        }

        if (clientId is not null)
        {
            claims["client_id"] = clientId;
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer ?? Issuer,
            Audience = audience,
            IssuedAt = until.AddHours(-1).UtcDateTime,
            NotBefore = until.AddHours(-1).UtcDateTime,
            Expires = until.UtcDateTime,
            TokenType = "at+jwt",
            Claims = claims,
            SigningCredentials = unsigned ? null : new SigningCredentials(key ?? new RsaSecurityKey(_signingKey) { KeyId = KeyId }, SecurityAlgorithms.RsaSha256),
        };
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <summary>Requests for the discovery document and the keys.</summary>
    public int DiscoveryRequests => Logged("/.well-known/openid-configuration").Count() + Logged("/.well-known/openid-configuration/jwks").Count();

    private void AnswerDiscovery()
    {
        Server.Given(Request.Create().WithPath("/.well-known/openid-configuration").UsingGet())
            .RespondWith(Json($$"""
                {
                  "issuer": "{{Issuer}}",
                  "jwks_uri": "{{Url}}/.well-known/openid-configuration/jwks",
                  "token_endpoint": "{{Url}}/connect/token",
                  "introspection_endpoint": "{{Url}}/connect/introspect",
                  "grant_types_supported": ["authorization_code", "client_credentials"],
                  "id_token_signing_alg_values_supported": ["RS256"]
                }
                """));
        var p = _signingKey.ExportParameters(includePrivateParameters: false);
        Server.Given(Request.Create().WithPath("/.well-known/openid-configuration/jwks").UsingGet())
            .RespondWith(Json($$"""
                {"keys":[{"kid":"{{KeyId}}","use":"sig","kty":"RSA","alg":"RS256","e":"{{Base64UrlEncoder.Encode(p.Exponent)}}","n":"{{Base64UrlEncoder.Encode(p.Modulus)}}"}]}
                """));
    }
}
