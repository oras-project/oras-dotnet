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
using OrasProject.Oras.Oci;
using OrasProject.Oras.Registry;
using Xunit;
using static OrasProject.Oras.Tests.Remote.Util.Util;

namespace OrasProject.Oras.Tests.Registry;

public class BlobLocationProviderTest
{
    /// <summary>
    /// An implementer written before the options overload was added.
    /// </summary>
    private sealed class LegacyProvider : IBlobLocationProvider
    {
        public Uri Location { get; } = new("https://storage.example.com/blob");

        public List<(Descriptor Target, CancellationToken Token)> Calls { get; } = [];

        public Task<Uri?> GetBlobLocationAsync(
            Descriptor target,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((target, cancellationToken));
            return Task.FromResult<Uri?>(Location);
        }
    }

    [Fact]
    public async Task GetBlobLocationAsync_DefaultImplementation_ForwardsToExistingOverload()
    {
        var legacy = new LegacyProvider();
        IBlobLocationProvider provider = legacy;
        var target = ZeroDescriptor();
        using var cts = new CancellationTokenSource();
        var options = new BlobLocationOptions
        {
            Headers = new Dictionary<string, IEnumerable<string>>
            {
                ["X-Custom-Header"] = ["value"]
            }
        };

        var location = await provider.GetBlobLocationAsync(target, options, cts.Token);

        Assert.Same(legacy.Location, location);
        var call = Assert.Single(legacy.Calls);
        Assert.Same(target, call.Target);
        Assert.Equal(cts.Token, call.Token);
    }
}
