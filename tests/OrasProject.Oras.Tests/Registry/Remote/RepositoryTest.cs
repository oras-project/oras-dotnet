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

using OrasProject.Oras.Content;
using OrasProject.Oras.Exceptions;
using OrasProject.Oras.Oci;
using OrasProject.Oras.Registry;
using OrasProject.Oras.Registry.Exceptions;
using OrasProject.Oras.Registry.Remote;
using OrasProject.Oras.Registry.Remote.Auth;
using OrasProject.Oras.Registry.Remote.Exceptions;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using Xunit;
using Xunit.Abstractions;
using static OrasProject.Oras.Content.Digest;
using static OrasProject.Oras.Tests.Remote.Util.Util;
using static OrasProject.Oras.Tests.Remote.Util.RandomDataGenerator;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace OrasProject.Oras.Tests.Registry.Remote;

public class RepositoryTest(ITestOutputHelper iTestOutputHelper)
{
    public struct TestIoStruct
    {
        public bool IsTag;
        public bool ErrExpectedOnHead;
        public string ServerCalculatedDigest;
        public string ClientSuppliedReference;
        public bool ErrExpectedOnGet;
    }

    private readonly ITestOutputHelper _iTestOutputHelper = iTestOutputHelper;
    private readonly byte[] _theAmazingBanClan = "Ban Gu, Ban Chao, Ban Zhao"u8.ToArray();
    private const string _theAmazingBanDigest = "b526a4f2be963a2f9b0990c001255669eab8a254ab1a6e3f84f1820212ac7078";

    private const string _dockerContentDigestHeader = "Docker-Content-Digest";

    private const string _contentTypeHeader = "Content-Type";

    private const string _headerOciFiltersApplied = "OCI-Filters-Applied";

    // The following truth table aims to cover the expected GET/HEAD request outcome
    // for all possible permutations of the client/server "containing a digest", for
    // both Manifests and Blobs.  Where the results between the two differ, the index
    // of the first column has an exclamation mark.
    //
    // The client is said to "contain a digest" if the user-supplied reference string
    // is of the form that contains a digest rather than a tag.  The server, on the
    // other hand, is said to "contain a digest" if the server responded with the
    // special header `Docker-Content-Digest`.
    //
    // In this table, anything denoted with an asterisk indicates that the true
    // response should actually be the opposite of what's expected; for example,
    // `*PASS` means we will get a `PASS`, even though the true answer would be its
    // diametric opposite--a `FAIL`. This may seem odd, and deserves an explanation.
    // This function has blind-spots, and while it can expend power to gain sight,
    // i.e., perform the expensive validation, we chose not to.  The reason is two-
    // fold: a) we "know" that even if we say "!PASS", it will eventually fail later
    // when checks are performed, and with that assumption, we have the luxury for
    // the second point, which is b) performance.
    //
    //	 _______________________________________________________________________________________________________________
    //	| ID | CLIENT          | SERVER           | Manifest.GET          | Blob.GET  | Manifest.HEAD       | Blob.HEAD |
    //	|----+-----------------+------------------+-----------------------+-----------+---------------------+-----------+
    //	| 1  | tag             | missing          | CALCULATE,PASS        | n/a       | FAIL                | n/a       |
    //	| 2  | tag             | presentCorrect   | TRUST,PASS            | n/a       | TRUST,PASS          | n/a       |
    //	| 3  | tag             | presentIncorrect | TRUST,*PASS           | n/a       | TRUST,*PASS         | n/a       |
    //	| 4  | correctDigest   | missing          | TRUST,PASS            | PASS      | TRUST,PASS          | PASS      |
    //	| 5  | correctDigest   | presentCorrect   | TRUST,COMPARE,PASS    | PASS      | TRUST,COMPARE,PASS  | PASS      |
    //	| 6  | correctDigest   | presentIncorrect | TRUST,COMPARE,FAIL    | FAIL      | TRUST,COMPARE,FAIL  | FAIL      |
    //	 ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// GetTestIOStructMapForGetDescriptorClass returns a map of test cases for different
    /// GET/HEAD request outcome for all possible permutations of the client/server "containing a digest", for
    /// both Manifests and Blobs. 
    /// </summary>
    /// <returns></returns>
    public static Dictionary<string, TestIoStruct> GetTestIOStructMapForGetDescriptorClass()
    {
        string correctDigest = $"sha256:{_theAmazingBanDigest}";
        string incorrectDigest = $"sha256:ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff";

        return new Dictionary<string, TestIoStruct>
        {
            ["1. Client:Tag & Server:DigestMissing"] = new TestIoStruct
            {
                IsTag = true,
                ErrExpectedOnHead = true
            },
            ["2. Client:Tag & Server:DigestValid"] = new TestIoStruct
            {
                IsTag = true,
                ServerCalculatedDigest = correctDigest
            },
            ["3. Client:Tag & Server:DigestWrongButSyntacticallyValid"] = new TestIoStruct
            {
                IsTag = true,
                ServerCalculatedDigest = incorrectDigest
            },
            ["4. Client:DigestValid & Server:DigestMissing"] = new TestIoStruct
            {
                ClientSuppliedReference = correctDigest
            },
            ["5. Client:DigestValid & Server:DigestValid"] = new TestIoStruct
            {
                ClientSuppliedReference = correctDigest,
                ServerCalculatedDigest = correctDigest
            },
            ["6. Client:DigestValid & Server:DigestWrongButSyntacticallyValid"] = new TestIoStruct
            {
                ClientSuppliedReference = correctDigest,
                ServerCalculatedDigest = incorrectDigest,
                ErrExpectedOnHead = true,
                ErrExpectedOnGet = true
            }
        };
    }

    /// <summary>
    /// Repository_FetchAsync tests the FetchAsync method of the Repository.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_FetchAsync()
    {
        var blob = Encoding.UTF8.GetBytes("hello world");
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var index = """{"manifests":[]}"""u8.ToArray();
        var indexDesc = new Descriptor()
        {
            Digest = ComputeSha256(index),
            MediaType = MediaType.ImageIndex,
            Size = index.Length
        };
        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var resp = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                Debug.WriteLine("Expected GET request");
                resp.StatusCode = HttpStatusCode.BadRequest;
                return resp;
            }

            var path = req.RequestUri!.AbsolutePath;
            if (path == "/v2/test/blobs/" + blobDesc.Digest)
            {
                resp.Content = new ByteArrayContent(blob);
                resp.Content.Headers.Add("Content-Type", "application/octet-stream");
                resp.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return resp;
            }

            if (path == "/v2/test/manifests/" + indexDesc.Digest)
            {
                if (!req.Headers.Accept.Contains(new MediaTypeWithQualityHeaderValue(MediaType.ImageIndex)))
                {
                    resp.StatusCode = HttpStatusCode.BadRequest;
                    Debug.WriteLine("manifest not convertable: " + req.Headers.Accept);
                    return resp;
                }

                resp.Content = new ByteArrayContent(index);
                resp.Content.Headers.Add("Content-Type", indexDesc.MediaType);
                resp.Headers.Add(_dockerContentDigestHeader, indexDesc.Digest);
                return resp;
            }

            resp.StatusCode = HttpStatusCode.NotFound;
            return resp;
        }
        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var stream = await repo.FetchAsync(blobDesc, cancellationToken);
        var buf = new byte[stream.Length];
        await stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);
        stream = await repo.FetchAsync(indexDesc, cancellationToken);
        buf = new byte[stream.Length];
        await stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(index, buf);

    }

    /// <summary>
    /// Repository_PushAsync tests the PushAsync method of the Repository
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_PushAsync()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var index = @"{""manifests"":[]}"u8.ToArray();
        var indexDesc = new Descriptor()
        {
            Digest = ComputeSha256(index),
            MediaType = MediaType.ImageIndex,
            Size = index.Length
        };
        var uuid = Guid.NewGuid().ToString();
        var gotBlob = new byte[blobDesc.Size];
        var gotIndex = new byte[indexDesc.Size];
        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var resp = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/v2/test/blobs/uploads/")
            {
                resp.Headers.Location = new Uri("http://localhost:5000/v2/test/blobs/uploads/" + uuid);
                resp.StatusCode = HttpStatusCode.Accepted;
                return resp;
            }

            if (req.Method == HttpMethod.Put &&
                req.RequestUri!.AbsolutePath == "/v2/test/blobs/uploads/" + uuid)
            {
                if (req.Headers.TryGetValues("Content-Type", out var values) &&
                    !values.Contains("application/octet-stream"))
                {
                    resp.StatusCode = HttpStatusCode.BadRequest;
                    return resp;

                }

                var queries = HttpUtility.ParseQueryString(req.RequestUri.Query);
                if (queries["digest"] != blobDesc.Digest)
                {
                    resp.StatusCode = HttpStatusCode.BadRequest;
                    return resp;
                }

                var stream = req.Content!.ReadAsStream(cancellationToken);
                stream.ReadExactly(gotBlob);
                resp.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                resp.StatusCode = HttpStatusCode.Created;
                return resp;

            }

            if (req.Method == HttpMethod.Put &&
                req.RequestUri!.AbsolutePath == "/v2/test/manifests/" + indexDesc.Digest)
            {
                if (req.Headers.TryGetValues("Content-Type", out var values) &&
                    !values.Contains(MediaType.ImageIndex))
                {
                    resp.StatusCode = HttpStatusCode.BadRequest;
                    return resp;
                }

                var stream = req.Content!.ReadAsStream(cancellationToken);
                stream.ReadExactly(gotIndex);
                resp.Headers.Add(_dockerContentDigestHeader, indexDesc.Digest);
                resp.StatusCode = HttpStatusCode.Created;
                return resp;
            }

            resp.StatusCode = HttpStatusCode.Forbidden;
            return resp;

        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        await repo.PushAsync(blobDesc, new MemoryStream(blob), cancellationToken);
        Assert.Equal(blob, gotBlob);
        await repo.PushAsync(indexDesc, new MemoryStream(index), cancellationToken);
        Assert.Equal(index, gotIndex);
    }

    /// <summary>
    /// Repository_ExistsAsync tests the ExistsAsync method of the Repository
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_ExistsAsync()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var index = @"{""manifests"":[]}"u8.ToArray();
        var indexDesc = new Descriptor()
        {
            Digest = ComputeSha256(index),
            MediaType = MediaType.ImageIndex,
            Size = index.Length
        };
        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Head)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri!.AbsolutePath == "/v2/test/blobs/" + blobDesc.Digest)
            {
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Content.Headers.Add("Content-Length", blobDesc.Size.ToString());
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            if (req.RequestUri!.AbsolutePath == "/v2/test/manifests/" + indexDesc.Digest)
            {
                if (req.Headers.TryGetValues("Accept", out var values) &&
                    !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotAcceptable);
                }

                res.Content.Headers.Add("Content-Type", indexDesc.MediaType);
                res.Content.Headers.Add("Content-Length", indexDesc.Size.ToString());
                res.Headers.Add(_dockerContentDigestHeader, indexDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var exists = await repo.ExistsAsync(blobDesc, cancellationToken);
        Assert.True(exists);
        exists = await repo.ExistsAsync(indexDesc, cancellationToken);
        Assert.True(exists);
    }

    /// <summary>
    /// Repository_DeleteAsync tests the DeleteAsync method of the Repository
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_DeleteAsync()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var blobDeleted = false;
        var index = @"{""manifests"":[]}"u8.ToArray();
        var indexDesc = new Descriptor()
        {
            Digest = ComputeSha256(index),
            MediaType = MediaType.ImageIndex,
            Size = index.Length
        };
        var indexDeleted = false;
        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Delete && req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.Method == HttpMethod.Delete && req.RequestUri!.AbsolutePath == "/v2/test/blobs/" + blobDesc.Digest)
            {
                blobDeleted = true;
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                res.StatusCode = HttpStatusCode.Accepted;
                return res;
            }

            if (req.Method == HttpMethod.Delete && req.RequestUri!.AbsolutePath == "/v2/test/manifests/" + indexDesc.Digest)
            {
                indexDeleted = true;
                // no dockerContentDigestHeader header for manifest deletion
                res.StatusCode = HttpStatusCode.Accepted;
                return res;
            }

            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{indexDesc.Digest}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Content = new ByteArrayContent(index);
                res.Headers.Add(_dockerContentDigestHeader, [indexDesc.Digest]);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        await repo.DeleteAsync(blobDesc, cancellationToken);
        Assert.True(blobDeleted);
        await repo.DeleteAsync(indexDesc, cancellationToken);
        Assert.True(indexDeleted);
    }

    /// <summary>
    /// Repository_ResolveAsync tests the ResolveAsync method of the Repository
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_ResolveAsync()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var index = @"{""manifests"":[]}"u8.ToArray();
        var indexDesc = new Descriptor()
        {
            Digest = ComputeSha256(index),
            MediaType = MediaType.ImageIndex,
            Size = index.Length
        };
        var reference = "foobar";

        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Head)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri!.AbsolutePath == "/v2/test/manifests/" + blobDesc.Digest)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (req.RequestUri!.AbsolutePath == "/v2/test/manifests/" + indexDesc.Digest
                || req.RequestUri!.AbsolutePath == "/v2/test/manifests/" + reference)

            {
                if (req.Headers.TryGetValues("Accept", out var values) &&
                    !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                res.Content.Headers.Add("Content-Type", indexDesc.MediaType);
                res.Content.Headers.Add("Content-Length", indexDesc.Size.ToString());
                res.Headers.Add(_dockerContentDigestHeader, indexDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        await Assert.ThrowsAsync<NotFoundException>(async () =>
            await repo.ResolveAsync(blobDesc.Digest, cancellationToken));
        // await repo.ResolveAsync(blobDesc.Digest, cancellationToken);
        var got = await repo.ResolveAsync(indexDesc.Digest, cancellationToken);
        Assert.True(AreDescriptorsEqual(indexDesc, got));

        got = await repo.ResolveAsync(reference, cancellationToken);
        Assert.True(AreDescriptorsEqual(indexDesc, got));
        var tagDigestRef = "whatever" + "@" + indexDesc.Digest;
        got = await repo.ResolveAsync(tagDigestRef, cancellationToken);
        Assert.True(AreDescriptorsEqual(indexDesc, got));
        var fqdnRef = "localhost:5000/test" + ":" + tagDigestRef;
        got = await repo.ResolveAsync(fqdnRef, cancellationToken);
        Assert.True(AreDescriptorsEqual(indexDesc, got));
    }

    /// <summary>
    /// Repository_ResolveAsync tests the ResolveAsync method of the Repository
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_TagAsync()
    {
        var blob = "hello"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var index = @"{""manifests"":[]}"u8.ToArray();
        var indexDesc = new Descriptor()
        {
            Digest = ComputeSha256(index),
            MediaType = MediaType.ImageIndex,
            Size = index.Length
        };
        byte[]? gotIndex = null;
        var reference = "foobar";

        async Task<HttpResponseMessage> MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Get &&
                req.RequestUri?.AbsolutePath == "/v2/test/manifests/" + blobDesc.Digest)
            {
                return new HttpResponseMessage(HttpStatusCode.Found);
            }

            if (req.Method == HttpMethod.Get &&
                req.RequestUri?.AbsolutePath == "/v2/test/manifests/" + indexDesc.Digest)
            {
                if (req.Headers.TryGetValues("Accept", out var values) &&
                    !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                res.Content = new ByteArrayContent(index);
                res.Content.Headers.Add("Content-Type", indexDesc.MediaType);
                res.Headers.Add(_dockerContentDigestHeader, indexDesc.Digest);
                return res;
            }

            if (req.Method == HttpMethod.Put && req.RequestUri?.AbsolutePath == "/v2/test/manifests/" + reference
                || req.RequestUri?.AbsolutePath == "/v2/test/manifests/" + indexDesc.Digest)

            {
                if (req.Headers.TryGetValues("Content-Type", out var values) &&
                    !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                if (req.Content != null)
                {
                    gotIndex = await req.Content.ReadAsByteArrayAsync(cancellationToken);
                }
                res.Headers.Add(_dockerContentDigestHeader, indexDesc.Digest);
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }
        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        await Assert.ThrowsAnyAsync<Exception>(
            async () => await repo.TagAsync(blobDesc, reference, cancellationToken));
        await repo.TagAsync(indexDesc, reference, cancellationToken);
        Assert.Equal(index, gotIndex);
        await repo.TagAsync(indexDesc, indexDesc.Digest, cancellationToken);
        Assert.Equal(index, gotIndex);
    }

    /// <summary>
    /// Repository_PushReferenceAsync tests the PushReferenceAsync method of the Repository
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_PushReferenceAsync()
    {
        var index = @"{""manifests"":[]}"u8.ToArray();
        var indexDesc = new Descriptor()
        {
            Digest = ComputeSha256(index),
            MediaType = MediaType.ImageIndex,
            Size = index.Length
        };
        byte[]? gotIndex = null;
        var reference = "foobar";

        async Task<HttpResponseMessage> MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Put && req.RequestUri?.AbsolutePath == "/v2/test/manifests/" + reference)
            {
                if (req.Headers.TryGetValues("Content-Type", out var values) &&
                    !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                if (req.Content != null)
                {
                    gotIndex = await req.Content.ReadAsByteArrayAsync(cancellationToken);
                }
                res.Headers.Add(_dockerContentDigestHeader, indexDesc.Digest);
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }
        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var streamContent = new MemoryStream(index);
        await repo.PushAsync(indexDesc, streamContent, reference, cancellationToken);
        Assert.Equal(index, gotIndex);
    }

    /// <summary>
    /// Repository_FetchReferenceAsync tests the FetchReferenceAsync method of the Repository
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_FetchReferenceAsyc()
    {
        var blob = "hello"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var index = @"{""manifests"":[]}"u8.ToArray();
        var indexDesc = new Descriptor()
        {
            Digest = ComputeSha256(index),
            MediaType = MediaType.ImageIndex,
            Size = index.Length
        };
        var reference = "foobar";

        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == "/v2/test/manifests/" + blobDesc.Digest)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (req.RequestUri?.AbsolutePath == "/v2/test/manifests/" + indexDesc.Digest
                || req.RequestUri?.AbsolutePath == "/v2/test/manifests/" + reference)
            {
                if (req.Headers.TryGetValues("Accept", out var values) &&
                    !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                res.Content = new ByteArrayContent(index);
                res.Content.Headers.Add("Content-Type", indexDesc.MediaType);
                res.Headers.Add(_dockerContentDigestHeader, indexDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.Found);
        }
        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        // test with blob digest
        await Assert.ThrowsAsync<NotFoundException>(
            async () => await repo.FetchAsync(blobDesc.Digest, cancellationToken));

        // test with manifest digest
        var data = await repo.FetchAsync(indexDesc.Digest, cancellationToken);
        Assert.True(AreDescriptorsEqual(indexDesc, data.Descriptor));
        var buf = new byte[data.Stream.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(index, buf);

        // test with manifest tag
        data = await repo.FetchAsync(reference, cancellationToken);
        Assert.True(AreDescriptorsEqual(indexDesc, data.Descriptor));
        buf = new byte[data.Stream.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(index, buf);

        // test with manifest tag@digest
        var tagDigestRef = "whatever" + "@" + indexDesc.Digest;
        data = await repo.FetchAsync(tagDigestRef, cancellationToken);
        Assert.True(AreDescriptorsEqual(indexDesc, data.Descriptor));
        buf = new byte[data.Stream.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(index, buf);

        // test with manifest FQDN
        var fqdnRef = "localhost:5000/test" + ":" + tagDigestRef;
        data = await repo.FetchAsync(fqdnRef, cancellationToken);
        Assert.True(AreDescriptorsEqual(indexDesc, data.Descriptor));

        buf = new byte[data.Stream.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(index, buf);
    }

    /// <summary>
    /// Repository_TagsAsync tests the TagsAsync method of the Repository
    /// to check if the tags are returned correctly
    /// </summary>
    /// <returns></returns>
    /// <exception cref="Exception"></exception>
    [Fact]
    public async Task Repository_TagsAsync()
    {
        var tagSet = new List<List<string>>()
        {
            new() {"the", "quick", "brown", "fox"},
            new() {"jumps", "over", "the", "lazy"},
            new() {"dog"}
        };
        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get ||
                req.RequestUri?.AbsolutePath != "/v2/test/tags/list"
                )
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var q = req.RequestUri.Query;
            try
            {
                var n = int.Parse(Regex.Match(q, @"(?<=n=)\d+").Value);
                if (n != 4) throw new Exception();
            }
            catch
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            var tags = new List<string>();
            var serverUrl = "http://localhost:5000";
            var matched = Regex.Match(q, @"(?<=test=)\w+").Value;
            switch (matched)
            {
                case "foo":
                    tags = tagSet[1];
                    res.Headers.Add("Link", $"<{serverUrl}/v2/test/tags/list?n=4&test=bar>; rel=\"next\"");
                    break;
                case "bar":
                    tags = tagSet[2];
                    break;
                default:
                    tags = tagSet[0];
                    res.Headers.Add("Link", $"</v2/test/tags/list?n=4&test=foo>; rel=\"next\"");
                    break;
            }

            var listOfTags = new Repository.TagList
            {
                Tags = [.. tags]
            };
            res.Content = new StringContent(JsonSerializer.Serialize(listOfTags));
            return res;

        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
            TagListPageSize = 4,
        });

        var cancellationToken = new CancellationToken();

        var wantTags = new List<string>();
        foreach (var set in tagSet)
        {
            wantTags.AddRange(set);
        }
        var gotTags = new List<string>();
        await foreach (var tag in repo.ListTagsAsync().WithCancellation(cancellationToken))
        {
            gotTags.Add(tag);
        }
        Assert.Equal(wantTags, gotTags);
    }

    /// <summary>
    /// Repository_TagsAsync tests the TagsAsync method of the Repository returning null tags 
    /// (this is the case of ghcr.io/oras-project/registry).
    /// </summary>
    /// <returns></returns>
    /// <exception cref="Exception"></exception>
    [Fact]
    public async Task Repository_TagsAsync_Empty()
    {
        HttpResponseMessage func(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get ||
                req.RequestUri?.AbsolutePath != "/v2/test/tags/list"
                )
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var q = req.RequestUri.Query;
            try
            {
                var n = int.Parse(Regex.Match(q, @"(?<=n=)\d+").Value);
                if (n != 4) throw new Exception();
            }
            catch
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            var listOfTags = new Repository.TagList
            {
                Tags = null!
            };
            res.Content = new StringContent(JsonSerializer.Serialize(listOfTags));
            return res;

        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(func),
            PlainHttp = true,
            TagListPageSize = 4,
        });

        var cancellationToken = new CancellationToken();

        var wantTags = new List<string>();
        var gotTags = new List<string>();
        await foreach (var tag in repo.ListTagsAsync().WithCancellation(cancellationToken))
        {
            gotTags.Add(tag);
        }
        Assert.Equal(wantTags, gotTags);
    }

    /// <summary>
    /// BlobStore_FetchAsync tests the FetchAsync method of the BlobStore
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_FetchAsync()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.Content = new ByteArrayContent(blob);
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);
        var stream = await store.FetchAsync(blobDesc, cancellationToken);
        var buf = new byte[stream.Length];
        await stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);

    }

    /// <summary>
    /// BlobStore_FetchAsync_CanSeek tests the FetchAsync method of the BlobStore for a stream that can seek
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_FetchAsync_CanSeek()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var seekable = false;
        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                if (seekable)
                {
                    res.Headers.AcceptRanges.Add("bytes");
                }

                if (req.Headers.TryGetValues("Range", out IEnumerable<string>? rangeHeader))
                {
                }

                if (!seekable || rangeHeader == null || rangeHeader.FirstOrDefault() == "")
                {
                    res.StatusCode = HttpStatusCode.OK;
                    res.Content = new ByteArrayContent(blob);
                    res.Content.Headers.Add("Content-Type", "application/octet-stream");
                    res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                    return res;
                }

                long start = -1, end = -1;
                var hv = req.Headers?.Range?.Ranges?.FirstOrDefault();
                if (hv != null && hv.From.HasValue && hv.To.HasValue)
                {
                    start = hv.From.Value;
                    end = hv.To.Value;
                }

                if (start < 0 || start > end || start >= blobDesc.Size)
                {
                    return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
                }

                end++;
                if (end > blobDesc.Size)
                {
                    end = blobDesc.Size;
                }

                res.StatusCode = HttpStatusCode.PartialContent;
                res.Content = new ByteArrayContent(blob[(int)start..(int)end]);
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            res.Content.Headers.Add("Content-Type", "application/octet-stream");
            res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
            res.StatusCode = HttpStatusCode.NotFound;
            return res;
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);
        var stream = await store.FetchAsync(blobDesc, cancellationToken);
        var buf = new byte[stream.Length];
        await stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);

        seekable = true;
        stream = await store.FetchAsync(blobDesc, cancellationToken);
        buf = new byte[stream.Length];
        await stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);

        buf = new byte[stream.Length - 3];
        stream.Seek(3, SeekOrigin.Begin);
        await stream.ReadExactlyAsync(buf, cancellationToken);
        var seg = blob[3..];
        Assert.Equal(seg, buf);
    }

    /// <summary>
    /// BlobStore_FetchAsync_ZeroSizedBlob tests the FetchAsync method of the BlobStore for a zero sized blob
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_FetchAsync_ZeroSizedBlob()
    {
        var blob = ""u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                if (req.Headers.TryGetValues("Range", out var rangeHeader))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                res.Content = new ByteArrayContent(blob);
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);
        var stream = await store.FetchAsync(blobDesc, cancellationToken);
        var buf = new byte[stream.Length];
        await stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync tests the GetBlobLocationAsync method of BlobStore for success scenarios.
    /// Tests: redirect with absolute URI and no redirect (HTTP 200).
    /// </summary>
    [Fact]
    public async Task BlobStore_GetBlobLocationAsync()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var redirectLocation = "https://storage.example.com/blob";

        // Test case 1: Redirect with absolute URI
        HttpResponseMessage MockHandlerRedirect(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage { RequestMessage = req };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.TemporaryRedirect;
                res.Headers.Location = new Uri(redirectLocation);
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerRedirect),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        // Test BlobStore implementation directly (via IBlobLocationProvider)
        IBlobLocationProvider blobLocationProvider = new BlobStore(repo);
        var uri = await blobLocationProvider.GetBlobLocationAsync(blobDesc, cancellationToken);
        Assert.NotNull(uri);
        Assert.Equal(redirectLocation, uri.ToString());

        // Test case 2: No redirect (HTTP 200)
        HttpResponseMessage MockHandlerNoRedirect(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage { RequestMessage = req };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.OK;
                res.Content = new ByteArrayContent(blob);
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        // Test the user-facing API on IRepository
        IRepository repo1 = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerNoRedirect),
            PlainHttp = true,
        });

        uri = await repo1.GetBlobLocationAsync(blobDesc, cancellationToken);
        Assert.Null(uri); // Should return null when no redirect
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_RelativeLocation tests that a relative redirect Location header
    /// is resolved against the request URI, as required by RFC 9110 section 10.2.2.
    /// A protocol-relative reference is a relative reference that resolves to a different host,
    /// which is accepted because an absolute cross-host location is accepted as well.
    /// </summary>
    [Theory]
    [InlineData("/storage/blobs/test", true, "http://localhost:5000/storage/blobs/test")]
    [InlineData("/storage/blobs/test", false, "https://localhost:5000/storage/blobs/test")]
    [InlineData("//storage.example.com/blob", false, "https://storage.example.com/blob")]
    [InlineData("//storage.example.com:8443/blob", false, "https://storage.example.com:8443/blob")]
    [InlineData("?token=xyz", false, "https://localhost:5000/v2/test/blobs/{digest}?token=xyz")]
    public async Task BlobStore_GetBlobLocationAsync_RelativeLocation(
        string relativeLocation, bool plainHttp, string expectedLocation)
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };

        HttpResponseMessage MockHandlerRelativeRedirect(HttpRequestMessage req, CancellationToken ct = default)
        {
            var res = new HttpResponseMessage { RequestMessage = req };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.TemporaryRedirect;
                res.Headers.Location = new Uri(relativeLocation, UriKind.Relative);
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerRelativeRedirect),
            PlainHttp = plainHttp,
        });

        var uri = await repo.GetBlobLocationAsync(blobDesc, new CancellationToken());
        Assert.NotNull(uri);
        Assert.Equal(expectedLocation.Replace("{digest}", blobDesc.Digest), uri.ToString());
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_RejectsNonHttpScheme tests that a redirect Location using a
    /// scheme other than HTTP(S) is rejected, including when PlainHttp is enabled.
    /// </summary>
    [Theory]
    [InlineData("javascript:alert(1)", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///c:/secret", true)]
    public async Task BlobStore_GetBlobLocationAsync_RejectsNonHttpScheme(string location, bool plainHttp)
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };

        HttpResponseMessage MockHandlerNonHttpScheme(HttpRequestMessage req, CancellationToken ct = default)
        {
            var res = new HttpResponseMessage { RequestMessage = req };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.TemporaryRedirect;
                res.Headers.Location = new Uri(location);
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerNonHttpScheme),
            PlainHttp = plainHttp,
        });
        var store = new BlobStore(repo);

        var exception = await Assert.ThrowsAsync<HttpIOException>(async () =>
            await store.GetBlobLocationAsync(blobDesc, new CancellationToken()));
        Assert.Contains("HTTPS", exception.Message);
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_RejectsMalformedLocation tests that a malformed redirect Location
    /// is rejected rather than resolved into a bogus URL, consistent with the Link header handling in
    /// HttpResponseMessageExtensions.
    /// </summary>
    [Theory]
    [InlineData("ht!tp://[bad")]
    [InlineData(@"\\evil.example.com\blob")]
    public async Task BlobStore_GetBlobLocationAsync_RejectsMalformedLocation(string location)
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };

        HttpResponseMessage MockHandlerMalformed(HttpRequestMessage req, CancellationToken ct = default)
        {
            var res = new HttpResponseMessage { RequestMessage = req };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.TemporaryRedirect;
                res.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMalformed),
            PlainHttp = true,
        });
        var store = new BlobStore(repo);

        var exception = await Assert.ThrowsAsync<HttpIOException>(async () =>
            await store.GetBlobLocationAsync(blobDesc, new CancellationToken()));
        Assert.Contains("invalid redirect location", exception.Message);
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_DoesNotContactRedirectTarget tests that the redirect target is
    /// never requested: exactly one request is made, and it goes to the registry blob endpoint.
    /// </summary>
    [Fact]
    public async Task BlobStore_GetBlobLocationAsync_DoesNotContactRedirectTarget()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var redirectLocation = "https://storage.example.com/blob";
        var requestedUris = new List<Uri>();

        HttpResponseMessage MockHandlerRecording(HttpRequestMessage req, CancellationToken ct = default)
        {
            requestedUris.Add(req.RequestUri!);
            var res = new HttpResponseMessage { RequestMessage = req };
            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.TemporaryRedirect;
                res.Headers.Location = new Uri(redirectLocation);
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerRecording),
            PlainHttp = true,
        });

        var uri = await repo.GetBlobLocationAsync(blobDesc, new CancellationToken());
        Assert.Equal(redirectLocation, uri?.ToString());

        // The blob is never downloaded: the redirect target is not contacted.
        var requested = Assert.Single(requestedUris);
        Assert.Equal($"http://localhost:5000/v2/test/blobs/{blobDesc.Digest}", requested.ToString());
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_Errors tests GetBlobLocationAsync error scenarios.
    /// Tests: 404 Not Found, missing Location header, and non-HTTPS location when PlainHttp is false.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_GetBlobLocationAsync_Errors()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var cancellationToken = new CancellationToken();

        // Test case 1: HTTP 404 Not Found
        HttpResponseMessage MockHandlerNotFound(HttpRequestMessage req, CancellationToken ct = default)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerNotFound),
            PlainHttp = true,
        });
        var store = new BlobStore(repo);

        await Assert.ThrowsAsync<NotFoundException>(async () =>
            await store.GetBlobLocationAsync(blobDesc, cancellationToken));

        // Test case 2: Missing Location header
        HttpResponseMessage MockHandlerMissingLocation(HttpRequestMessage req, CancellationToken ct = default)
        {
            var res = new HttpResponseMessage { RequestMessage = req };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.TemporaryRedirect;
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                // Intentionally NOT setting Location header
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMissingLocation),
            PlainHttp = true,
        });
        store = new BlobStore(repo);

        var exception = await Assert.ThrowsAsync<HttpIOException>(async () =>
            await store.GetBlobLocationAsync(blobDesc, cancellationToken));
        Assert.Contains("Location header", exception.Message);

        // Test case 3: Non-HTTPS location when PlainHttp is false
        var httpLocation = "http://insecure.example.com/blob";
        HttpResponseMessage MockHandlerNonHttps(HttpRequestMessage req, CancellationToken ct = default)
        {
            var res = new HttpResponseMessage { RequestMessage = req };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.TemporaryRedirect;
                res.Headers.Location = new Uri(httpLocation);
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerNonHttps),
            PlainHttp = false, // HTTPS is required
        });
        store = new BlobStore(repo);

        exception = await Assert.ThrowsAsync<HttpIOException>(async () =>
            await store.GetBlobLocationAsync(blobDesc, cancellationToken));
        Assert.Contains("HTTPS", exception.Message);
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_AutoRedirectDetection tests that GetBlobLocationAsync
    /// detects when a custom HttpClient is incorrectly configured with AllowAutoRedirect=true.
    /// </summary>
    [Fact]
    public async Task BlobStore_GetBlobLocationAsync_AutoRedirectDetection()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var redirectLocation = "https://storage.example.com/blob";
        var cancellationToken = new CancellationToken();

        // Create a mock handler that simulates an HttpClient that followed a redirect
        // (by returning a response with a different RequestUri)
        HttpResponseMessage MockHandlerFollowedRedirect(HttpRequestMessage req, CancellationToken ct = default)
        {
            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                // Simulate what happens when HttpClient follows a redirect:
                // The response.RequestMessage.RequestUri will be the redirect target, not the original URL
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, redirectLocation),
                    Content = new ByteArrayContent(blob)
                };
                response.Content.Headers.Add("Content-Type", "application/octet-stream");
                response.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return response;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerFollowedRedirect),
            PlainHttp = true,
        });
        var store = new BlobStore(repo);

        // Should throw ArgumentException when it detects the client followed redirects
        var exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await store.GetBlobLocationAsync(blobDesc, cancellationToken));

        Assert.Contains("AllowAutoRedirect = false", exception.Message);
    }

    private const string _blobLocation = "https://storage.example.com/blob";

    private static HttpResponseMessage BlobRedirect(HttpRequestMessage req, Descriptor target)
    {
        var res = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
        {
            RequestMessage = req
        };
        res.Headers.Location = new Uri(_blobLocation);
        res.Headers.Add(_dockerContentDigestHeader, target.Digest);
        return res;
    }

    private static Descriptor BlobLocationTarget()
    {
        var blob = "hello world"u8.ToArray();
        return new Descriptor
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_WithOptions tests that custom headers are sent when the
    /// location is requested through BlobStore and through IRepository.
    /// </summary>
    [Fact]
    public async Task BlobStore_GetBlobLocationAsync_WithOptions()
    {
        var target = BlobLocationTarget();
        var requests = new List<HttpRequestMessage>();
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient((req, _) =>
            {
                requests.Add(req);
                return BlobRedirect(req, target);
            }),
            PlainHttp = true,
        });
        IRepository repository = repo;
        var options = new BlobLocationOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                ["X-Custom-Header"] = ["custom-value"],
                ["X-Multi-Header"] = ["first", "second"]
            }
        };

        var fromStore = await new BlobStore(repo).GetBlobLocationAsync(target, options);
        var fromRepository = await repository.GetBlobLocationAsync(target, options);

        Assert.Equal(_blobLocation, fromStore?.ToString());
        Assert.Equal(_blobLocation, fromRepository?.ToString());
        Assert.Equal(2, requests.Count);
        Assert.All(requests, req =>
        {
            Assert.Equal($"/v2/test/blobs/{target.Digest}", req.RequestUri?.AbsolutePath);
            Assert.Equal(["custom-value"], req.Headers.GetValues("X-Custom-Header"));
            Assert.Equal(["first", "second"], req.Headers.GetValues("X-Multi-Header"));
        });
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_WithOptions_AuthRetry tests that custom headers are kept
    /// when the request is retried after a 401, and are not sent to the token endpoint.
    /// </summary>
    [Fact]
    public async Task BlobStore_GetBlobLocationAsync_WithOptions_AuthRetry()
    {
        const string headerName = "X-Custom-Header";
        var target = BlobLocationTarget();
        // The default token cache is shared by the process, so use a host no other test uses.
        var host = $"reg-{Guid.NewGuid():N}.example.com";
        var requests = new List<(string Path, bool Authorized, bool HasHeader)>();

        HttpResponseMessage Handler(HttpRequestMessage req, CancellationToken cancellationToken)
        {
            var path = req.RequestUri!.AbsolutePath;
            var authorized = req.Headers.Authorization != null;
            requests.Add((path, authorized, req.Headers.Contains(headerName)));
            if (path == "/token")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = req,
                    Content = new StringContent("{\"access_token\":\"token\"}")
                };
            }
            if (authorized)
            {
                return BlobRedirect(req, target);
            }
            var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                RequestMessage = req
            };
            challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue(
                "Bearer",
                $"realm=\"https://{host}/token\",service=\"registry\"," +
                "scope=\"repository:test:pull\""));
            return challenge;
        }

        using var httpClient = new HttpClient(CustomHandler(Handler).Object);
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse($"{host}/test"),
            Client = new Client(httpClient, httpClient, credentialProvider: null, cache: null),
        });
        var options = new BlobLocationOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                [headerName] = ["custom-value"]
            }
        };

        var uri = await repo.GetBlobLocationAsync(target, options);

        Assert.Equal(_blobLocation, uri?.ToString());
        var blobPath = $"/v2/test/blobs/{target.Digest}";
        Assert.Equal(
            [(blobPath, false, true), ("/token", false, false), (blobPath, true, true)],
            requests);
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_WithOptions_CustomHeadersAndHost tests that a header also
    /// set in Client.CustomHeaders is sent with both values, and that a Host header does not change
    /// the server that is contacted.
    /// </summary>
    [Fact]
    public async Task BlobStore_GetBlobLocationAsync_WithOptions_CustomHeadersAndHost()
    {
        var target = BlobLocationTarget();
        HttpRequestMessage? request = null;
        using var httpClient = new HttpClient(CustomHandler((req, _) =>
        {
            request = req;
            return BlobRedirect(req, target);
        }).Object);
        var client = new Client(httpClient, httpClient, credentialProvider: null, cache: null);
        client.CustomHeaders["X-Custom-Header"] = ["from-client"];
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("registry.example.com/test"),
            Client = client,
        });
        var options = new BlobLocationOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                ["X-Custom-Header"] = ["from-request"],
                ["Host"] = ["other.example.com"]
            }
        };

        await repo.GetBlobLocationAsync(target, options);

        Assert.NotNull(request);
        Assert.Equal(["from-request", "from-client"], request.Headers.GetValues("X-Custom-Header"));
        Assert.Equal("other.example.com", request.Headers.Host);
        Assert.Equal("registry.example.com", request.RequestUri?.Host);
    }

    /// <summary>
    /// BlobStore_GetBlobLocationAsync_WithOptions_Invalid tests that null options and invalid
    /// headers are rejected before a request is sent.
    /// </summary>
    [Theory]
    [InlineData(null, null, typeof(ArgumentNullException))]
    [InlineData("Content-Type", "text/plain", typeof(InvalidOperationException))]
    [InlineData("X-Custom-Header", "value\r\nX-Injected: true", typeof(FormatException))]
    public async Task BlobStore_GetBlobLocationAsync_WithOptions_Invalid(
        string? name, string? value, Type expectedException)
    {
        var target = BlobLocationTarget();
        var requestSent = false;
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient((req, _) =>
            {
                requestSent = true;
                return BlobRedirect(req, target);
            }),
            PlainHttp = true,
        });
        var options = name == null ? null : new BlobLocationOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>> { [name] = [value!] }
        };

        await Assert.ThrowsAsync(
            expectedException,
            () => repo.GetBlobLocationAsync(target, options!));

        Assert.False(requestSent);
    }

    /// <summary>
    /// BlobStore_PushAsync tests the PushAsync method of the BlobStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_PushAsync()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var gotBlob = new byte[blob.Length];
        var uuid = Guid.NewGuid().ToString();
        var existingQueryParameter = "existingParam=value";

        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Post && req.RequestUri?.AbsolutePath == $"/v2/test/blobs/uploads/")
            {
                res.StatusCode = HttpStatusCode.Accepted;
                res.Headers.Add("Location", $"/v2/test/blobs/uploads/{uuid}?{existingQueryParameter}");
                return res;
            }

            if (req.Method == HttpMethod.Put && req.RequestUri?.AbsolutePath == "/v2/test/blobs/uploads/" + uuid)
            {
                // Assert that the existing query parameter is present
                var queryParameters = HttpUtility.ParseQueryString(req.RequestUri.Query);
                Assert.Equal("value", queryParameters["existingParam"]);

                if (req.Headers.TryGetValues("Content-Type", out var contentType) &&
                    contentType.FirstOrDefault() != "application/octet-stream")
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                if (HttpUtility.ParseQueryString(req.RequestUri.Query)["digest"] != blobDesc.Digest)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                // read content into buffer
                var stream = req.Content!.ReadAsStream(cancellationToken);
                stream.ReadExactly(gotBlob);
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);
        await store.PushAsync(blobDesc, new MemoryStream(blob), cancellationToken);
        Assert.Equal(blob, gotBlob);
    }

    /// <summary>
    /// BlobStore_ExistsAsync tests the ExistsAsync method of the BlobStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_ExistsAsync()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var content = "foobar"u8.ToArray();
        var contentDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(content),
            Size = content.Length
        };
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Head)
            {
                res.StatusCode = HttpStatusCode.MethodNotAllowed;
                return res;
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                res.Content.Headers.Add("Content-Length", blobDesc.Size.ToString());
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);
        var exists = await store.ExistsAsync(blobDesc, cancellationToken);
        Assert.True(exists);
        exists = await store.ExistsAsync(contentDesc, cancellationToken);
        Assert.False(exists);
    }

    /// <summary>
    /// BlobStore_DeleteAsync tests the DeleteAsync method of the BlobStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_DeleteAsync()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var blobDeleted = false;
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Delete)
            {
                res.StatusCode = HttpStatusCode.MethodNotAllowed;
                return res;
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                blobDeleted = true;
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                res.StatusCode = HttpStatusCode.Accepted;
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);
        await store.DeleteAsync(blobDesc, cancellationToken);
        Assert.True(blobDeleted);

        var content = "foobar"u8.ToArray();
        var contentDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(content),
            Size = content.Length
        };
        await Assert.ThrowsAsync<NotFoundException>(async () => await store.DeleteAsync(contentDesc, cancellationToken));
    }

    /// <summary>
    /// BlobStore_ResolveAsync tests the ResolveAsync method of the BlobStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_ResolveAsync()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Head)
            {
                res.StatusCode = HttpStatusCode.MethodNotAllowed;
                return res;
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                res.Content.Headers.Add("Content-Length", blobDesc.Size.ToString());
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);
        var got = await store.ResolveAsync(blobDesc.Digest, cancellationToken);
        Assert.Equal(blobDesc.Digest, got.Digest);
        Assert.Equal(blobDesc.Size, got.Size);

        var fqdnRef = $"localhost:5000/test@{blobDesc.Digest}";
        got = await store.ResolveAsync(fqdnRef, cancellationToken);
        Assert.Equal(blobDesc.Digest, got.Digest);

        var content = "foobar"u8.ToArray();
        var contentDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(content),
            Size = content.Length
        };
        await Assert.ThrowsAsync<NotFoundException>(async () =>
            await store.ResolveAsync(contentDesc.Digest, cancellationToken));
    }

    /// <summary>
    /// BlobStore_ResolveAsync_WithOptions tests the ResolveAsync method with ResolveOptions.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_ResolveAsync_WithOptions()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "application/octet-stream",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var customHeaderKey = "X-Custom-Header";
        var customHeaderValue = "custom-value";
        var receivedCustomHeader = false;

        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Head)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                // Check for custom header
                if (req.Headers.TryGetValues(customHeaderKey, out var values) && values.Contains(customHeaderValue))
                {
                    receivedCustomHeader = true;
                }
                res.StatusCode = HttpStatusCode.OK;
                res.Content = new ByteArrayContent([]);
                res.Content.Headers.ContentLength = blobDesc.Size;
                res.Content.Headers.Add(_contentTypeHeader, "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);

        var options = new ResolveOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                { customHeaderKey, new[] { customHeaderValue } }
            }
        };

        var got = await store.ResolveAsync(blobDesc.Digest, options, cancellationToken);
        Assert.Equal(blobDesc.Digest, got.Digest);
        Assert.Equal(blobDesc.Size, got.Size);
        Assert.True(receivedCustomHeader, "Custom header was not received by the server");
    }

    /// <summary>
    /// BlobStore_FetchReferenceAsync tests the FetchReferenceAsync method of BlobStore
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_FetchReferenceAsync()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                res.StatusCode = HttpStatusCode.MethodNotAllowed;
                return res;
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                res.Content = new ByteArrayContent(blob);
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);

        // test with digest
        var gotDesc = await store.FetchAsync(blobDesc.Digest, cancellationToken);
        Assert.Equal(blobDesc.Digest, gotDesc.Descriptor.Digest);
        Assert.Equal(blobDesc.Size, gotDesc.Descriptor.Size);

        var buf = new byte[gotDesc.Descriptor.Size];
        await gotDesc.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);

        // test with FQDN reference
        var fqdnRef = $"localhost:5000/test@{blobDesc.Digest}";
        gotDesc = await store.FetchAsync(fqdnRef, cancellationToken);
        Assert.Equal(blobDesc.Digest, gotDesc.Descriptor.Digest);
        Assert.Equal(blobDesc.Size, gotDesc.Descriptor.Size);

        var content = "foobar"u8.ToArray();
        var contentDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(content),
            Size = content.Length
        };
        // test with other digest
        await Assert.ThrowsAsync<NotFoundException>(async () =>
            await store.FetchAsync(contentDesc.Digest, cancellationToken));
    }

    /// <summary>
    /// BlobStore_FetchReferenceAsync_WithOptions tests the FetchAsync method with FetchOptions.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_FetchReferenceAsync_WithOptions()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "application/octet-stream",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var customHeaderKey = "X-Custom-Header";
        var customHeaderValue = "custom-value";
        var receivedCustomHeader = false;

        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                // Check for custom header
                if (req.Headers.TryGetValues(customHeaderKey, out var values) && values.Contains(customHeaderValue))
                {
                    receivedCustomHeader = true;
                }
                res.StatusCode = HttpStatusCode.OK;
                res.Content = new ByteArrayContent(blob);
                res.Content.Headers.Add(_contentTypeHeader, "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);

        var options = new FetchOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                { customHeaderKey, new[] { customHeaderValue } }
            }
        };

        var data = await store.FetchAsync(blobDesc.Digest, options, cancellationToken);
        Assert.Equal(blobDesc.Digest, data.Descriptor.Digest);
        Assert.Equal(blobDesc.Size, data.Descriptor.Size);
        Assert.True(receivedCustomHeader, "Custom header was not received by the server");

        var buf = new byte[data.Descriptor.Size];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);
    }

    /// <summary>
    /// BlobStore_FetchReferenceAsync_WithOptions_ChunkedResponse tests that FetchOptions headers
    /// are propagated to the fallback HEAD request when the GET response has no Content-Length.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_FetchReferenceAsync_WithOptions_ChunkedResponse()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "application/octet-stream",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var customHeaderKey = "X-Custom-Header";
        var customHeaderValue = "custom-value";
        var receivedCustomHeaderOnGet = false;
        var receivedCustomHeaderOnHead = false;

        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                // Check for custom header on both GET and HEAD
                var hasCustomHeader = req.Headers.TryGetValues(customHeaderKey, out var values)
                    && values.Contains(customHeaderValue);

                if (req.Method == HttpMethod.Get)
                {
                    receivedCustomHeaderOnGet = hasCustomHeader;
                    res.StatusCode = HttpStatusCode.OK;
                    // Return content WITHOUT Content-Length to trigger fallback to HEAD
                    var content = new ByteArrayContent(blob);
                    content.Headers.ContentLength = null;
                    res.Content = content;
                    res.Content.Headers.Add(_contentTypeHeader, "application/octet-stream");
                    res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                    return res;
                }
                if (req.Method == HttpMethod.Head)
                {
                    receivedCustomHeaderOnHead = hasCustomHeader;
                    res.StatusCode = HttpStatusCode.OK;
                    res.Content = new ByteArrayContent([]);
                    res.Content.Headers.ContentLength = blobDesc.Size;
                    res.Content.Headers.Add(_contentTypeHeader, "application/octet-stream");
                    res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                    return res;
                }
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new BlobStore(repo);

        var options = new FetchOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                { customHeaderKey, new[] { customHeaderValue } }
            }
        };

        var data = await store.FetchAsync(blobDesc.Digest, options, cancellationToken);
        Assert.Equal(blobDesc.Digest, data.Descriptor.Digest);
        Assert.Equal(blobDesc.Size, data.Descriptor.Size);
        Assert.True(receivedCustomHeaderOnGet, "Custom header was not received on GET request");
        Assert.True(receivedCustomHeaderOnHead, "Custom header was not received on HEAD fallback request");

        var buf = new byte[data.Descriptor.Size];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);
    }

    /// <summary>
    /// BlobStore_FetchAsyncReferenceAsync_Seek tests the FetchAsync method of BlobStore with seek.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task BlobStore_FetchReferenceAsync_Seek()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var seekable = false;
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/blobs/{blobDesc.Digest}")
            {
                if (seekable)
                {
                    res.Headers.AcceptRanges.Add("bytes");
                }

                if (req.Headers.TryGetValues("Range", out IEnumerable<string>? rangeHeader))
                {
                }

                if (!seekable || rangeHeader == null || rangeHeader.FirstOrDefault() == "")
                {
                    res.StatusCode = HttpStatusCode.OK;
                    res.Content = new ByteArrayContent(blob);
                    res.Content.Headers.Add("Content-Type", "application/octet-stream");
                    res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                    return res;
                }

                var hv = req.Headers?.Range?.Ranges?.FirstOrDefault();
                var start = hv != null && hv.To.HasValue ? hv.To.Value : -1;
                if (start < 0 || start >= blobDesc.Size)
                {
                    return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
                }

                res.StatusCode = HttpStatusCode.PartialContent;
                res.Content = new ByteArrayContent(blob[(int)start..]);
                res.Content.Headers.Add("Content-Type", "application/octet-stream");
                res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                return res;
            }

            res.Content.Headers.Add("Content-Type", "application/octet-stream");
            res.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
            res.StatusCode = HttpStatusCode.NotFound;
            return res;
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        var store = new BlobStore(repo);

        // test non-seekable content

        var data = await store.FetchAsync(blobDesc.Digest, cancellationToken);

        Assert.Equal(data.Descriptor.Digest, blobDesc.Digest);
        Assert.Equal(data.Descriptor.Size, blobDesc.Size);

        var buf = new byte[data.Descriptor.Size];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob, buf);

        // test seekable content
        seekable = true;
        data = await store.FetchAsync(blobDesc.Digest, cancellationToken);
        Assert.Equal(data.Descriptor.Digest, blobDesc.Digest);
        Assert.Equal(data.Descriptor.Size, blobDesc.Size);

        data.Stream.Seek(3, SeekOrigin.Begin);
        buf = new byte[data.Descriptor.Size - 3];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(blob[3..], buf);
    }

    /// <summary>
    /// GenerateBlobDescriptor_WithVariusDockerContentDigestHeaders tests the GenerateBlobDescriptor method of BlobStore with various Docker-Content-Digest headers.
    /// </summary>
    /// <returns></returns>
    /// <exception cref="Exception"></exception>
    [Fact]
    public void GenerateBlobDescriptor_WithVariousDockerContentDigestHeaders()
    {
        var reference = new Reference("eastern.haan.com", "from25to220ce");
        var tests = GetTestIOStructMapForGetDescriptorClass();
        foreach ((string testName, TestIoStruct dcdIOStruct) in tests)
        {
            if (dcdIOStruct.IsTag)
            {
                continue;
            }
            HttpMethod[] methods = [HttpMethod.Get, HttpMethod.Head];
            foreach ((int i, HttpMethod method) in methods.Select((value, i) => (i, value)))
            {
                reference.ContentReference = dcdIOStruct.ClientSuppliedReference;
                var resp = new HttpResponseMessage();
                if (method == HttpMethod.Get)
                {
                    resp.Content = new ByteArrayContent(_theAmazingBanClan);
                    resp.Content.Headers.Add("Content-Type", ["application/vnd.docker.distribution.manifest.v2+json"]);
                    resp.Headers.Add(_dockerContentDigestHeader, [dcdIOStruct.ServerCalculatedDigest]);
                }
                if (!resp.Headers.TryGetValues(_dockerContentDigestHeader, out IEnumerable<string>? values))
                {
                    resp.Content.Headers.Add("Content-Type", ["application/vnd.docker.distribution.manifest.v2+json"]);
                    resp.Headers.Add(_dockerContentDigestHeader, [dcdIOStruct.ServerCalculatedDigest]);
                    resp.RequestMessage = new HttpRequestMessage()
                    {
                        Method = method
                    };
                }
                else
                {
                    resp.RequestMessage = new HttpRequestMessage()
                    {
                        Method = method
                    };
                }

                var d = string.Empty;
                try
                {
                    d = reference.Digest;
                }
                catch
                {
                    throw new Exception(
                        $"[Blob.{method}] {testName}; got digest from a tag reference unexpectedly");
                }

                var errExpected = new bool[] { dcdIOStruct.ErrExpectedOnGet, dcdIOStruct.ErrExpectedOnHead }[i];
                if (d.Length == 0)
                {
                    // To avoid an otherwise impossible scenario in the tested code
                    // path, we set d so that verifyContentDigest does not break.
                    d = dcdIOStruct.ServerCalculatedDigest;
                }

                var err = false;
                try
                {
                    resp.GenerateBlobDescriptor(d);
                }
                catch (Exception e)
                {
                    err = true;
                    if (!errExpected)
                    {
                        throw new Exception(
                            $"[Blob.{method}] {testName}; expected no error for request, but got err; {e.Message}");
                    }
                }

                if (errExpected && !err)
                {
                    throw new Exception($"[Blob.{method}] {testName}; expected error for request, but got none");
                }
            }
        }
    }

    /// <summary>
    /// ManifestStore_FetchAsync tests the FetchAsync method of ManifestStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_FetchAsync()
    {
        var manifest = """{"layers":[]}"""u8.ToArray();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifest),
            Size = manifest.Length
        };

        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{manifestDesc.Digest}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageManifest))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Content = new ByteArrayContent(manifest);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageManifest]);
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);
        var data = await store.FetchAsync(manifestDesc, cancellationToken);
        var buf = new byte[data.Length];
        await data.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(manifest, buf);

        var content = """{"manifests":[]}"""u8.ToArray();
        var contentDesc = new Descriptor
        {
            MediaType = MediaType.ImageIndex,
            Digest = ComputeSha256(content),
            Size = content.Length
        };
        await Assert.ThrowsAsync<NotFoundException>(async () => await store.FetchAsync(contentDesc, cancellationToken));
    }

    [Fact]
    public async Task ManifestStore_FetchAsync_ManifestUnknown()
    {
        static HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageManifest))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
            res.Content = new StringContent("""{"errors":[{"code":"UNAUTHORIZED","message":"authentication required","detail":[{"Type":"repository","Class":"","Name":"repo","Action":"pull"}]}]}""");
            return res;
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);
        try
        {
            var data = await store.FetchAsync("hello", cancellationToken);
            Assert.Fail();
        }
        catch (ResponseException e)
        {
            Assert.Equal("UNAUTHORIZED", e.Errors?[0].Code);
        }
    }

    /// <summary>
    /// ManifestStore_PushAsync tests the PushAsync method of ManifestStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_PushAsync()
    {
        var (_, manifestBytes) = RandomManifest();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifestBytes),
            Size = manifestBytes.Length
        };
        byte[]? gotManifest = null;

        async Task<HttpResponseMessage> MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Put && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{manifestDesc.Digest}")
            {
                if (req.Headers.TryGetValues("Content-Type", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageManifest))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                if (req.Content?.Headers?.ContentLength != null)
                {
                    var buf = new byte[req.Content.Headers.ContentLength.Value];
                    (await req.Content.ReadAsByteArrayAsync(cancellationToken)).CopyTo(buf, 0);
                    gotManifest = buf;
                }
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }
            else
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);
        await store.PushAsync(manifestDesc, new MemoryStream(manifestBytes), cancellationToken);
        Assert.Equal(manifestBytes, gotManifest);
    }

    /// <summary>
    /// ManifestStore_ExistAsync tests the ExistAsync method of ManifestStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_ExistAsync()
    {
        var manifest = """{"layers":[]}"""u8.ToArray();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifest),
            Size = manifest.Length
        };
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Head)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{manifestDesc.Digest}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageManifest))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageManifest]);
                res.Content.Headers.Add("Content-Length", [manifest.Length.ToString()]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);
        var exist = await store.ExistsAsync(manifestDesc, cancellationToken);
        Assert.True(exist);

        var content = """{"manifests":[]}"""u8.ToArray();
        var contentDesc = new Descriptor
        {
            MediaType = MediaType.ImageIndex,
            Digest = ComputeSha256(content),
            Size = content.Length
        };
        exist = await store.ExistsAsync(contentDesc, cancellationToken);
        Assert.False(exist);
    }

    /// <summary>
    /// ManifestStore_DeleteAsync tests the DeleteAsync method of ManifestStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_DeleteAsync()
    {
        var (_, manifestBytes) = RandomManifest();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifestBytes),
            Size = manifestBytes.Length
        };
        var manifestDeleted = false;
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Delete && req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.Method == HttpMethod.Delete && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{manifestDesc.Digest}")
            {
                manifestDeleted = true;
                res.StatusCode = HttpStatusCode.Accepted;
                return res;
            }
            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{manifestDesc.Digest}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageManifest))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Content = new ByteArrayContent(manifestBytes);
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageManifest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);
        await store.DeleteAsync(manifestDesc, cancellationToken);
        Assert.True(manifestDeleted);

        var content = """{"manifests":[]}"""u8.ToArray();
        var contentDesc = new Descriptor
        {
            MediaType = MediaType.ImageIndex,
            Digest = ComputeSha256(content),
            Size = content.Length
        };
        await Assert.ThrowsAsync<NotFoundException>(async () => await store.DeleteAsync(contentDesc, cancellationToken));
    }

    /// <summary>
    /// ManifestStore_ResolveAsync tests the ResolveAsync method of ManifestStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_ResolveAsync()
    {
        var manifest = """{"layers":[]}"""u8.ToArray();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifest),
            Size = manifest.Length
        };
        var reference = "foobar";
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Head)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{manifestDesc.Digest}" || req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{reference}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageManifest))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageManifest]);
                res.Content.Headers.Add("Content-Length", [manifest.Length.ToString()]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);
        var got = await store.ResolveAsync(manifestDesc.Digest, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, got));
        got = await store.ResolveAsync(reference, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, got));

        var tagDigestRef = "whatever" + "@" + manifestDesc.Digest;
        got = await store.ResolveAsync(tagDigestRef, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, got));

        var fqdnRef = "localhost:5000/test" + ":" + tagDigestRef;
        got = await store.ResolveAsync(fqdnRef, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, got));

        var content = """{"manifests":[]}"""u8.ToArray();
        var contentDesc = new Descriptor
        {
            MediaType = MediaType.ImageIndex,
            Digest = ComputeSha256(content),
            Size = content.Length
        };

        await Assert.ThrowsAsync<NotFoundException>(async () => await store.ResolveAsync(contentDesc.Digest, cancellationToken));

    }

    /// <summary>
    /// ManifestStore_ResolveAsync_WithOptions tests the ResolveAsync method with ResolveOptions.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_ResolveAsync_WithOptions()
    {
        var manifest = """{"layers":[]}"""u8.ToArray();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifest),
            Size = manifest.Length
        };
        var reference = "foobar";
        var customHeaderKey = "X-Custom-Header";
        var customHeaderValue = "custom-value";
        var receivedCustomHeader = false;

        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Head)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{reference}")
            {
                // Check for custom header
                if (req.Headers.TryGetValues(customHeaderKey, out var values) && values.Contains(customHeaderValue))
                {
                    receivedCustomHeader = true;
                }
                res.StatusCode = HttpStatusCode.OK;
                res.Content = new ByteArrayContent([]);
                res.Content.Headers.ContentLength = manifestDesc.Size;
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.Content.Headers.Add(_contentTypeHeader, [MediaType.ImageManifest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);

        var options = new ResolveOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                { customHeaderKey, new[] { customHeaderValue } }
            }
        };

        var got = await store.ResolveAsync(reference, options, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, got));
        Assert.True(receivedCustomHeader, "Custom header was not received by the server");
    }

    /// <summary>
    /// ManifestStore_FetchReferenceAsync tests the FetchReferenceAsync method of ManifestStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_FetchReferenceAsync()
    {
        var manifest = """{"layers":[]}"""u8.ToArray();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifest),
            Size = manifest.Length
        };
        var reference = "foobar";
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{manifestDesc.Digest}" || req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{reference}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageManifest))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Content = new ByteArrayContent(manifest);
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageManifest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);

        // test with tag
        var data = await store.FetchAsync(reference, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, data.Descriptor));
        var buf = new byte[manifest.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(manifest, buf);

        // test with other tag
        var randomRef = "whatever";
        await Assert.ThrowsAsync<NotFoundException>(async () => await store.FetchAsync(randomRef, cancellationToken));

        // test with digest
        data = await store.FetchAsync(manifestDesc.Digest, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, data.Descriptor));

        buf = new byte[manifest.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(manifest, buf);

        // test with tag@digest
        var tagDigestRef = randomRef + "@" + manifestDesc.Digest;
        data = await store.FetchAsync(tagDigestRef, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, data.Descriptor));
        buf = new byte[manifest.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(manifest, buf);

        // test with FQDN
        var fqdnRef = "localhost:5000/test" + ":" + tagDigestRef;
        data = await store.FetchAsync(fqdnRef, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, data.Descriptor));
        buf = new byte[manifest.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(manifest, buf);
    }

    /// <summary>
    /// ManifestStore_FetchReferenceAsync_WithOptions tests the FetchAsync method with FetchOptions.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_FetchReferenceAsync_WithOptions()
    {
        var manifest = """{"layers":[]}"""u8.ToArray();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifest),
            Size = manifest.Length
        };
        var reference = "foobar";
        var customHeaderKey = "X-Custom-Header";
        var customHeaderValue = "custom-value";
        var receivedCustomHeader = false;

        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{reference}")
            {
                // Check for custom header
                if (req.Headers.TryGetValues(customHeaderKey, out var values) && values.Contains(customHeaderValue))
                {
                    receivedCustomHeader = true;
                }
                res.Content = new ByteArrayContent(manifest);
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.Content.Headers.Add(_contentTypeHeader, [MediaType.ImageManifest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);

        var options = new FetchOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                { customHeaderKey, new[] { customHeaderValue } }
            }
        };

        var data = await store.FetchAsync(reference, options, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, data.Descriptor));
        Assert.True(receivedCustomHeader, "Custom header was not received by the server");

        var buf = new byte[manifest.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(manifest, buf);
    }

    /// <summary>
    /// ManifestStore_FetchReferenceAsync_WithOptions_ChunkedResponse tests that FetchOptions headers
    /// are propagated to the fallback HEAD request when the GET response has no Content-Length.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_FetchReferenceAsync_WithOptions_ChunkedResponse()
    {
        var manifest = """{"layers":[]}"""u8.ToArray();
        var manifestDesc = new Descriptor
        {
            MediaType = MediaType.ImageManifest,
            Digest = ComputeSha256(manifest),
            Size = manifest.Length
        };
        var reference = "foobar";
        var customHeaderKey = "X-Custom-Header";
        var customHeaderValue = "custom-value";
        var receivedCustomHeaderOnGet = false;
        var receivedCustomHeaderOnHead = false;

        HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            // Check for custom header on both GET and HEAD
            var hasCustomHeader = req.Headers.TryGetValues(customHeaderKey, out var values)
                && values.Contains(customHeaderValue);

            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{reference}")
            {
                receivedCustomHeaderOnGet = hasCustomHeader;
                // Return content WITHOUT Content-Length to trigger fallback to HEAD
                var content = new ByteArrayContent(manifest);
                content.Headers.ContentLength = null;
                res.Content = content;
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.Content.Headers.Add(_contentTypeHeader, [MediaType.ImageManifest]);
                return res;
            }
            if (req.Method == HttpMethod.Head && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{reference}")
            {
                receivedCustomHeaderOnHead = hasCustomHeader;
                res.StatusCode = HttpStatusCode.OK;
                res.Content = new ByteArrayContent([]);
                res.Content.Headers.ContentLength = manifestDesc.Size;
                res.Headers.Add(_dockerContentDigestHeader, [manifestDesc.Digest]);
                res.Content.Headers.Add(_contentTypeHeader, [MediaType.ImageManifest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);

        var options = new FetchOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                { customHeaderKey, new[] { customHeaderValue } }
            }
        };

        var data = await store.FetchAsync(reference, options, cancellationToken);
        Assert.True(AreDescriptorsEqual(manifestDesc, data.Descriptor));
        Assert.True(receivedCustomHeaderOnGet, "Custom header was not received on GET request");
        Assert.True(receivedCustomHeaderOnHead, "Custom header was not received on HEAD fallback request");

        var buf = new byte[manifest.Length];
        await data.Stream.ReadExactlyAsync(buf, cancellationToken);
        Assert.Equal(manifest, buf);
    }

    /// <summary>
    /// ManifestStore_TagAsync tests the TagAsync method of ManifestStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_TagAsync()
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor
        {
            MediaType = "test",
            Digest = ComputeSha256(blob),
            Size = blob.Length
        };
        var index = """{"manifests":[]}"""u8.ToArray();
        var indexDesc = new Descriptor
        {
            MediaType = MediaType.ImageIndex,
            Digest = ComputeSha256(index),
            Size = index.Length
        };
        var gotIndex = new byte[index.Length];
        var reference = "foobar";

        async Task<HttpResponseMessage> MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{blobDesc.Digest}")
            {
                res.StatusCode = HttpStatusCode.NotFound;
                return res;
            }
            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{indexDesc.Digest}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(indexDesc.MediaType))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Content = new ByteArrayContent(index);
                res.Headers.Add(_dockerContentDigestHeader, [indexDesc.Digest]);
                res.Content.Headers.Add("Content-Type", [indexDesc.MediaType]);
                return res;
            }
            if (req.Method == HttpMethod.Put && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{reference}" || req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{indexDesc.Digest}")
            {
                if (req.Headers.TryGetValues("Content-Type", out IEnumerable<string>? values) && !values.Contains(indexDesc.MediaType))
                {
                    res.StatusCode = HttpStatusCode.BadRequest;
                    return res;
                }
                if (req.Content?.Headers?.ContentLength != null)
                {
                    var buf = new byte[req.Content.Headers.ContentLength.Value];
                    (await req.Content.ReadAsByteArrayAsync(cancellationToken)).CopyTo(buf, 0);
                    gotIndex = buf;
                }

                res.Headers.Add(_dockerContentDigestHeader, [indexDesc.Digest]);
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }

            res.StatusCode = HttpStatusCode.Forbidden;
            return res;
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);

        await Assert.ThrowsAnyAsync<Exception>(async () => await store.TagAsync(blobDesc, reference, cancellationToken));

        await store.TagAsync(indexDesc, reference, cancellationToken);
        Assert.Equal(index, gotIndex);

        gotIndex = null;
        await store.TagAsync(indexDesc, indexDesc.Digest, cancellationToken);
        Assert.Equal(index, gotIndex);
    }

    /// <summary>
    /// ManifestStore_PushReferenceAsync tests the PushReferenceAsync of ManifestStore.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task ManifestStore_PushReferenceAsync()
    {
        var index = RandomIndex();
        var indexBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(index));
        var indexDesc = new Descriptor
        {
            MediaType = MediaType.ImageIndex,
            Digest = ComputeSha256(indexBytes),
            Size = indexBytes.Length
        };
        var gotIndex = new byte[indexBytes.Length];
        var reference = "foobar";

        async Task<HttpResponseMessage> MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };

            if (req.Method == HttpMethod.Put && req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{reference}")
            {
                if (req.Headers.TryGetValues("Content-Type", out IEnumerable<string>? values) && !values.Contains(indexDesc.MediaType))
                {
                    res.StatusCode = HttpStatusCode.BadRequest;
                    return res;
                }

                if (req.Content?.Headers?.ContentLength != null)
                {
                    var buf = new byte[req.Content.Headers.ContentLength.Value];
                    (await req.Content.ReadAsByteArrayAsync(cancellationToken)).CopyTo(buf, 0);
                    gotIndex = buf;
                }

                res.Headers.Add(_dockerContentDigestHeader, [indexDesc.Digest]);
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }
            res.StatusCode = HttpStatusCode.Forbidden;
            return res;
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        var store = new ManifestStore(repo);
        await store.PushAsync(indexDesc, new MemoryStream(indexBytes), reference, cancellationToken);
        Assert.Equal(indexBytes, gotIndex);
    }

    /// <summary>
    /// This test tries copying artifacts from the remote target to the memory target
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task CopyFromRepositoryToMemory()
    {
        var exampleManifest = @"hello world"u8.ToArray();

        var exampleManifestDescriptor = new Descriptor
        {
            MediaType = MediaType.Descriptor,
            Digest = ComputeSha256(exampleManifest),
            Size = exampleManifest.Length
        };
        var exampleUploadUUid = new Guid().ToString();
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            var path = req.RequestUri != null ? req.RequestUri.AbsolutePath : string.Empty;
            var method = req.Method;
            if (path.Contains("/blobs/uploads/") && method == HttpMethod.Post)
            {
                res.StatusCode = HttpStatusCode.Accepted;
                res.Headers.Location = new Uri($"{path}/{exampleUploadUUid}");
                res.Headers.Add("Content-Type", MediaType.ImageManifest);
                return res;
            }
            if (path.Contains("/blobs/uploads/" + exampleUploadUUid) && method == HttpMethod.Get)
            {
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }

            if (path.Contains("/manifests/latest") && method == HttpMethod.Put)
            {
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }

            if (path.Contains("/manifests/latest"))
            {
                if (method == HttpMethod.Get)
                {
                    res.Content = new ByteArrayContent(exampleManifest);
                    res.Content.Headers.Add("Content-Type", MediaType.Descriptor);
                    res.Headers.Add(_dockerContentDigestHeader, exampleManifestDescriptor.Digest);
                    res.Content.Headers.Add("Content-Length", exampleManifest.Length.ToString());
                    return res;
                }
                res.Content.Headers.Add("Content-Type", MediaType.Descriptor);
                res.Headers.Add(_dockerContentDigestHeader, exampleManifestDescriptor.Digest);
                res.Content.Headers.Add("Content-Length", exampleManifest.Length.ToString());
                return res;
            }

            if (path.Contains("/blobs/") && (method == HttpMethod.Get || method == HttpMethod.Head))
            {
                var arr = path.Split("/");
                var digest = arr[^1];

                if (digest == exampleManifestDescriptor.Digest)
                {
                    byte[] content = exampleManifest;
                    res.Content = new ByteArrayContent(content);
                    res.Content.Headers.Add("Content-Type", exampleManifestDescriptor.MediaType);
                    res.Content.Headers.Add("Content-Length", content.Length.ToString());
                }

                res.Headers.Add(_dockerContentDigestHeader, digest);

                return res;
            }

            if (path.Contains("/manifests/") && method == HttpMethod.Put)
            {
                res.StatusCode = HttpStatusCode.Created;
                return res;
            }

            return res;
        }

        var reg = new Oras.Registry.Remote.Registry(new RepositoryOptions()
        {
            Reference = new Reference("localhost:5000"),
            Client = CustomClient(MockHandlerMockHandler),
        });
        var src = await reg.GetRepositoryAsync("source", CancellationToken.None);

        var dst = new MemoryStore();
        var tagName = "latest";
        var desc = await src.CopyAsync(tagName, dst, tagName, CancellationToken.None);
    }

    [Fact]
    public async Task ManifestStore_generateDescriptorWithVariousDockerContentDigestHeaders()
    {
        var reference = new Reference("eastern.haan.com", "from25to220ce");
        var tests = GetTestIOStructMapForGetDescriptorClass();
        foreach ((string testName, TestIoStruct dcdIOStruct) in tests)
        {
            var repo = new Repository(reference.Repository + "/" + reference.Repository, new PlainClient(new HttpClient()));
            HttpMethod[] methods = [HttpMethod.Get, HttpMethod.Head];
            var s = new ManifestStore(repo);
            foreach ((int i, HttpMethod method) in methods.Select((value, i) => (i, value)))
            {
                reference.ContentReference = dcdIOStruct.ClientSuppliedReference;
                var resp = new HttpResponseMessage();
                if (method == HttpMethod.Get)
                {
                    resp.Content = new ByteArrayContent(_theAmazingBanClan);
                    resp.Content.Headers.Add("Content-Type", ["application/vnd.docker.distribution.manifest.v2+json"]);
                    resp.Headers.Add(_dockerContentDigestHeader, [dcdIOStruct.ServerCalculatedDigest]);
                }
                else
                {
                    resp.Content.Headers.Add("Content-Type", ["application/vnd.docker.distribution.manifest.v2+json"]);
                    resp.Headers.Add(_dockerContentDigestHeader, [dcdIOStruct.ServerCalculatedDigest]);
                }
                resp.RequestMessage = new HttpRequestMessage()
                {
                    Method = method
                };

                var errExpected = new bool[] { dcdIOStruct.ErrExpectedOnGet, dcdIOStruct.ErrExpectedOnHead }[i];

                var err = false;
                try
                {
                    await resp.GenerateDescriptorAsync(reference, repo.Options.MaxMetadataBytes, CancellationToken.None);
                }
                catch (Exception e)
                {
                    err = true;
                    if (!errExpected)
                    {
                        throw new Exception(
                            $"[Manifest.{method}] {testName}; expected no error for request, but got err; {e.Message}");
                    }
                }
                if (errExpected && !err)
                {
                    throw new Exception($"[Manifest.{method}] {testName}; expected error for request, but got none");
                }
            }
        }
    }

    [Fact]
    public void Repository_ParseReference_MismatchedRepository_UsesRepositoryPathInMessage()
    {
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(static (req, cancellationToken) => new HttpResponseMessage()
            {
                RequestMessage = req
            }),
            PlainHttp = true,
        });

        var exception = Assert.Throws<InvalidReferenceException>(
            () => repo.ParseReference("localhost:5000/other:latest"));

        Assert.Equal(
            "Mismatch between received localhost:5000/other and expected localhost:5000/test",
            exception.Message);
    }

    [Theory]
    [InlineData(
        "localhost:5000/test:-invalid@" +
        "sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b")]
    [InlineData(
        "other.registry.io/other:-invalid@" +
        "sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b")]
    [InlineData("localhost:5000/test@sha256:zz$")]
    public void Repository_ParseReference_MalformedFullDigestReference_Throws(string reference)
    {
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(static (req, cancellationToken) => new HttpResponseMessage()
            {
                RequestMessage = req
            }),
            PlainHttp = true,
        });

        Assert.Throws<InvalidReferenceException>(() => repo.ParseReference(reference));
    }

    [Fact]
    public void Repository_ParseReference_EmptyTagWithDigest_Succeeds()
    {
        const string digest =
            "sha256:6c3c624b58dbbcd3c0dd82b4c53f04194d1247c6eebdaab7c610cf7d66709b3b";
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(static (req, cancellationToken) => new HttpResponseMessage()
            {
                RequestMessage = req
            }),
            PlainHttp = true,
        });

        var parsed = repo.ParseReference($"localhost:5000/test:@{digest}");
        Assert.Equal("localhost:5000", parsed.Registry);
        Assert.Equal("test", parsed.Repository);
        Assert.Equal(digest, parsed.Digest);
    }

    [Fact]
    public void Repository_ParseReference_MixedCaseMatchingRegistry_Succeeds()
    {
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(static (req, cancellationToken) => new HttpResponseMessage()
            {
                RequestMessage = req
            }),
            PlainHttp = true,
        });

        var parsed = repo.ParseReference("LOCALHOST:5000/test:latest");
        Assert.Equal("localhost:5000", parsed.Registry);
        Assert.Equal("test", parsed.Repository);
        Assert.Equal("latest", parsed.Tag);
    }

    /// <summary>
    /// Verifies that after GenerateDescriptorAsync computes the digest
    /// from the response body (when Docker-Content-Digest header is
    /// absent), the response content remains readable. This is a
    /// regression test for the stream consumption bug where
    /// CalculateDigestFromResponseAsync consumed the stream without
    /// replacing response.Content.
    /// </summary>
    [Fact]
    public async Task GenerateDescriptorAsync_GetWithoutDigestHeader_ContentRemainsReadable()
    {
        // Arrange: simulate a GET response without Docker-Content-Digest
        var content = _theAmazingBanClan;
        var expectedDigest = $"sha256:{_theAmazingBanDigest}";
        var reference = new Reference("eastern.haan.com", "from25to220ce")
        {
            ContentReference = "latest"
        };

        using var requestMessage = new HttpRequestMessage
        {
            Method = HttpMethod.Get
        };
        using var resp = new HttpResponseMessage
        {
            Content = new ByteArrayContent(content),
            RequestMessage = requestMessage
        };
        resp.Content.Headers.Add(
            "Content-Type",
            "application/vnd.oci.image.index.v1+json");
        // Deliberately omit Docker-Content-Digest to force
        // CalculateDigestFromResponseAsync path

        var repo = new Repository(
            "eastern.haan.com/from25to220ce",
            new PlainClient(new HttpClient()));

        // Act: GenerateDescriptorAsync should read body for digest
        var desc = await resp.GenerateDescriptorAsync(
            reference,
            repo.Options.MaxMetadataBytes,
            CancellationToken.None);

        // Assert: descriptor is correct
        Assert.Equal(expectedDigest, desc.Digest);
        Assert.Equal(content.Length, desc.Size);

        // Assert: response content is still readable after digest
        // calculation (this is the regression check)
        using var stream = await resp.Content
            .ReadAsStreamAsync(CancellationToken.None);
        var buffer = new byte[content.Length];
        await stream.ReadExactlyAsync(buffer, CancellationToken.None);
        Assert.Equal(content, buffer);
    }

    [Fact]
    public async Task GenerateDescriptorAsync_CanceledToken_ThrowsOperationCanceledException()
    {
        var reference = new Reference("eastern.haan.com", "from25to220ce")
        {
            ContentReference = "latest"
        };

        using var requestMessage = new HttpRequestMessage()
        {
            Method = HttpMethod.Get
        };
        using var response = new HttpResponseMessage()
        {
            Content = new ByteArrayContent(_theAmazingBanClan),
            RequestMessage = requestMessage
        };
        response.Content.Headers.Add(
            "Content-Type",
            "application/vnd.oci.image.index.v1+json");

        using var cancellationTokenSource = new CancellationTokenSource();
        await cancellationTokenSource.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => response.GenerateDescriptorAsync(
                reference,
                OciLimits.MaxManifestBytes,
                cancellationTokenSource.Token));
    }

    /// <summary>
    /// Repository_MountAsync tests the MountAsync method of the Repository
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_MountAsync()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var gotMount = 0;
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var resp = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/v2/test2/blobs/uploads/")
            {
                var queries = HttpUtility.ParseQueryString(req.RequestUri.Query);
                if (queries["mount"] != blobDesc.Digest)
                {
                    resp.StatusCode = HttpStatusCode.InternalServerError;
                    return resp;
                }
                if (queries["from"] != "test")
                {
                    resp.StatusCode = HttpStatusCode.InternalServerError;
                    return resp;
                }
                gotMount++;
                resp.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                resp.StatusCode = HttpStatusCode.Created;
                return resp;
            }
            resp.StatusCode = HttpStatusCode.InternalServerError;
            return resp;
        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test2"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        await repo.MountAsync(blobDesc, "test", null, cancellationToken);
        Assert.Equal(1, gotMount);
    }

    [Theory]
    [InlineData("MyTeam/app")]
    [InlineData("other.registry.io:5000/app")]
    public async Task Repository_MountAsync_ForeignRegistrySource_ThrowsWithoutSendingRequestAsync(
        string fromRepository)
    {
        var blob = "hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        var requestCount = 0;
        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test2"),
            Client = CustomClient((req, _) =>
            {
                requestCount++;
                return new HttpResponseMessage(HttpStatusCode.InternalServerError) { RequestMessage = req };
            }),
            PlainHttp = true,
        });

        await Assert.ThrowsAsync<InvalidReferenceException>(
            () => repo.MountAsync(blobDesc, fromRepository, null));
        Assert.Equal(0, requestCount);
    }

    /// <summary>
    /// Repository_MountAsync_Fallback tests the MountAsync method of the Repository when the server doesn't support mount query parameters.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_MountAsync_Fallback()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        string sequence = "";
        byte[] gotBlob = [];
        var uuid = "4fd53bc9-565d-4527-ab80-3e051ac4880c";
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var resp = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/v2/test2/blobs/uploads/")
            {
                resp.Headers.Location = new Uri("/v2/test2/blobs/uploads/" + uuid, UriKind.Relative);
                resp.StatusCode = HttpStatusCode.Accepted;
                sequence += "post ";
                return resp;
            }
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/v2/test/blobs/" + blobDesc.Digest)
            {
                resp.Content.Headers.Add("Content-Type", "application/octet-stream");
                resp.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                resp.Content = new ByteArrayContent(blob);
                resp.StatusCode = HttpStatusCode.OK;
                sequence += "get ";
                return resp;
            }
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath == "/v2/test2/blobs/uploads/" + uuid)
            {
                if (req.Content?.Headers.GetValues("Content-Type").FirstOrDefault() != "application/octet-stream")
                {
                    resp.StatusCode = HttpStatusCode.BadRequest;
                    return resp;
                }
                if (HttpUtility.ParseQueryString(req.RequestUri.Query)["digest"] != blobDesc.Digest)
                {
                    resp.StatusCode = HttpStatusCode.BadRequest;
                    return resp;
                }
                gotBlob = req.Content!.ReadAsByteArrayAsync(cancellationToken).Result;
                resp.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                resp.StatusCode = HttpStatusCode.Created;
                sequence += "put ";
                return resp;
            }
            resp.StatusCode = HttpStatusCode.Forbidden;
            return resp;
        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test2"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        // getContent is null
        sequence = "";
        await repo.MountAsync(blobDesc, "localhost:5000/test", null, cancellationToken);
        Assert.Equal(blob, gotBlob);
        Assert.Equal("post get put ", sequence);

        // getContent is non-null
        sequence = "";
        await repo.MountAsync(blobDesc, "localhost:5000/test", _ => Task.FromResult<Stream>(new MemoryStream(blob)), cancellationToken);
        Assert.Equal(blob, gotBlob);
        Assert.Equal("post put ", sequence);
    }

    /// <summary>
    /// Repository_MountAsync_Error tests the error handling of the MountAsync method of the Repository.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_MountAsync_Error()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        static HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var resp = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/v2/test/blobs/uploads/")
            {
                resp.StatusCode = HttpStatusCode.BadRequest;
                resp.Content = new StringContent(@"{ ""errors"": [ { ""code"": ""NAME_UNKNOWN"", ""message"": ""some error"" } ] }");
                return resp;
            }
            resp.StatusCode = HttpStatusCode.InternalServerError;
            return resp;
        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        var ex = await Assert.ThrowsAsync<ResponseException>(async () =>
        {
            await repo.MountAsync(blobDesc, "foo", null, cancellationToken);
        });

        Assert.NotNull(ex.Errors);
        Assert.Single(ex.Errors);
        Assert.Equal("NAME_UNKNOWN", ex.Errors[0].Code);
        Assert.Equal("some error", ex.Errors[0].Message);
    }

    /// <summary>
    /// Repository_MountAsync_Fallback_GetContent tests the case where the server doesn't recognize mount query parameters,
    /// falling back to the regular push flow, using the getContent function parameter.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_MountAsync_Fallback_GetContent()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        string sequence = "";
        byte[] gotBlob = [];
        var uuid = "4fd53bc9-565d-4527-ab80-3e051ac4880c";
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var resp = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/v2/test2/blobs/uploads/")
            {
                resp.Headers.Location = new Uri("/v2/test2/blobs/uploads/" + uuid, UriKind.Relative);
                resp.StatusCode = HttpStatusCode.Accepted;
                sequence += "post ";
                return resp;
            }
            if (req.Method == HttpMethod.Put && req.RequestUri!.AbsolutePath == "/v2/test2/blobs/uploads/" + uuid)
            {
                if (req.Content?.Headers.GetValues("Content-Type").FirstOrDefault() != "application/octet-stream")
                {
                    resp.StatusCode = HttpStatusCode.BadRequest;
                    return resp;
                }
                if (HttpUtility.ParseQueryString(req.RequestUri.Query)["digest"] != blobDesc.Digest)
                {
                    resp.StatusCode = HttpStatusCode.BadRequest;
                    return resp;
                }
                gotBlob = req.Content!.ReadAsByteArrayAsync(cancellationToken).Result;
                resp.Headers.Add(_dockerContentDigestHeader, blobDesc.Digest);
                resp.StatusCode = HttpStatusCode.Created;
                sequence += "put ";
                return resp;
            }
            resp.StatusCode = HttpStatusCode.Forbidden;
            return resp;
        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test2"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        await repo.MountAsync(blobDesc, "test", _ => Task.FromResult<Stream>(new MemoryStream(blob)), cancellationToken);

        // Assert that the blob was pushed correctly
        Assert.Equal(blob, gotBlob);
        // Assert that the request sequence matches the expected behavior
        Assert.Equal("post put ", sequence);
    }

    /// <summary>
    /// Repository_MountAsync_Fallback_GetContentError tests the case where the server doesn't recognize mount query parameters,
    /// falling back to the regular push flow, but the caller wants to avoid the pull/push pattern, so an error is returned from getContent.
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task Repository_MountAsync_Fallback_GetContentError()
    {
        var blob = @"hello world"u8.ToArray();
        var blobDesc = new Descriptor()
        {
            Digest = ComputeSha256(blob),
            MediaType = "test",
            Size = (uint)blob.Length
        };
        string sequence = "";
        var uuid = "4fd53bc9-565d-4527-ab80-3e051ac4880c";
        HttpResponseMessage MockHandlerMockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var resp = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/v2/test2/blobs/uploads/")
            {
                resp.Headers.Location = new Uri("/v2/test2/blobs/uploads/" + uuid, UriKind.Relative);
                resp.StatusCode = HttpStatusCode.Accepted;
                sequence += "post ";
                return resp;
            }
            resp.StatusCode = HttpStatusCode.Forbidden;
            return resp;
        }

        IRepository repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test2"),
            Client = CustomClient(MockHandlerMockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        var testErr = new Exception("test error");
        var ex = await Assert.ThrowsAsync<Exception>(async () =>
        {
            await repo.MountAsync(blobDesc, "test", _ => throw testErr, cancellationToken);
        });

        Assert.Equal(testErr, ex);
        Assert.Equal("post ", sequence);
    }

    [Fact]
    public void SetReferrersState_ShouldSet_WhenInitiallyUnknown()
    {
        var repo = new Repository("localhost:5000/test2");
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        repo.ReferrersState = Referrers.ReferrersState.Supported;
        Assert.Equal(Referrers.ReferrersState.Supported, repo.ReferrersState);
    }

    [Fact]
    public void SetReferrersState_ShouldThrowException_WhenChangingAfterSet()
    {
        var repo = new Repository("localhost:5000/test2");
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        repo.ReferrersState = Referrers.ReferrersState.Supported;
        Assert.Equal(Referrers.ReferrersState.Supported, repo.ReferrersState);

        var exception = Assert.Throws<ReferrersStateAlreadySetException>(() =>
            repo.ReferrersState = Referrers.ReferrersState.NotSupported
        );

        Assert.Equal("current referrers state: Supported, latest referrers state: NotSupported", exception.Message);
    }

    [Fact]
    public void SetReferrersState_ShouldNotThrowException_WhenSettingSameValue()
    {
        var repo = new Repository("localhost:5000/test2");
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        repo.ReferrersState = Referrers.ReferrersState.Supported;
        Assert.Equal(Referrers.ReferrersState.Supported, repo.ReferrersState);

        var exception = Record.Exception(() => repo.ReferrersState = Referrers.ReferrersState.Supported);
        Assert.Null(exception);
    }

    [Fact]
    public async Task Repository_ReferrersByTagSchema_Successfully()
    {
        var referrersList = new List<Descriptor>
        {
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/example"),
        };
        var expectedIndex = RandomIndex(referrersList);
        var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);
        var expectedIndexDesc = new Descriptor()
        {
            Digest = ComputeSha256(expectedIndexBytes),
            MediaType = MediaType.ImageIndex,
        };

        var desc = RandomDescriptor();
        var referrersTag = Referrers.BuildReferrersTag(desc);
        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{referrersTag}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [expectedIndexDesc.Digest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        // no artifact type filtering
        var cancellationToken = new CancellationToken();
        var returnedReferrers1 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByTagSchema(desc, cancellationToken))
        {
            returnedReferrers1.Add(referrer);
        }
        Assert.Equivalent(expectedIndex.Manifests, returnedReferrers1);

        // filter out referrers with artifact type doc/example
        var artifactType2 = "doc/example";
        var returnedReferrers2 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByTagSchema(desc, artifactType2, cancellationToken))
        {
            returnedReferrers2.Add(referrer);
        }
        Assert.True(returnedReferrers2.All(referrer => referrer.ArtifactType == artifactType2));
        Assert.Equal(3, returnedReferrers2.Count);

        // filter out non-existent referrers with artifact type non/non
        var artifactType3 = "non/non";
        var returnedReferrers3 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByTagSchema(desc, artifactType3, cancellationToken))
        {
            returnedReferrers3.Add(referrer);
        }
        Assert.Empty(returnedReferrers3);
    }

    [Fact]
    public async Task Repository_ReferrersByTagSchema_ReferrersNotFound()
    {
        var desc = RandomDescriptor();
        static HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        var returnedReferrers1 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByTagSchema(desc, cancellationToken))
        {
            returnedReferrers1.Add(referrer);
        }
        Assert.Empty(returnedReferrers1);
    }

    [Fact]
    public async Task Repository_ReferrersByApi_SinglePageWithoutFilter_Successfully()
    {
        var expectedReferrersList = new List<Descriptor>
        {
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/example"),
        };
        var expectedIndex = RandomIndex(expectedReferrersList);
        var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);

        var desc = RandomDescriptor();
        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/referrers/{desc.Digest}")
            {
                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [desc.Digest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        // no artifact type specified
        var cancellationToken = new CancellationToken();
        var returnedReferrers1 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByApi(desc, cancellationToken))
        {
            returnedReferrers1.Add(referrer);
        }
        Assert.Equivalent(expectedReferrersList, returnedReferrers1);
    }

    [Fact]
    public async Task Repository_ReferrersByApi_NullManifests_ReturnsEmpty()
    {
        // Some non-conformant registries return `"manifests": null` instead of `[]`
        // for a subject with no referrers. FetchReferrersByApi must tolerate this and
        // yield an empty sequence rather than throwing a NullReferenceException.
        var nullManifestsIndex = """
            {
                "schemaVersion": 2,
                "mediaType": "application/vnd.oci.image.index.v1+json",
                "manifests": null
            }
            """;
        var indexBytes = Encoding.UTF8.GetBytes(nullManifestsIndex);

        var desc = RandomDescriptor();
        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/referrers/{desc.Digest}")
            {
                res.Content = new ByteArrayContent(indexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [desc.Digest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();

        // no artifact type specified
        var returnedReferrers = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByApi(desc, cancellationToken))
        {
            returnedReferrers.Add(referrer);
        }
        Assert.Empty(returnedReferrers);

        // with a client-side artifact type filter, exercising the FilterReferrers path
        var filteredReferrers = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByApi(desc, "doc/example", cancellationToken))
        {
            filteredReferrers.Add(referrer);
        }
        Assert.Empty(filteredReferrers);
    }

    [Fact]
    public async Task Repository_ReferrersByApi_SinglePageWithServerSideFilter_Successfully()
    {
        var expectedReferrersList = new List<Descriptor>
        {
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/example"),
        };
        var expectedIndex = RandomIndex(expectedReferrersList);
        var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);
        const string artifactType = "doc/example";
        var desc = RandomDescriptor();

        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            var expectedQuery = HttpUtility.ParseQueryString("");
            expectedQuery["artifactType"] = artifactType;
            var expectedQueryString = expectedQuery.ToString();

            if (req.RequestUri?.PathAndQuery == $"/v2/test/referrers/{desc.Digest}?{expectedQueryString}")
            {
                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [desc.Digest]);
                res.Headers.Add(_headerOciFiltersApplied, ["artifactType"]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        // filter out referrers with artifact type "doc/example"
        var cancellationToken = new CancellationToken();
        var returnedReferrers1 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByApi(desc, artifactType, cancellationToken))
        {
            returnedReferrers1.Add(referrer);
        }

        Assert.True(returnedReferrers1.All(referrer => referrer.ArtifactType == artifactType));
        Assert.Equal(3, returnedReferrers1.Count);
    }

    [Fact]
    public async Task Repository_ReferrersByApi_SinglePageWithClientSideFilter_Successfully()
    {
        var expectedReferrersList = new List<Descriptor>
        {
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/example"),
        };
        var expectedIndex = RandomIndex(expectedReferrersList);
        var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);
        const string artifactType = "doc/example";
        var desc = RandomDescriptor();

        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            var expectedQuery = HttpUtility.ParseQueryString("");
            expectedQuery["artifactType"] = artifactType;
            var expectedQueryString = expectedQuery.ToString();

            if (req.RequestUri?.PathAndQuery == $"/v2/test/referrers/{desc.Digest}?{expectedQueryString}")
            {
                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [desc.Digest]);
                res.Headers.Add(_headerOciFiltersApplied, ["abc/abc"]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        // filter out referrers with artifact type "doc/example"
        var cancellationToken = new CancellationToken();
        var returnedReferrers1 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByApi(desc, artifactType, cancellationToken))
        {
            returnedReferrers1.Add(referrer);
        }
        Assert.True(returnedReferrers1.All(referrer => referrer.ArtifactType == artifactType));
        Assert.Equal(3, returnedReferrers1.Count);
    }

    [Fact]
    public async Task Repository_ReferrersByApi_ThrowsNotSupportedException_WhenReferrersApiNotSupported()
    {
        var desc = RandomDescriptor();
        static HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var returnedReferrers1 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersByApi(desc, cancellationToken))
        {
            returnedReferrers1.Add(referrer);
        }

        Assert.Empty(returnedReferrers1);
    }

    [Fact]
    public async Task PingReferrers_ShouldReturnTrueWhenReferrersAPISupported()
    {
        static HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/referrers/{Referrers.ZeroDigest}")
            {
                res.Content.Headers.Add("Content-Type", MediaType.ImageIndex);
                res.StatusCode = HttpStatusCode.OK;
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var result = await repo.PingReferrersAsync(cancellationToken);
        Assert.True(result);
        Assert.Equal(Referrers.ReferrersState.Supported, repo.ReferrersState);
    }

    [Fact]
    public async Task PingReferrers_WaitsForSemaphoreRelease()
    {
        static HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/referrers/{Referrers.ZeroDigest}")
            {
                res.Content.Headers.Add("Content-Type", MediaType.ImageIndex);
                res.StatusCode = HttpStatusCode.OK;
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var ping1 = repo.PingReferrersAsync(cancellationToken);
        await Task.Delay(50, cancellationToken);
        var ping2 = repo.PingReferrersAsync(cancellationToken);
        Assert.True(ping1.IsCompletedSuccessfully);
        Assert.True(ping2.IsCompletedSuccessfully);
        Assert.Equal(Referrers.ReferrersState.Supported, repo.ReferrersState);
    }

    [Fact]
    public async Task PingReferrers_LimitsConcurrency()
    {
        static HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/referrers/{Referrers.ZeroDigest}")
            {
                res.Content.Headers.Add("Content-Type", MediaType.ImageIndex);
                res.StatusCode = HttpStatusCode.OK;
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);

        var tasks = new List<Task<bool>>();
        for (int i = 0; i < 5; ++i)
        {
            tasks.Add(repo.PingReferrersAsync(cancellationToken));
        }

        var results = await Task.WhenAll(tasks);
        Assert.All(results, result => Assert.True(result));
        Assert.Equal(Referrers.ReferrersState.Supported, repo.ReferrersState);
    }

    [Fact]
    public async Task PingReferrers_ShouldReturnFalseWhenReferrersAPINotSupportedNoContentTypeHeader()
    {
        static HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/referrers/{Referrers.ZeroDigest}")
            {
                res.StatusCode = HttpStatusCode.OK;
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var result = await repo.PingReferrersAsync(cancellationToken);
        Assert.False(result);
        Assert.Equal(Referrers.ReferrersState.NotSupported, repo.ReferrersState);
    }

    [Fact]
    public async Task Repository_ReferrersByApi_ThrowsResponseException_WhenRepoNotFound()
    {
        var desc = RandomDescriptor();
        static HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            res.Content = new StringContent(@"{ ""errors"": [ { ""code"": ""NAME_UNKNOWN"", ""message"": ""some error"" } ] }");
            res.StatusCode = HttpStatusCode.NotFound;
            return res;
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        var isInvoked = false;
        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var exception = await Assert.ThrowsAsync<ResponseException>(async () =>
        {
            await foreach (var _ in repo.FetchReferrersByApi(desc, cancellationToken))
            {
                isInvoked = true;
            }
        });

        Assert.False(isInvoked);
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        Assert.NotNull(exception.Errors);
        Assert.Single(exception.Errors);
        Assert.Equal("NAME_UNKNOWN", exception.Errors[0].Code);
        Assert.Equal("some error", exception.Errors[0].Message);
    }

    [Fact]
    public async Task Repository_ReferrersByApi_ThrowsResponseException_WhenServerErrors()
    {
        var desc = RandomDescriptor();
        static HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            res.Content = new StringContent(@"{ ""errors"": [ { ""code"": ""INTERNAL_SERVER_ERROR"", ""message"": ""some error"" } ] }");
            res.StatusCode = HttpStatusCode.InternalServerError;
            return res;
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        var isInvoked = false;
        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var exception = await Assert.ThrowsAsync<ResponseException>(async () =>
        {
            await foreach (var _ in repo.FetchReferrersByApi(desc, cancellationToken))
            {
                isInvoked = true;
            }
        });
        Assert.False(isInvoked);
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        Assert.NotNull(exception.Errors);
        Assert.Single(exception.Errors);
        Assert.Equal("INTERNAL_SERVER_ERROR", exception.Errors[0].Code);
        Assert.Equal("some error", exception.Errors[0].Message);
    }

    [Fact]
    public async Task Repository_ReferrersByApi_WhenContentIsNotImageIndex()
    {
        var expectedReferrersList = new List<Descriptor>
        {
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/example"),
        };
        var expectedIndex = RandomIndex(expectedReferrersList);
        var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);
        const string artifactType = "doc/example";
        var desc = RandomDescriptor();

        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            var expectedQuery = HttpUtility.ParseQueryString("");
            expectedQuery["artifactType"] = artifactType;
            var expectedQueryString = expectedQuery.ToString();

            if (req.RequestUri?.PathAndQuery == $"/v2/test/referrers/{desc.Digest}?{expectedQueryString}")
            {
                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageManifest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        var cancellationToken = new CancellationToken();
        var returnedReferrers = new List<Descriptor>();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        await foreach (var referrer in repo.FetchReferrersByApi(desc, artifactType, cancellationToken))
        {
            returnedReferrers.Add(referrer);
        }
        Assert.Equal(Referrers.ReferrersState.NotSupported, repo.ReferrersState);
        Assert.Empty(returnedReferrers);
    }

    [Fact]
    public async Task Repository_ReferrersAsync_SinglePage_ReferrersApiSupported()
    {
        var expectedReferrersList = new List<Descriptor>
        {
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/example"),
        };
        var expectedIndex = RandomIndex(expectedReferrersList);
        var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);
        const string artifactType = "doc/example";
        var desc = RandomDescriptor();

        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            var expectedQuery = HttpUtility.ParseQueryString("");
            expectedQuery["artifactType"] = artifactType;
            var expectedQueryString = expectedQuery.ToString();

            if (req.RequestUri?.PathAndQuery == $"/v2/test/referrers/{desc.Digest}?{expectedQueryString}")
            {
                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [desc.Digest]);
                res.Headers.Add(_headerOciFiltersApplied, ["abc/abc"]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        // filter out referrers with artifact type "doc/example"
        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var returnedReferrers = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersAsync(desc, artifactType, cancellationToken))
        {
            returnedReferrers.Add(referrer);
        }
        Assert.True(returnedReferrers.All(referrer => referrer.ArtifactType == artifactType));
        Assert.Equal(3, returnedReferrers.Count);
        Assert.Equal(Referrers.ReferrersState.Supported, repo.ReferrersState);
    }

    [Fact]
    public async Task Repository_ReferrersAsync_MultiplePages_ReferrersApiSupported()
    {
        var expectedReferrersList = new List<List<Descriptor>>
        {
            new (){
                RandomDescriptor(artifactType: "first/example"),
                RandomDescriptor(artifactType: "first/example"),
                RandomDescriptor(artifactType: "first/example"),
                RandomDescriptor(artifactType: "first/example")
            },
            new (){
                RandomDescriptor(artifactType: "second/example"),
                RandomDescriptor(artifactType: "second/example"),
                RandomDescriptor(artifactType: "second/example"),
                RandomDescriptor(artifactType: "second/example")
            },
            new (){
                RandomDescriptor(artifactType: "third/example"),
                RandomDescriptor(artifactType: "third/example"),
                RandomDescriptor(artifactType: "third/example"),
                RandomDescriptor(artifactType: "third/example")
            },

        };

        var desc = RandomDescriptor();

        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            var path = $"/v2/test/referrers/{desc.Digest}";
            IList<Descriptor>? referrers = null;
            if (req.RequestUri?.AbsolutePath == path)
            {
                var query = HttpUtility.ParseQueryString(req.RequestUri.Query);
                switch (query.Get("test"))
                {
                    case "foo":
                        res.Headers.Add("Link", [$"<{req.RequestUri.Scheme}://{req.RequestUri.Host}{path}?test=bar>; rel=\"next\""]);
                        referrers = expectedReferrersList.ElementAtOrDefault(1);
                        break;
                    case "bar":
                        referrers = expectedReferrersList.ElementAtOrDefault(2);
                        break;
                    default:
                        referrers = expectedReferrersList.ElementAtOrDefault(0);
                        res.Headers.Add("Link", [$"<{path}?test=foo>; rel=\"next\""]);
                        break;
                }

                var expectedIndex = RandomIndex(referrers);
                var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);

                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [desc.Digest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var returnedReferrers = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersAsync(desc, cancellationToken))
        {
            returnedReferrers.Add(referrer);
        }
        Assert.Equivalent(expectedReferrersList.SelectMany(list => list).ToList(), returnedReferrers);
        Assert.Equal(Referrers.ReferrersState.Supported, repo.ReferrersState);
    }

    [Fact]
    public async Task Repository_ReferrersAsync_WhenReferrersApiNotSupported()
    {
        var referrersList = new List<Descriptor>
        {
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"abc/abc"),
            RandomDescriptor(artifactType:"doc/example"),
            RandomDescriptor(artifactType:"doc/example"),
        };
        var expectedIndex = RandomIndex(referrersList);
        var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);
        var expectedIndexDesc = new Descriptor()
        {
            Digest = ComputeSha256(expectedIndexBytes),
            MediaType = MediaType.ImageIndex,
        };

        var desc = RandomDescriptor();
        var referrersTag = Referrers.BuildReferrersTag(desc);

        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{referrersTag}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) && !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [expectedIndexDesc.Digest]);
                return res;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        var cancellationToken = new CancellationToken();
        var returnedReferrers1 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersAsync(desc, cancellationToken))
        {
            returnedReferrers1.Add(referrer);
        }
        Assert.Equivalent(expectedIndex.Manifests, returnedReferrers1);

        // filter out referrers with artifact type doc/example
        var artifactType2 = "doc/example";
        var returnedReferrers2 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersAsync(desc, artifactType2, cancellationToken))
        {
            returnedReferrers2.Add(referrer);
        }
        Assert.Equal(3, returnedReferrers2.Count);
        Assert.True(returnedReferrers2.All(referrer => referrer.ArtifactType == artifactType2));

        // filter out non-existent referrers with artifact type non/non
        var artifactType3 = "non/non";
        var returnedReferrers3 = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersAsync(desc, artifactType3, cancellationToken))
        {
            returnedReferrers3.Add(referrer);
        }
        Assert.Empty(returnedReferrers3);
    }

    [Fact]
    public async Task Repository_ReferrersAsync_ReferrersStateUnknown_ReferrersApiNotSupported()
    {
        var referrersList = new List<Descriptor>
        {
            RandomDescriptor(artifactType: "doc/example"),
            RandomDescriptor(artifactType: "doc/abc"),
            RandomDescriptor(artifactType: "abc/abc"),
            RandomDescriptor(artifactType: "abc/abc"),
            RandomDescriptor(artifactType: "doc/example"),
            RandomDescriptor(artifactType: "doc/example"),
        };
        var expectedIndex = RandomIndex(referrersList);
        var expectedIndexBytes = JsonSerializer.SerializeToUtf8Bytes(expectedIndex);
        var desc = RandomDescriptor();
        var referrersTag = Referrers.BuildReferrersTag(desc);

        HttpResponseMessage MockedHttpHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            if (req.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/referrers/{desc.Digest}")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (req.RequestUri?.AbsolutePath == $"/v2/test/manifests/{referrersTag}")
            {
                if (req.Headers.TryGetValues("Accept", out IEnumerable<string>? values) &&
                    !values.Contains(MediaType.ImageIndex))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                res.Content = new ByteArrayContent(expectedIndexBytes);
                res.Content.Headers.Add("Content-Type", [MediaType.ImageIndex]);
                res.Headers.Add(_dockerContentDigestHeader, [ComputeSha256(expectedIndexBytes)]);
                return res;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockedHttpHandler),
            PlainHttp = true,
        });

        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        var returnedReferrers = new List<Descriptor>();
        await foreach (var referrer in repo.FetchReferrersAsync(desc, cancellationToken))
        {
            returnedReferrers.Add(referrer);
        }

        Assert.Equivalent(expectedIndex.Manifests, returnedReferrers);
        Assert.Equal(Referrers.ReferrersState.NotSupported, repo.ReferrersState);
    }

    [Fact]
    public async Task PingReferrers_ShouldFailWhenReturnNotFound()
    {
        static HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req,
                StatusCode = HttpStatusCode.NotFound
            };

            if (req.Method == HttpMethod.Get && req.RequestUri?.AbsolutePath == $"/v2/test/referrers/{Referrers.ZeroDigest}")
            {
                return res;
            }

            var errors = new
            {
                errors = new[]
                {
                    new
                    {
                        message = "The repository could not be found.",
                        code = nameof(ErrorCode.NAME_UNKNOWN)
                    }
                }
            };
            res.Content = new StringContent(JsonSerializer.Serialize(errors), Encoding.UTF8, "application/json");
            return res;
        }
        var cancellationToken = new CancellationToken();

        // repo abc is not found
        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/abc"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        await Assert.ThrowsAsync<ResponseException>(async () => await repo.PingReferrersAsync(cancellationToken));
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);

        // referrer API is not supported
        var repo1 = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        Assert.Equal(Referrers.ReferrersState.Unknown, repo1.ReferrersState);
        var result = await repo1.PingReferrersAsync(cancellationToken);
        Assert.False(result);
        Assert.Equal(Referrers.ReferrersState.NotSupported, repo1.ReferrersState);
    }

    [Fact]
    public async Task PingReferrers_ShouldFailWhenBadRequestReturns()
    {
        static HttpResponseMessage MockHandler(HttpRequestMessage req, CancellationToken cancellationToken = default)
        {
            var res = new HttpResponseMessage
            {
                RequestMessage = req
            };
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        var repo = new Repository(new RepositoryOptions()
        {
            Reference = Reference.Parse("localhost:5000/test"),
            Client = CustomClient(MockHandler),
            PlainHttp = true,
        });
        var cancellationToken = new CancellationToken();
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
        await Assert.ThrowsAsync<ResponseException>(async () => await repo.PingReferrersAsync(cancellationToken));
        Assert.Equal(Referrers.ReferrersState.Unknown, repo.ReferrersState);
    }
}
