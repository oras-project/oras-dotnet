// Copyright The ORAS Authors.
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
// http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Net;
using System.Net.Http.Headers;
using OrasProject.Oras.Registry.Remote.Auth;
using OrasProject.Oras.Registry.Remote.Exceptions;
using static OrasProject.Oras.Tests.Remote.Util.Util;
using Xunit;

namespace OrasProject.Oras.Tests.Registry.Remote.Auth;

public class OAuthFallbackTest
{
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, null)]
    [InlineData(HttpStatusCode.Unauthorized, null)]
    [InlineData(HttpStatusCode.NotFound, null)]
    [InlineData(HttpStatusCode.MethodNotAllowed, null)]
    [InlineData(HttpStatusCode.MethodNotAllowed, "")]
    [InlineData(HttpStatusCode.MethodNotAllowed, " ")]
    [InlineData(HttpStatusCode.MethodNotAllowed, "\t\r\n")]
    public async Task SendAsync_RejectedTokenGet_RetriesRegistryWithOAuthToken(
        HttpStatusCode getStatus, string? refreshToken)
    {
        var host = NewHost();
        var authorizations = new List<string?>();
        using var registry = new HttpClient(CustomHandler((request, _) =>
        {
            Assert.Equal("/v2/app/manifests/v1", request.RequestUri!.AbsolutePath);
            authorizations.Add(request.Headers.Authorization?.Parameter);
            return request.Headers.Authorization?.Parameter == "fresh-token"
                ? Reply(request, HttpStatusCode.OK)
                : Challenge(request, $"https://{host}/token");
        }).Object);
        var methods = new List<HttpMethod>();
        using var tokens = new HttpClient(CustomHandler(async (request, cancellationToken) =>
        {
            Assert.Equal("/token", request.RequestUri!.AbsolutePath);
            Assert.False(request.Headers.Contains("X-Registry-Only"));
            methods.Add(request.Method);
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
                return Reply(request, getStatus);
            }
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.Contains("grant_type=password", form);
            Assert.DoesNotContain("refresh_token", form);
            Assert.Contains("username=user", form);
            Assert.Contains("password=password", form);
            Assert.Contains("scope=repository%3Aapp%3Apull", form);
            return Token(request);
        }).Object);
        registry.DefaultRequestHeaders.Add("X-Registry-Only", "registry-value");
        var client = CreateClient(host, registry, tokens, refreshToken);
        using var original = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/v2/app/manifests/v1");

        using var response = await client.SendAsync(original);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new string?[] { null, "fresh-token" }, authorizations);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Post }, methods);
        Assert.Null(original.Headers.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task SendAsync_BothTokenRequestsRejected_PreservesGetError(HttpStatusCode postStatus)
    {
        var host = NewHost();
        using var registry = new HttpClient(CustomHandler((request, _) =>
            Challenge(request, $"https://{host}/token")).Object);
        var methods = new List<HttpMethod>();
        using var tokens = new HttpClient(CustomHandler((request, _) =>
        {
            methods.Add(request.Method);
            return request.Method == HttpMethod.Get
                ? Reply(request, HttpStatusCode.Unauthorized,
                    "{\"errors\":[{\"code\":\"DENIED\",\"message\":\"distribution credentials rejected\"}]}")
                : Reply(request, postStatus, "{\"error\":\"unsupported_grant_type\"}");
        }).Object);
        var client = CreateClient(host, registry, tokens);
        using var original = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/v2/app/manifests/v1");

        var error = await Assert.ThrowsAsync<ResponseException>(() => client.SendAsync(original));

        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Equal(HttpMethod.Get, error.Method);
        Assert.Equal($"https://{host}/token?scope=repository%3Aapp%3Apull", error.RequestUri!.AbsoluteUri);
        Assert.Contains("distribution credentials rejected", error.Message);
        Assert.Contains(nameof(Client.FetchDistributionTokenAsync), error.StackTrace);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Post }, methods);
    }

    [Theory]
    [InlineData("GET", HttpStatusCode.BadRequest)]
    [InlineData("HEAD", HttpStatusCode.NotFound)]
    [InlineData("GET", HttpStatusCode.MethodNotAllowed)]
    public async Task SendAsync_StaleTokenAndRejectedOAuth_ColdProbeRecovers(
        string method, HttpStatusCode postStatus)
    {
        var host = NewHost();
        var authorizations = new List<string?>();
        using var registry = new HttpClient(CustomHandler((request, _) =>
        {
            var token = request.Headers.Authorization?.Parameter;
            authorizations.Add(token);
            return token == "fresh-token" ? Reply(request, HttpStatusCode.OK)
                : Challenge(request, $"https://{host}/{(token == "stale-token" ? "stale" : "fresh")}/token");
        }).Object);
        var attempts = new List<string>();
        using var tokens = new HttpClient(CustomHandler((request, _) =>
        {
            attempts.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            if (request.RequestUri.AbsolutePath == "/fresh/token")
            {
                return Token(request);
            }
            return Reply(request, request.Method == HttpMethod.Get ? HttpStatusCode.Unauthorized : postStatus);
        }).Object);
        var client = CreateClient(host, registry, tokens);
        client.Cache.SetCache(host, ChallengeScheme.Bearer, string.Empty, "stale-token");
        using var original = new HttpRequestMessage(new HttpMethod(method), $"https://{host}/v2/app/manifests/v1");

        using var response = await client.SendAsync(original);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new string?[] { "stale-token", null, "fresh-token" }, authorizations);
        Assert.Equal(new[] { "GET /stale/token", "POST /stale/token", "GET /fresh/token" }, attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_CancelledAfterTokenRejection_DoesNotContinue(bool afterPost)
    {
        var host = NewHost();
        using var cancellation = new CancellationTokenSource();
        using var registry = new HttpClient(CustomHandler((request, _) =>
            Challenge(request, $"https://{host}/token")).Object);
        var methods = new List<HttpMethod>();
        using var tokens = new HttpClient(CustomHandler((request, _) =>
        {
            methods.Add(request.Method);
            if (afterPost && request.Method == HttpMethod.Get)
            {
                return Reply(request, HttpStatusCode.Unauthorized);
            }
            return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
            {
                RequestMessage = request,
                Content = new CancelOnDisposeContent(cancellation),
            };
        }).Object);
        var client = CreateClient(host, registry, tokens);
        using var original = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/v2/app/manifests/v1");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(
            original, cancellationToken: cancellation.Token));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(afterPost ? new[] { HttpMethod.Get, HttpMethod.Post } : [HttpMethod.Get], methods);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_OAuthTransportFailure_IsNotReplacedByGetError(bool cancel)
    {
        var host = NewHost();
        using var registry = new HttpClient(CustomHandler((request, _) =>
            Challenge(request, $"https://{host}/token")).Object);
        Exception failure = cancel ? new OperationCanceledException() : new HttpRequestException("POST failed");
        var methods = new List<HttpMethod>();
        using var tokens = new HttpClient(CustomHandler((request, _) =>
        {
            methods.Add(request.Method);
            return request.Method == HttpMethod.Get
                ? Task.FromResult(Reply(request, HttpStatusCode.MethodNotAllowed))
                : Task.FromException<HttpResponseMessage>(failure);
        }).Object);
        var client = CreateClient(host, registry, tokens);
        using var original = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/v2/app/manifests/v1");

        var error = await Record.ExceptionAsync(() => client.SendAsync(original));

        if (cancel)
        {
            Assert.IsAssignableFrom<OperationCanceledException>(error);
        }
        else
        {
            Assert.Same(failure, error);
        }
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Post }, methods);
    }

    [Theory]
    [InlineData("", "password")]
    [InlineData("user", "")]
    [InlineData(" ", "password")]
    [InlineData("user", " ")]
    public async Task SendAsync_IncompleteCredentials_DoNotAttemptPasswordGrant(string username, string password)
    {
        var host = NewHost();
        using var registry = new HttpClient(CustomHandler((request, _) =>
            Challenge(request, $"https://{host}/token")).Object);
        var methods = new List<HttpMethod>();
        using var tokens = new HttpClient(CustomHandler((request, _) =>
        {
            methods.Add(request.Method);
            return Reply(request, HttpStatusCode.MethodNotAllowed);
        }).Object);
        var client = new Client(registry, null,
            new SingleRegistryCredentialProvider(host, new Credential(username, password)), null, null, tokens)
        {
            AttemptOAuth2Fallback = true,
        };
        using var original = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/v2/app/manifests/v1");

        var error = await Assert.ThrowsAsync<ResponseException>(() => client.SendAsync(original));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, error.StatusCode);
        Assert.Equal(new[] { HttpMethod.Get }, methods);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SendAsync_ForcedOAuthOrRefreshToken_SkipsDistributionGet(bool force, bool refresh)
    {
        var host = NewHost();
        using var registry = new HttpClient(CustomHandler((request, _) =>
            request.Headers.Authorization?.Parameter == "fresh-token" ? Reply(request, HttpStatusCode.OK)
                : Challenge(request, $"https://{host}/token")).Object);
        var methods = new List<HttpMethod>();
        using var tokens = new HttpClient(CustomHandler(async (request, cancellationToken) =>
        {
            methods.Add(request.Method);
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.Contains(refresh ? "grant_type=refresh_token" : "grant_type=password", form);
            return Token(request);
        }).Object);
        var credential = new Credential("user", "password") { RefreshToken = refresh ? "refresh-token" : null };
        var client = new Client(registry, null, new SingleRegistryCredentialProvider(host, credential),
            null, null, tokens);
        // Both properties follow the existing mutable authentication configuration pattern.
        client.AttemptOAuth2Fallback = true;
        client.ForceAttemptOAuth2 = force;
        using var original = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/v2/app/manifests/v1");

        using var response = await client.SendAsync(original);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { HttpMethod.Post }, methods);
    }

    // Cancel after ParseErrorResponseAsync has read the token error, as the response leaves its using scope.
    private sealed class CancelOnDisposeContent(CancellationTokenSource cancellation) : StringContent("{}")
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                cancellation.Cancel();
            }
            base.Dispose(disposing);
        }
    }

    private static string NewHost() => $"reg-{Guid.NewGuid():N}.example.com";

    private static Client CreateClient(
        string host, HttpClient registry, HttpClient tokens, string? refreshToken = null)
        => new(registry, new SingleRegistryCredentialProvider(host, new Credential("user", "password", refreshToken)))
        {
            TokenClient = tokens,
            AttemptOAuth2Fallback = true,
        };

    private static HttpResponseMessage Reply(HttpRequestMessage request, HttpStatusCode status, string body = "{}")
        => new(status) { RequestMessage = request, Content = new StringContent(body) };

    private static HttpResponseMessage Token(HttpRequestMessage request)
        => Reply(request, HttpStatusCode.OK, "{\"access_token\":\"fresh-token\"}");

    private static HttpResponseMessage Challenge(HttpRequestMessage request, string realm)
    {
        var response = Reply(request, HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue(
            "Bearer", $"realm=\"{realm}\",scope=\"repository:app:pull\""));
        return response;
    }
}
