# Realm Validation

When a registry responds to a request with a `401 Unauthorized` and a
`WWW-Authenticate: Bearer` challenge, that challenge contains a `realm` — the URL
of the token endpoint the client should contact to obtain a bearer token. The
`realm` is **supplied by the (potentially untrusted) registry**, so before the
client sends credentials there, it validates the realm with an
[`IRealmValidator`](../../src/OrasProject.Oras/Registry/Remote/Auth/IRealmValidator.cs).

This guards against a malicious or compromised registry directing the client to
send credentials/tokens to an attacker-controlled host.

## Default behavior: least-permissive

`Client` uses [`DefaultRealmValidator`](../../src/OrasProject.Oras/Registry/Remote/Auth/DefaultRealmValidator.cs)
unless you supply your own. It applies these rules, in order:

1. Reject non-HTTP(S) schemes.
2. Reject `http` unless `AllowInsecureHttp` is enabled.
3. Reject realm URLs containing userinfo (e.g. `https://user:pass@host/...`).
4. **Allow** if the realm host matches the registry host (same host, port-aware).
5. **Allow** if the realm host is in `TrustedRealmHosts` and the realm is on the scheme-default port.
6. Otherwise **deny**.

> [!IMPORTANT]
> `TrustedRealmHosts` is **empty by default**. Out of the box, only realms on the
> **same host** as the registry are allowed (rule 4). The SDK is intentionally
> host-agnostic and does **not** bake in trust for any specific registry.

Many public registries serve their token endpoint from a **different** host than
the registry itself, for example:

| Registry            | Auth realm host     |
| ------------------- | ------------------- |
| `registry-1.docker.io` (Docker Hub) | `auth.docker.io`    |
| `registry.gitlab.com` (GitLab)      | `gitlab.com`        |
| `nvcr.io` (NVIDIA NGC)              | `authn.nvidia.com`  |

Because these auth hosts differ from the registry host, they are **rejected by
default** and must be opted into explicitly (see below).

## Opting in to cross-host auth realms

Add the realm's auth host(s) to `TrustedRealmHosts`:

```csharp
using System.Collections.Immutable;
using OrasProject.Oras.Registry.Remote.Auth;

var validator = new DefaultRealmValidator
{
    TrustedRealmHosts = ImmutableHashSet.Create(
        "auth.docker.io",       // Docker Hub (registry-1.docker.io)
        "gitlab.com",           // GitLab (registry.gitlab.com)
        "authn.nvidia.com",     // NVIDIA NGC (nvcr.io)
        "login.mycompany.com")  // your enterprise auth endpoint
};

var client = new Client(httpClient)
{
    RealmValidator = validator
};
```

`TrustedRealmHosts` accepts any `IReadOnlySet<string>`. Prefer an
[`ImmutableHashSet<string>`](https://learn.microsoft.com/dotnet/api/system.collections.immutable.immutablehashset-1):
the trusted-host allowlist is fixed configuration, so an immutable set makes
that intent explicit and is safe to share across clients. The validator also
snapshots the set on assignment, so later mutations to a mutable collection you
passed in have no effect.

Hostnames are normalized (lowercased, trailing dots stripped) and the match is
case-insensitive. A trusted host is still required to be on the default port for
its scheme and to pass the scheme/userinfo checks above.

## Local development over HTTP

For a registry running on `localhost` without TLS, enable `AllowInsecureHttp`:

```csharp
var validator = new DefaultRealmValidator { AllowInsecureHttp = true };
var client = new Client(httpClient) { RealmValidator = validator };
```

This only relaxes the scheme check; the same-host / trusted-host rules still apply.

## Custom validators

For full control (for example, allowing any auth host within a corporate domain
suffix), implement `IRealmValidator` and assign it to `Client.RealmValidator`:

```csharp
public class CorporateDomainRealmValidator : IRealmValidator
{
    private readonly string _allowedSuffix;

    public CorporateDomainRealmValidator(string allowedDomainSuffix)
        => _allowedSuffix = allowedDomainSuffix.ToLowerInvariant();

    public Task<bool> IsRealmAllowedAsync(
        Uri registryUri, Uri realmUri, CancellationToken cancellationToken = default)
    {
        if (!realmUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(false);
        }

        var host = realmUri.Host.ToLowerInvariant();
        return Task.FromResult(host.EndsWith(_allowedSuffix, StringComparison.Ordinal));
    }
}
```

## Token transport and OAuth2 fallback

Realm validation decides which token endpoints are allowed. `Client.TokenClient`
lets callers apply a separate HTTP policy to those endpoints. It handles both
distribution-token GET requests and OAuth2 POST requests, including refresh grants.
When it is null, token requests use `BaseClient` as before. `NoRedirectClient`
continues to control registry requests that capture redirect locations.

A supplied token client inherits none of `BaseClient`'s timeout, proxy, default
headers, or delegating handlers such as logging and retries. Configure those
settings independently. The caller owns and disposes the supplied HTTP clients.
Disable automatic redirects on the token transport to prevent forwarding
credentials in headers or OAuth form bodies to another endpoint.

For example, given an `ICredentialProvider` named `credentials`:

```csharp
using var registryTransport = new HttpClient();
using var tokenTransport = new HttpClient(new HttpClientHandler
{
    AllowAutoRedirect = false,
})
{
    Timeout = TimeSpan.FromSeconds(30),
};
var client = new Client(
    httpClient: registryTransport,
    noRedirectHttpClient: null,
    credentialProvider: credentials,
    accessTokenProvider: null,
    cache: null,
    tokenHttpClient: tokenTransport)
{
    AttemptOAuth2Fallback = true,
};
```

The constructor overload and `TokenClient` property configure the same transport.
Configure the client before sending requests, including when using the mutable
`TokenClient`, `AttemptOAuth2Fallback`, and `ForceAttemptOAuth2` properties.

`AttemptOAuth2Fallback` is disabled by default. When enabled with a nonempty
username and password, a token GET rejected with **400, 401, 404, or 405** is retried
once as an OAuth2 password-grant POST. Other statuses, including 403, 429, and 5xx,
do not trigger fallback. Neither do redirects, transport failures, cancellation,
or anonymous authentication. If the POST also returns an HTTP rejection, the
original GET exception is rethrown with its status, diagnostics, and stack intact.
This preserves the existing cold-probe recovery for stale cached bearer tokens.
Transport failures and cancellation during the POST propagate directly.

`ForceAttemptOAuth2 = true` skips the distribution GET and uses OAuth2 directly.
A refresh token also selects OAuth2 directly, using the refresh-token grant.
Neither flow adds another POST on failure. A ready-to-use token returned by an
`IAccessTokenProvider`, or a credential's `AccessToken`, bypasses token acquisition.

Fallback can double failed authentication attempts: one GET and one POST per
acquisition. Stale-token cold-probe recovery can repeat acquisition, making up to
four failed attempts for one registry request. Repeated or concurrent requests can
repeat these attempts. Consider the registry's account-lockout policy when enabling
this option.

## Runnable examples

See
[`examples/OrasProject.Oras.Examples.RealmValidation`](../../examples/OrasProject.Oras.Examples.RealmValidation/RealmValidationExamples.cs)
for runnable versions of the snippets above, including
`CreateClientTrustingWellKnownPublicRegistries`.
