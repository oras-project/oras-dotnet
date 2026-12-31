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
using System.IO;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using Moq;
using Moq.Protected;
using OrasProject.Oras.Registry.Remote.Auth;
using OrasProject.Oras.Registry.Remote.Exceptions;
using OrasProject.Oras.Tests.Registry.Remote;
using static OrasProject.Oras.Tests.Remote.Util.Util;
using Xunit;

namespace OrasProject.Oras.Tests.Registry.Remote.Auth;

public class ClientTest
{
    private const string _userAgent = "oras-dotnet";

    [Fact]
    public void IsCredentialEmpty_AllFieldsEmpty_ReturnsTrue()
    {
        // Arrange
        var credential = new Credential
        {
            Username = string.Empty,
            Password = string.Empty,
            RefreshToken = string.Empty,
            AccessToken = string.Empty
        };

        // Act
        var result = credential.IsEmpty();

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void IsCredentialEmpty_UsernameNotEmpty_ReturnsFalse()
    {
        // Arrange
        var credential = new Credential
        {
            Username = "user",
            Password = string.Empty,
            RefreshToken = string.Empty,
            AccessToken = string.Empty
        };

        // Act
        var result = credential.IsEmpty();

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void IsCredentialEmpty_PasswordNotEmpty_ReturnsFalse()
    {
        // Arrange
        var credential = new Credential
        {
            Username = string.Empty,
            Password = "password",
            RefreshToken = string.Empty,
            AccessToken = string.Empty
        };

        // Act
        var result = credential.IsEmpty();

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void IsCredentialEmpty_RefreshTokenNotEmpty_ReturnsFalse()
    {
        // Arrange
        var credential = new Credential
        {
            Username = string.Empty,
            Password = string.Empty,
            RefreshToken = "refreshToken",
            AccessToken = string.Empty
        };

        // Act
        var result = credential.IsEmpty();

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void IsCredentialEmpty_AccessTokenNotEmpty_ReturnsFalse()
    {
        // Arrange
        var credential = new Credential
        {
            Username = string.Empty,
            Password = string.Empty,
            RefreshToken = string.Empty,
            AccessToken = "accessToken"
        };

        // Act
        var result = credential.IsEmpty();

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task FetchOauth2Token_WithRefreshToken_ReturnsAccessToken()
    {
        // Arrange
        var expectedToken = "test_access_token";
        var realm = "https://example.com";
        var service = "test_service";
        var refreshToken = "refresh_token";
        string[] scopes = ["repository:repo1:push", "repository:repo2:*"];
        var credential = new Credential
        {
            RefreshToken = refreshToken
        };

        async Task<HttpResponseMessage> MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var response = new HttpResponseMessage();
            response.RequestMessage = req;
            if (req.Method == HttpMethod.Post && req.RequestUri?.AbsoluteUri.TrimEnd('/') == realm.TrimEnd('/'))
            {
                if (req.Content?.Headers.ContentType?.MediaType != "application/x-www-form-urlencoded")
                {
                    return new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType);
                }

                var formData = await req.Content.ReadAsStringAsync(cancellationToken);
                if (!string.IsNullOrEmpty(formData))
                {
                    var formValues = System.Web.HttpUtility.ParseQueryString(formData);
                    if (formValues["grant_type"] == "refresh_token"
                        && formValues["refresh_token"] == refreshToken
                        && formValues["service"] == service
                        && formValues["client_id"] == _userAgent
                        && formValues["scope"] == string.Join(" ", scopes))
                    {
                        response.StatusCode = HttpStatusCode.OK;
                        response.Content = new StringContent($"{{\"access_token\": \"{expectedToken}\"}}");
                        return response;
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));

        var cancellationToken = new CancellationToken();
        // Act
        var result = await client.FetchOauth2TokenAsync(
            realm,
            service,
            scopes,
            credential,
            cancellationToken);

        // Assert
        Assert.Equal(expectedToken, result);
    }

    [Fact]
    public async Task FetchOauth2Token_WithUsernameAndPassword_ReturnsAccessToken()
    {
        // Arrange
        var expectedToken = "test_access_token";
        var realm = "https://example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:push", "repository:repo2:*"];
        var username = "test_user";
        var password = "password";
        var credential = new Credential
        {
            Username = username,
            Password = password
        };

        async Task<HttpResponseMessage> MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var response = new HttpResponseMessage();
            response.RequestMessage = req;
            if (req.Method == HttpMethod.Post && req.RequestUri?.AbsoluteUri.TrimEnd('/') == realm.TrimEnd('/'))
            {
                if (req.Content?.Headers.ContentType?.MediaType != "application/x-www-form-urlencoded")
                {
                    return new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType);
                }

                var formData = await req.Content.ReadAsStringAsync(cancellationToken);
                if (!string.IsNullOrEmpty(formData))
                {
                    var formValues = System.Web.HttpUtility.ParseQueryString(formData);
                    if (formValues["grant_type"] == "password"
                        && formValues["username"] == username
                        && formValues["password"] == password
                        && formValues["service"] == service
                        && formValues["client_id"] == _userAgent
                        && formValues["scope"] == string.Join(" ", scopes))
                    {
                        response.StatusCode = HttpStatusCode.OK;
                        response.Content = new StringContent($"{{\"access_token\": \"{expectedToken}\"}}");
                        return response;
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));
        var cancellationToken = new CancellationToken();
        // Act
        var result = await client.FetchOauth2TokenAsync(
            realm,
            service,
            scopes,
            credential,
            cancellationToken);

        // Assert
        Assert.Equal("test_access_token", result);
    }

    [Fact]
    public async Task FetchOauth2Token_MissingCredentials_ThrowsAuthenticationException()
    {
        // Arrange
        var credential = new Credential();
        var realm = "https://example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:push", "repository:repo2:*"];
        var client = new Client(new HttpClient());

        // Act & Assert
        var exception = await Assert.ThrowsAsync<AuthenticationException>(() =>
            client.FetchOauth2TokenAsync(
            realm,
            service,
            scopes,
            credential,
            CancellationToken.None));
        Assert.Equal("missing username or password for bearer auth", exception.Message);
    }

    [Fact]
    public async Task FetchOauth2Token_InvalidResponse_ThrowsAuthenticationException()
    {
        // Arrange
        var realm = "https://example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:push", "repository:repo2:*"];

        var mockHandler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent("{\"access_token\":\"\"}")
            });

        var credential = new Credential
        {
            RefreshToken = "test_refresh_token"
        };

        var client = new Client(new HttpClient(mockHandler.Object));

        // Act & Assert
        var exception = await Assert.ThrowsAsync<AuthenticationException>(() =>
            client.FetchOauth2TokenAsync(
                realm,
                service,
                scopes,
                credential,
                CancellationToken.None));
        Assert.Equal("AccessToken is empty or missing", exception.Message);
    }

    [Fact]
    public async Task FetchOauth2Token_NonOkResponse_ThrowsException()
    {
        // Arrange
        var realm = "https://example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:push", "repository:repo2:*"];
        var mockHandler = new Mock<HttpMessageHandler>();
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.BadRequest,
                Content = new StringContent("{\"error\": \"invalid_request\"}")
            });

        var credential = new Credential
        {
            RefreshToken = "test_refresh_token"
        };

        var client = new Client(new HttpClient(mockHandler.Object));

        // Act & Assert
        await Assert.ThrowsAsync<ResponseException>(() =>
            client.FetchOauth2TokenAsync(
                realm,
                service,
                scopes,
                credential,
                CancellationToken.None));
    }

    [Fact]
    public async Task FetchDistributionToken_WithUsernamePassword_ReturnsAccessToken()
    {
        // Arrange
        var expectedToken = "test_access_token";
        var realm = "https://example.com";
        var service = "test_service";
        string[] expectedScopes = ["repository:repo1:pull", "repository:repo2:push"];
        var username = "test_user";
        var password = "test_password";

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.GetLeftPart(UriPartial.Path).TrimEnd('/') == realm.TrimEnd('/'))
            {
                var queryParams = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                if (queryParams["service"] == service &&
                    queryParams["scope"]?.Split(",").SequenceEqual(expectedScopes) == true)
                {
                    if (req.Headers.Authorization != null &&
                        req.Headers.Authorization.Scheme == "Basic" &&
                        req.Headers.Authorization.Parameter ==
                        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")))
                    {
                        return new HttpResponseMessage
                        {
                            StatusCode = HttpStatusCode.OK,
                            Content = new StringContent($"{{\"access_token\": \"{expectedToken}\"}}"),
                            RequestMessage = req
                        };
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = req };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));

        // Act
        var result = await client.FetchDistributionTokenAsync(
            realm,
            service,
            expectedScopes,
            username,
            password,
            CancellationToken.None);

        // Assert
        Assert.Equal(expectedToken, result);
    }

    [Fact]
    public async Task FetchDistributionToken_WithUsernamePassword_ValidResponse_ReturnsToken()
    {
        // Arrange
        var expectedToken = "test_token";
        var realm = "https://example.com";
        var service = "test_service";
        string[] expectedScopes = ["repository:repo1:pull", "repository:repo2:push"];
        var username = "test_user";
        var password = "test_password";

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.GetLeftPart(UriPartial.Path).TrimEnd('/') == realm.TrimEnd('/'))
            {
                var queryParams = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                if (queryParams["service"] == service &&
                    queryParams["scope"]?.Split(",").SequenceEqual(expectedScopes) == true)
                {

                    if (req.Headers.Authorization != null &&
                        req.Headers.Authorization.Scheme == "Basic" &&
                        req.Headers.Authorization.Parameter ==
                        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{username}:{password}")))
                    {
                        return new HttpResponseMessage
                        {
                            StatusCode = HttpStatusCode.OK,
                            Content = new StringContent($"{{\"access_token\": \"{expectedToken}\"}}"),
                            RequestMessage = req
                        };
                    }
                }
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = req };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));

        // Act
        var result = await client.FetchDistributionTokenAsync(
            realm,
            service,
            expectedScopes,
            username,
            password,
            CancellationToken.None);

        // Assert
        Assert.Equal(expectedToken, result);
    }

    [Fact]
    public async Task FetchDistributionToken_MissingToken_ThrowsAuthenticationException()
    {
        // Arrange
        var realm = "https://example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:pull", "repository:repo2:push"];
        var username = "test_user";
        var password = "test_password";

        var mockHandler = new Mock<HttpMessageHandler>();
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent("{}")
            });

        var client = new Client(new HttpClient(mockHandler.Object));

        // Act & Assert
        var exception = await Assert.ThrowsAsync<AuthenticationException>(() =>
            client.FetchDistributionTokenAsync(
                realm,
                service,
                scopes,
                username,
                password,
                CancellationToken.None));
        Assert.Equal("Both AccessToken and Token are empty or missing", exception.Message);
    }

    [Fact]
    public async Task FetchDistributionToken_NonOkResponse_ThrowsResponseException()
    {
        // Arrange
        var realm = "https://example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:pull", "repository:repo2:push"];
        var username = "test_user";
        var password = "test_password";

        var mockHandler = new Mock<HttpMessageHandler>();
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) => new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.BadRequest,
                RequestMessage = req,
                Headers = { { "X-Request-Id", "token-service-request" } },
                Content = new StringContent("{\"error\": \"invalid_request\"}")
            });

        var client = new Client(new HttpClient(mockHandler.Object));

        // Act & Assert
        var exception = await Assert.ThrowsAsync<ResponseException>(() =>
            client.FetchDistributionTokenAsync(
                realm,
                service,
                scopes,
                username,
                password,
                CancellationToken.None));
        Assert.Equal("example.com", exception.RequestUri?.Host);
        Assert.Equal(["token-service-request"], exception.ResponseHeaders["X-Request-Id"]);
    }

    [Fact]
    public async Task FetchDistributionToken_EmptyUsernameAndPassword_NoAuthorizationHeader()
    {
        // Arrange
        var realm = "https://example.com";
        var service = "test_service";
        string[] expectedScopes = ["repository:repo1:pull", "repository:repo2:push"];
        var expectedToken = "test_access_token";

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.GetLeftPart(UriPartial.Path).TrimEnd('/') == realm.TrimEnd('/'))
            {
                var queryParams = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                if (queryParams["service"] == service &&
                    queryParams["scope"]?.Split(",").SequenceEqual(expectedScopes) == true)
                {
                    return new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.OK,
                        Content = new StringContent($"{{\"access_token\": \"{expectedToken}\"}}"),
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = req };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }
        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));

        // Act
        var result = await client.FetchDistributionTokenAsync(
            realm,
            service,
            expectedScopes,
            null,
            null,
            CancellationToken.None);

        // Assert
        Assert.Equal("test_access_token", result);

        // with only username
        result = await client.FetchDistributionTokenAsync(
            realm,
            service,
            expectedScopes,
            "username",
            null,
            CancellationToken.None);

        // Assert
        Assert.Equal("test_access_token", result);

        // with only password
        result = await client.FetchDistributionTokenAsync(
            realm,
            service,
            expectedScopes,
            null,
            "password",
            CancellationToken.None);

        // Assert
        Assert.Equal("test_access_token", result);
    }

    [Fact]
    public async Task FetchBasicAuth_ValidCredentials_ReturnsBase64EncodedToken()
    {
        // Arrange
        var registry = "https://example.com";
        var username = "test_user";
        var password = "test_password";
        var expectedToken = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(provider => provider.ResolveCredentialAsync(registry, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Credential
            {
                Username = username,
                Password = password
            });

        var client = new Client(new HttpClient(), mockCredentialProvider.Object);

        // Act
        var result = await client.FetchBasicAuthAsync(registry, CancellationToken.None);

        // Assert
        Assert.Equal(expectedToken, result);
    }

    [Fact]
    public async Task FetchBasicAuth_EmptyUsername_ThrowsAuthenticationException()
    {
        // Arrange
        var registry = "https://example.com";
        var password = "test_password";

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(provider => provider.ResolveCredentialAsync(registry, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Credential
            {
                Username = string.Empty,
                Password = password
            });

        var client = new Client(new HttpClient(), mockCredentialProvider.Object);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<AuthenticationException>(() =>
            client.FetchBasicAuthAsync(registry, CancellationToken.None));
        Assert.Equal("Missing username or password for basic authentication.", exception.Message);
    }

    [Fact]
    public async Task FetchBasicAuth_EmptyPassword_ThrowsAuthenticationException()
    {
        // Arrange
        var registry = "https://example.com";
        var username = "test_user";

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(provider => provider.ResolveCredentialAsync(registry, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Credential
            {
                Username = username,
                Password = string.Empty
            });

        var client = new Client(new HttpClient(), mockCredentialProvider.Object);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<AuthenticationException>(() =>
            client.FetchBasicAuthAsync(registry, CancellationToken.None));
        Assert.Equal("Missing username or password for basic authentication.", exception.Message);
    }

    [Fact]
    public async Task SendAsync_WithoutCredential_FetchDistributionToken()
    {
        // Arrange
        var host = "example.com";
        var expectedToken = "test_access_token";
        var realm = "https://auth.example.com";
        var service = "test_service";
        string[] expectedScopes = ["repository:repo1:pull", "repository:repo2:push"];

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.GetLeftPart(UriPartial.Path).TrimEnd('/') == realm.TrimEnd('/'))
            {
                var queryParams = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                if (queryParams["service"] == service &&
                    queryParams["scope"]?.Split(",").SequenceEqual(expectedScopes) == true)
                {
                    return new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.OK,
                        Content = new StringContent($"{{\"access_token\": \"{expectedToken}\"}}"),
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = req };
            }

            if (req.Method == HttpMethod.Get && req.RequestUri?.Host.TrimEnd('/') == host.TrimEnd('/'))
            {
                if (req.Headers.Authorization == null
                    || req.Headers.Authorization.Parameter != expectedToken
                    || req.Headers.Authorization.Scheme != "Bearer")
                {
                    return new HttpResponseMessage()
                    {
                        StatusCode = HttpStatusCode.Unauthorized,
                        Headers =
                        {
                            WwwAuthenticate =
                            {
                                new AuthenticationHeaderValue(
                                    "Bearer",
                                    $"realm=\"{realm}\",service=\"{service}\",scope=\"{string.Join(" ", expectedScopes)}\"")
                            }
                        },
                        RequestMessage = req
                    };
                }
                return new HttpResponseMessage()
                {
                    StatusCode = HttpStatusCode.OK,
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object))
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.example.com" }
            }
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        var cancellationToken = new CancellationToken();

        // Act
        var result = await client.SendAsync(request, cancellationToken: cancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null
                                                && req.Headers.Authorization.Scheme == "Bearer"
                                                && req.Headers.Authorization.Parameter == expectedToken),
            ItExpr.IsAny<CancellationToken>());

        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization == null
                                                && req.RequestUri != null
                                                && req.RequestUri.Host.TrimEnd('/') == host.TrimEnd('/')),
            ItExpr.IsAny<CancellationToken>());

        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization == null
                                                && req.RequestUri != null
                                                && req.RequestUri.GetLeftPart(UriPartial.Path).TrimEnd('/') == realm.TrimEnd('/')),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_WithAuthorizationHeader_ReturnsResponse()
    {
        // Arrange
        var mockHandler = new Mock<HttpMessageHandler>();
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK
            });

        var client = new Client(new HttpClient(mockHandler.Object));
        client.BaseClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test_token");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.com");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_WithCustomHeader_ReturnsResponse()
    {
        // Arrange
        var mockHandler = new Mock<HttpMessageHandler>();
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK
            });

        var expectedToken = "test_token";
        var client = new Client(new HttpClient(mockHandler.Object));
        client.CustomHeaders["Authorization"] = [$"Bearer {expectedToken}"];
        client.CustomHeaders["foo"] = ["bar", "bar1"];

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.com");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null &&
                                                req.Headers.Authorization.Scheme == "Bearer" &&
                                                req.Headers.Authorization.Parameter == expectedToken &&
                                                string.Join(" ", req.Headers.GetValues("foo")).Equals("bar bar1")),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_WithoutAuthorizationHeader_UsesCachedBasicAuth()
    {
        // Arrange
        var host = "example.com";
        var token = "test_basic_token";

        var mockHandler = new Mock<HttpMessageHandler>();
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK
            });

        var client = new Client(new HttpClient(mockHandler.Object));
        client.Cache.SetCache(host, ChallengeScheme.Basic, "", token);
        client.CustomHeaders["foo"] = ["bar"];
        client.CustomHeaders["foo"] = ["newBar"];

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null
                                                && req.Headers.Authorization.Scheme == "Basic"
                                                && req.Headers.Authorization.Parameter == token
                                                && "newBar".Equals(req.Headers.GetValues("foo").FirstOrDefault())),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_WithoutAuthorizationHeader_UsesCachedBearerAuth()
    {
        // Arrange
        var host = "example.com";
        var token = "test_bearer_token";
        string[] scopes = ["repository:repo1:pull,push", "repository:repo2:pull"];

        var mockHandler = new Mock<HttpMessageHandler>();
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK
            });

        var client = new Client(new HttpClient(mockHandler.Object));
        client.Cache.SetCache(host, ChallengeScheme.Bearer, string.Join(" ", scopes), token);
        Assert.True(Scope.TryParse(scopes[0], out var scope1));
        client.ScopeManager.SetScopeForRegistry(host, scope1, null);
        Assert.True(Scope.TryParse(scopes[1], out var scope2));
        client.ScopeManager.SetScopeForRegistry(host, scope2, null);
        client.CustomHeaders["foo"] = ["bar"];
        client.CustomHeaders["foo"] = ["newBar"];
        client.CustomHeaders["key1"] = ["value1"];

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null &&
                                                req.Headers.Authorization.Scheme == "Bearer"
                                                && req.Headers.Authorization.Parameter == token
                                                && "newBar".Equals(req.Headers.GetValues("foo").FirstOrDefault())
                                                && "value1".Equals(req.Headers.GetValues("key1").FirstOrDefault())),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_UnauthorizedResponse_FetchesNewBearerTokenAndRetries()
    {
        // Arrange
        var host = "example.com";
        var realm = "https://auth.example.com";
        var service = "test_service";
        var refreshToken = "refresh_token";
        var expectedToken = "access_token";

        string[] scopes = ["repository:repo1:pull,*,delete", "repository:repo2:delete"];
        string[] expectedScopes = ["repository:repo1:*", "repository:repo2:delete"];
        async Task<HttpResponseMessage> MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Post && req.RequestUri?.AbsoluteUri.TrimEnd('/') == realm.TrimEnd('/'))
            {
                if (req.Content?.Headers.ContentType?.MediaType != "application/x-www-form-urlencoded")
                {
                    return new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType);
                }

                var formData = await req.Content.ReadAsStringAsync(cancellationToken);
                if (!string.IsNullOrEmpty(formData))
                {
                    var formValues = System.Web.HttpUtility.ParseQueryString(formData);
                    if (formValues["grant_type"] == "refresh_token"
                        && formValues["refresh_token"] == refreshToken
                        && formValues["service"] == service
                        && formValues["client_id"] == _userAgent
                        && formValues["scope"] == string.Join(" ", expectedScopes))
                    {
                        return new HttpResponseMessage()
                        {
                            StatusCode = HttpStatusCode.OK,
                            Content = new StringContent($"{{\"access_token\": \"{expectedToken}\"}}"),
                            RequestMessage = req
                        };
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            if (req.Method == HttpMethod.Get && req.RequestUri?.Host.TrimEnd('/') == host.TrimEnd('/'))
            {
                if (req.Headers.Authorization == null
                    || req.Headers.Authorization.Parameter != expectedToken
                    || req.Headers.Authorization.Scheme != "Bearer")
                {
                    return new HttpResponseMessage()
                    {
                        StatusCode = HttpStatusCode.Unauthorized,
                        Headers =
                        {
                            WwwAuthenticate =
                            {
                                new AuthenticationHeaderValue(
                                    "Bearer",
                                    $"realm=\"{realm}\",service=\"{service}\",scope=\"{string.Join(" ", scopes)}\"")
                            }
                        },
                        RequestMessage = req
                    };
                }

                if (string.Join(" ", req.Headers.GetValues("foo")).Equals("bar abc") &&
                    "value1".Equals(req.Headers.GetValues("key1").FirstOrDefault()))
                {
                    return new HttpResponseMessage()
                    {
                        StatusCode = HttpStatusCode.OK,
                        RequestMessage = req
                    };
                }
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(provider => provider.ResolveCredentialAsync(host, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Credential
            {
                RefreshToken = refreshToken
            });
        var mockHandler = CustomHandler(MockHttpRequestHandler);

        var client = new Client(new HttpClient(mockHandler.Object), mockCredentialProvider.Object)
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.example.com" }
            }
        };
        client.CustomHeaders["foo"] = ["bar"];
        client.CustomHeaders["foo"].Add("abc");
        client.CustomHeaders["key1"] = ["value1"];
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null &&
                                                req.Headers.Authorization.Scheme == "Bearer"
                                                && req.Headers.Authorization.Parameter == expectedToken),
            ItExpr.IsAny<CancellationToken>());
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Exactly(2),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization == null),
            ItExpr.IsAny<CancellationToken>());

        mockHandler.Invocations.Clear(); // Clear invocations to ensure no residual state between tests

        using var request2 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        response = await client.SendAsync(request2, cancellationToken: CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization == null),
            ItExpr.IsAny<CancellationToken>());

        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null &&
                                                req.Headers.Authorization.Scheme == "Bearer"
                                                && req.Headers.Authorization.Parameter == expectedToken),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_UnauthorizedResponse_BearerChallengeWithoutService_OmitsServiceInTokenRequest()
    {
        // Arrange
        var host = "noservice.example.com";
        var realm = "https://auth.noservice.example.com";
        var refreshToken = "refresh_token";
        var expectedToken = "access_token";
        string[] scopes = ["repository:repo1:pull"];

        async Task<HttpResponseMessage> MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Post && req.RequestUri?.AbsoluteUri.TrimEnd('/') == realm.TrimEnd('/'))
            {
                if (req.Content?.Headers.ContentType?.MediaType != "application/x-www-form-urlencoded")
                {
                    return new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType);
                }

                var formData = await req.Content.ReadAsStringAsync(cancellationToken);
                var formValues = System.Web.HttpUtility.ParseQueryString(formData);

                // service MUST be omitted (i.e., null) when absent in challenge
                if (formValues["grant_type"] == "refresh_token"
                    && formValues["refresh_token"] == refreshToken
                    && formValues["client_id"] == _userAgent
                    && formValues["scope"] == string.Join(" ", scopes)
                    && formValues["service"] == null)
                {
                    return new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.OK,
                        Content = new StringContent($"{{\"access_token\": \"{expectedToken}\"}}"),
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            if (req.Method == HttpMethod.Get && req.RequestUri?.Host.TrimEnd('/') == host.TrimEnd('/'))
            {
                // First attempt will be unauthorized (no token yet)
                if (req.Headers.Authorization == null || req.Headers.Authorization.Parameter != expectedToken)
                {
                    return new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.Unauthorized,
                        Headers =
                        {
                            WwwAuthenticate =
                            {
                                // Challenge deliberately omits service parameter
                                new AuthenticationHeaderValue(
                                    "Bearer",
                                    $"realm=\"{realm}\",scope=\"{string.Join(" ", scopes)}\"")
                            }
                        },
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(p => p.ResolveCredentialAsync(host, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Credential { RefreshToken = refreshToken });

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object), mockCredentialProvider.Object)
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.noservice.example.com" }
            }
        };
        // Populate scope manager to ensure scopes passed into token request
        Assert.True(Scope.TryParse(scopes[0], out var scope));
        client.ScopeManager.SetScopeForRegistry(host, scope, null);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Ensure subsequent cached call works and still no service param used
        using var request2 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        var second = await client.SendAsync(request2, cancellationToken: CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }

    [Fact]
    public async Task SendAsync_UnauthorizedResponse_PreservesOpaqueChallengeScope()
    {
        // Arrange
        var host = "example.com";
        var realm = $"https://{host}/token";
        var service = "test_service";
        var structuredScope = "repository:docker/library/redis:pull";
        var opaqueScope = "opaque-scope";
        var expectedToken = "opaque_scope_token";
        var tokenRequestCount = 0;

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.AbsoluteUri.StartsWith(realm, StringComparison.Ordinal) == true)
            {
                tokenRequestCount++;
                var query = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                var requestedScopes = query.GetValues("scope") ?? [];

                if (query["service"] == service
                    && requestedScopes.OrderBy(scope => scope, StringComparer.Ordinal)
                        .SequenceEqual(new[] { opaqueScope, structuredScope }))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{{\"token\": \"{expectedToken}\"}}"),
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    RequestMessage = req
                };
            }

            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization.Parameter == expectedToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\",service=\"{service}\",scope=\"{opaqueScope}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));
        Assert.True(Scope.TryParse(structuredScope, out var scope));
        client.ScopeManager.SetScopeForRegistry(host, scope, null);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, tokenRequestCount);
    }

    [Fact]
    public async Task SendAsync_UnauthorizedResponse_PreservesDuplicateOpaqueChallengeScopes()
    {
        // Arrange
        var host = "example.com";
        var realm = $"https://{host}/token";
        var service = "test_service";
        var structuredScope = "repository:docker/library/redis:pull";
        var opaqueScope = "opaque-scope";
        var expectedToken = "duplicate_opaque_scope_token";
        var tokenRequestCount = 0;

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.AbsoluteUri.StartsWith(realm, StringComparison.Ordinal) == true)
            {
                tokenRequestCount++;
                var query = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                var requestedScopes = query.GetValues("scope") ?? [];

                if (query["service"] == service
                    && requestedScopes.SequenceEqual(new[] { structuredScope, opaqueScope, opaqueScope }))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{{\"token\": \"{expectedToken}\"}}"),
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    RequestMessage = req
                };
            }

            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization.Parameter == expectedToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\",service=\"{service}\",scope=\"{opaqueScope} {opaqueScope}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));
        Assert.True(Scope.TryParse(structuredScope, out var scope));
        client.ScopeManager.SetScopeForRegistry(host, scope, null);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, tokenRequestCount);
    }

    [Fact]
    public async Task SendAsync_UnauthorizedResponse_DoesNotCacheOpaqueChallengeScopeToken()
    {
        // Arrange
        var host = "example.com";
        var realm = $"https://{host}/token";
        var service = "test_service";
        var structuredScope = "repository:docker/library/redis:pull";
        var opaqueScope = "opaque-scope";
        var tokenRequestCount = 0;
        var currentToken = string.Empty;

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.AbsoluteUri.StartsWith(realm, StringComparison.Ordinal) == true)
            {
                var query = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                var requestedScopes = query.GetValues("scope") ?? [];
                if (query["service"] != service
                    || !requestedScopes.OrderBy(scope => scope, StringComparer.Ordinal)
                        .SequenceEqual(new[] { opaqueScope, structuredScope }))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        RequestMessage = req
                    };
                }

                currentToken = $"opaque_scope_token_{++tokenRequestCount}";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"token\": \"{currentToken}\"}}"),
                    RequestMessage = req
                };
            }

            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization.Parameter == currentToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\",service=\"{service}\",scope=\"{opaqueScope}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));
        Assert.True(Scope.TryParse(structuredScope, out var scope));
        client.ScopeManager.SetScopeForRegistry(host, scope, null);

        // Act
        using var request1 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        var response1 = await client.SendAsync(request1, cancellationToken: CancellationToken.None);
        using var request2 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        var response2 = await client.SendAsync(request2, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response2.StatusCode);
        Assert.Equal(2, tokenRequestCount);
    }

    [Fact]
    public async Task SendAsync_AccessTokenProviderReceivesOpaqueChallengeScope()
    {
        // Arrange
        var host = "example.com";
        var realm = $"https://{host}/token";
        var service = "test_service";
        var structuredScope = "repository:docker/library/redis:pull";
        var opaqueScope = "opaque-scope";
        var expectedToken = "provider_opaque_scope_token";

        var mockProvider = new Mock<IAccessTokenProvider>();
        mockProvider
            .Setup(provider => provider.ResolveAccessTokenAsync(
                host,
                realm,
                service,
                It.Is<IReadOnlyList<string>>(scopes =>
                    scopes.OrderBy(scope => scope, StringComparer.Ordinal)
                        .SequenceEqual(new[] { opaqueScope, structuredScope })),
                true,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedToken);

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization.Parameter == expectedToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\",service=\"{service}\",scope=\"{opaqueScope}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var client = new Client(
            new HttpClient(CustomHandler(MockHttpRequestHandler).Object),
            noRedirectHttpClient: null,
            credentialProvider: null,
            accessTokenProvider: mockProvider.Object,
            cache: null);
        Assert.True(Scope.TryParse(structuredScope, out var scope));
        client.ScopeManager.SetScopeForRegistry(host, scope, null);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockProvider.VerifyAll();
    }

    [Fact]
    public async Task SendAsync_UnauthorizedResponse_PreservesStructuredScopeCacheKeyOrder()
    {
        // Arrange
        var host = "example.com";
        var realm = $"https://{host}/token";
        var service = "test_service";
        var expectedToken = "structured_scope_token";
        var tokenRequestCount = 0;
        var expectedScopes = new[]
        {
            "repository:redis:pull",
            "repository:redis-extra:pull"
        };

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.AbsoluteUri.StartsWith(realm, StringComparison.Ordinal) == true)
            {
                tokenRequestCount++;
                var query = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                var requestedScopes = query.GetValues("scope") ?? [];

                if (query["service"] == service
                    && requestedScopes.OrderBy(scope => scope, StringComparer.Ordinal)
                        .SequenceEqual(expectedScopes.OrderBy(scope => scope, StringComparer.Ordinal)))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{{\"token\": \"{expectedToken}\"}}"),
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    RequestMessage = req
                };
            }

            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization.Parameter == expectedToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\",service=\"{service}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));
        foreach (var scopeString in expectedScopes)
        {
            Assert.True(Scope.TryParse(scopeString, out var scope));
            client.ScopeManager.SetScopeForRegistry(host, scope, null);
        }

        // Act
        using var request1 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        var response1 = await client.SendAsync(request1, cancellationToken: CancellationToken.None);
        using var request2 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        var response2 = await client.SendAsync(request2, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response2.StatusCode);
        Assert.Equal(1, tokenRequestCount);
    }

    [Fact]
    public async Task SendAsync_UnauthorizedResponse_PreservesMixedChallengeScopes()
    {
        // Arrange
        var host = "example.com";
        var realm = $"https://{host}/token";
        var service = "test_service";
        var structuredScope = "repository:docker/library/redis:pull";
        var challengeStructuredScope = "repository:docker/library/redis:push";
        var opaqueScope = "opaque-scope";
        var expectedToken = "mixed_scope_token";
        var tokenRequestCount = 0;

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.AbsoluteUri.StartsWith(realm, StringComparison.Ordinal) == true)
            {
                tokenRequestCount++;
                var query = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                var requestedScopes = query.GetValues("scope") ?? [];

                if (query["service"] == service
                    && requestedScopes.OrderBy(scope => scope, StringComparer.Ordinal)
                        .SequenceEqual(new[] { opaqueScope, "repository:docker/library/redis:pull,push" }))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{{\"token\": \"{expectedToken}\"}}"),
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    RequestMessage = req
                };
            }

            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization.Parameter == expectedToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\",service=\"{service}\",scope=\"{opaqueScope} {challengeStructuredScope}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));
        Assert.True(Scope.TryParse(structuredScope, out var scope));
        client.ScopeManager.SetScopeForRegistry(host, scope, null);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, tokenRequestCount);
        Assert.Equal(
            new[] { structuredScope },
            client.ScopeManager.GetScopesStringForHost(host, null));
    }

    [Fact]
    public async Task SendAsync_BearerChallengeMissingRealm_ThrowsKeyNotFoundException()
    {
        // Arrange
        var host = "missingrealm.example.com";
        var service = "svc"; // Present but realm intentionally missing
        string[] scopes = ["repository:repo1:pull"];

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get && req.RequestUri?.Host == host)
            {
                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.Unauthorized,
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            // Missing realm parameter (should trigger KeyNotFoundException in client)
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"service=\"{service}\",scope=\"{string.Join(" ", scopes)}\"")
                        }
                    },
                    RequestMessage = req
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var client = new Client(new HttpClient(CustomHandler(MockHttpRequestHandler).Object));
        Assert.True(Scope.TryParse(scopes[0], out var scope));
        client.ScopeManager.SetScopeForRegistry(host, scope, null);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act + Assert
        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(
            async () => await client.SendAsync(
                request, cancellationToken: CancellationToken.None));
        Assert.Equal("Missing 'realm' parameter in WWW-Authenticate Bearer challenge.", ex.Message);
    }

    [Fact]
    public async Task SendAsync_UnauthorizedResponse_FetchesNewBasicTokenAndRetries()
    {
        // Arrange
        var host = "example.com";
        var realm = "https://auth.example.com";
        var service = "test_service";
        var username = "username";
        var password = "password";
        var basicToken =
            Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password));

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host.TrimEnd('/') == host.TrimEnd('/'))
            {
                if (req.Headers.Authorization == null
                    || req.Headers.Authorization.Parameter != basicToken
                    || req.Headers.Authorization.Scheme != "Basic")
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        RequestMessage = req,
                        StatusCode = HttpStatusCode.Unauthorized,
                        Headers =
                        {
                            WwwAuthenticate = { new AuthenticationHeaderValue(
                                "Basic",
                                $"realm=\"{realm}\",service=\"{service}\"") }
                        }
                    };
                }

                if (string.Join(" ", req.Headers.GetValues("foo")).Equals("bar abc") &&
                    "value1".Equals(req.Headers.GetValues("key1").FirstOrDefault())
                    && req.Headers.UserAgent.FirstOrDefault() != null
                    && req.Headers.UserAgent.FirstOrDefault()!.ToString().Equals("oras-dotnet"))
                {
                    return new HttpResponseMessage()
                    {
                        StatusCode = HttpStatusCode.OK,
                        RequestMessage = req
                    };
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(provider => provider.ResolveCredentialAsync(host, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Credential
            {
                Username = username,
                Password = password
            });
        var mockHandler = CustomHandler(MockHttpRequestHandler);

        var client = new Client(new HttpClient(mockHandler.Object), mockCredentialProvider.Object)
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.example.com" }
            }
        };
        client.CustomHeaders["foo"] = ["bar"];
        client.CustomHeaders["foo"].Add("abc");
        client.CustomHeaders["key1"] = ["value1"];
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var response = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization == null),
            ItExpr.IsAny<CancellationToken>());

        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null &&
                                                req.Headers.Authorization.Scheme == "Basic"
                                                && req.Headers.Authorization.Parameter == basicToken),
            ItExpr.IsAny<CancellationToken>());

        mockHandler.Invocations.Clear(); // Clear invocations to ensure no residual state between tests

        using var request2 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        Assert.True(client.Cache.TryGetToken(host, ChallengeScheme.Basic, "", out var token));
        Assert.Equal(basicToken, token);
        // Act
        response = await client.SendAsync(request2, cancellationToken: CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Headers.Authorization != null &&
                                                req.Headers.Authorization.Scheme == "Basic"
                                                && req.Headers.Authorization.Parameter == basicToken),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_WithoutCredential_FetchBasicAuthThrowsAuthenticationException()
    {
        // Arrange
        var host = "example.com";
        var realm = "https://auth.example.com";
        var service = "test_service";

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host.TrimEnd('/') == host.TrimEnd('/'))
            {
                if (req.Headers.Authorization == null)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        RequestMessage = req,
                        StatusCode = HttpStatusCode.Unauthorized,
                        Headers =
                        {
                            WwwAuthenticate = { new AuthenticationHeaderValue(
                                "Basic",
                                $"realm=\"{realm}\",service=\"{service}\"") }
                        }
                    };
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var exception = await Assert.ThrowsAsync<AuthenticationException>(
            async () => await client.SendAsync(
                request, cancellationToken: CancellationToken.None));

        // Assert
        Assert.Equal("Missing username or password for basic authentication.", exception.Message);
    }

    [Fact]
    public async Task ResolveCredentialAsync_NullCredentialProvider_ReturnsEmptyCredential()
    {
        // Arrange
        var client = new Client();

        // Act
        var result = await client.ResolveCredentialAsync("anyregistry", CancellationToken.None);

        // Assert
        Assert.True(result.IsEmpty());
    }

    [Fact]
    public async Task ResolveCredentialAsync_CredentialProviderConfigured_ReturnsExpectedCredential()
    {
        // Arrange
        var expected = new Credential
        {
            Username = "user",
            Password = "pass",
            RefreshToken = "refresh",
            AccessToken = "access"
        };
        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(provider => provider.ResolveCredentialAsync("myregistry", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);
        var client = new Client(new HttpClient(), mockCredentialProvider.Object);

        // Act
        var result = await client.ResolveCredentialAsync("myregistry", CancellationToken.None);

        // Assert
        Assert.Equal(expected.Username, result.Username);
        Assert.Equal(expected.Password, result.Password);
        Assert.Equal(expected.RefreshToken, result.RefreshToken);
        Assert.Equal(expected.AccessToken, result.AccessToken);
    }

    [Fact]
    public async Task SendAsync_UsesAuthorityForCacheKey_Bearer()
    {
        // Arrange
        var host = "example.com";
        var realm = "https://auth.example.com";
        var service = "test_service";
        string[] scopes5000 = ["repository:repo1:pull5000"]; // distinct per port
        string[] scopes443 = ["repository:repo1:pull443"];  // distinct per port
        var token5000 = "token5000";
        var token443 = "token443";

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get && req.RequestUri?.GetLeftPart(UriPartial.Path).TrimEnd('/') == realm.TrimEnd('/'))
            {
                var query = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                var scope = query["scope"] ?? string.Empty;
                var svc = query["service"] ?? string.Empty;
                if (svc == service && (scope == string.Join(" ", scopes5000) || scope == string.Join(" ", scopes443)))
                {
                    var tok = scope == string.Join(" ", scopes5000) ? token5000 : token443;
                    return new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.OK,
                        Content = new StringContent($"{{\"access_token\": \"{tok}\"}}"),
                        RequestMessage = req
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = req };
            }

            if (req.Method == HttpMethod.Get && req.RequestUri?.Host == host)
            {
                var expectedTok = req.RequestUri!.Port == 5000 ? token5000 : token443;
                if (req.Headers.Authorization == null || req.Headers.Authorization.Scheme != "Bearer" || req.Headers.Authorization.Parameter != expectedTok)
                {
                    var scopes = req.RequestUri.Port == 5000 ? scopes5000 : scopes443;
                    return new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.Unauthorized,
                        Headers =
                        {
                            WwwAuthenticate =
                            {
                                new AuthenticationHeaderValue(
                                    "Bearer",
                                    $"realm=\"{realm}\",service=\"{service}\",scope=\"{string.Join(" ", scopes)}\"")
                            }
                        },
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object))
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.example.com" }
            }
        };

        // Act: call port 5000
        using var request1 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}:5000");
        var r1 = await client.SendAsync(request1, cancellationToken: CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);

        // Act: call port 443 (explicit)
        using var request2 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}:443");
        var r2 = await client.SendAsync(request2, cancellationToken: CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);

        // Assert: ensure an authorized call happened with token per port
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.AtLeastOnce(),
            ItExpr.Is<HttpRequestMessage>(req => req.RequestUri != null && req.RequestUri.Host == host && req.RequestUri.Port == 5000 &&
                                            req.Headers.Authorization != null && req.Headers.Authorization.Scheme == "Bearer" && req.Headers.Authorization.Parameter == token5000),
            ItExpr.IsAny<CancellationToken>());

        mockHandler.Protected().Verify(
            "SendAsync",
            Times.AtLeastOnce(),
            ItExpr.Is<HttpRequestMessage>(req => req.RequestUri != null && req.RequestUri.Host == host && req.RequestUri.Port == 443 &&
                                            req.Headers.Authorization != null && req.Headers.Authorization.Scheme == "Bearer" && req.Headers.Authorization.Parameter == token443),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_UsesAuthorityForCacheKey_Basic()
    {
        // Arrange
        var host = "example.com";
        var realm = "https://auth.example.com";
        var service = "test_service";
        var up5000 = (User: "u5000", Pass: "p5000");
        var up443 = (User: "u443", Pass: "p443");
        var tok5000 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{up5000.User}:{up5000.Pass}"));
        var tok443 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{up443.User}:{up443.Pass}"));

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get && req.RequestUri?.Host == host)
            {
                var expectedTok = req.RequestUri!.Port == 5000 ? tok5000 : tok443;
                if (req.Headers.Authorization == null || req.Headers.Authorization.Scheme != "Basic" || req.Headers.Authorization.Parameter != expectedTok)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        RequestMessage = req,
                        Headers = { WwwAuthenticate = { new AuthenticationHeaderValue("Basic", $"realm=\"{realm}\",service=\"{service}\"") } }
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = req };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(p => p.ResolveCredentialAsync(It.Is<string>(s => s.Contains(":5000")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Credential { Username = up5000.User, Password = up5000.Pass });
        mockCredentialProvider
            .Setup(p => p.ResolveCredentialAsync(It.Is<string>(s => s.Contains(":443") || s == host), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Credential { Username = up443.User, Password = up443.Pass });

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object), mockCredentialProvider.Object);

        // Act: call port 5000
        using var request1 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}:5000");
        var r1 = await client.SendAsync(request1, cancellationToken: CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);

        // Act: call port 443 (explicit)
        using var request2 = new HttpRequestMessage(HttpMethod.Get, $"https://{host}:443");
        var r2 = await client.SendAsync(request2, cancellationToken: CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);

        // Assert: ensure proper basic auth token per port was used
        mockHandler.Protected().Verify(
            "SendAsync",
            Times.AtLeastOnce(),
            ItExpr.Is<HttpRequestMessage>(req => req.RequestUri != null && req.RequestUri.Host == host && req.RequestUri.Port == 5000 &&
                                            req.Headers.Authorization != null && req.Headers.Authorization.Scheme == "Basic" && req.Headers.Authorization.Parameter == tok5000),
            ItExpr.IsAny<CancellationToken>());

        mockHandler.Protected().Verify(
            "SendAsync",
            Times.AtLeastOnce(),
            ItExpr.Is<HttpRequestMessage>(req => req.RequestUri != null && req.RequestUri.Host == host && (req.RequestUri.Port == 443 || req.RequestUri.Port == -1) &&
                                            req.Headers.Authorization != null && req.Headers.Authorization.Scheme == "Basic" && req.Headers.Authorization.Parameter == tok443),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task Cache_Setter_UsesInjectedCache_ForBearer()
    {
        // Arrange
        var host = "example.com";
        var authority = $"{host}:5000";
        string[] scopes = ["repository:repo1:pull", "repository:repo2:push"]; // any values
        var expectedKey = string.Join(" ", scopes);
        var expectedToken = "cached_bearer";

        HttpResponseMessage Mock(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Method == HttpMethod.Get && req.RequestUri?.Host == host && req.RequestUri.Port == 5000)
            {
                if (req.Headers.Authorization != null && req.Headers.Authorization.Scheme == "Bearer" && req.Headers.Authorization.Parameter == expectedToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = req };
                }
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = req };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var handler = CustomHandler(Mock);
        var client = new Client(new HttpClient(handler.Object));
        // Inject scopes for the authority so the client builds the same key
        Assert.True(Scope.TryParse(scopes[0], out var s1));
        client.ScopeManager.SetScopeForRegistry(authority, s1, null);
        Assert.True(Scope.TryParse(scopes[1], out var s2));
        client.ScopeManager.SetScopeForRegistry(authority, s2, null);

        // Inject mocked ICache to supply pre-cached token
        var cacheMock = new Mock<ICache>(MockBehavior.Strict);
        var schemeOut = ChallengeScheme.Bearer;
        cacheMock.Setup(m => m.TryGetScheme(authority, out schemeOut, null)).Returns(true);
        var tokenOut = expectedToken;
        cacheMock.Setup(m => m.TryGetToken(
            authority, ChallengeScheme.Bearer, expectedKey, out tokenOut, null)).Returns(true);
        client.Cache = cacheMock.Object;

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{authority}");

        // Act
        var resp = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        cacheMock.Verify(m => m.TryGetScheme(authority, out schemeOut, null), Times.AtLeastOnce());
        cacheMock.Verify(
            m => m.TryGetToken(
                authority, ChallengeScheme.Bearer, expectedKey, out tokenOut, null),
            Times.AtLeastOnce());
        handler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(r => r.RequestUri != null && r.RequestUri.Host == host && r.RequestUri.Port == 5000 && r.Headers.Authorization != null && r.Headers.Authorization.Scheme == "Bearer" && r.Headers.Authorization.Parameter == expectedToken),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task Cache_Setter_UsesInjectedCache_ForBasic()
    {
        // Arrange
        var host = "example.com";
        var authority = host; // Uri.Authority omits default :443 for https
        var basicToken = Convert.ToBase64String(Encoding.UTF8.GetBytes("u:p"));

        HttpResponseMessage Mock(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Method == HttpMethod.Get && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization != null && req.Headers.Authorization.Scheme == "Basic" && req.Headers.Authorization.Parameter == basicToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = req };
                }
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = req };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var handler = CustomHandler(Mock);
        var client = new Client(new HttpClient(handler.Object));
        var cacheMock = new Mock<ICache>(MockBehavior.Strict);
        var schemeOut = ChallengeScheme.Basic;
        cacheMock.Setup(m => m.TryGetScheme(authority, out schemeOut, null)).Returns(true);
        var tokenOut = basicToken;
        cacheMock.Setup(m => m.TryGetToken(
            authority, ChallengeScheme.Basic, string.Empty, out tokenOut, null)).Returns(true);
        client.Cache = cacheMock.Object;

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");

        // Act
        var resp = await client.SendAsync(request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        cacheMock.Verify(m => m.TryGetScheme(authority, out schemeOut, null), Times.AtLeastOnce());
        cacheMock.Verify(
            m => m.TryGetToken(
                authority, ChallengeScheme.Basic, string.Empty, out tokenOut, null),
            Times.AtLeastOnce());
        handler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(r => r.RequestUri != null && r.RequestUri.Host == host && r.Headers.Authorization != null && r.Headers.Authorization.Scheme == "Basic" && r.Headers.Authorization.Parameter == basicToken),
            ItExpr.IsAny<CancellationToken>());
    }

    /// <summary>
    /// Tests Client with two HttpClient parameters for consistent configuration across redirect modes.
    /// </summary>
    [Fact]
    public async Task Client_WithTwoHttpClients_AppliesConfigurationToBoth()
    {
        var baseUrl = "https://example.com";
        var expectedRedirectLocation = new Uri("https://storage.example.com/blob");

        // Create mock handlers
        var mockHandlerWithRedirect = new Mock<HttpMessageHandler>();
        var mockHandlerNoRedirect = new Mock<HttpMessageHandler>();

        mockHandlerWithRedirect.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>((req, ct) =>
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = req });
            });

        mockHandlerNoRedirect.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>((req, ct) =>
            {
                if (req.RequestUri?.AbsolutePath == "/redirect")
                {
                    var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
                    {
                        RequestMessage = req
                    };
                    response.Headers.Location = expectedRedirectLocation;
                    return Task.FromResult(response);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = req });
            });

        // Create HttpClients with custom timeout configuration
        var httpClientWithRedirect = new HttpClient(mockHandlerWithRedirect.Object)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        var httpClientNoRedirect = new HttpClient(mockHandlerNoRedirect.Object)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        // Create Client with both HttpClients
        var client = new Client(
            httpClient: httpClientWithRedirect,
            noRedirectHttpClient: httpClientNoRedirect,
            credentialProvider: null,
            cache: null);

        // Test standard request (follows redirects)
        using var standardRequest = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/test");
        using (var standardResponse = await client.SendAsync(
            standardRequest,
            cancellationToken: CancellationToken.None))
        {
            Assert.Equal(HttpStatusCode.OK, standardResponse.StatusCode);
        }

        // Test no-redirect request (captures redirect location)
        using var noRedirectRequest = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/redirect");
        using (var noRedirectResponse = await client.SendAsync(
            noRedirectRequest,
            allowAutoRedirect: false,
            cancellationToken: CancellationToken.None))
        {
            Assert.Equal(HttpStatusCode.TemporaryRedirect, noRedirectResponse.StatusCode);
            Assert.Equal(expectedRedirectLocation, noRedirectResponse.Headers.Location);
        }

        // Verify both clients were used with the custom timeout configuration
        Assert.Equal(TimeSpan.FromSeconds(30), client.BaseClient.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(30), client.NoRedirectClient.Timeout);
    }

    [Fact]
    public async Task SendAsync_NonSeekableContent_BufferedForAuthRetry()
    {
        // Arrange
        var host = "example.com";
        var realm = "https://auth.example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:push"];
        var expectedToken = "access_token";
        var bodyContent = "test body content"u8.ToArray();
        string? capturedBody = null;

        async Task<HttpResponseMessage> MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            // Token endpoint
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.GetLeftPart(UriPartial.Path)
                    .TrimEnd('/') == realm.TrimEnd('/'))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"access_token\": \"{expectedToken}\"}}"),
                    RequestMessage = req
                };
            }

            // Registry endpoint
            if (req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization is { Scheme: "Bearer" }
                    && req.Headers.Authorization.Parameter == expectedToken)
                {
                    // Capture the body on the successful retry
                    if (req.Content != null)
                    {
                        capturedBody = await req.Content
                            .ReadAsStringAsync(cancellationToken);
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                // Simulate the transport consuming the body on the
                // initial attempt, as a real HttpClient would.
                if (req.Content != null)
                {
                    var s = await req.Content.ReadAsStreamAsync(cancellationToken);
                    await s.CopyToAsync(Stream.Null, cancellationToken);
                }

                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.Unauthorized,
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\""
                                + $",service=\"{service}\""
                                + $",scope=\"{string.Join(" ", scopes)}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object))
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.example.com" }
            }
        };

        // Use a non-seekable stream as request content
        var nonSeekableStream =
            new NonSeekableStream(bodyContent);
        var content = new StreamContent(nonSeekableStream);
        content.Headers.TryAddWithoutValidation(
            "Content-Type", "application/octet-stream");
        content.Headers.ContentLength = bodyContent.Length;

        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"https://{host}/v2/repo/blobs/uploads/1")
        {
            Content = content
        };

        // Act
        var response = await client.SendAsync(
            request, cancellationToken: CancellationToken.None);

        // Assert — request succeeded and body was preserved
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("test body content", capturedBody);
    }

    [Fact]
    public async Task SendAsync_SeekableContent_RewindWorks()
    {
        // Arrange
        var host = "example.com";
        var realm = "https://auth.example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:push"];
        var expectedToken = "access_token";
        var bodyContent = "seekable body"u8.ToArray();
        string? capturedBody = null;

        async Task<HttpResponseMessage> MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.GetLeftPart(UriPartial.Path)
                    .TrimEnd('/') == realm.TrimEnd('/'))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"access_token\": \"{expectedToken}\"}}"),
                    RequestMessage = req
                };
            }

            if (req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization is { Scheme: "Bearer" }
                    && req.Headers.Authorization.Parameter == expectedToken)
                {
                    if (req.Content != null)
                    {
                        capturedBody = await req.Content
                            .ReadAsStringAsync(cancellationToken);
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                // Simulate the transport consuming the body on the
                // initial attempt, as a real HttpClient would.
                if (req.Content != null)
                {
                    var s = await req.Content.ReadAsStreamAsync(cancellationToken);
                    await s.CopyToAsync(Stream.Null, cancellationToken);
                }

                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.Unauthorized,
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\""
                                + $",service=\"{service}\""
                                + $",scope=\"{string.Join(" ", scopes)}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object))
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.example.com" }
            }
        };

        // Use a seekable MemoryStream as request content
        var seekableStream = new MemoryStream(bodyContent);
        var content = new StreamContent(seekableStream);
        content.Headers.TryAddWithoutValidation(
            "Content-Type", "application/octet-stream");

        using var request = new HttpRequestMessage(
            HttpMethod.Put, $"https://{host}/v2/repo/blobs/uploads/1")
        {
            Content = content
        };

        // Act
        var response = await client.SendAsync(
            request, cancellationToken: CancellationToken.None);

        // Assert — body preserved through seekable rewind
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("seekable body", capturedBody);
    }

    [Fact]
    public async Task SendAsync_NonSeekableContent_PreservesContentHeaders()
    {
        // Arrange
        var host = "example.com";
        var realm = "https://auth.example.com";
        var service = "test_service";
        string[] scopes = ["repository:repo1:push"];
        var expectedToken = "access_token";
        var bodyContent = "header test"u8.ToArray();
        string? capturedContentType = null;

        async Task<HttpResponseMessage> MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.GetLeftPart(UriPartial.Path)
                    .TrimEnd('/') == realm.TrimEnd('/'))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"access_token\": \"{expectedToken}\"}}"),
                    RequestMessage = req
                };
            }

            if (req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization is { Scheme: "Bearer" }
                    && req.Headers.Authorization.Parameter == expectedToken)
                {
                    capturedContentType = req.Content?.Headers
                        .ContentType?.MediaType;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                // Simulate the transport consuming the body on the
                // initial attempt, as a real HttpClient would.
                if (req.Content != null)
                {
                    var s = await req.Content.ReadAsStreamAsync(cancellationToken);
                    await s.CopyToAsync(Stream.Null, cancellationToken);
                }

                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.Unauthorized,
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\""
                                + $",service=\"{service}\""
                                + $",scope=\"{string.Join(" ", scopes)}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object))
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.example.com" }
            }
        };

        var nonSeekableStream =
            new NonSeekableStream(bodyContent);
        var content = new StreamContent(nonSeekableStream);
        content.Headers.TryAddWithoutValidation(
            "Content-Type",
            "application/vnd.oci.image.manifest.v1+json");
        content.Headers.ContentLength = bodyContent.Length;

        using var request = new HttpRequestMessage(
            HttpMethod.Put, $"https://{host}/v2/repo/manifests/latest")
        {
            Content = content
        };

        // Act
        var response = await client.SendAsync(
            request, cancellationToken: CancellationToken.None);

        // Assert — content type header survived the buffering
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "application/vnd.oci.image.manifest.v1+json",
            capturedContentType);
    }

    [Fact]
    public async Task SendAsync_LargeNonSeekableContent_SkipsBuffering()
    {
        // Arrange — Content-Length exceeds MaxBufferSize so buffering
        // is skipped and the request proceeds on the first attempt.
        var host = "example.com";
        var bodyContent = "small"u8.ToArray();

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object));

        var nonSeekableStream = new NonSeekableStream(bodyContent);
        var content = new StreamContent(nonSeekableStream);
        content.Headers.ContentLength = 5L * 1024 * 1024;

        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"https://{host}/v2/repo/blobs/uploads/1")
        {
            Content = content
        };

        // Act — should succeed without throwing
        var response = await client.SendAsync(
            request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SendAsync_UnknownLengthNonSeekableContent_BufferedSuccessfully()
    {
        // Arrange — no Content-Length on a small non-seekable stream;
        // buffering succeeds (content is within MaxBufferSize).
        var host = "example.com";
        var bodyContent = "payload"u8.ToArray();

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object));

        var nonSeekableStream = new NonSeekableStream(bodyContent);
        var content = new StreamContent(nonSeekableStream);

        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"https://{host}/v2/repo/blobs/uploads/1")
        {
            Content = content
        };

        // Act — should succeed without throwing
        var response = await client.SendAsync(
            request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SendAsync_NonSeekableContent_ContentLengthLies_Throws()
    {
        // Arrange — Content-Length claims small but stream yields
        // more than MaxBufferSize.  LoadIntoBufferAsync discovers
        // the overflow and throws HttpRequestException; since the
        // stream is non-seekable we rethrow.
        var host = "example.com";
        var bodyContent = new byte[Client.MaxBufferSize + 1];

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object));

        var nonSeekableStream =
            new NonSeekableStream(bodyContent);
        var content = new StreamContent(nonSeekableStream);
        // Lie: claim small enough to buffer
        content.Headers.ContentLength = 1024;

        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"https://{host}/v2/repo/blobs/uploads/1")
        {
            Content = content
        };

        // Act & Assert
        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SendAsync(
                request,
                cancellationToken: CancellationToken.None));
    }

    [Fact]
    public async Task SendAsync_ByteArrayContent_ReplaysSegmentWithoutCopying()
    {
        // Arrange — chunked blob uploads send one ByteArrayContent per chunk. It already
        // replays from its own array, so the client must not buffer a second copy.
        // A dedicated host keeps the cached Basic token out of the shared cache other tests use.
        var host = "byte-array-replay.example.com";
        var source = "xxxchunkyyy"u8.ToArray();
        var attempts = new List<string>();

        async Task<HttpResponseMessage> MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken cancellationToken = default)
        {
            if (attempts.Count == 0)
            {
                // Visible to the transport only when the client sends the caller's
                // array rather than a buffered copy of it.
                source[3] = (byte)'C';
            }

            using var body = new MemoryStream();
            await req.Content!.CopyToAsync(body, cancellationToken);
            attempts.Add(Encoding.ASCII.GetString(body.ToArray()));
            if (req.Headers.Authorization is null)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Headers = { WwwAuthenticate = { new AuthenticationHeaderValue("Basic", "realm=\"test\"") } },
                    RequestMessage = req,
                };
            }

            return new HttpResponseMessage(HttpStatusCode.Accepted) { RequestMessage = req };
        }

        var client = new Client(
            new HttpClient(CustomHandler(MockHttpRequestHandler).Object),
            new SingleRegistryCredentialProvider(host, new Credential("user", "pass")));
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"https://{host}/v2/repo/blobs/uploads/1")
        {
            Content = new ByteArrayContent(source, 3, 5),
        };

        // Act
        using var response = await client.SendAsync(
            request, cancellationToken: CancellationToken.None);

        // Assert — the 401 replay resends exactly the original segment
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(["Chunk", "Chunk"], attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BearerTokenRequestsUseSeparateConfiguredTransport(bool oauth)
    {
        using var registry = new HttpClient(CustomHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError)).Object);
        var requests = 0;
        using var tokens = new HttpClient(CustomHandler((request, _) =>
        {
            requests++;
            Assert.Equal("auth.example.com", request.RequestUri!.Host);
            Assert.Equal(oauth ? HttpMethod.Post : HttpMethod.Get, request.Method);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"token\":\"token-value\",\"access_token\":\"token-value\"}"),
            };
        }).Object);
        var client = new Client(registry,
            new SingleRegistryCredentialProvider("registry.example.com", new Credential("user", "password")))
        {
            TokenClient = tokens,
            ForceAttemptOAuth2 = oauth,
        };
        var result = await client.FetchBearerAuthAsync("registry.example.com", "https://auth.example.com/token",
            "registry", ["repository:app:pull"], false, CancellationToken.None);
        Assert.Equal("token-value", result);
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true, true, 1)]
    [InlineData(HttpStatusCode.Unauthorized, true, true, 2)]
    [InlineData(HttpStatusCode.BadRequest, true, true, 2)]
    [InlineData(HttpStatusCode.NotFound, true, true, 2)]
    [InlineData(HttpStatusCode.MethodNotAllowed, true, true, 2)]
    [InlineData(HttpStatusCode.Forbidden, true, true, 1)]
    [InlineData(HttpStatusCode.TooManyRequests, true, true, 1)]
    [InlineData(HttpStatusCode.InternalServerError, true, true, 1)]
    [InlineData(HttpStatusCode.Unauthorized, false, true, 1)]
    [InlineData(HttpStatusCode.Unauthorized, true, false, 1)]
    [InlineData(HttpStatusCode.TemporaryRedirect, true, true, 1)]
    public async Task FetchBearerAuth_OptionalPasswordGrantFallback(
        HttpStatusCode getStatus, bool enabled, bool hasCredentials, int expectedRequests)
    {
        var methods = new List<HttpMethod>();
        using var http = new HttpClient(CustomHandler(async (request, cancellationToken) =>
        {
            methods.Add(request.Method);
            if (request.Method == HttpMethod.Post)
            {
                var form = await request.Content!.ReadAsStringAsync(cancellationToken);
                Assert.Contains("grant_type=password", form);
                Assert.Contains("username=user", form);
                Assert.Contains("password=password", form);
                Assert.Contains("scope=repository%3Aapp%3Apull", form);
            }
            return new HttpResponseMessage(request.Method == HttpMethod.Get ? getStatus : HttpStatusCode.OK)
            {
                Content = new StringContent("{\"token\":\"token-value\",\"access_token\":\"token-value\"}"),
            };
        }).Object);
        var credential = hasCredentials ? new Credential("user", "password") : new Credential();
        var client = new Client(http,
            hasCredentials ? new SingleRegistryCredentialProvider("registry.example.com", credential) : null)
        {
            TokenClient = http,
            AttemptOAuth2Fallback = enabled,
        };
        var task = client.FetchBearerAuthAsync("registry.example.com", "https://auth.example.com/token",
            "registry", ["repository:app:pull"], false, CancellationToken.None);
        if (getStatus == HttpStatusCode.OK || expectedRequests == 2)
            Assert.Equal("token-value", await task);
        else
            await Assert.ThrowsAsync<ResponseException>(() => task);
        Assert.Equal(expectedRequests, methods.Count);
        Assert.Equal(HttpMethod.Get, methods[0]);
        if (expectedRequests == 2) Assert.Equal(HttpMethod.Post, methods[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FetchBearerAuth_PasswordGrantFallbackDoesNotRetryTransportOrCancellation(bool cancel)
    {
        var attempts = 0;
        using var http = new HttpClient(CustomHandler((_, _) =>
        {
            attempts++;
            return Task.FromException<HttpResponseMessage>(cancel
                ? new OperationCanceledException()
                : new HttpRequestException("Token transport failed"));
        }).Object);
        var client = new Client(http,
            new SingleRegistryCredentialProvider("registry.example.com", new Credential("user", "password")))
        {
            AttemptOAuth2Fallback = true,
        };
        var task = client.FetchBearerAuthAsync("registry.example.com", "https://auth.example.com/token",
            "registry", [], false, CancellationToken.None);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        else await Assert.ThrowsAsync<HttpRequestException>(() => task);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task FetchBearerAuth_WithAccessTokenProvider_ReturnsToken()
    {
        // Arrange
        var registry = "example.com";
        var realm = "https://auth.example.com/token";
        var service = "test_service";
        var scopes = new List<string> { "repository:repo:pull" };
        var expectedToken = "access-token-from-provider";

        var mockProvider = new Mock<IAccessTokenProvider>();
        mockProvider
            .Setup(p => p.ResolveAccessTokenAsync(
                registry, realm, service,
                It.Is<IReadOnlyList<string>>(
                    s => s.SequenceEqual(scopes)),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedToken);

        var client = new Client(new HttpClient(), null, null,
            mockProvider.Object, null);

        // Act
        var result = await client.FetchBearerAuthAsync(
            registry, realm, service, scopes, false, CancellationToken.None);

        // Assert
        Assert.Equal(expectedToken, result);
        mockProvider.Verify(
            p => p.ResolveAccessTokenAsync(
                registry, realm, service,
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task FetchBearerAuth_AccessTokenProviderReturnsNull_FallsThroughToCredential()
    {
        // Arrange
        var registry = "example.com";
        var realm = "https://auth.example.com/token";
        var service = "test_service";
        var scopes = new List<string> { "repository:repo:pull" };
        var expectedToken = "credential-access-token";

        var mockProvider = new Mock<IAccessTokenProvider>();
        mockProvider
            .Setup(p => p.ResolveAccessTokenAsync(
                registry, realm, service,
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(p => p.ResolveCredentialAsync(
                registry, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new Credential { AccessToken = expectedToken });

        var client = new Client(
            null, null, mockCredentialProvider.Object,
            mockProvider.Object, null);

        // Act
        var result = await client.FetchBearerAuthAsync(
            registry, realm, service, scopes, false, CancellationToken.None);

        // Assert — fell through to credential-based auth
        Assert.Equal(expectedToken, result);
        mockProvider.Verify(
            p => p.ResolveAccessTokenAsync(
                registry, realm, service,
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        mockCredentialProvider.Verify(
            p => p.ResolveCredentialAsync(
                registry, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task FetchBearerAuth_AccessTokenProviderReturnsEmptyOrWhitespace_FallsThrough(
        string emptyToken)
    {
        // Arrange
        var registry = "example.com";
        var realm = "https://auth.example.com/token";
        var service = "test_service";
        var scopes = new List<string> { "repository:repo:pull" };
        var expectedToken = "credential-access-token";

        var mockProvider = new Mock<IAccessTokenProvider>();
        mockProvider
            .Setup(p => p.ResolveAccessTokenAsync(
                registry, realm, service,
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(emptyToken);

        var mockCredentialProvider = new Mock<ICredentialProvider>();
        mockCredentialProvider
            .Setup(p => p.ResolveCredentialAsync(
                registry, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new Credential { AccessToken = expectedToken });

        var client = new Client(
            null, null, mockCredentialProvider.Object,
            mockProvider.Object, null);

        // Act
        var result = await client.FetchBearerAuthAsync(
            registry, realm, service, scopes, false, CancellationToken.None);

        // Assert — whitespace/empty triggers fallthrough
        Assert.Equal(expectedToken, result);
        mockCredentialProvider.Verify(
            p => p.ResolveCredentialAsync(
                registry, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public void Client_AccessTokenProviderProperty_CanBeSetViaInitializer()
    {
        // The init property allows setting via object initializer.
        var mockProvider = new Mock<IAccessTokenProvider>();
        var client = new Client(new HttpClient())
        {
            AccessTokenProvider = mockProvider.Object
        };

        Assert.Same(mockProvider.Object, client.AccessTokenProvider);
    }

    [Fact]
    public async Task FetchBearerAuth_WithBothProviders_SkipsCredentialWhenTokenResolved()
    {
        // Arrange — both providers configured, token provider succeeds
        var registry = "example.com";
        var realm = "https://auth.example.com/token";
        var service = "test_service";
        var scopes = new List<string> { "repository:repo:pull" };
        var expectedToken = "provider-token";

        var mockProvider = new Mock<IAccessTokenProvider>();
        mockProvider
            .Setup(p => p.ResolveAccessTokenAsync(
                registry, realm, service,
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedToken);

        var mockCredentialProvider = new Mock<ICredentialProvider>();

        var client = new Client(
            null, null, mockCredentialProvider.Object,
            mockProvider.Object, null);

        // Act
        var result = await client.FetchBearerAuthAsync(
            registry, realm, service, scopes, false, CancellationToken.None);

        // Assert — credential provider was never consulted
        Assert.Equal(expectedToken, result);
        mockCredentialProvider.Verify(
            p => p.ResolveCredentialAsync(
                It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SendAsync_WithAccessTokenProvider_BypassesCredentialResolution()
    {
        // Arrange — a mock registry that returns 401 with a Bearer
        // challenge, then succeeds when the expected token is
        // presented.
        var host = "example.com";
        var expectedToken = "provider-scoped-token";
        var realm = "https://auth.example.com/token";
        var service = "test_service";
        string[] expectedScopes = ["repository:repo1:pull"];

        var mockProvider = new Mock<IAccessTokenProvider>();
        mockProvider
            .Setup(p => p.ResolveAccessTokenAsync(
                host, realm, service,
                It.Is<IReadOnlyList<string>>(
                    s => s.SequenceEqual(expectedScopes)),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedToken);

        // No credential provider — proves we never fall through
        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Method == HttpMethod.Get
                && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization.Parameter
                        == expectedToken)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = req
                    };
                }

                return new HttpResponseMessage(
                    HttpStatusCode.Unauthorized)
                {
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\","
                                + $"service=\"{service}\","
                                + $"scope=\"{string.Join(
                                    " ", expectedScopes)}\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(
            new HttpClient(mockHandler.Object), null, null,
            mockProvider.Object, null)
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase)
                { "auth.example.com" }
            }
        };
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://{host}");

        // Act
        var result = await client.SendAsync(
            request, cancellationToken: CancellationToken.None);

        // Assert
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        mockProvider.Verify(
            p => p.ResolveAccessTokenAsync(
                host, realm, service,
                It.Is<IReadOnlyList<string>>(
                    s => s.SequenceEqual(expectedScopes)),
                true,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }


    [Fact]
    public async Task SendAsync_RealmValidation_RejectsUntrustedRealm()
    {
        // Arrange: registry returns a Bearer challenge with an
        // untrusted realm host.
        var host = "victim.io";
        var evilRealm = "https://evil.com/token";

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken ct)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Headers =
                {
                    WwwAuthenticate =
                    {
                        new AuthenticationHeaderValue(
                            "Bearer",
                            $"realm=\"{evilRealm}\","
                            + "service=\"test\"")
                    }
                },
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(
            new HttpClient(mockHandler.Object));

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://{host}/v2/");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => client.SendAsync(request,
                cancellationToken: CancellationToken.None));
        Assert.Contains("evil.com", ex.Message);
        Assert.Contains("not allowed", ex.Message);
    }

    [Fact]
    public async Task SendAsync_RealmValidation_AllowsSameHost()
    {
        // Arrange: registry returns a Bearer challenge pointing to
        // the same host — should be allowed.
        var host = "myreg.io";
        var realm = $"https://{host}/token";
        var expectedToken = "good_token";

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken ct)
        {
            // Token endpoint
            if (req.RequestUri?.GetLeftPart(UriPartial.Path)
                    .Contains("/token") == true)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"access_token\":\"{expectedToken}\"}}"),
                    RequestMessage = req
                };
            }

            // First call returns 401
            if (req.Headers.Authorization == null)
            {
                return new HttpResponseMessage(
                    HttpStatusCode.Unauthorized)
                {
                    Headers =
                    {
                        WwwAuthenticate =
                        {
                            new AuthenticationHeaderValue(
                                "Bearer",
                                $"realm=\"{realm}\","
                                + "service=\"test\"")
                        }
                    },
                    RequestMessage = req
                };
            }

            // Authenticated call succeeds
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(
            new HttpClient(mockHandler.Object));

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://{host}/v2/");

        // Act
        var response = await client.SendAsync(request,
            cancellationToken: CancellationToken.None);

        // Assert — no exception, request succeeded
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SendAsync_RealmValidation_InvalidRealmUrl_Throws()
    {
        // Arrange: registry returns a Bearer challenge with an
        // invalid realm URL.
        var host = "myreg.io";

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken ct)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Headers =
                {
                    WwwAuthenticate =
                    {
                        new AuthenticationHeaderValue(
                            "Bearer",
                            "realm=\"not-a-valid-url\","
                            + "service=\"test\"")
                    }
                },
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(
            new HttpClient(mockHandler.Object));

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://{host}/v2/");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => client.SendAsync(request,
                cancellationToken: CancellationToken.None));
        Assert.Contains("Invalid realm URL", ex.Message);
    }

    [Fact]
    public async Task SendAsync_RealmValidation_EmptyRealm_Throws()
    {
        // Arrange: registry returns a Bearer challenge with an
        // empty realm string.
        var host = "myreg.io";

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken ct)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Headers =
                {
                    WwwAuthenticate =
                    {
                        new AuthenticationHeaderValue(
                            "Bearer",
                            "realm=\"\",service=\"test\"")
                    }
                },
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(
            new HttpClient(mockHandler.Object));

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://{host}/v2/");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => client.SendAsync(request,
                cancellationToken: CancellationToken.None));
        Assert.Contains("Invalid realm URL", ex.Message);
    }

    [Fact]
    public async Task SendAsync_RealmValidation_RelativeRealm_Throws()
    {
        // Arrange: registry returns a Bearer challenge with a
        // relative realm URL.
        var host = "myreg.io";

        HttpResponseMessage MockHttpRequestHandler(
            HttpRequestMessage req,
            CancellationToken ct)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Headers =
                {
                    WwwAuthenticate =
                    {
                        new AuthenticationHeaderValue(
                            "Bearer",
                            "realm=\"/token\","
                            + "service=\"test\"")
                    }
                },
                RequestMessage = req
            };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(
            new HttpClient(mockHandler.Object));

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://{host}/v2/");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => client.SendAsync(request,
                cancellationToken: CancellationToken.None));
        Assert.Contains("Invalid realm URL", ex.Message);
    }

    [Fact]
    public async Task SendAsync_BearerAuth_IsolatesScopesByPartition()
    {
        // Arrange: one shared Client/ScopeManager serving two partitions against the same
        // host. Each partition has a distinct repository scope; the token request issued for
        // one partition must carry ONLY that partition's scope (no cross-partition bleed).
        var host = "example.com";
        var realm = "https://auth.example.com";
        var authHost = "auth.example.com";
        var service = "test_service";
        var token = "access_token";

        var tokenRequestScopes = new List<string>();

        HttpResponseMessage MockHttpRequestHandler(HttpRequestMessage req, CancellationToken ct)
        {
            // Distribution token endpoint (GET) — no credentials configured.
            if (req.Method == HttpMethod.Get && req.RequestUri?.Host == authHost)
            {
                var query = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
                tokenRequestScopes.Add(query["scope"] ?? string.Empty);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"access_token\": \"{token}\"}}"),
                    RequestMessage = req
                };
            }

            // Registry endpoint: 200 only with the issued token, otherwise a Bearer challenge.
            if (req.Method == HttpMethod.Get && req.RequestUri?.Host == host)
            {
                if (req.Headers.Authorization?.Scheme == "Bearer"
                    && req.Headers.Authorization.Parameter == token)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = req };
                }

                var unauthorized = new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    RequestMessage = req
                };
                unauthorized.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue(
                    "Bearer", $"realm=\"{realm}\",service=\"{service}\""));
                return unauthorized;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var mockHandler = CustomHandler(MockHttpRequestHandler);
        var client = new Client(new HttpClient(mockHandler.Object))
        {
            RealmValidator = new DefaultRealmValidator
            {
                TrustedRealmHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    authHost
                }
            }
        };

        // Pre-seed distinct scopes per partition on the same host.
        Assert.True(Scope.TryParse("repository:repo-a:pull", out var scopeA));
        client.ScopeManager.SetScopeForRegistry(host, scopeA, "partition-a");
        Assert.True(Scope.TryParse("repository:repo-b:pull", out var scopeB));
        client.ScopeManager.SetScopeForRegistry(host, scopeB, "partition-b");

        // Act: send a request for each partition against the same host.
        using var requestA = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        using var responseA = await client.SendAsync(
            requestA, partitionId: "partition-a", cancellationToken: CancellationToken.None);

        using var requestB = new HttpRequestMessage(HttpMethod.Get, $"https://{host}");
        using var responseB = await client.SendAsync(
            requestB, partitionId: "partition-b", cancellationToken: CancellationToken.None);

        // Assert: both succeed, and each partition's token request carried only its own scope.
        Assert.Equal(HttpStatusCode.OK, responseA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, responseB.StatusCode);

        Assert.Equal(2, tokenRequestScopes.Count);
        Assert.Equal("repository:repo-a:pull", tokenRequestScopes[0]);
        Assert.DoesNotContain("repo-b", tokenRequestScopes[0]);
        Assert.Equal("repository:repo-b:pull", tokenRequestScopes[1]);
        Assert.DoesNotContain("repo-a", tokenRequestScopes[1]);
    }
}
