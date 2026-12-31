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

using OrasProject.Oras.Registry;
using OrasProject.Oras.Registry.Exceptions;
using Xunit;

namespace OrasProject.Oras.Tests.Registry.Remote;

public class ReferenceTest
{
    private const string ValidDigest =
        "sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b";

    [Theory]
    [InlineData("docker.io/repo", "registry-1.docker.io", "repo", "", "")]
    [InlineData("Docker.IO/repo", "registry-1.docker.io", "repo", "", "")]
    [InlineData("example.com/repo", "example.com", "repo", "", "")]
    [InlineData("MyRegistry.AzureCR.io/repo:tag", "myregistry.azurecr.io", "repo", "tag", "")]
    [InlineData(
        "MCR.Microsoft.com:5000/dotnet/runtime:8.0",
        "mcr.microsoft.com:5000",
        "dotnet/runtime",
        "8.0",
        "")]
    [InlineData("[2001:DB8::1]/repo:tag", "[2001:db8::1]", "repo", "tag", "")]
    [InlineData("[2001:DB8::1]:5000/repo:tag", "[2001:db8::1]:5000", "repo", "tag", "")]
    [InlineData("m\u00FCller.com/repo:tag", "m\u00FCller.com", "repo", "tag", "")]
    [InlineData("example.com/repo:tag", "example.com", "repo", "tag", "")]
    [InlineData("example.com/repo:_v1.0-rc", "example.com", "repo", "_v1.0-rc", "")]
    [InlineData("example.com/repo:a", "example.com", "repo", "a", "")]
    [InlineData("example.com/repo@sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b",
        "example.com",
        "repo",
        "",
        "sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b")]
    [InlineData("example.com/repo:tag@sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b",
        "example.com",
        "repo",
        "",
        "sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b")]
    [InlineData("example.com/repo:@sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b",
        "example.com",
        "repo",
        "",
        "sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b")]
    public void Reference_IsValid(string referenceString,
                                    string expectedHost,
                                    string expectedRepository,
                                    string expectedTag,
                                    string expectedDigest)
    {
        var reference = Reference.Parse(referenceString);
        Assert.Equal(expectedHost, reference.Host);
        Assert.Equal(expectedRepository, reference.Repository);
        if (expectedDigest == "") Assert.Throws<InvalidReferenceException>(() => reference.Digest);
        else Assert.Equal(expectedDigest, reference.Digest);
        if (expectedTag == "") Assert.Throws<InvalidReferenceException>(() => reference.Tag);
        else Assert.Equal(expectedTag, reference.Tag);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/test")]
    [InlineData("test")]
    [InlineData("test:test")]
    [InlineData("-InvalidHost.com")]
    [InlineData("invalid host.com/repo:tag")]
    [InlineData("foo@example.com/repo:tag")]
    [InlineData("FOO@EXAMPLE.COM/repo:tag")]
    [InlineData("doc\u212Aer.io/repo")]
    [InlineData("M\u00DCLLER.com/repo")]
    [InlineData("example.com/")]
    [InlineData("example.com/repo:")]
    [InlineData("example.com/InvalidRepo")]
    [InlineData("example.com/InvalidRepo:tag")]
    [InlineData("example.com/InvalidRepo@sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b")]
    [InlineData("example.com/repo:tag$$")]
    [InlineData("example.com/repo:\u00E9")]
    [InlineData("example.com/repo:v1-\u00E9")]
    [InlineData("example.com/repo:latest\n")]
    [InlineData("example.com/repo@sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b:tag")]
    [InlineData("example.com/repo@sha256:6c3c624b58dbbc$$")]
    [InlineData("example.com/repo:-invalid@" + ValidDigest)]
    [InlineData("example.com/repo:.invalid@" + ValidDigest)]
    [InlineData("example.com/repo:tag1:tag2@" + ValidDigest)]
    [InlineData("example.com/dotnet:6.0/runtime@" + ValidDigest)]
    [InlineData("example.com/repo:tag$$@" + ValidDigest)]
    [InlineData("example.com/repo:\u00E9@" + ValidDigest)]
    [InlineData("example.com/repo:latest\n@" + ValidDigest)]
    public void Reference_NotValid(string referenceString)
    {
        Assert.False(Reference.TryParse(referenceString, out Reference? parsed));
        Assert.Null(parsed);
        Assert.Throws<InvalidReferenceException>(() => Reference.Parse(referenceString));
    }

    [Fact]
    public void Reference_NormalizesMixedCaseRegistry()
    {
        var parsed = Reference.Parse("MyRegistry.AzureCR.io:5000/repo:v1");
        Assert.Equal("myregistry.azurecr.io:5000", parsed.Registry);
        Assert.Equal("myregistry.azurecr.io:5000", parsed.Host);

        var constructed = new Reference("Docker.IO", "library/hello-world", "latest");
        Assert.Equal("docker.io", constructed.Registry);
        Assert.Equal("registry-1.docker.io", constructed.Host);

        constructed.Registry = "EXAMPLE.COM:443";
        Assert.Equal("example.com:443", constructed.Registry);
        Assert.Equal("example.com:443", constructed.Host);
    }

    [Fact]
    public void Reference_AcceptsMaxLengthTagWithDigest()
    {
        string maxLengthTag = new('a', 128);
        string referenceString = $"example.com/repo:{maxLengthTag}@{ValidDigest}";

        Assert.True(Reference.TryParse(referenceString, out Reference? parsed));
        Assert.NotNull(parsed);
        Assert.Equal("example.com", parsed.Registry);
        Assert.Equal("repo", parsed.Repository);
        Assert.Equal(ValidDigest, parsed.Digest);
    }

    [Fact]
    public void Reference_RejectsOverlongTagWithDigest()
    {
        string overlongTag = new('a', 129);
        string referenceString = $"example.com/repo:{overlongTag}@{ValidDigest}";

        Assert.False(Reference.TryParse(referenceString, out Reference? parsed));
        Assert.Null(parsed);
        Assert.Throws<InvalidReferenceException>(() => Reference.Parse(referenceString));
    }

    [Fact]
    public void Reference_InvalidPropertyAssignment()
    {
        var reference = Reference.Parse("example.com/repo:tag");
        Assert.Throws<InvalidReferenceException>(() => reference.Registry = "invalid registry");
        Assert.Throws<InvalidReferenceException>(() => reference.Repository = "invalid repo");
        Assert.Throws<InvalidReferenceException>(() => reference.ContentReference = "invalid tag");
    }

    [Fact]
    public void Reference_ValidPropertyAssignment()
    {
        var reference = Reference.Parse("foo.com/bar:baz");

        // null out properties  
        reference.Repository = null;
        reference.ContentReference = null;

        // Assign valid properties
        reference.Registry = "example.com";
        reference.Repository = "repo";
        reference.ContentReference = "sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b";

        // Confirm cloning
        var reference2 = Reference.Parse("example.com/repo@sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b");
        var reference3 = new Reference(reference2);
        Assert.Equal(reference.Host, reference3.Host);
        Assert.Equal(reference.Repository, reference3.Repository);
        Assert.Equal(reference.Registry, reference3.Registry);
        Assert.Equal(reference.ContentReference, reference3.ContentReference);
    }
}
