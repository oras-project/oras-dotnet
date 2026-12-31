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

using System.Collections.Generic;

namespace OrasProject.Oras.Content;

/// <summary>
/// Base class for request options that support custom HTTP headers.
/// </summary>
/// <remarks>
/// Not all options apply to all implementations. HTTP-based implementations
/// (e.g., <see cref="global::OrasProject.Oras.Registry.Remote.BlobStore"/>,
/// <see cref="global::OrasProject.Oras.Registry.Remote.ManifestStore"/>)
/// support all options. Local or in-memory implementations may ignore
/// options that are not applicable to their transport.
/// </remarks>
public abstract class RequestOptions
{
    /// <summary>
    /// Custom HTTP headers to include in the request.
    /// </summary>
    /// <remarks>
    /// This property is only honored by HTTP-based registry implementations.
    /// Non-HTTP implementations (e.g., local OCI layout stores) will ignore this property.
    /// <para>
    /// A <c>Host</c> header replaces the host name sent to the registry, but does not change the
    /// server that is contacted. Over HTTPS it is also used as the server name for TLS, including
    /// certificate validation. Do not set it from untrusted input.
    /// </para>
    /// <para>
    /// If a header is also set in
    /// <see cref="global::OrasProject.Oras.Registry.Remote.Auth.Client.CustomHeaders"/>, both
    /// values are sent, with the value from this property first. Do not set a header that accepts
    /// only one value, such as <c>Host</c> or <c>Authorization</c>, in both places.
    /// </para>
    /// <para>
    /// If a fetch or resolve request is redirected, for example to a storage server, the HTTP
    /// client may send these headers to the redirect target as well. By default, .NET removes only
    /// <c>Authorization</c>. A <c>Host</c> header can make the redirected request fail. Do not put
    /// secrets meant only for the registry in other headers.
    /// </para>
    /// </remarks>
    public IDictionary<string, IEnumerable<string>>? Headers { get; set; }
}
